# Status files survive shutdown. Never use a PID or an on-disk report as
# authority to stop a worker. The current-user worker confirms both owners.
function Test-DesktopImage([string]$Path, [string]$Executable) {
    if (-not $Path) { throw 'Cannot identify running Desktop image.' }
    if ($Path -eq $Executable) { return $true }
    if (-not $IsWindows -or -not [IO.File]::Exists($Executable)) { return $false }
    if (-not ('F10DesktopImage' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class F10DesktopImage
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind,
        [Out] byte[] information, uint size);

    public static string Identity(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // FileIdInfo includes the volume serial number and the 128-bit file ID.
        byte[] information = new byte[24];
        if (!GetFileInformationByHandleEx(file, 18, information, 24))
        {
            throw new System.ComponentModel.Win32Exception();
        }
        return Convert.ToHexString(information);
    }
}
'@
    }
    [F10DesktopImage]::Identity($Path) -ceq [F10DesktopImage]::Identity($Executable)
}

function Get-DesktopProcess([int]$Id) {
    $process = Get-Process -Id $Id -ErrorAction SilentlyContinue
    if (-not $process) { return }
    try {
        [pscustomobject]@{ Id = $Id; Path = $process.Path; StartTime = $process.StartTime }
    } finally { $process.Dispose() }
}

function Get-DevelopmentInstance([string]$Profile) {
    $ui = $worker = $window = $recorder = $null
    foreach ($file in 'worker-status.json','status.json') {
        $path = Join-Path $Profile $file
        if (-not [IO.File]::Exists($path)) { continue }
        $item = Get-Item -LiteralPath $path
        $state = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        $isUi = $file -eq 'status.json'
        $id = if ($isUi) { $state.UiProcessId } else { $state.WorkerProcessId }
        if (-not $id) { throw "Unknown process identity in $path." }
        $process = Get-DesktopProcess $id
        if (-not $process -or $process.StartTime.ToUniversalTime() -gt $item.LastWriteTimeUtc) { continue }
        if ($isUi) { $ui = $state; $window = $process }
        else { $worker = $state; $recorder = $process }
    }
    if ($window -or $recorder) {
        $description = "Already running per unverified profile report in $Profile. Desktop $($ui.DesktopBuild.BuildId) PID $($window.Id), worker $($worker.Build.BuildId) PID $($recorder.Id)."
        [pscustomobject]@{ Description = $description; Ui = $ui; Worker = $worker; Window = $window; Recorder = $recorder }
    }
}

function Assert-DesktopOutputIdle([string]$Executable) {
    $processes = Get-Process -Name F10Recorder.Desktop -ErrorAction SilentlyContinue
    try {
        $owners = foreach ($process in $processes) {
            if (-not $process.HasExited -and (Test-DesktopImage $process.Path $Executable)) { $process.Id }
        }
    } finally {
        foreach ($process in $processes) { $process.Dispose() }
    }
    if (-not $owners) { return }
    $profiles = Join-Path $PSScriptRoot 'artifacts/development/profiles'
    if (Test-Path -LiteralPath $profiles) {
        foreach ($profile in Get-ChildItem -LiteralPath $profiles -Directory -Attributes !ReparsePoint) {
            $active = Get-DevelopmentInstance $profile.FullName
            if ($active -and ($active.Window.Id -in $owners -or $active.Recorder.Id -in $owners)) {
                throw "$($active.Description) Quit before rebuilding."
            }
        }
    }
    throw "Cannot replace running $Executable. Verify the profile and quit before rebuilding."
}

function Stop-DevelopmentInstance($Active, [string]$Executable, [string]$Profile, [switch]$SelfContained) {
    $ui = $Active.Ui
    $worker = $Active.Worker
    if (-not $ui.Development -or -not $worker.Development -or
        -not (Test-DesktopImage $Active.Window.Path $Executable) -or
        -not (Test-DesktopImage $Active.Recorder.Path $Executable) -or
        $ui.WorkerProcessId -ne $Active.Recorder.Id -or $ui.DevelopmentLaunchId -cnotmatch '^[a-f0-9]{32}$' -or
        $ui.DevelopmentLaunchId -cne $worker.DevelopmentLaunchId -or $worker.Instance -cnotmatch '^[a-f0-9]{32}$' -or
        -not $worker.Build.BuildId -or $ui.DesktopBuild.BuildId -cne $worker.Build.BuildId -or
        $ui.WorkerBuild.BuildId -cne $worker.Build.BuildId) {
        throw "Uncertain development ownership in $Profile. Verify the instance and quit manually."
    }
    if (-not $worker.Paused -or -not $ui.Paused -or $ui.CaptureProcessId -or $ui.SavingReplay -or
        $worker.Saving -or $worker.Applying -or $worker.ScreenshotInProgress -or $worker.Stopping -or
        $worker.ManualRecording -or $worker.Finalizing -or $ui.ManualRecording -or $ui.Finalizing) {
        throw "Recorder busy in $Profile. Pause and wait for work to finish."
    }
    $start = New-DevelopmentStart $Executable -SelfContained:$SelfContained
    $start.Environment['F10_DEVELOPMENT_LAUNCH_ID'] = $worker.DevelopmentLaunchId
    foreach ($arg in '--development','--development-quit',$worker.Instance,$ui.UiProcessId,'--data-dir',$Profile) {
        $start.ArgumentList.Add($arg)
    }
    $window = $recorder = $request = $null
    try {
        $window = Get-Process -Id $Active.Window.Id
        $recorder = Get-Process -Id $Active.Recorder.Id
        if ($window.StartTime -ne $Active.Window.StartTime -or $recorder.StartTime -ne $Active.Recorder.StartTime) {
            throw "Development ownership changed in $Profile."
        }
        # A delayed helper startup must consume the same deadline as UI dispatch.
        $start.Environment['F10_DEVELOPMENT_QUIT_TICK'] = [string][Environment]::TickCount64
        $request = [Diagnostics.Process]::Start($start)
        if (-not $request.WaitForExit(15000) -or $request.ExitCode -or
            -not $recorder.WaitForExit(20000) -or -not $window.WaitForExit(5000)) {
            throw "Graceful shutdown not confirmed in $Profile. Check F10 before retrying."
        }
    } finally {
        foreach ($process in $window,$recorder,$request) { if ($process) { $process.Dispose() } }
    }
}

function New-DevelopmentStart([string]$Executable, [switch]$SelfContained) {
    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    $start.WorkingDirectory = Split-Path $Executable
    $start.UseShellExecute = $false
    # An explicit publication may reside in another checkout. The development
    # profile and recording tools belong to the launcher, even in that case.
    $start.Environment['F10_DEVELOPMENT_CHECKOUT'] = $PSScriptRoot
    if ($SelfContained) { return $start }
    $sdk = & "$PSScriptRoot/resolve-sdk.ps1" -Inspect
    $start.Environment['DOTNET_ROOT'] = Split-Path $sdk
    $start.Environment["DOTNET_ROOT_$([Runtime.InteropServices.RuntimeInformation]::OSArchitecture)"] = Split-Path $sdk
    $start
}
