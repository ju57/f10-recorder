param([switch]$Json)
$ErrorActionPreference = 'Stop'
function Result([string]$Status, [string]$Message) {
    [ordered]@{ status = $Status; message = $Message }
}
try {
    $selection = & (Join-Path $PSScriptRoot 'resolve-sdk.ps1') -Inspect -Optional -Details
    if ($selection) {
        $sdk = Result ready "$($selection.Source) .NET SDK $($selection.Version) found by file inspection."
        $sdk.source = $selection.Source
        $sdk.version = $selection.Version
    } else {
        $sdk = Result missing 'Run ./setup-development.ps1 on Windows x64 or set F10_DOTNET.'
    }
} catch {
    $sdk = Result invalid 'Check F10_DOTNET against global.json, F10_SDK_CACHE and SDK policy files.'
}
function Get-Dependencies {
    try {
        $cache = & (Join-Path $PSScriptRoot 'nuget-cache.ps1')
        $missing = $false
        foreach ($name in 'Desktop','Windows','Core') {
            $project = Join-Path $PSScriptRoot "projects/F10Recorder.$name"
            $lock = Get-Content -Raw -LiteralPath (Join-Path $project 'packages.lock.json') | ConvertFrom-Json -AsHashtable
            if ($lock.version -ne 1 -or -not $lock.dependencies.Count) { throw 'Invalid lock.' }
            foreach ($target in $lock.dependencies.Values) {
                foreach ($entry in $target.GetEnumerator()) {
                    if ($entry.Value.type -eq 'Project') { continue }
                    $id = $entry.Key.ToLowerInvariant()
                    $version = $entry.Value.resolved
                    if ($id -notmatch '^[a-z0-9_][a-z0-9_.-]*$' -or $version -notmatch '^[0-9][0-9a-z.+-]*$') {
                        throw 'Invalid lock entry.'
                    }
                    if (-not [IO.File]::Exists((Join-Path $cache "$id/$version/.nupkg.metadata"))) { $missing = $true }
                }
            }
        }
        if ($missing) { return Result missing 'Run ./build.ps1 online to restore locked packages.' }
        return Result ready 'Package markers found for the Desktop locks.'
    } catch {
        return Result invalid 'Check Desktop, Windows and Core package locks and the absolute F10_NUGET_CACHE setting.'
    }
}
$dependencies = Get-Dependencies
function Test-Inputs($Paths) {
    foreach ($path in $Paths) {
        if (-not [IO.File]::Exists((Join-Path $PSScriptRoot $path))) { return $false }
    }
    return $true
}
$projects = 'Desktop','Windows','Core'
$projectFiles = $projects | ForEach-Object { "projects/F10Recorder.$_/F10Recorder.$_.csproj" }
$projectFiles += 'projects/Directory.Build.props','projects/Directory.Build.targets','projects/ReplayStorageGenerator.cs'
$assets = $projects | ForEach-Object { "projects/F10Recorder.$_/obj/project.assets.json" }
$output = 'exe','dll','deps.json','runtimeconfig.json' | ForEach-Object { "bin/avalonia/F10Recorder.Desktop.$_" }
$output += 'bin/avalonia/F10Recorder.Core.dll','bin/avalonia/F10Recorder.Windows.dll'
$build = if (-not $IsWindows) {
    Result blocked 'Use Windows for Desktop. Portable Core checks are separate.'
} elseif ($sdk.status -ne 'ready' -or $dependencies.status -eq 'invalid') {
    Result blocked 'Resolve SDK or dependency errors first.'
} elseif (-not (Test-Inputs $projectFiles) -or
          -not (Test-Path -LiteralPath (Join-Path $PSScriptRoot '.git')) -or
          -not (Get-Command git -CommandType Application -ErrorAction SilentlyContinue)) {
    Result blocked 'Use a complete Git checkout with Git on PATH.'
} elseif ($dependencies.status -eq 'missing' -or -not (Test-Inputs ($assets + '.tools/restore.json'))) {
    Result unknown 'Package markers, restore receipt or project assets missing. Run ./build.ps1 online.'
} else {
    Result ready 'Desktop build inputs detected. Run ./build.ps1 to validate them.'
}
function Test-UiRuntime {
    try {
        $directory = Join-Path $PSScriptRoot 'bin/avalonia'
        $deps = Get-Content -Raw -LiteralPath (Join-Path $directory 'F10Recorder.Desktop.deps.json') |
            ConvertFrom-Json -AsHashtable
        $target = $deps.targets[$deps.runtimeTarget.name]
        $rid = 'win-' + [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
        $hasAvalonia = $false
        foreach ($library in $target.Values) {
            foreach ($path in $library.runtime.Keys) {
                $leaf = [IO.Path]::GetFileName($path)
                if (-not [IO.File]::Exists((Join-Path $directory $leaf))) { return $false }
                if ($leaf -eq 'Avalonia.Base.dll') { $hasAvalonia = $true }
            }
            foreach ($path in $library.runtimeTargets.Keys) {
                $asset = $library.runtimeTargets[$path]
                if ($asset.rid -ne $rid -or $asset.assetType -ne 'native' -or $path -notlike '*.dll') { continue }
                $leaf = [IO.Path]::GetFileName($path)
                if (-not [IO.File]::Exists((Join-Path $directory "runtimes/$rid/native/$leaf"))) { return $false }
            }
        }
        return $hasAvalonia
    } catch { return $false }
}
$ui = if (-not $IsWindows) {
    Result blocked 'Use a Windows desktop.'
} elseif ($sdk.status -ne 'ready' -or -not (Test-Inputs $output) -or -not (Test-UiRuntime)) {
    Result blocked 'Prepare the SDK and run ./build.ps1 to create local UI output.'
} else {
    Result ready 'Local UI output detected. Rebuild to inspect current changes.'
}
$engine = if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    Result blocked 'Use Windows x64 for the development recording engine.'
} elseif (-not [IO.Directory]::Exists((Join-Path $PSScriptRoot 'artifacts/development/engines/Stock'))) {
    Result missing 'Run ./setup-development.ps1 -RecordingEngine for stock recording tests.'
} else {
    try {
        $verified = & (Join-Path $PSScriptRoot 'development-engine.ps1') -Variant Stock
        if ($verified.Variant -ne 'Stock') { throw 'Unexpected engine.' }
        Result ready 'Stock development engine verified.'
    } catch {
        Result invalid 'Preserve the rejected engine. Run ./setup-development.ps1 -RecordingEngine in a fresh checkout.'
    }
}
$recording = if ($engine.status -eq 'ready' -and $ui.status -eq 'ready') {
    Result unknown 'Capture hardware, permissions and storage admission require separate checks.'
} else {
    Result blocked 'Prepare local UI output and the verified stock engine before recording tests.'
}
$report = [ordered]@{
    sdk = $sdk
    dependencies = $dependencies
    build = $build
    ui = $ui
    engine = $engine
    calibration = Result unknown 'Verify replay storage calibration for the intended build, device and settings separately.'
    recording = $recording
}
if ($Json) {
    $report | ConvertTo-Json -Compress
} else {
    foreach ($item in $report.GetEnumerator()) {
        '{0,-13} {1,-8} {2}' -f $item.Key, $item.Value.status, $item.Value.message
    }
}
