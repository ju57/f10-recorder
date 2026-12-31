# The parent owns admission, receipts and the fresh generation. No path supplied by a saved inventory.
[CmdletBinding()]
param(
    [ValidatePattern('^[a-f0-9]{32}$')][string]$Generation,
    [ValidateSet('install','install-recovery','uninstall','publication','run','build','sdk','development-check',
        'development-engine','clean','publication-rotation')][string]$Test,
    [string]$Options,
    [string]$Result,
    [hashtable]$Parameters,
    [string]$Expected
)
$ErrorActionPreference = 'Stop'
if ($null -ne $Parameters) {
    $values = @{}
    foreach ($pair in $Parameters.GetEnumerator()) {
        $values[$pair.Key] = if ($pair.Value -is [switch]) { [bool]$pair.Value } else { $pair.Value }
    }
    Push-Location (Split-Path $PSScriptRoot)
    try {
        & python -B "$PSScriptRoot/install_fixture.py" $Test ($values | ConvertTo-Json -Compress)
        if ($LASTEXITCODE) { throw 'Development check or fixture retirement incomplete. Inspect the development receipts.' }
    } finally { Pop-Location }
    return
}
if (!$Generation) { throw 'Missing fixture generation.' }
$fixtureRoot = Join-Path $PWD "artifacts/fixture-$Generation"
Add-Type -Path "$PSScriptRoot/../HeldPublication.cs"
function Get-FixtureDigest($Held) {
    $Held.CheckMembership()
    $json = ConvertTo-Json -InputObject $Held.Inventory -Compress
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($json)))
}
if ($Expected) {
    # A compiler or scanner can briefly hold a sharing lock after exit.
    # Retry only acquisition. Never replay a deletion or a digest mismatch.
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try {
            $held = [HeldPublication]::new($fixtureRoot, $true)
            break
        } catch {
            $cause = $_.Exception.GetBaseException()
            if ($timer.Elapsed.TotalSeconds -ge 30 -or $cause -isnot [ComponentModel.Win32Exception] -or
                $cause.NativeErrorCode -notin 32,33) { throw }
            if ($timer.Elapsed.TotalSeconds -lt 2) { Write-Warning "Waiting for fixture handles. $cause" }
            Start-Sleep -Seconds 1
        }
    }
    try {
        if ((Get-FixtureDigest $held) -cne $Expected) { throw 'Fixture changed since verification.' }
        $held.RetireFixture($PWD.Path, $Generation)
    } finally { $held.Dispose() }
    return
}
# A real index and detached HEAD exercise Git identity without copying history
# or registering a developer worktree. Only committed objects are shared.
$checkouts = @{}
$gitInputs = @{}
function New-EmptyTestRepository([string]$Path) {
    git init --quiet --template= $Path
    if ($LASTEXITCODE) { throw 'Cannot initialize synthetic Git repository.' }
    $initial = [HeldPublication]::new("$Path/.git", $false)
    try {
        $prefix = [IO.Path]::GetRelativePath($fixtureRoot, "$Path/.git").Replace('\','/')
        foreach ($entry in $initial.Inventory.GetEnumerator()) {
            $name = if ($entry.Key -eq '.') { $prefix } else { "$prefix/$($entry.Key)" }
            $gitInputs[$name] = $entry.Value
        }
    } finally { $initial.Dispose() }
}
function Save-TestInputs([string]$Path) {
    $initial = [HeldPublication]::new($Path, $false)
    try { $checkouts[$Path] = @{Original=$initial.Inventory; Changes=@{}} }
    finally { $initial.Dispose() }
}
function New-TestCheckout([string]$Path) {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Path)) -ne $fixtureRoot) { throw 'Expected a direct fixture child.' }
    $overrides = 'GIT_DIR','GIT_WORK_TREE','GIT_INDEX_FILE','GIT_COMMON_DIR','GIT_OBJECT_DIRECTORY','GIT_ALTERNATE_OBJECT_DIRECTORIES'
    if ($overrides | Where-Object { Test-Path "Env:$_" }) {
        throw 'Clear Git repository overrides before creating test checkouts.'
    }
    $head = git rev-parse --verify HEAD
    if ($LASTEXITCODE) { throw 'Missing test revision.' }
    $objects = git rev-parse --path-format=absolute --git-path objects
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath $objects -PathType Container)) { throw 'Missing Git objects.' }
    $null = New-Item -ItemType Directory -Path $Path
    git init --quiet --template= $Path
    if ($LASTEXITCODE) { throw 'Cannot create private index.' }
    Set-Content -LiteralPath "$Path/.git/objects/info/alternates" -Value $objects -Encoding utf8NoBOM -NoNewline
    Set-Content -LiteralPath "$Path/.git/HEAD" -Value $head -Encoding ascii
    git -C $Path read-tree HEAD
    if ($LASTEXITCODE) { throw 'Cannot populate private index.' }
    git -C $Path checkout-index --all
    if ($LASTEXITCODE) { throw 'Cannot materialize test source.' }
    Save-TestInputs $Path
    $fixtureResult.Build = $head
}
function Confirm-TestCheckout([string]$Path, $Held) {
    # Compare against the very same held inventory used for retirement.
    # This includes ignored inputs, the index, hidden edits, refs and objects.
    $state = $checkouts[$Path]
    $prefix = [IO.Path]::GetFileName($Path) + '/'
    $metadata = '\.(owner|[a-f0-9]{32}\.(owner|inventory\.json|retirement\.log))$'
    foreach ($entry in $Held.Inventory.GetEnumerator()) {
        if (!$entry.Key.StartsWith($prefix, [StringComparison]::Ordinal)) { continue }
        $file = $entry.Key.Substring($prefix.Length)
        if ($state.Original.ContainsKey($file) -and $state.Original[$file] -ceq $entry.Value) { continue }
        if ($state.Changes.ContainsKey($file) -and $state.Changes[$file] -ceq $entry.Value.Split(' ')[-1]) { continue }
        if ($Test -eq 'run' -and (!$optionsMap.Visible -or $prefix -in 'alias/','stale/')) {
            if ($file -ceq '.tools' -and $entry.Value.Length -eq 48) { continue }
            if ($file -cin '.tools/build.lock','.tools/launch.lock' -and $entry.Value.Split(' ')[1] -eq '0') { continue }
            throw "Unexpected source change in launcher fixture: $file"
        }
        if ($Test -eq 'publication' -and $file -ceq 'projects/F10Recorder.Desktop/vendor' -and
            $entry.Value -cmatch '^[A-F0-9]{48}$') { continue } # Empty probe directory only.
        if ($file -notmatch '(^|/)\.git(/|$)|\.(retain|reference|pending|tmp)$|^\.tools/build-consumer-[a-f0-9]+\.json$') {
            if ($file -cmatch '^projects/F10Recorder\.(Desktop|Core|Windows)/(bin|obj)(/|$)' -or
                $file -cmatch '^(\.tools|artifacts|bin)$' -or
                $file -cmatch '^\.tools/(home|nuget-http)(/|$)' -or
                $file -cmatch ('^\.tools/(nuget-http|obj-(Desktop|Core|Windows))' + $metadata) -or
                $file -cmatch '^\.tools/((build|launch)\.lock|restore\.json|build-[a-f0-9]{32}(/manifest\.json|\.json)?)$' -or
                $file -cmatch '^\.tools/(build-close\.pending\.[a-f0-9]{32}\.complete|build-consumer-[a-f0-9]{32}\.json\.released)$') {
                continue
            }
            if ($Test -in 'build','run' -and ($file -cmatch '^bin/avalonia(/|$)' -or
                $file -cmatch ('^bin/avalonia' + $metadata))) { continue }
            if ($Test -eq 'build' -and $file -cmatch '^(bin/avalonia-publish(/keep\.txt)?|artifacts/evidence(/.*)?)$') { continue }
            if ($Test -eq 'run' -and $file -cmatch '^artifacts/development(/profiles(/.*)?)?$') { continue }
            if ($Test -in 'publication','publication-rotation' -and
                $file -cmatch '^bin/publications(/(latest\.json|staging|[a-f0-9]{32}(/.*|\.inventory\.json|\.retirement\.log)?))?$') {
                continue
            }
        }
        throw "Unexpected source change in test checkout: $file"
    }
    foreach ($file in $state.Original.Keys) {
        if ($file -ne '.' -and !$Held.Inventory.ContainsKey($prefix + $file)) { throw "Missing test source: $file" }
    }
}
if ($Test -in 'run','build','sdk','development-check','development-engine','clean','publication-rotation') {
    $fixtureResult = @{ Build = "synthetic-$Test"; Passed = $false }
} else {
    $fixtureResult = @{ Build = 'unverified'; Passed = $false }
}
$fixtureRecords = Split-Path $Result
$optionsMap = ConvertFrom-Json -AsHashtable -InputObject $Options
try {
    & "$PWD/tests/$Test.ps1" @optionsMap
    if ($fixtureResult.Build -eq 'unverified') { throw 'Missing verified build identity.' }
    $fixtureResult.Passed = $true
} catch {
    $fixtureResult.Error = $_.Exception.Message
    throw
} finally {
    $held = [HeldPublication]::new($fixtureRoot, $false)
    try {
        $fixtureResult.Digest = Get-FixtureDigest $held
        if ($fixtureResult.Passed) {
            if ($checkouts.Count -or $Test -eq 'run') {
                $allowed = switch ($Test) {
                    'run' { ($checkouts.Keys | ForEach-Object { [IO.Path]::GetFileName($_) }) -join '|' }
                    'build' { 'a|b|packages|offline\.targets' }
                    'publication' { 'publisher|copy|staging|[a-f0-9]{32}' }
                    'publication-rotation' { 'publisher' }
                }
                foreach ($name in $held.Inventory.Keys) {
                    if ($name -ne '.' -and $name -cnotmatch "^($allowed)(/|$)") { throw "Unexpected fixture entry: $name" }
                }
            }
            foreach ($checkout in $checkouts.Keys) { Confirm-TestCheckout $checkout $held }
            foreach ($entry in $held.Inventory.GetEnumerator()) {
                $name = $entry.Key
                if ($name -match '(^|/)\.git(/|$)' -and
                    !$checkouts.ContainsKey((Join-Path $fixtureRoot $name.Split('/')[0])) -and
                    $gitInputs[$name] -cne $entry.Value) { throw "Unexpected Git state: $name" }
                if ($name -like '*.retirement.log') {
                    $saved = Join-Path $fixtureRecords "journals/$name"
                    [void][IO.Directory]::CreateDirectory((Split-Path $saved))
                    [IO.File]::Copy((Join-Path $fixtureRoot $name), $saved)
                    if ((Get-FileHash -LiteralPath $saved).Hash -cne $entry.Value.Split(' ')[-1]) {
                        throw "Changed cleanup journal: $name"
                    }
                }
            }
        }
    } catch {
        $fixtureResult.Passed = $false
        $fixtureResult.Error = $_.Exception.Message
        throw
    } finally {
        $held.Dispose()
        $fixtureResult | ConvertTo-Json | Out-File -LiteralPath $Result -NoClobber
    }
}
