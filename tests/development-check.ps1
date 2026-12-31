# Run in a child shell so synthetic paths cannot leak to the caller.
param([switch]$Fixture)
$ErrorActionPreference = 'Stop'
if ($IsWindows) {
    if ($MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
        & "$PSScriptRoot/install-fixture.ps1" -Test development-check -Parameters @{}
        return
    }
} elseif (-not $Fixture) {
    & (Join-Path $PSHOME 'pwsh') -NoProfile -File $PSCommandPath -Fixture
    if ($LASTEXITCODE) { throw 'Development diagnostics failed.' }
    return
}

$repo = Split-Path $PSScriptRoot
$parent = if ($IsWindows) { $fixtureRoot } else { Join-Path $repo 'artifacts' }
$root = [IO.Directory]::CreateDirectory((Join-Path $parent "private-check-$([guid]::NewGuid())")).FullName
foreach ($file in 'private-storage.ps1','setup-development.ps1','check-development.ps1','resolve-sdk.ps1','sdk-policy.ps1',
    'sdk-checksums.json','global.json','nuget-cache.ps1','development-engine.ps1','engine-checksums.json') {
    Copy-Item -LiteralPath (Join-Path $repo $file) -Destination $root
}
$originalPath = $env:PATH
$env:PATH = $root
$env:F10_DOTNET = $null
$env:F10_SDK_CACHE = Join-Path $root 'sdk-cache'
$env:F10_NUGET_CACHE = Join-Path $root 'nuget'
$env:LOCALAPPDATA = $env:APPDATA = Join-Path $root 'profile'
$setup = Join-Path $root 'setup-development.ps1'
function Invoke-WebRequest { throw 'Unexpected download.' }
function Start-Process { throw 'Unexpected launch.' }
function Get-FixtureState {
    $startup = if ($IsWindows) {
        [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run','F10Recorder','')
    }
    $files = (Get-ChildItem -LiteralPath $root -Recurse -Force | ForEach-Object {
        $_.FullName
        if (-not $_.PSIsContainer) { (Get-FileHash -LiteralPath $_.FullName).Hash }
    }) -join "`n"
    "$startup`n$files"
}
function Read-Report {
    $before = Get-FixtureState
    $lines = @(& $setup -Check -Json *>&1)
    if ($lines.Count -ne 1 -or $lines[0] -match 'private-check-') { throw 'Invalid or sensitive output.' }
    if ($before -cne (Get-FixtureState)) { throw 'Check changed the fixture.' }
    $lines[0] | ConvertFrom-Json
}
$report = Read-Report
if ($report.sdk.status -ne 'missing' -or $report.sdk.message -notmatch 'setup-development' -or
    $report.build.status -ne 'blocked') { throw 'Missing SDK did not block the build with a remedy.' }
$binary = if ($IsWindows) { 'dotnet.exe' } else { 'dotnet' }
$pin = (Get-Content -Raw (Join-Path $root 'global.json') | ConvertFrom-Json).sdk.version
function Add-Input([string]$RelativePath, [string]$Value = 'inert') {
    $file = Join-Path $root $RelativePath
    $null = [IO.Directory]::CreateDirectory((Split-Path $file))
    [IO.File]::WriteAllText($file, $Value)
}
Add-Input ".tools/dotnet/$binary"
Add-Input ".tools/dotnet/sdk/$pin/dotnet.dll"
$env:F10_DOTNET = Join-Path $root $binary
Add-Input $binary
Add-Input 'sdk/9.0.100/dotnet.dll'
if ((Read-Report).sdk.status -ne 'invalid') { throw 'Ignored incompatible override.' }
$env:F10_DOTNET = $null
$report = Read-Report
if ($report.sdk.source -ne 'worktree' -or $report.sdk.version -ne $pin) { throw 'Missing SDK identity.' }
$env:PATH = $originalPath
Add-Input '.git'
if ($IsWindows) {
    $sentinel = [HeldPublication]::new($root, $false)
    try { $gitInputs["$([IO.Path]::GetFileName($root))/.git"] = $sentinel.Inventory['.git'] }
    finally { $sentinel.Dispose() }
}
Add-Input 'projects/Directory.Build.props'
Add-Input 'projects/Directory.Build.targets'
Add-Input 'projects/ReplayStorageGenerator.cs'
foreach ($name in 'Desktop','Windows','Core') {
    Add-Input "projects/F10Recorder.$name/F10Recorder.$name.csproj"
    Add-Input "projects/F10Recorder.$name/packages.lock.json" '{"version":1,"dependencies":{"net10.0":{"Example":{"type":"Direct","resolved":"1.0.0"}}}}'
}
$partial = Read-Report
$pending = if ($IsWindows) { 'unknown' } else { 'blocked' }
if ($partial.dependencies.status -ne 'missing' -or $partial.build.status -ne $pending) {
    throw 'Expected an online restore before build.'
}
Add-Input 'nuget/example/1.0.0/.nupkg.metadata'
$cached = Read-Report
if ($cached.dependencies.status -ne 'ready' -or $cached.build.status -ne $pending -or
    $cached.ui.status -ne 'blocked') { throw 'Missing restore inputs or application were overlooked.' }
foreach ($name in 'Desktop','Windows','Core') {
    Add-Input "projects/F10Recorder.$name/obj/project.assets.json"
}
foreach ($leaf in 'exe','dll','deps.json','runtimeconfig.json') {
    Add-Input "bin/avalonia/F10Recorder.Desktop.$leaf"
}
Add-Input '.tools/restore.json'
if ((Read-Report).ui.status -ne 'blocked') { throw 'Incomplete local UI output passed inspection.' }
Add-Input 'bin/avalonia/F10Recorder.Core.dll'
Add-Input 'bin/avalonia/F10Recorder.Windows.dll'
$rid = 'win-' + [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
Add-Input 'bin/avalonia/F10Recorder.Desktop.deps.json' @"
{
  "runtimeTarget": { "name": ".NETCoreApp,Version=v10.0" },
  "targets": { ".NETCoreApp,Version=v10.0": {
    "Avalonia/12.1.4": { "runtime": { "lib/net10.0/Avalonia.Base.dll": {}, "lib/net10.0/Avalonia.Controls.dll": {} } },
    "SkiaSharp.NativeAssets.Win32/3.119.4": { "runtimeTargets": {
      "runtimes/$rid/native/libSkiaSharp.dll": { "rid": "$rid", "assetType": "native" }
    } }
  } }
}
"@
if ((Read-Report).ui.status -ne 'blocked') { throw 'Missing Avalonia runtime passed inspection.' }
Add-Input 'bin/avalonia/Avalonia.Base.dll'
if ((Read-Report).ui.status -ne 'blocked') { throw 'Partial Avalonia runtime passed inspection.' }
Add-Input 'bin/avalonia/Avalonia.Controls.dll'
if ((Read-Report).ui.status -ne 'blocked') { throw 'Missing native runtime passed inspection.' }
Add-Input "bin/avalonia/runtimes/$rid/native/libSkiaSharp.dll"
$prepared = Read-Report
$expected = if ($IsWindows) { 'ready' } else { 'blocked' }
if ($prepared.build.status -ne $expected -or $prepared.ui.status -ne $expected) {
    throw 'Build or UI preflight depended on recording.'
}
if ($prepared.recording.status -ne 'blocked' -or $prepared.calibration.status -ne 'unknown') {
    throw 'Missing engine or unknown calibration was overlooked.'
}
if ($IsWindows -and [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'X64') {
    $policy = Get-Content -Raw (Join-Path $root 'engine-checksums.json') | ConvertFrom-Json
    $parent = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/development'))
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $sid = $identity.User.Value } finally { $identity.Dispose() }
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetSecurityDescriptorSddlForm("O:${sid}D:P(A;OICI;FA;;;$sid)")
    [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new((Join-Path $parent.FullName 'engines')), $acl)
    $package = "artifacts/development/engines/Stock/ffmpeg-$($policy.Version)"
    foreach ($leaf in 'bin/ffmpeg.exe','bin/ffprobe.exe','LICENSE','README.txt') { Add-Input "$package/$leaf" }
    $rejected = Read-Report
    if ($rejected.engine.status -ne 'invalid' -or $rejected.ui.status -ne 'ready') { throw 'Incorrect engine rejection.' }
    $policy.Probe = $policy.Variants.Stock = (Get-FileHash -LiteralPath "$root/$package/bin/ffmpeg.exe").Hash
    Add-Input 'engine-checksums.json' ($policy | ConvertTo-Json)
    $accepted = Read-Report
    if ($accepted.engine.status -ne 'ready' -or $accepted.recording.status -ne 'unknown') {
        throw 'Verified engine cannot establish capture readiness.'
    }
}
$before = Get-FixtureState
$human = (& $setup -Check *>&1) -join "`n"
foreach ($item in 'sdk','dependencies','build','ui','engine','calibration','recording') {
    if ($human -notmatch "(?m)^$item " -or $human -match 'private-check-') { throw "Missing or sensitive $item report." }
}
$null = & $setup -Json | ConvertFrom-Json
if ($before -cne (Get-FixtureState)) { throw 'Read-only options modified the fixture.' }
