# Run in a child shell so fixture environment variables never reach the caller.
param([switch]$Fixture)
$ErrorActionPreference = 'Stop'
if (-not $Fixture) {
    & (Join-Path $PSHOME 'pwsh') -NoProfile -File $PSCommandPath -Fixture
    if ($LASTEXITCODE) { throw 'SDK checks failed.' }
    return
}

$repo = Split-Path $PSScriptRoot
$scenario = Join-Path $repo "artifacts/sdk-$([guid]::NewGuid())"
$env:F10_SDK_CACHE = Join-Path $scenario 'shared'
$env:F10_DOTNET = $null
$build = 'build.ps1'
$first, $second, $third = foreach ($name in 'first checkout','second checkout','third checkout') {
    $tree = [IO.Directory]::CreateDirectory((Join-Path $scenario $name)).FullName
    foreach ($file in 'global.json',$build,'setup-development.ps1','resolve-sdk.ps1','sdk-policy.ps1','sdk-checksums.json') {
        $path = Join-Path $repo $file
        if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $tree }
    }
    $tree
}
function Expect-Failure([scriptblock]$Command, [string]$Pattern) {
    try { & $Command } catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
        return
    }
    throw "Expected failure matching $Pattern."
}
$path = $env:PATH
$env:PATH = $scenario
Expect-Failure { & (Join-Path $first $build) -NoRestore } 'setup-development.ps1'
if (Test-Path -LiteralPath $env:F10_SDK_CACHE) { throw 'Build prepared the SDK.' }
$env:PATH = $path
$env:F10_DOTNET = Join-Path $scenario 'absent/dotnet'
Expect-Failure { & (Join-Path $first $build) -NoRestore } 'override'

$pin = (Get-Content -Raw -LiteralPath (Join-Path $repo 'global.json') | ConvertFrom-Json).sdk.version
$scripts = [IO.Directory]::CreateDirectory((Join-Path $second 'tests')).FullName
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'replay-manifest.ps1') -Destination $scripts
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'sdk-verification.ps1') -Destination $scripts
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'audio-clock.ps1') -Destination $scripts
$binary = if ($IsWindows) { 'dotnet.exe' } else { 'dotnet' }
$fixtureRoot = [IO.Directory]::CreateDirectory((Join-Path $scenario 'sdk')).FullName
$env:F10_DOTNET = Join-Path $fixtureRoot $binary
# Fake only the external dotnet process. No compiler packages or Windows capture tools.
if ($IsWindows) {
    $source = Join-Path $scenario 'host.cs'
    @'
using System;
class Host
{
    static int Main(string[] args)
    {
        if (args[0] != "--version")
        {
            string record = Environment.GetEnvironmentVariable("FIXTURE_RECORD");
            if (record != null)
            {
                System.IO.File.WriteAllText(record, Environment.CurrentDirectory);
            }
            return Environment.GetEnvironmentVariable("FIXTURE_SUCCESS") == "yes" ? 0 : 7;
        }
        if (Environment.GetEnvironmentVariable("FIXTURE_VERSION") == "timeout")
        {
            Console.Error.WriteLine(new string('x', 100000));
            System.Threading.Thread.Sleep(30000);
        }
        Console.WriteLine(Environment.GetEnvironmentVariable("FIXTURE_VERSION"));
        return 0;
    }
}
'@ | Set-Content -LiteralPath $source
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo "/out:$env:F10_DOTNET" $source
    if ($LASTEXITCODE) { throw 'Fixture compile failed.' }
} else {
    @'
#!/bin/sh
[ "$1" = "--version" ] || { [ -z "$FIXTURE_RECORD" ] || pwd > "$FIXTURE_RECORD"; exit 7; }
echo "$FIXTURE_VERSION"
'@ | Set-Content -LiteralPath $env:F10_DOTNET
    chmod +x $env:F10_DOTNET
    if ($LASTEXITCODE) { throw 'Fixture chmod failed.' }
}
$env:FIXTURE_VERSION = '9.0.100'
Expect-Failure { & (Join-Path $first $build) -NoRestore } 'override'
$env:FIXTURE_VERSION = $pin
$env:DOTNET_CLI_HOME = 'fixture-original'
$original = Get-Location
Expect-Failure { & (Join-Path $first $build) -NoRestore } 'build failed'
if ($env:DOTNET_CLI_HOME -ne 'fixture-original' -or (Get-Location).Path -ne $original.Path) {
    throw 'Build modified caller state.'
}
$env:FIXTURE_RECORD = Join-Path $scenario 'cwd.txt'
$env:FIXTURE_SUCCESS = $null
$env:FIXTURE_VERSION = '9.0.100'
Expect-Failure { & (Join-Path $scripts 'audio-clock.ps1') } 'override'
if ($env:DOTNET_CLI_HOME -ne 'fixture-original') { throw 'Failed verification probe leaked CLI home.' }
$env:FIXTURE_VERSION = $pin
Expect-Failure { & (Join-Path $scripts 'audio-clock.ps1') } 'Core clock checks failed'
if ((Get-Content -Raw -LiteralPath $env:FIXTURE_RECORD).Trim() -ne $second) { throw 'Wrong SDK working directory.' }
if ($env:DOTNET_CLI_HOME -ne 'fixture-original' -or (Get-Location).Path -ne $original.Path) {
    throw 'Verification modified caller state.'
}
$env:FIXTURE_RECORD = $null
$env:F10_DOTNET = $null
$local = [IO.Directory]::CreateDirectory((Join-Path $first '.tools/dotnet')).FullName
Copy-Item -LiteralPath (Join-Path $fixtureRoot $binary) -Destination $local
$env:PATH = $fixtureRoot
$resolve = Join-Path $first 'resolve-sdk.ps1'
if ((& $resolve) -ne (Join-Path $local $binary)) { throw 'Worktree did not precede PATH.' }
if ((& (Join-Path $second 'resolve-sdk.ps1')) -ne (Join-Path $fixtureRoot $binary)) { throw 'System SDK fallback failed.' }
$env:PATH = $path
if (-not $IsWindows) { return }
$layout = [IO.Directory]::CreateDirectory((Join-Path $fixtureRoot "sdk/$pin")).FullName
Set-Content -LiteralPath (Join-Path $layout 'dotnet.dll') -Value 'fixture'
$archive = Join-Path $scenario 'fixture.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($fixtureRoot, $archive)
$env:PATH = $scenario
function Invoke-WebRequest { throw 'Unexpected network request.' }
$setup = Join-Path $second 'setup-development.ps1'
Expect-Failure { & $setup -ArchivePath $archive } 'SHA-512'
if (-not [IO.File]::Exists($archive)) { throw 'Caller archive removed.' }
if (Test-Path -LiteralPath (Join-Path $env:F10_SDK_CACHE $pin)) { throw 'Unapproved SDK published.' }
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash
foreach ($tree in $first,$second,$third) {
    @{ "$pin-win-x64" = $hash } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $tree 'sdk-checksums.json')
}
$results = $second,$third | ForEach-Object -Parallel {
    $ErrorActionPreference = 'Stop'
    & (Join-Path $_ 'setup-development.ps1') -ArchivePath $using:archive
    & (Join-Path $_ 'resolve-sdk.ps1')
}
$shared = Join-Path $env:F10_SDK_CACHE "$pin/dotnet.exe"
if ($results.Count -ne 2 -or $results[0] -ne $shared -or $results[1] -ne $shared) {
    throw 'Concurrent setup failed to reuse a single SDK.'
}
$env:PATH = $fixtureRoot
if ((& (Join-Path $second 'resolve-sdk.ps1')) -ne $shared) { throw 'Shared SDK lost priority.' }
if ((& $resolve) -ne (Join-Path $local $binary)) { throw 'Local SDK lost priority.' }
$preview = & (Join-Path $scripts 'replay-manifest.ps1') -AssemblyPath 'dummy.dll' -DataDirectory 'preview'
if ($preview.executable -ne $shared) { throw 'Verification preview did not use the prepared SDK.' }
$env:FIXTURE_SUCCESS = 'yes'
$env:DOTNET_ROOT = 'before-success'
& (Join-Path $scripts 'replay-manifest.ps1') -AssemblyPath $archive -DataDirectory (Join-Path $scenario 'preview') `
    -ExpectedAssemblySha256 (Get-FileHash -LiteralPath $archive).Hash -Run
if ($env:DOTNET_ROOT -ne 'before-success') { throw 'Verification success leaked the runtime root.' }
$env:FIXTURE_SUCCESS = $null
$env:F10_DOTNET = $shared
Add-Content -LiteralPath $shared -Value 'modified'
Expect-Failure { & $resolve } 'override'
$env:F10_DOTNET = $shared.Replace('\','/')
Expect-Failure { & $resolve } 'override'
$aliasRoot = Join-Path $third '.tools/dotnet'
[IO.Directory]::CreateDirectory((Split-Path $aliasRoot)) | Out-Null
New-Item -ItemType Junction -Path $aliasRoot -Target (Split-Path $shared) | Out-Null
$env:F10_DOTNET = Join-Path $aliasRoot $binary
Expect-Failure { & $resolve } 'override'
$env:F10_DOTNET = $null
$env:PATH = $scenario
Expect-Failure { & $setup -ArchivePath $archive } 'Unverified SDK'
if (-not [IO.File]::Exists($archive)) { throw 'Supplied archive not preserved.' }
$env:F10_DOTNET = Join-Path $fixtureRoot $binary
$env:FIXTURE_VERSION = 'timeout'
Expect-Failure { & $resolve } 'timed out'
