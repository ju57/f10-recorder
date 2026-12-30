param([switch]$Plan, [switch]$Visible)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$run = Join-Path $root 'run.ps1'
if ($Plan) {
    'In a disposable checkout, check missing publication or use -Visible after publishing to open two paused sessions serially, with a temporary source edit before explicit reuse. Global shortcuts and NVIDIA Instant Replay may be affected.'
    return
}
function Assert-Rejection([string]$Expected, [string[]]$Options) {
    $message = & pwsh -NoProfile -File $run -Published @Options 2>&1 | Out-String
    if (-not $LASTEXITCODE -or $message -notmatch $Expected) {
        throw "Expected $Expected. Got $message"
    }
}
Assert-Rejection 'Select either' @('-Plan','-NoBuild')
Assert-Rejection 'Cannot use publication' @('-Plan','-PackagePath',"$root/tests/missing-publication")
if (-not $Visible) {
    if (Test-Path "$root/bin/publications/latest.json") { throw 'Use an unpublished disposable checkout.' }
    Assert-Rejection 'build.ps1 -Publish' @('-Plan')
    return
}

$profilePath = Join-Path $root 'artifacts/development/profiles/default'
if (Test-Path $profilePath) { throw 'Use a disposable checkout with no default development profile.' }
function Get-ExternalState {
    $installed = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'F10Recorder'
    foreach ($path in "$installed/settings.json","$installed/worker-state.json","$installed/application/F10Recorder.exe","$root/bin/avalonia/F10Recorder.Desktop.exe") {
        if (Test-Path -LiteralPath $path) { "$path $((Get-FileHash -LiteralPath $path).Hash)" }
    }
    [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run','F10Recorder',$null)
}
$before = Get-ExternalState | Out-String
function Test-PublishedLaunch([hashtable]$Selection) {
    $launchedUi = $null
    try {
        $expected = Join-Path $package.PackagePath 'F10Recorder.Desktop.exe'
        $log = & $run -Published -Offline @Selection | Out-String
        if ($log -notmatch 'Paused Settings PID (\d+)') { throw "Missing launch PID. $log" }
        $launchedUi = [int]$Matches[1]
        if (!$log.Contains($package.Build.BuildId) -or !$log.Contains($package.PackagePath)) { throw "Missing publication identity. $log" }
        $ui = Get-Content "$profilePath/status.json" -Raw | ConvertFrom-Json
        $worker = Get-Content "$profilePath/worker-status.json" -Raw | ConvertFrom-Json
        if ($ui.StartupControlEnabled -ne $false -or -not $ui.SettingsVisible -or -not $ui.Development -or
            -not $ui.Paused -or -not $worker.Paused -or $ui.CaptureProcessId -or
            $ui.DesktopBuild.BuildId -cne $package.Build.BuildId -or $worker.Build.BuildId -cne $package.Build.BuildId -or
            (Get-Process -Id $ui.UiProcessId).Path -ne $expected -or (Get-Process -Id $worker.WorkerProcessId).Path -ne $expected) {
            throw 'Expected paused, matching published Settings and worker.'
        }
        Assert-Rejection 'Already\s+running' @('-PackagePath',$package.PackagePath)
        if ((Get-Content "$profilePath/status.json" -Raw | ConvertFrom-Json).UiProcessId -ne $ui.UiProcessId) {
            throw 'Conflict replaced the active instance.'
        }
        $log
    } finally {
        . "$root/development-instance.ps1"
        $active = Get-DevelopmentInstance $profilePath
        if ($launchedUi -and $active) {
            if ($active.Window.Id -ne $launchedUi) { throw 'Profile ownership changed. Check processes manually.' }
            Stop-DevelopmentInstance $active $expected $profilePath -SelfContained
        }
    }
}

$previous = $env:F10_DOTNET
$package = & "$root/verify-publication.ps1" -AcquireLease
try {
    $env:F10_DOTNET = Join-Path $root 'missing-sdk.exe'
    Test-PublishedLaunch @{}
    # A new source file makes the default stale. Keep it as evidence outside the source tree.
    $name = "Publication-$([guid]::NewGuid().ToString('N')).cs"
    $edit = Join-Path $root "src/$name"
    '// Deliberate publication input change' | Set-Content -LiteralPath $edit
    try {
        Assert-Rejection 'Stale\s+publication' @('-Plan')
        Test-PublishedLaunch @{ PackagePath = $package.PackagePath }
    } finally { [IO.File]::Move($edit, "$root/artifacts/$name") }
} finally {
    $env:F10_DOTNET = $previous
    $package.Lease.Dispose()
}
if ((Get-ExternalState | Out-String) -cne $before) { throw 'Installed state, startup or local build changed.' }
