# Run in a child shell so fixture environment variables never reach the caller.
param([switch]$Fixture, [ValidatePattern('^[0-9a-f]{32}$')][string]$GenerationId)
$ErrorActionPreference = 'Stop'
if ($IsWindows -and $Fixture -and !$GenerationId) {
    throw 'Invoke sdk.ps1 without internal fixture arguments.'
}
if ($IsWindows -and !$Fixture -and $MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test sdk -Parameters @{}
    return
}
if (-not $Fixture) {
    $parent = if ($IsWindows) { $fixtureRoot } else { Join-Path $PSScriptRoot '../artifacts' }
    if ($IsWindows) { New-EmptyTestRepository $parent }
    $probe = [IO.Directory]::CreateDirectory((Join-Path $parent "sdk-parent-$([guid]::NewGuid())"))
    $sentinel = Join-Path $probe.FullName 'sentinel.txt'
    [IO.File]::WriteAllText($sentinel, 'unchanged')
    $priorRecord, $priorSuccess = $env:FIXTURE_RECORD, $env:FIXTURE_SUCCESS
    try {
        $env:FIXTURE_RECORD = $sentinel
        $env:FIXTURE_SUCCESS = 'yes'
        $options = if ($IsWindows) { @{GenerationId=$Generation} } else { @{} }
        & (Join-Path $PSHOME 'pwsh') -NoProfile -File $PSCommandPath -Fixture @options
        if ([IO.File]::ReadAllText($sentinel) -ne 'unchanged') { throw 'Fixture overwrote inherited output.' }
        if ($LASTEXITCODE) { throw 'SDK checks failed.' }
    } finally {
        $env:FIXTURE_RECORD, $env:FIXTURE_SUCCESS = $priorRecord, $priorSuccess
    }
    return
}

$env:FIXTURE_RECORD = $null
$env:FIXTURE_SUCCESS = $null
$repo = Split-Path $PSScriptRoot
$scenario = if ($IsWindows) { Join-Path $repo "artifacts/fixture-$GenerationId" } else { Join-Path $repo "artifacts/sdk-$([guid]::NewGuid())" }
$env:F10_SDK_CACHE = Join-Path $scenario 'shared'
$env:F10_DOTNET = $null
$build = 'build.ps1'
$first, $second, $third = foreach ($name in 'first checkout','second checkout','third checkout') {
    $tree = [IO.Directory]::CreateDirectory((Join-Path $scenario $name)).FullName
    foreach ($file in 'global.json',$build,'nuget-cache.ps1','build-restore-state.ps1','development-instance.ps1','build-output.ps1','HeldPublication.cs','setup-development.ps1','resolve-sdk.ps1','sdk-policy.ps1','sdk-checksums.json') {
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
Expect-Failure { & (Join-Path $first $build) -NoRestore } 'without -NoRestore'
foreach ($file in 'development_command.py','artifact_inventory.py','artifact_reservations.py','artifact_preflight.py','artifact_startup.py') {
    $folder = [IO.Directory]::CreateDirectory("$first/tests")
    Copy-Item -LiteralPath "$PSScriptRoot/$file" -Destination $folder.FullName
}
if (!$IsWindows) {
    git init --quiet $scenario
    if ($LASTEXITCODE) { throw 'Fixture Git initialization failed.' }
}
[void][IO.Directory]::CreateDirectory("$scenario/artifacts")
Push-Location $scenario
try {
    & python -B "$PSScriptRoot/artifact_reservations.py" init
    if ($LASTEXITCODE) { throw 'Fixture ledger initialization failed.' }
} finally { Pop-Location }
foreach ($name in 'Desktop','Core','Windows') {
    $target = [IO.Directory]::CreateDirectory("$first/projects/F10Recorder.$name")
    Copy-Item "$repo/projects/F10Recorder.$name/packages.lock.json" $target.FullName
}
if ($IsWindows) {
    . "$first/build-output.ps1"
    Add-Type -Path "$first/HeldPublication.cs"
    $priorOutput = [IO.Directory]::CreateDirectory("$first/bin/avalonia").FullName
    [IO.File]::WriteAllText("$priorOutput/F10Recorder.Desktop.dll", 'known good')
    Complete-OutputInventory $priorOutput ('A'*64)
    $activeOwner = [IO.File]::ReadAllText("$priorOutput.owner")
    $priorCache = $env:F10_NUGET_CACHE
    $env:F10_NUGET_CACHE = "$scenario/blocked"
    [IO.File]::WriteAllText($env:F10_NUGET_CACHE, 'not a directory')
    try { Expect-Failure { & (Join-Path $first $build) } 'build failed' }
    finally { $env:F10_NUGET_CACHE = $priorCache }
    if (!(Test-Path "$priorOutput.owner") -or [IO.File]::ReadAllText("$priorOutput.owner") -cne $activeOwner) {
        throw 'Pre-launch refusal discarded successful build ownership.'
    }
}
Expect-Failure { & (Join-Path $first $build) } 'build failed'
if (!(Test-Path "$first/.tools/build-*.json")) { throw 'Expected a development storage plan.' }
foreach ($target in 'bin/avalonia','.tools/nuget-http') {
    $dir = [IO.Directory]::CreateDirectory("$first/$target").FullName
    $marker = if ($target -eq 'bin/avalonia') { "$dir.retain" } else { "$dir.reference" }
    [IO.File]::WriteAllText($marker, 'protected')
    $env:FIXTURE_RECORD = "$dir/output"
    [IO.File]::WriteAllText($env:FIXTURE_RECORD, 'unchanged')
    Expect-Failure { & (Join-Path $first $build) } 'Protected by'
    if ([IO.File]::ReadAllText($env:FIXTURE_RECORD) -cne 'unchanged') { throw 'Overwrote protected output.' }
    [IO.File]::Move($marker, "$marker.released")
}
$env:FIXTURE_RECORD = $null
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
$precision = Join-Path $scripts 'replay-precision.ps1'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'replay-precision.ps1') -Destination $precision
$fixtureProject = [IO.Directory]::CreateDirectory((Join-Path $second 'projects/F10Recorder.WorkerChecks')).FullName
foreach ($leaf in 'F10Recorder.WorkerChecks.dll','F10Recorder.Core.dll','F10Recorder.Windows.dll',
    'F10Recorder.WorkerChecks.deps.json','F10Recorder.WorkerChecks.runtimeconfig.json',
    'ReplayPrecisionChecks.cs','ReplayIntegrationChecks.cs') {
    Set-Content -LiteralPath (Join-Path $fixtureProject $leaf) -Value 'inert'
}
$engine = [IO.Directory]::CreateDirectory((Join-Path $second 'ffmpeg-9.0.2/bin')).FullName
Set-Content -LiteralPath (Join-Path $engine 'ffmpeg.exe') -Value 'inert'
$arguments = @{
    EngineRoot = $second
    OutputRoot = Join-Path $second 'artifacts/output'
    PlanFile = Join-Path $second 'artifacts/plan.json'
    AssemblyPath = Join-Path $fixtureProject 'F10Recorder.WorkerChecks.dll'
}
$null = & $precision @arguments -Plan
$null = & $precision @arguments -Prepare
$frozen = Get-Content -LiteralPath $arguments.PlanFile -Raw | ConvertFrom-Json -AsHashtable
foreach ($inputPath in 'tests/sdk-verification.ps1','resolve-sdk.ps1','sdk-policy.ps1','global.json','sdk-checksums.json') {
    $boundPath = Join-Path $second $inputPath
    $copy = Join-Path ($arguments.PlanFile + '.inputs') (Split-Path -Leaf $boundPath)
    if (-not $frozen.files.Contains($boundPath) -or $frozen.files[$boundPath] -ne (Get-FileHash -LiteralPath $copy).Hash) {
        throw "Unbound or unarchived SDK input $inputPath."
    }
}
$scopePath = Join-Path $scripts 'sdk-verification.ps1'
Add-Content -LiteralPath $scopePath -Value "throw 'Unverified helper executed.'"
Expect-Failure { & $precision @arguments -Run } 'Precision identity changed.*sdk-verification'
$frozen.files.Remove($scopePath)
$frozen | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $arguments.PlanFile
Expect-Failure { & $precision @arguments -Run } 'Unbound SDK input'
if (Test-Path -LiteralPath ($arguments.PlanFile + '.controller.json')) { throw 'Unbound host launched.' }
$transport = Join-Path $scripts 'replay-transport-index.ps1'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'replay-transport-index.ps1') -Destination $transport
$externalPlan = Join-Path $second 'artifacts/external.json'
@{
    kind = 'transport-index-file-only-v1'
    output = Join-Path $second 'artifacts/issue83/generated'
    files = @{ $transport = (Get-FileHash -LiteralPath $transport).Hash }
} | ConvertTo-Json | Set-Content -LiteralPath $externalPlan
$null = & $transport -PlanFile $externalPlan -Plan
$externalHash = (Get-FileHash -LiteralPath $externalPlan).Hash
Expect-Failure { & $transport -Run -PlanFile $externalPlan -ExpectedPlanSha256 $externalHash } 'Unbound SDK'
$invalid = Get-Content -LiteralPath $externalPlan -Raw | ConvertFrom-Json -AsHashtable
$invalid.files[$shared] = '0' * 64
$invalid | ConvertTo-Json | Set-Content -LiteralPath $externalPlan
$externalHash = (Get-FileHash -LiteralPath $externalPlan).Hash
Expect-Failure { & $transport -Run -PlanFile $externalPlan -ExpectedPlanSha256 $externalHash } 'Changed bound input'
foreach ($hostPath in $shared,(Join-Path $local $binary)) {
    $invalid.files[$hostPath] = (Get-FileHash -LiteralPath $hostPath).Hash
}
$invalid | ConvertTo-Json | Set-Content -LiteralPath $externalPlan
$externalHash = (Get-FileHash -LiteralPath $externalPlan).Hash
Expect-Failure { & $transport -Run -PlanFile $externalPlan -ExpectedPlanSha256 $externalHash } 'ambiguous frozen host'
if (Test-Path -LiteralPath "$externalPlan.controller.json") { throw 'Invalid frozen binding launched a process.' }
# WorkerChecks plans bind Environment.ProcessPath. Exercise the real controllers
# with a synthetic dotnet process and inert files, never a worker or capture engine.
$controllers = @{
    'replay-aac-copy-pilot' = 'issue83-aac-copy-short-gate-v1'
    'replay-intra-short' = 'issue83-intra-short-gate-v1'
    'replay-hybrid-product' = 'issue83-hybrid-product-pilot-v1'
    'replay-audio-shard-pilot' = 'issue83-audio-shard-feasibility-v2'
    'replay-latency-baseline' = 'issue83-baseline-v1'
    'replay-latency-pilots' = 'issue83-finite-pilot-v1'
    'replay-parallel-pilot' = 'issue83-parallel-full-pilot-v1'
    'replay-entropy-pilot' = 'offline-entropy-counterfactual-v1'
    'native-api-pilot' = 'native-full-decode-pilot-v1'
    'replay-transport-index' = 'transport-index-file-only-v1'
}
$env:FIXTURE_SUCCESS = 'yes'
$env:F10_DOTNET = Join-Path $scenario 'absent/dotnet.exe'
foreach ($name in $controllers.Keys) {
    $controller = Join-Path $scripts "$name.ps1"
    if ($controller -ne $transport) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot "$name.ps1") -Destination $controller }
    $assembly = if ($controller -eq $transport) {
        Join-Path $second 'projects/F10Recorder.CoreChecks/bin/Release/net10.0/F10Recorder.CoreChecks.dll'
    } else {
        Join-Path $fixtureProject 'bin/Release/net10.0-windows/F10Recorder.WorkerChecks.dll'
    }
    [IO.Directory]::CreateDirectory((Split-Path $assembly)) | Out-Null
    Set-Content -LiteralPath $assembly -Value 'inert'
    $planFile = Join-Path $second "artifacts/$name.json"
    $bindings = @{}
    foreach ($item in $controller,$assembly,$shared) { $bindings[$item] = (Get-FileHash -LiteralPath $item).Hash }
    $output = Join-Path $second "artifacts/issue83/$name"
    $plan = @{
        kind = $controllers[$name]; files = $bindings; root = $output; output = $output
        expiresUtc = [datetime]::UtcNow.AddMinutes(10); deadlineSeconds = 15
        bounds = @{ outer_seconds = 10; child_memory_bytes = 128MB; report_bytes = 1MB }
    }
    $parameters = @{PlanFile = $planFile}
    if ((Get-Command $controller).Parameters.ContainsKey('AssemblyPath')) { $parameters.AssemblyPath = $assembly }
    $plan | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $planFile
    $null = & $controller @parameters -Plan
    & $controller @parameters -Run -ExpectedPlanSha256 (Get-FileHash -LiteralPath $planFile).Hash
    $receipt = Get-Content -LiteralPath "$planFile.controller.json" -Raw | ConvertFrom-Json
    if ($receipt.exit -ne 0 -or -not $receipt.pid) { throw "Frozen host failed for $name." }
}
$env:FIXTURE_SUCCESS = $null
$env:F10_DOTNET = $shared
Add-Content -LiteralPath $shared -Value 'modified'
Expect-Failure { & $resolve } 'override'
$env:F10_DOTNET = $shared.Replace('\','/')
Expect-Failure { & $resolve } 'override'
$aliasRoot = Join-Path $third '.tools/dotnet'
[IO.Directory]::CreateDirectory((Split-Path $aliasRoot)) | Out-Null
$link = @{Root=$scenario; Path=$aliasRoot; Destination=(Split-Path $shared)}
$linkId = & "$PSScriptRoot/fixture-link.ps1" @link
$env:F10_DOTNET = Join-Path $aliasRoot $binary
Expect-Failure { & $resolve } 'override'
& "$PSScriptRoot/fixture-link.ps1" @link -RemoveIdentity $linkId
$env:F10_DOTNET = $null
$env:PATH = $scenario
Expect-Failure { & $setup -ArchivePath $archive } 'Unverified SDK'
if (-not [IO.File]::Exists($archive)) { throw 'Supplied archive not preserved.' }
$env:F10_DOTNET = Join-Path $fixtureRoot $binary
$env:FIXTURE_VERSION = 'timeout'
Expect-Failure { & $resolve } 'timed out'
