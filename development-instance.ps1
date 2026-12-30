# Status files survive shutdown. Keep the process handles for exit verification,
# but never use a PID or an on-disk report as authority to stop a worker.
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
        $process = Get-Process -Id $id -ErrorAction SilentlyContinue
        if (-not $process -or $process.StartTime.ToUniversalTime() -gt $item.LastWriteTimeUtc) { continue }
        if ($isUi) { $ui = $state; $window = $process }
        else { $worker = $state; $recorder = $process }
    }
    if ($window -or $recorder) {
        $description = "Already running in $Profile. Desktop $($ui.DesktopBuild.BuildId) PID $($window.Id), worker $($worker.Build.BuildId) PID $($recorder.Id)."
        [pscustomobject]@{ Description = $description; Ui = $ui; Worker = $worker; Window = $window; Recorder = $recorder }
    }
}

function Assert-DesktopOutputIdle([string]$Executable) {
    $processes = Get-Process -Name F10Recorder.Desktop -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $Executable }
    if (-not $processes) { return }
    $profiles = Join-Path $PSScriptRoot 'artifacts/development/profiles'
    if (Test-Path -LiteralPath $profiles) {
        foreach ($profile in Get-ChildItem -LiteralPath $profiles -Directory -Attributes !ReparsePoint) {
            $active = Get-DevelopmentInstance $profile.FullName
            if ($active -and ($active.Window.Path -eq $Executable -or $active.Recorder.Path -eq $Executable)) {
                throw "$($active.Description) Quit before rebuilding."
            }
        }
    }
    throw "Cannot replace running $Executable. Verify the profile and quit before rebuilding."
}

function Stop-DevelopmentInstance($Active, [string]$Executable, [string]$Profile) {
    $ui = $Active.Ui
    $worker = $Active.Worker
    if (-not $ui.Development -or -not $worker.Development -or
        $Active.Window.Path -ne $Executable -or $Active.Recorder.Path -ne $Executable -or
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
    $start = New-DevelopmentStart $Executable
    $start.Environment['F10_DEVELOPMENT_LAUNCH_ID'] = $worker.DevelopmentLaunchId
    foreach ($arg in '--development','--development-quit',$worker.Instance,$ui.UiProcessId,'--data-dir',$Profile) {
        $start.ArgumentList.Add($arg)
    }
    $request = [Diagnostics.Process]::Start($start)
    try {
        if (-not $request.WaitForExit(15000) -or $request.ExitCode -or
            -not $Active.Recorder.WaitForExit(20000) -or -not $Active.Window.WaitForExit(5000)) {
            throw "Graceful shutdown not confirmed in $Profile. Check F10 before retrying."
        }
    } finally { $request.Dispose() }
}

function New-DevelopmentStart([string]$Executable) {
    $sdk = & "$PSScriptRoot/resolve-sdk.ps1" -Inspect
    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    $start.WorkingDirectory = Split-Path $Executable
    $start.UseShellExecute = $false
    $start.Environment['DOTNET_ROOT'] = Split-Path $sdk
    $start.Environment["DOTNET_ROOT_$([Runtime.InteropServices.RuntimeInformation]::OSArchitecture)"] = Split-Path $sdk
    $start
}
