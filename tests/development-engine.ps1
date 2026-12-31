# Windows-only. Inert bytes in an isolated checkout with its own trust pins.
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Development engine checks require Windows.' }
if ($MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test development-engine -Parameters @{}
    return
}
function Get-StartupState($Value = [Microsoft.Win32.Registry]::GetValue(
    'HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run','F10Recorder',$null)) {
    "startup:$(ConvertTo-Json -InputObject $Value -Compress)"
}
function Get-ConsumerState {
    $base = [Environment]::GetFolderPath('LocalApplicationData')
    Get-StartupState
    foreach ($path in "$base/F10Recorder/application","$base/F10Recorder.Security","$base/F10Recorder/settings.json") {
        if (Test-Path -LiteralPath $path) {
            (Get-Item -LiteralPath $path).LastWriteTimeUtc.Ticks
        } else { 'absent' }
    }
    $state = Join-Path $base 'F10Recorder/worker-state.json'
    if (Test-Path -LiteralPath $state -PathType Leaf) {
        "worker-state:$((Get-FileHash -LiteralPath $state -Algorithm SHA256).Hash)"
    } else { 'worker-state:absent' }
    Get-Process -Name 'F10Recorder*','ffmpeg' -ErrorAction SilentlyContinue | Sort-Object Id | Select-Object -ExpandProperty Id
}
# Check real trust roots before substituting the inert fixture policy.
function Assert-EnginePins([string]$Root) {
    $policy = Get-Content -Raw -LiteralPath "$Root/engine-checksums.json" | ConvertFrom-Json
    $worker = Get-Content -Raw -LiteralPath "$Root/src/MediaDependency.cs"
    $constants = @{
        PackageVersion = $policy.Version
        PackageUrl = $policy.Url
        PackageSha256 = $policy.Archive
        ProbeSha256 = $policy.Probe
    }
    foreach ($name in $constants.Keys) {
        $value = [regex]::Escape($constants[$name])
        if ($worker -cnotmatch ('const\s+string\s+' + $name + '\s*=\s*"' + $value + '"')) {
            throw "$name differs from the worker pin."
        }
    }

    $variants = $policy.Variants
    # Match the worker's nested preprocessor branches, including both defaults.
    $branches = @{
        WindowClock = '#if F10_WINDOW_CLOCK_ENGINE'
        WindowStop = '#elif F10_WINDOW_STOP_ENGINE'
        Queue = '#else'
        Stock = 'SupportsDelayedDesktop => false;'
    }
    if (Compare-Object @($branches.Keys) @($variants.PSObject.Properties.Name)) { throw 'Unexpected engine variants.' }
    foreach ($name in $branches.Keys) {
        $pattern = [regex]::Escape($branches[$name]) + '\s+internal const string ExecutableSha256\s*=\s*"([a-fA-F0-9]{64})"'
        if ($worker -notmatch $pattern -or $Matches[1] -ne $variants.$name) { throw "$name differs from the worker pin." }
    }

    [xml]$project = Get-Content -Raw -LiteralPath "$Root/projects/F10Recorder.Windows/F10Recorder.Windows.csproj"
    $target = $project.Project.Target | Where-Object Name -eq 'VerifyQueueEngine'
    $allowed = [regex]::Matches($target.Error.Condition, '[a-fA-F0-9]{64}').Value
    if (Compare-Object @($variants.Queue,$variants.WindowClock,$variants.WindowStop) @($allowed)) {
        throw 'Windows build and development engine pins differ.'
    }
    foreach ($name in 'WindowClock','WindowStop') {
        $symbol = if ($name -eq 'WindowClock') { 'F10_WINDOW_CLOCK_ENGINE' } else { 'F10_WINDOW_STOP_ENGINE' }
        $group = $target.PropertyGroup | Where-Object { $_.DefineConstants -like "*;$symbol" }
        if ($group.Condition -notlike "*'$($variants.$name)'") { throw "Windows build selects the wrong $name pin." }
    }
}

Assert-EnginePins (Split-Path $PSScriptRoot)
# A new Windows account may have no Run key. An empty value is still an entry.
$missing = @(Get-StartupState $null)
if ((Compare-Object $missing @(Get-StartupState $null)) -or
    !(Compare-Object $missing @(Get-StartupState ''))) {
    throw 'Startup comparison must distinguish absent and empty entries.'
}
$before = @(Get-ConsumerState)
$repo = Split-Path $PSScriptRoot
$tree = [IO.Directory]::CreateDirectory((Join-Path $fixtureRoot 'engine fixture')).FullName
foreach ($name in 'private-storage.ps1','setup-development.ps1','development-engine.ps1') {
    $source = Join-Path $repo $name
    Copy-Item -LiteralPath $source -Destination $tree
}
$setup = Join-Path $tree 'setup-development.ps1'
$package = Join-Path $tree 'input/ffmpeg-9.0.2-essentials_build'
$null = [IO.Directory]::CreateDirectory("$package/bin")
[IO.File]::WriteAllText("$package/bin/ffmpeg.exe", 'stock')
[IO.File]::WriteAllText("$package/bin/ffprobe.exe", 'probe')
[IO.File]::WriteAllText("$package/LICENSE", 'license')
[IO.File]::WriteAllText("$package/README.txt", 'readme')
$zip = Join-Path $tree 'approved.zip'
[IO.Compression.ZipFile]::CreateFromDirectory("$tree/input", $zip)
$policy = @{
    Version = '9.0.2'
    Url = 'invalid://no-network'
    Archive = (Get-FileHash -LiteralPath $zip).Hash
    Probe = (Get-FileHash -LiteralPath "$package/bin/ffprobe.exe").Hash
    Variants = @{ Stock = (Get-FileHash -LiteralPath "$package/bin/ffmpeg.exe").Hash }
}
$policy | ConvertTo-Json | Set-Content -LiteralPath "$tree/engine-checksums.json"
function Expect-Rejection([scriptblock]$Command, [string]$Pattern) {
    try { & $Command } catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
        return
    }
    throw "Expected rejection matching $Pattern."
}
Expect-Rejection { & $setup -RecordingEngine -QueueEnginePath '' } 'QueueEnginePath'
Expect-Rejection { & $setup -QueueEnginePath "$tree/arbitrary.exe" } 'RecordingEngine'
$damaged = "$tree/damaged.zip"
Copy-Item -LiteralPath $zip -Destination $damaged
[IO.File]::AppendAllText($damaged, 'tampered')
Expect-Rejection { & $setup -RecordingEngine -ArchivePath $damaged } 'archive SHA-256'
$check = Join-Path $tree 'development-engine.ps1'
Expect-Rejection { & $check } 'setup-development.ps1'
if (Test-Path -LiteralPath "$tree/artifacts/development/engines/Stock") { throw 'Partial engine was activated.' }
$policy.Probe = '0' * 64
$policy | ConvertTo-Json | Set-Content -LiteralPath "$tree/engine-checksums.json"
Expect-Rejection { & $setup -RecordingEngine -ArchivePath $zip } 'ffprobe.exe.*repair'
Expect-Rejection { & $check } 'setup-development.ps1'
$policy.Probe = (Get-FileHash -LiteralPath "$package/bin/ffprobe.exe").Hash
$policy | ConvertTo-Json | Set-Content -LiteralPath "$tree/engine-checksums.json"
$lease = [IO.File]::Open("$tree/artifacts/development/engines/Stock.lock", 'OpenOrCreate', 'ReadWrite', 'None')
try {
    Expect-Rejection { & $setup -RecordingEngine -ArchivePath $zip } 'busy'
} finally { $lease.Dispose() }
$stock = & $setup -RecordingEngine -ArchivePath $zip
$expected = Join-Path $tree 'artifacts/development/engines/Stock'
if ($stock.Root -ne $expected -or $stock.Variant -ne 'Stock' -or
    [IO.File]::ReadAllText($stock.Executable) -ne 'stock' -or [IO.File]::ReadAllText($stock.Probe) -ne 'probe' -or
    [IO.File]::ReadAllText("$expected/ffmpeg-9.0.2/LICENSE") -ne 'license') { throw 'Stock setup failed.' }
if ((& $check).Executable -ne $stock.Executable -or (& $setup -RecordingEngine).Root -ne $expected) {
    throw 'Offline reuse failed.'
}
[IO.File]::AppendAllText($stock.Probe, 'tampered')
Expect-Rejection { & $check } 'ffprobe.exe.*repair'
Expect-Rejection { & $setup -RecordingEngine } 'ffprobe.exe.*repair'
$replacement = "$tree/patched.exe"
[IO.File]::WriteAllText($replacement, 'unapproved')
Expect-Rejection { & $setup -RecordingEngine -QueueEnginePath $replacement -ArchivePath $zip } 'unapproved'
foreach ($variant in 'Queue','WindowStop','WindowClock') {
    [IO.File]::WriteAllText($replacement, $variant)
    $policy.Variants[$variant] = (Get-FileHash -LiteralPath $replacement).Hash
    $policy | ConvertTo-Json | Set-Content -LiteralPath "$tree/engine-checksums.json"
    Expect-Rejection { & $check -Variant $variant } 'setup-development.ps1.*QueueEnginePath'
    $result = & $setup -RecordingEngine -QueueEnginePath $replacement -ArchivePath $zip
    if ($result.Root -ne (Join-Path $tree "artifacts/development/engines/$variant") -or
        [IO.File]::ReadAllText($result.Executable) -ne $variant -or
        (& $check -Variant $variant).Executable -ne $result.Executable) { throw "Wrong $variant engine." }
}
Copy-Item -LiteralPath $stock.Executable -Destination $result.Executable -Force
Expect-Rejection { & $check -Variant WindowClock } 'ffmpeg.exe.*repair'
$queue = & $check -Variant Queue
[IO.File]::WriteAllText("$($queue.Root)/ffmpeg-9.0.2/LICENSE", '')
Expect-Rejection { & $check -Variant Queue } 'LICENSE.*repair'
$untrusted = Join-Path $tree 'profile'
$null = [IO.Directory]::CreateDirectory($untrusted)
$engineHome = Join-Path $tree 'artifacts/development/engines'
[IO.Directory]::Move($engineHome, "$tree/saved")
$link = @{Root=$fixtureRoot; Path=$engineHome; Destination=$untrusted; Kind="Junction"}
$linkId = & "$PSScriptRoot/fixture-link.ps1" @link
Expect-Rejection { & $setup -RecordingEngine -ArchivePath $zip } 'reparse'
if (Get-ChildItem -LiteralPath $untrusted -Force) { throw 'Profile was modified.' }
if (Compare-Object $before @(Get-ConsumerState) -CaseSensitive) { throw 'Consumer state changed during the fixture.' }
& "$PSScriptRoot/fixture-link.ps1" @link -RemoveIdentity $linkId
'Development engine checks passed.'
