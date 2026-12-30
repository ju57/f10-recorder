param(
    [ValidateNotNullOrWhiteSpace()][string]$Executable,
    [ValidateNotNullOrWhiteSpace()][string]$DataDirectory,
    [switch]$KeepOpen,
    [ValidateNotNullOrWhiteSpace()][string]$PackagePath,
    [switch]$Plan
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($Plan) {
    'Verify publication and open paused Settings with an unused smoke profile. Test notification and overlay. May claim global shortcuts and interrupt NVIDIA Instant Replay. No recording.'
    return
}
if ($Executable) {
    if ($PackagePath -or (Split-Path -Leaf $Executable) -ine 'F10Recorder.Desktop.exe') {
        throw 'Specify a single verified publication directory with -PackagePath.'
    }
    $PackagePath = Split-Path -Parent (Get-Item -LiteralPath $Executable).FullName
}
$options = @{}
if ($PackagePath) { $options.PackagePath = $PackagePath }
$package = & "$root/verify-publication.ps1" -AcquireLease @options
try {
$Executable = Join-Path $package.PackagePath 'F10Recorder.Desktop.exe'
if (-not $DataDirectory) { $DataDirectory = Join-Path $root ('artifacts/published-smoke-' + [guid]::NewGuid().ToString('N')) }
$DataDirectory = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($DataDirectory))
if ([IO.Path]::GetDirectoryName($DataDirectory) -ne (Join-Path $root 'artifacts') -or
    ([IO.DirectoryInfo]::new((Join-Path $root 'artifacts'))).LinkTarget) {
    throw 'Use a new smoke directory directly under artifacts/ in this checkout.'
}
if (Test-Path -LiteralPath $DataDirectory) { throw 'Choose an unused smoke directory. Existing profiles are preserved.' }
New-Item -ItemType Directory -Path $DataDirectory | Out-Null
# Current paused test profile. Keep the synthetic bindings independent of product defaults.
[ordered]@{
    SchemaVersion = 1
    ReplayMinutes = 5
    FramesPerSecond = 60
    BitrateMbps = 20
    SaveKey = 112
    SaveModifiers = 7
    OverlayKey = 113
    OverlayModifiers = 7
    ScreenshotKey = 123
    ScreenshotModifiers = 7
    OutputDirectory = Join-Path $DataDirectory 'clips'
    ScreenshotDirectory = Join-Path $DataDirectory 'screenshots'
} | ConvertTo-Json | Set-Content -LiteralPath "$DataDirectory/settings.json" -Encoding UTF8
@{ SchemaVersion = 1; Paused = $true; UserStopped = $false; ActivationRequired = $false } |
    ConvertTo-Json | Set-Content -LiteralPath "$DataDirectory/worker-state.json" -Encoding UTF8
if (-not ('F10PublishedProbe' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class F10PublishedProbe {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    public static IntPtr FindByTitle(string title) { return FindWindow(null, title); }
    [DllImport("user32.dll")] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    public static bool Owned(IntPtr window, int processId) =>
        GetWindowThreadProcessId(window, out int pid) != 0 && pid == processId;
    public static Rect VisibleBounds(IntPtr window, int processId) {
        if (!Owned(window, processId) || !IsWindowVisible(window) || !GetWindowRect(window, out Rect bounds)
            || bounds.Left >= bounds.Right || bounds.Top >= bounds.Bottom)
            throw new InvalidOperationException("Expected a visible window belonging to the probe.");
        return bounds;
    }
    public static IntPtr Notice(int processId) {
        IntPtr window = IntPtr.Zero;
        while ((window = FindWindowEx(IntPtr.Zero, window, null, "F10 Recorder Notification")) != IntPtr.Zero)
            if (Owned(window, processId) && IsWindowVisible(window)) return window;
        throw new InvalidOperationException("Missing visible notification.");
    }
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect rect);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
}
'@
}
$configBefore = (Get-FileHash -LiteralPath (Join-Path $DataDirectory 'settings.json')).Hash
$arguments = '--paused --settings --data-dir "' + $DataDirectory + '"'
$start = [Diagnostics.ProcessStartInfo]::new($Executable, $arguments)
$start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.WindowStyle = 'Hidden'
$start.Environment['DOTNET_ROOT'] = Join-Path $DataDirectory 'no-installed-runtime'
$start.Environment['DOTNET_ROOT_X64'] = $start.Environment['DOTNET_ROOT']
function Invoke-ProbeCommand([string]$Command) {
    $request = [Diagnostics.ProcessStartInfo]::new($Executable)
    $request.UseShellExecute = $false
    $request.CreateNoWindow = $true
    foreach ($arg in $Command,'--data-dir',$DataDirectory) { $request.ArgumentList.Add($arg) }
    $helper = [Diagnostics.Process]::Start($request)
    try {
        if (-not $helper.WaitForExit(45000)) { throw "$Command timed out for $DataDirectory." }
        if ($helper.ExitCode -ne 0) { throw "$Command exited with $($helper.ExitCode) for $DataDirectory." }
    } finally { $helper.Dispose() }
}
$probeFailure = $null
$worker = $null
$process = [Diagnostics.Process]::Start($start)
$statusFile = Join-Path $DataDirectory 'status.json'
function Wait-State([scriptblock]$Condition) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        Start-Sleep -Milliseconds 100
        if ($process.HasExited) { throw "Published application exited: $($process.ExitCode)" }
        try { $script:probeState = Get-Content -LiteralPath $statusFile -Raw | ConvertFrom-Json } catch { continue }
        if ($probeState.UiProcessId -ne $process.Id) { continue }
        if (& $Condition) { return }
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Published application did not reach the requested state.'
}
try {
    Wait-State { $probeState.Ui -eq 'Avalonia' -and $probeState.Paused -and $probeState.SettingsVisible }
    $worker = Get-Process -Id $probeState.WorkerProcessId
    # Hold the original process handle even if the UI exits first.
    $null = $worker.Handle
    $controlTitle = $probeState.ControlTitle
    if (-not $probeState.DesktopBuild.BuildId) { throw 'Desktop did not report its build identity.' }
    $selected = & $Executable --build-info | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $selected.BuildId -cnotmatch '^[A-F0-9]{64}$' -or
        $selected.BuildId -cne $package.Build.BuildId -or $process.Path -ne $Executable -or
        $worker.Id -eq $process.Id -or $worker.Path -ne $Executable -or
        $probeState.DesktopBuild.BuildId -cne $selected.BuildId -or
        $probeState.WorkerBuild.BuildId -cne $selected.BuildId) {
        throw 'Desktop or worker does not match the selected executable.'
    }
    foreach ($log in 'recorder.log', 'worker.log') {
        if (-not (Select-String -LiteralPath (Join-Path $DataDirectory $log) -SimpleMatch $selected.BuildId -Quiet)) {
            throw "$log did not identify the selected build."
        }
    }
    $window = [F10PublishedProbe]::FindByTitle($controlTitle)
    if (-not [F10PublishedProbe]::Owned($window, $probeState.WorkerProcessId)) { throw 'Native control window was not created.' }
    # Save while paused produces a passive notice without recording any footage.
    if (-not [F10PublishedProbe]::PostMessage($window,0x0312,[IntPtr]1,[IntPtr]::Zero)) { throw 'Could not dispatch the paused-save probe.' }
    Wait-State { $probeState.NotificationVisible -and $probeState.NotificationTitle -eq 'Replay not saved' }
    $notice = [F10PublishedProbe]::Notice($process.Id)
    $before = [F10PublishedProbe]::VisibleBounds($notice, $process.Id)
    # Send through a second copy of the published executable: proves single-instance routing.
    Invoke-ProbeCommand '--overlay'
    Wait-State { $probeState.OverlayVisible }
    # The overlay opens at the left edge. The same card should stay visible on the right.
    $beside = [F10PublishedProbe]::VisibleBounds($notice, $process.Id)
    $overlay = [F10PublishedProbe]::VisibleBounds($probeState.OverlayWindow, $process.Id)
    if ($beside.Right -ne $before.Right -or ($beside.Left -lt $overlay.Right -and
        $beside.Right -gt $overlay.Left -and $beside.Top -lt $overlay.Bottom -and $beside.Bottom -gt $overlay.Top)) {
        throw 'Notification moved from the right edge or overlapped the controls.'
    }
    Invoke-ProbeCommand '--overlay'
    Wait-State { -not $probeState.OverlayVisible -and $probeState.SettingsVisible }
    if ((Get-FileHash -LiteralPath (Join-Path $DataDirectory 'settings.json')).Hash -ne $configBefore) { throw 'Cold launch changed recording preferences.' }
    if ($process.HasExited -or $worker.HasExited) { throw 'Published pair exited unexpectedly.' }
} catch {
    $probeFailure = $_.Exception
    throw
} finally {
    try {
        if (-not $KeepOpen) {
            # Profile-specific Quit routes directly to the worker if its UI exited first.
            Invoke-ProbeCommand '--quit'
            $uiStopped = $process.WaitForExit(20000)
            $workerStopped = $worker -and $worker.WaitForExit(20000)
            if (-not $uiStopped -or -not $workerStopped -or $process.ExitCode -ne 0 -or $worker.ExitCode -ne 0) {
                throw "Could not verify clean UI and worker shutdown for $DataDirectory."
            }
        }
    } catch {
        if ($probeFailure) {
            throw [AggregateException]::new('Published probe and shutdown failed.',
                [Exception[]]@($probeFailure, $_.Exception))
        }
        throw
    } finally {
        if ($worker) { $worker.Dispose() }
        $process.Dispose()
    }
}
'Passed: self-contained cold launch, visible Settings, paused state, single-instance commands, notification placement and preserved preferences.'
} finally { $package.Lease.Dispose() }
