<#
.SYNOPSIS
Build and open F10 Settings paused with a worktree-local development profile.
.PARAMETER NoBuild
Reuse bin/avalonia explicitly. Source changes are ignored.
.PARAMETER Published
Run a verified self-contained Windows x64 publication without building or installing.
.PARAMETER PackagePath
Select a trusted package explicitly with -Published. Allows deliberate older builds.
.PARAMETER Offline
Build offline using a previous locked restore and audit.
.PARAMETER FreshProfile
Use a new empty profile. Existing preferences and media are preserved.
.PARAMETER Restart
Request graceful Quit of this worktree's verified paused development pair before launching.
.PARAMETER Plan
Show paths and effects without building or launching.
.EXAMPLE
./run.ps1 -NoBuild -FreshProfile
#>
[CmdletBinding()]
param(
    [switch]$NoBuild,
    [switch]$Published,
    [ValidateNotNullOrWhiteSpace()][string]$PackagePath,
    [switch]$Offline,
    [switch]$FreshProfile,
    [switch]$Restart,
    [switch]$Plan
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'bin/avalonia/F10Recorder.Desktop.exe'
$name = if ($FreshProfile) { 'fresh-' + [guid]::NewGuid().ToString('N') } else { 'default' }
$data = Join-Path $PSScriptRoot "artifacts/development/profiles/$name"
if ($PackagePath -and -not $Published) { throw 'Use -PackagePath with -Published.' }
if ($Published -and $NoBuild) { throw 'Select either -Published or -NoBuild.' }
function Get-LaunchPublication {
    $options = @{}
    if ($PackagePath) { $options.PackagePath = $PackagePath }
    try { & "$PSScriptRoot/verify-publication.ps1" -AcquireLease @options }
    catch { throw "Cannot use publication. Run ./build.ps1 -Publish or select a verified -PackagePath. $_" }
}
if ($Plan) {
    if ($Published) {
        $package = Get-LaunchPublication
        try { $exe = Join-Path $package.PackagePath 'F10Recorder.Desktop.exe' }
        finally { $package.Lease.Dispose() }
    }
    Write-Output "Build: $(-not ($NoBuild -or $Published)) Offline: $Offline Restart: $Restart. Launch $exe with $data"
    Write-Output 'Visible paused Settings and independent worker. Global shortcuts and NVIDIA Instant Replay may be affected.'
    return
}
if (-not $IsWindows) { throw 'Use PowerShell 7 on a Windows desktop.' }
for ($directory = [IO.DirectoryInfo]::new($data); $directory -and $directory.FullName -ne $PSScriptRoot; $directory = $directory.Parent) {
    if ($directory.LinkTarget) { throw "Refusing redirected development profile path at $directory." }
}
. "$PSScriptRoot/development-instance.ps1"
# Older Desktop versions silently ignore --development. Inspect the assembly
# metadata without invoking even --build-info on an unknown executable.
function Test-DevelopmentOutput([string]$Assembly) {
    $stream = [IO.File]::OpenRead($Assembly)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        foreach ($handle in $metadata.GetAssemblyDefinition().GetCustomAttributes()) {
            $attribute = $metadata.GetCustomAttribute($handle)
            if ($attribute.Constructor.Kind -ne 'MemberReference') { continue }
            $ctor = $metadata.GetMemberReference([Reflection.Metadata.MemberReferenceHandle]$attribute.Constructor)
            if ($ctor.Parent.Kind -ne 'TypeReference') { continue }
            $type = $metadata.GetTypeReference([Reflection.Metadata.TypeReferenceHandle]$ctor.Parent)
            if ($metadata.GetString($type.Name) -cne 'AssemblyMetadataAttribute' -or
                $metadata.GetString($type.Namespace) -cne 'System.Reflection') { continue }
            $reader = [IO.BinaryReader]::new([IO.MemoryStream]::new($metadata.GetBlobBytes($attribute.Value)))
            try {
                if ($reader.ReadUInt16() -eq 1 -and $reader.ReadString() -ceq 'F10DevelopmentLaunch') {
                    return $reader.ReadString() -ceq '2'
                }
            } finally { $reader.Dispose() }
        }
        return $false
    } finally {
        if ($pe) { $pe.Dispose() }
        $stream.Dispose()
    }
}
function Start-DevelopmentSettings([string]$Built) {
    if (-not [IO.File]::Exists($exe)) {
        throw "Missing $exe. Run ./build.ps1 first."
    }
    try { $supported = Test-DevelopmentOutput ([IO.Path]::ChangeExtension($exe, 'dll')) }
    catch { throw "Cannot inspect Desktop. Run ./build.ps1 first. $_" }
    if (-not $supported) {
        if ($Published) { throw 'Unsupported development publication. Run ./build.ps1 -Publish first.' }
        throw 'Unsupported development output. Run ./build.ps1 first.'
    }
    if ($Published) {
        Open-DevelopmentWindow $Built
        return
    }
    $ui = (& "$PSScriptRoot/check-development.ps1" -Json | ConvertFrom-Json).ui
    if ($ui.status -ne 'ready') { throw $ui.message }
    if (-not $Built) {
        $sdk = & "$PSScriptRoot/resolve-sdk.ps1" -Inspect
        $identity = & $sdk ([IO.Path]::ChangeExtension($exe, 'dll')) --build-info | ConvertFrom-Json
        if ($LASTEXITCODE -or $identity.BuildId -cnotmatch '^[A-F0-9]{64}$') { throw 'Cannot identify existing build.' }
        $Built = $identity.BuildId
    }
    Open-DevelopmentWindow $Built
}

function Invoke-DevelopmentLaunch {
    $active = Get-DevelopmentInstance $data
    if ($active) {
        if (-not $Restart) { throw "$($active.Description) Quit or use -Restart when paused." }
        Write-Output $active.Description
        if (-not (Test-DevelopmentOutput ([IO.Path]::ChangeExtension($exe, 'dll')))) {
            throw 'Unsupported development output. Quit manually and rebuild.'
        }
        Stop-DevelopmentInstance $active $exe $data -SelfContained:$Published
    }
    if ($Published) {
        Start-DevelopmentSettings $package.Build.BuildId
        return
    }
    $built = $null
    if (-not $NoBuild) {
        & "$PSScriptRoot/build.ps1" -Offline:$Offline | ForEach-Object {
            if ($_ -cmatch '^F10 build (.+)$') { $built = ($Matches[1] | ConvertFrom-Json).BuildId }
            $_
        }
        if (-not $built) { throw 'Build did not report an identity. Launch cancelled.' }
    }
    try { $output = [IO.File]::Open((Join-Path $tools.FullName 'build.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] { throw 'Build in progress. Retry when it finishes.' }
    try { Start-DevelopmentSettings $built }
    finally { $output.Dispose() }
}

function Open-DevelopmentWindow([string]$Built) {
    $start = New-DevelopmentStart $exe -SelfContained:$Published
    foreach ($argument in '--development','--settings','--paused','--data-dir',$data) { $start.ArgumentList.Add($argument) }
    $launchId = [guid]::NewGuid().ToString('N')
    $start.Environment['F10_DEVELOPMENT_LAUNCH_ID'] = $launchId
    Write-Output "Development profile $data"
    $process = [Diagnostics.Process]::Start($start)
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 150
            if ($process.HasExited) { throw "F10 exited ($($process.ExitCode)). Check for an existing instance and inspect logs in $data." }
            try {
                $state = Get-Content -LiteralPath "$data/status.json" -Raw | ConvertFrom-Json
                $worker = Get-Content -LiteralPath "$data/worker-status.json" -Raw | ConvertFrom-Json
            } catch [IO.IOException], [Management.Automation.ItemNotFoundException] { continue }
            if ($state.UiProcessId -ne $process.Id -or -not $state.SettingsVisible -or
                -not $state.WorkerProcessId -or $state.WorkerProcessId -ne $worker.WorkerProcessId) { continue }
            $process.Refresh()
            if ($process.MainWindowTitle -ne 'F10 (Development)') { continue }
            if (-not $state.Development -or -not $worker.Development -or $Built -cne $state.DesktopBuild.BuildId -or
                -not (Test-DesktopImage (Get-DesktopProcess $state.WorkerProcessId).Path $exe) -or
                $state.DevelopmentLaunchId -cne $launchId -or $worker.DevelopmentLaunchId -cne $launchId -or
                $state.WorkerBuild.BuildId -cne $worker.Build.BuildId -or $state.CaptureProcessId -or
                -not $worker.Paused -or -not $state.Paused -or -not $state.DesktopBuild.BuildId -or
                $state.DesktopBuild.BuildId -cne $worker.Build.BuildId) {
                throw "Could not verify a paused matching worker in $data."
            }
            if (-not ($worker.SaveRegistered -and $worker.OverlayRegistered -and $worker.ScreenshotRegistered)) {
                Write-Warning 'Some global shortcuts are unavailable. Other applications retain their bindings.'
            }
            Write-Output "Paused Settings PID $($process.Id), worker $($state.WorkerProcessId), build $($state.DesktopBuild.BuildId)"
            return
        } while ($timer.Elapsed.TotalSeconds -lt 30)
        throw "Settings did not report ready. Check $data before retrying."
    } catch {
        # A failed launch can leave a worker. Quit only a confirmed pair.
        try {
            $pair = Get-DevelopmentInstance $data
            if ($pair.Worker.DevelopmentLaunchId -ceq $launchId) {
                if ($pair.Window.Id -ne $process.Id -or $pair.Recorder.StartTime -lt $process.StartTime) {
                    throw 'Uncertain development instance ownership.'
                }
                Stop-DevelopmentInstance $pair $exe $data -SelfContained:$Published
            }
        } catch { Write-Warning "Verify processes for $data. $_" }
        throw
    } finally {
        $process.Dispose()
    }
}

$tools = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '.tools'))
try { $launch = [IO.File]::Open((Join-Path $tools.FullName 'launch.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
catch [IO.IOException] { throw 'Another development launch is in progress. Retry when it finishes.' }
$package = $null
try {
    if ($Published) {
        $package = Get-LaunchPublication
        $exe = Join-Path $package.PackagePath 'F10Recorder.Desktop.exe'
        Write-Output "Publication $($package.PackagePath) $($package.Build | ConvertTo-Json -Compress)"
    }
    Invoke-DevelopmentLaunch
} finally {
    if ($package) { $package.Lease.Dispose() }
    $launch.Dispose()
}
