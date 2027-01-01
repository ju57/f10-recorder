[CmdletBinding()]
param([switch]$Plan, [switch]$Visible)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    Write-Output 'Minimal offline fixture. -Visible uses two isolated Git snapshots, builds, launches concurrently and restarts paused Settings and workers. May claim global shortcuts and interrupt NVIDIA Instant Replay. No recording. Retire successful Windows fixtures. Preserve failures.'
    return
}
if ($Visible -and !$IsWindows) { throw 'Visible launcher checks require Windows.' }
$repo = Split-Path $PSScriptRoot
if ($IsWindows -and $MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test run -Parameters $PSBoundParameters
    return
}
$scenario = if ($IsWindows) { $fixtureRoot } else { Join-Path $repo "artifacts/r-$([guid]::NewGuid())" }
$root = Join-Path $scenario 'a'
if ($Visible) {
    New-TestCheckout $root
} else {
    $null = New-Item -ItemType Directory -Path $root
    foreach ($script in 'run.ps1','development-instance.ps1','build.ps1','nuget-cache.ps1',
             'resolve-sdk.ps1','sdk-policy.ps1','global.json','sdk-checksums.json') {
        Copy-Item -LiteralPath "$repo/$script" -Destination $root
    }
    if ($IsWindows) { Save-TestInputs $root }
}
$run = Join-Path $root 'run.ps1'


function Assert-LaunchFailure([string]$Expected, [string[]]$Options) {
    $log = & pwsh -NoProfile -File $run @Options 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0 -or $log -notmatch $Expected) {
        throw "Expected launch failure matching $Expected. Got $log"
    }
}

Assert-LaunchFailure '(?s)Missing.*F10Recorder.Desktop.exe.*build.ps1' @('-NoBuild')
Assert-LaunchFailure 'Prepare dependencies online' @('-Offline')
if (Test-Path "$root/artifacts/development/profiles") { throw 'Failed build opened a profile.' }
# An incompatible managed assembly and an inert apphost must be rejected before launch.
$stale = Join-Path $scenario 'stale'
$bin = New-Item -ItemType Directory -Path "$stale/bin/avalonia"
Copy-Item $run "$stale/run.ps1"
Copy-Item "$root/development-instance.ps1" $stale
Copy-Item ([object].Assembly.Location) "$bin/F10Recorder.Desktop.dll"
'Not executable' | Set-Content "$bin/F10Recorder.Desktop.exe"
if ($IsWindows) { Save-TestInputs $stale }
& {
    $run = "$stale/run.ps1"
    Assert-LaunchFailure 'unsupported development output' @('-NoBuild')
}
if (-not $Visible) { return }
$profileRoot = Join-Path $root 'artifacts/development/profiles'
$persistent = Join-Path $profileRoot 'default'

function Read-TestProcess([int]$Id) {
    $process = Get-Process -Id $Id -ErrorAction SilentlyContinue
    if (-not $process) { return }
    try { [pscustomobject]@{ Path = $process.Path; MainWindowTitle = $process.MainWindowTitle } }
    finally { $process.Dispose() }
}

function Read-PausedSettings([string]$Tree, [string]$Data) {
    $ui = Get-Content -LiteralPath "$Data/status.json" -Raw | ConvertFrom-Json
    $worker = Get-Content -LiteralPath "$Data/worker-status.json" -Raw | ConvertFrom-Json
    $window = Read-TestProcess $ui.UiProcessId
    $hostProcess = Read-TestProcess $worker.WorkerProcessId
    $expected = Join-Path $Tree 'bin/avalonia/F10Recorder.Desktop.exe'
    if ($ui.StartupControlEnabled -ne $false -or -not $worker.Development -or
        -not $ui.DevelopmentLaunchId -or $ui.DevelopmentLaunchId -cne $worker.DevelopmentLaunchId -or
        -not $ui.Development -or $window.Path -ne $expected -or $hostProcess.Path -ne $expected -or
        $window.MainWindowTitle -ne 'F10 (Development)' -or -not $ui.SettingsVisible -or
        -not $ui.Paused -or -not $worker.Paused -or $ui.CaptureProcessId -or
        $ui.WorkerProcessId -ne $worker.WorkerProcessId -or $ui.DesktopBuild.BuildId -ne $worker.Build.BuildId) {
        throw "Expected visible paused development Settings and matching worker for $Data."
    }
    $worker.Config
}

function Stop-TestSettings([string]$Tree, [string]$Data) {
    if (-not $Data -or -not (Test-Path -LiteralPath "$Data/worker-status.json")) { return }
    $worker = Get-Content -LiteralPath "$Data/worker-status.json" -Raw | ConvertFrom-Json
    $exe = Join-Path $Tree 'bin/avalonia/F10Recorder.Desktop.exe'
    $ids = @($worker.WorkerProcessId)
    if (Test-Path -LiteralPath "$Data/status.json") {
        $state = Get-Content -LiteralPath "$Data/status.json" -Raw | ConvertFrom-Json
        if ($state.WorkerProcessId -eq $worker.WorkerProcessId) { $ids += $state.UiProcessId }
    }
    $processes = Get-Process -Id $ids -ErrorAction SilentlyContinue
    if (-not $processes) { return }
    $quit = $null
    try {
        foreach ($process in $processes) {
            if ($process.Path -ne $exe) { throw 'Unexpected process path. Refusing shutdown.' }
        }
        $start = [Diagnostics.ProcessStartInfo]::new($exe)
        $start.UseShellExecute = $false
        $start.Environment['DOTNET_ROOT_X64'] = Split-Path (& "$Tree/resolve-sdk.ps1" -Inspect)
        foreach ($arg in '--quit','--data-dir',$Data) { $start.ArgumentList.Add($arg) }
        $quit = [Diagnostics.Process]::Start($start)
        if (-not $quit.WaitForExit(15000) -or $quit.ExitCode) { throw 'Quit command failed.' }
        foreach ($process in $processes) {
            if (-not $process.WaitForExit(20000)) { throw "Still running in $Data." }
        }
    } finally {
        if ($quit) { $quit.Dispose() }
        foreach ($process in $processes) { $process.Dispose() }
    }
}

try {
    & $run
    $config = Read-PausedSettings $root $persistent
    $running = Get-Content "$persistent/status.json" -Raw | ConvertFrom-Json
    Assert-LaunchFailure ("(?s)Already running.*" + [regex]::Escape($persistent) + ".*" + $running.DesktopBuild.BuildId) @('-NoBuild')
    Assert-LaunchFailure 'Already running' @('-Offline','-FreshProfile')
    # A different checkout path can address the same image. Never get as
    # far as compilation, even when no development status files exist there.
    $aliasTree = Join-Path $scenario 'alias'
    $aliasBin = New-Item -ItemType Directory -Path "$aliasTree/bin/avalonia"
    Copy-Item "$root/build.ps1","$root/development-instance.ps1" $aliasTree
    Save-TestInputs $aliasTree
    $link = @{Root=$fixtureRoot; Path="$aliasBin/F10Recorder.Desktop.exe"; Destination=(Read-TestProcess $running.UiProcessId).Path; Kind="HardLink"}
    $linkId = & "$PSScriptRoot/fixture-link.ps1" @link
    & {
        $run = "$aliasTree/build.ps1"
        Assert-LaunchFailure 'Cannot replace running' @('-Offline')
    }
    if (-not (Read-TestProcess $running.UiProcessId) -or -not (Read-TestProcess $running.WorkerProcessId)) {
        throw 'Conflict displaced F10.'
    }

    Write-Output 'Conflict identified without displacing F10.'
    & $run -Restart -NoBuild
    $null = Read-PausedSettings $root $persistent
    if ((Read-TestProcess $running.UiProcessId) -or (Read-TestProcess $running.WorkerProcessId)) {
        throw 'Restart left the previous instance running.'
    }
    $current = Get-Content "$persistent/status.json" -Raw | ConvertFrom-Json
    $owner = Get-Content "$persistent/worker-status.json" -Raw | ConvertFrom-Json
    $request = [Diagnostics.ProcessStartInfo]::new((Read-TestProcess $current.UiProcessId).Path)
    $request.UseShellExecute = $false
    $request.Environment['DOTNET_ROOT_X64'] = Split-Path (& "$root/resolve-sdk.ps1" -Inspect)
    $request.Environment['F10_DEVELOPMENT_LAUNCH_ID'] = $owner.DevelopmentLaunchId
    $request.Environment['F10_DEVELOPMENT_CHECKOUT'] = $root
    $alias = Join-Path $profileRoot 'default/../default'
    foreach ($instance in $owner.Instance,[guid]::NewGuid().ToString('N')) {
        $issued = [Environment]::TickCount64
        if ($instance -eq $owner.Instance) { $issued -= 6000 }
        $request.Environment['F10_DEVELOPMENT_QUIT_TICK'] = [string]$issued
        $request.ArgumentList.Clear()
        foreach ($arg in '--development','--development-quit',$instance,$current.UiProcessId,'--data-dir',$alias) {
            $request.ArgumentList.Add($arg)
        }
        $refusal = [Diagnostics.Process]::Start($request)
        try {
            if (-not $refusal.WaitForExit(15000) -or $refusal.ExitCode -ne 1) { throw 'Stale quit request accepted.' }
        } finally { $refusal.Dispose() }
    }
    $request.ArgumentList.Clear()
    foreach ($arg in '--development','--paused','--settings','--data-dir',$alias) { $request.ArgumentList.Add($arg) }
    $duplicate = [Diagnostics.Process]::Start($request)
    try {
        if (-not $duplicate.WaitForExit(15000) -or $duplicate.ExitCode -ne 2) { throw 'Alias bypassed UI ownership.' }
    } finally { $duplicate.Dispose() }
    $null = Read-PausedSettings $root $persistent
    if ($config.OutputDirectory -ne (Join-Path $persistent 'clips') -or
        $config.ScreenshotDirectory -ne (Join-Path $persistent 'screenshots') -or $config.ReplayCacheDirectory) {
        throw 'Expected profile-local destinations.'
    }
} finally { Stop-TestSettings $root $persistent }
& "$PSScriptRoot/fixture-link.ps1" @link -RemoveIdentity $linkId

# A copied report is never authority to quit the instance it describes.
# Exercise busy reports without accepting work or recording on this desktop.
try {
    & $run -NoBuild -FreshProfile
    $live = (Get-ChildItem $profileRoot -Directory -Filter 'fresh-*').FullName
    Copy-Item "$live/status.json" "$persistent/status.json"
    $original = Get-Content "$persistent/status.json" -Raw | ConvertFrom-Json
    function Assert-RestartRefused([string]$Reason) {
        $report = (Get-FileHash "$persistent/worker-status.json").Hash
        Assert-LaunchFailure $Reason @('-NoBuild','-Restart')
        $null = Read-PausedSettings $root $live
        $after = Get-Content "$live/status.json" -Raw | ConvertFrom-Json
        if ($after.DevelopmentLaunchId -cne $original.DevelopmentLaunchId -or
            $after.UiProcessId -ne $original.UiProcessId -or
            $after.WorkerProcessId -ne $original.WorkerProcessId -or
            (Get-FileHash "$persistent/worker-status.json").Hash -cne $report) {
            throw "Refused restart replaced the live pair or overwrote the copied report ($Reason)."
        }
    }
    foreach ($flag in 'Saving','Applying','ScreenshotInProgress','ManualRecording','Finalizing','Stopping') {
        $status = Get-Content "$live/worker-status.json" -Raw | ConvertFrom-Json -AsHashtable
        $status[$flag] = $true
        $status | ConvertTo-Json -Depth 30 | Set-Content "$persistent/worker-status.json"
        Assert-RestartRefused 'Recorder busy'
    }
    Copy-Item "$live/worker-status.json" "$persistent/worker-status.json"
    Assert-RestartRefused 'Graceful shutdown not confirmed'
} finally {
    if ($live) { Stop-TestSettings $root $live }
}

$exe = Join-Path $root 'bin/avalonia/F10Recorder.Desktop.exe'
$start = [Diagnostics.ProcessStartInfo]::new($exe)
$start.UseShellExecute = $false
$start.Environment['DOTNET_ROOT_X64'] = Split-Path (& "$root/resolve-sdk.ps1" -Inspect)
$start.RedirectStandardOutput = $true
# Read-only identity probe validates the same canonical profile before any initialization.
foreach ($path in $persistent,(Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'F10Recorder')) {
    $start.ArgumentList.Clear()
    foreach ($arg in '--build-info','--development','--data-dir',$path) { $start.ArgumentList.Add($arg) }
    $probe = [Diagnostics.Process]::Start($start)
    $expected = if ($path -eq $persistent) { 0 } else { 1 }
    try {
        if (-not $probe.WaitForExit(5000) -or $probe.ExitCode -ne $expected) { throw 'Profile isolation probe failed.' }
    } finally { $probe.Dispose() }
}

$start.ArgumentList.Clear()
foreach ($arg in '--recorder-worker','--paused','--data-dir',$persistent) { $start.ArgumentList.Add($arg) }
$ordinary = [Diagnostics.Process]::Start($start)
try {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 150
        if ($ordinary.HasExited -or $timer.Elapsed.TotalSeconds -gt 15) { throw 'Ordinary worker unavailable.' }
        $worker = Get-Content "$persistent/worker-status.json" -Raw | ConvertFrom-Json
    } until ($worker.WorkerProcessId -eq $ordinary.Id -and $worker.Paused)
    Assert-LaunchFailure 'Already running' @('-NoBuild')
    Assert-LaunchFailure 'Uncertain development ownership' @('-Restart','-NoBuild')
    if ($ordinary.HasExited) { throw 'Failed launch stopped a pre-existing worker.' }
} finally {
    try { if (-not $ordinary.HasExited) { Stop-TestSettings $root $persistent } }
    finally { $ordinary.Dispose() }
}

$custom = Join-Path $persistent 'custom-clips'
$config = @{ ReplayMinutes = 7; OutputDirectory = $custom }
$settings = Join-Path $persistent 'settings.json'
$config | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $settings
$before = (Get-FileHash $settings).Hash
try {
    $contenders = @()
    try {
        foreach ($index in 1,2) {
            $command = [Diagnostics.ProcessStartInfo]::new('pwsh')
            $command.UseShellExecute = $false
            $command.RedirectStandardError = $true
            foreach ($arg in '-NoProfile','-File',$run,'-NoBuild') { $command.ArgumentList.Add($arg) }
            $contenders += [Diagnostics.Process]::Start($command)
        }
        foreach ($contender in $contenders) {
            if (-not $contender.WaitForExit(45000)) { throw 'Concurrent launch timed out.' }
            if ($contender.ExitCode) {
                $errorText = $contender.StandardError.ReadToEnd()
                if ($errorText -notmatch 'launch is in progress|Already running') {
                    throw "Unexpected concurrent launch failure. $errorText"
                }
            }
        }
        if (@($contenders | Where-Object ExitCode -eq 0).Count -ne 1) { throw 'Expected one successful launch.' }
    } finally {
        foreach ($contender in $contenders) { $contender.Dispose() }
    }
    $null = Read-PausedSettings $root $persistent
    & $run -Restart -Offline
    $retained = Read-PausedSettings $root $persistent
    if ($retained.ReplayMinutes -ne 7 -or $retained.OutputDirectory -ne $custom -or
        $retained.ScreenshotDirectory -ne (Join-Path $persistent 'screenshots')) {
        throw 'Lost explicit preferences or inherited a consumer destination.'
    }

    try {
        & $run -FreshProfile -NoBuild
        $fresh = Get-ChildItem -LiteralPath $profileRoot -Directory -Filter 'fresh-*' |
            Where-Object FullName -ne $live
        $new = Read-PausedSettings $root $fresh.FullName
        if ($new.ReplayMinutes -ne 5 -or $new.OutputDirectory -ne (Join-Path $fresh.FullName 'clips')) {
            throw 'Expected an independent first run.'
        }
    } finally {
        foreach ($item in Get-ChildItem -LiteralPath $profileRoot -Directory -Filter 'fresh-*' | Where-Object FullName -ne $live) {
            Stop-TestSettings $root $item.FullName
        }
    }

    $other = Join-Path $scenario 'b'
    New-TestCheckout $other
    $second = Join-Path $other 'artifacts/development/profiles/default'
    try {
        & "$other/run.ps1"
        if ((Read-PausedSettings $other $second).ReplayMinutes -ne 5 -or
            (Read-PausedSettings $root $persistent).ReplayMinutes -ne 7) {
            throw 'Concurrent checkouts shared state.'
        }
    } finally { Stop-TestSettings $other $second }
} finally { Stop-TestSettings $root $persistent }
if ((Get-FileHash $settings).Hash -ne $before) { throw 'Launch altered preferences.' }

$last = (Get-FileHash "$persistent/status.json").Hash
'#error Intentional launch test' | Set-Content "$root/projects/F10Recorder.Desktop/Fail.cs"
$checkouts[$root].Changes['projects/F10Recorder.Desktop/Fail.cs'] = (Get-FileHash "$root/projects/F10Recorder.Desktop/Fail.cs").Hash
Assert-LaunchFailure 'Intentional launch test' @()
if ((Get-FileHash "$persistent/status.json").Hash -ne $last) { throw 'Failed build launched stale output.' }
# Report a mismatched identity after a successful build in the disposable second checkout.
# The resulting failed launch may quit only its newly started, paused pair.
'Write-Output ''F10 build {"BuildId":"unexpected"}''' | Add-Content "$other/build.ps1"
$checkouts[$other].Changes['build.ps1'] = (Get-FileHash "$other/build.ps1").Hash
try {
    & {
        $run = "$other/run.ps1"
        Assert-LaunchFailure '(?s)Could not verify.*paused matching worker' @('-Offline')
    }
    $latest = Get-Content "$second/status.json" -Raw | ConvertFrom-Json
    if ((Read-TestProcess $latest.UiProcessId) -or (Read-TestProcess $latest.WorkerProcessId)) {
        throw 'Verification failure left an owned instance running.'
    }
} finally { Stop-TestSettings $other $second }
