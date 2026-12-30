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
