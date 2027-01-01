# Run in a disposable Windows checkout. Preserve failed attempts and test evidence.
[CmdletBinding()]
param([switch]$Offline, [switch]$Plan)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    'Reserve 4 GiB for an isolated publisher or 2 GiB with -Offline in your prepared checkout, plus build admission.'
    'Keep failed checks. Retire verified simulations after evidence capture. No UI or capture.'
    return
}
$root = Split-Path $PSScriptRoot
if ($MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test publication -Parameters $PSBoundParameters
    return
}
if (!$Offline) {
    $root = Join-Path $fixtureRoot 'publisher'
    New-TestCheckout $root
}
$build = "$root/build.ps1"
$verify = "$root/verify-publication.ps1"
$store = "$root/bin/publications"
$evidence = Join-Path $fixtureRecords "checks"
[void][IO.Directory]::CreateDirectory($evidence)
$marker = "$root/dirty-$([guid]::NewGuid().ToString('N')).txt"
[IO.File]::WriteAllText($marker, 'local edit')
try {
    $log = & $build -Publish -Offline:$Offline | Tee-Object "$evidence/publish.log"
    if (-not (Test-Path -LiteralPath "$store/latest.json")) { throw 'No verified selection.' }
    $package = & $verify -ExpectedEngine Stock
    if (-not $package.Build.Modified -or $package.Build.Target -cne 'win-x64' -or
        $package.ReleaseCandidate -or -not ($log -match $package.Build.BuildId)) {
        throw 'Missing dirty local build identity.'
    }
} finally {
    [IO.File]::Move($marker, "$evidence/marker.txt")
}

function Assert-Rejection([scriptblock]$Action, [string]$Reason) {
    try { $null = & $Action }
    catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        return
    }
    throw "Accepted an invalid package. Expected $Reason."
}

$fixtureResult.Build = $package.Build.BuildId
$copy = "$fixtureRoot/copy"
$reader = & $verify -PackagePath $package.PackagePath -AcquireLease
try { Copy-Item -LiteralPath $reader.PackagePath -Destination $copy -Recurse }
finally { $reader.Lease.Dispose() }
$held = "$evidence/saved"
[IO.File]::Move("$copy/LICENSE", $held)
Assert-Rejection { & $verify -PackagePath $copy } 'payload'
[IO.File]::Move($held, "$copy/LICENSE")
[IO.File]::WriteAllText("$copy/extra.txt", 'unexpected')
Assert-Rejection { & $verify -PackagePath $copy } 'payload'
[IO.File]::Move("$copy/extra.txt", "$evidence/extra.txt")
$exe = "$copy/F10Recorder.Desktop.exe"
$original = [IO.File]::ReadAllBytes($exe)
$changed = $original.Clone()
$changed[-1] = $changed[-1] -bxor 1
[IO.File]::WriteAllBytes($exe, $changed)
Assert-Rejection { & $verify -PackagePath $copy } 'payload'
[IO.File]::WriteAllBytes($exe, $original)
Assert-Rejection { & $verify -PackagePath $copy -ExpectedEngine WindowClock } 'engine'

$manifestPath = "$copy/publication.json"
$json = [IO.File]::ReadAllText($manifestPath)
$manifest = $json | ConvertFrom-Json
$manifest.Build.Target = 'win-arm64'
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath
Assert-Rejection { & $verify -PackagePath $copy } 'identity'
$manifest = $json | ConvertFrom-Json
$manifest.Build.BuildId = 'A' * 64
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath
Assert-Rejection { & $verify -PackagePath $copy } 'identity'
[IO.File]::WriteAllText($manifestPath, $json)

function Assert-RehashedRejection([string]$Name, [byte[]]$Bytes, [string]$Reason) {
    $target = "$copy/$Name"
    $saved = [IO.File]::ReadAllBytes($target)
    try {
        [IO.File]::WriteAllBytes($target, $Bytes)
        $manifest = $json | ConvertFrom-Json
        $entry = $manifest.Files | Where-Object Path -eq $Name
        $entry.Size = $Bytes.Length
        $entry.Sha256 = (Get-FileHash -LiteralPath $target).Hash
        $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath
        Assert-Rejection { & $verify -PackagePath $copy } $Reason
    } finally {
        [IO.File]::WriteAllBytes($target, $saved)
        [IO.File]::WriteAllText($manifestPath, $json)
    }
}
foreach ($name in 'Avalonia.Base.dll','libHarfBuzzSharp.dll','en/F10Recorder.Core.resources.dll') {
    Assert-RehashedRejection $name @() 'runtime payload'
}
foreach ($name in 'F10Recorder.Desktop.exe','libSkiaSharp.dll','libHarfBuzzSharp.dll') {
    $changed = [IO.File]::ReadAllBytes("$copy/$name")
    $offset = [BitConverter]::ToInt32($changed, 60) + 4
    $changed[$offset] = 0x4c
    $changed[$offset + 1] = 1
    Assert-RehashedRejection $name $changed 'architecture'
}
Assert-RehashedRejection 'F10Recorder.Desktop.exe' ([IO.File]::ReadAllBytes("$copy/hostfxr.dll")) 'image type'
Assert-RehashedRejection 'F10Recorder.Desktop.exe' ([IO.File]::ReadAllBytes("$copy/createdump.exe")) 'apphost'
$changed = $original.Clone()
$binding = [Text.Encoding]::ASCII.GetString($changed).IndexOf("F10Recorder.Desktop.dll`0", [StringComparison]::Ordinal)
if ($binding -lt 0) { throw 'Fixture missing Desktop binding.' }
$changed[$binding] = [byte][char]'X'
$changed += [Text.Encoding]::ASCII.GetBytes("F10Recorder.Desktop.dll`0")
Assert-RehashedRejection 'F10Recorder.Desktop.exe' $changed 'apphost'

$manifest = $json | ConvertFrom-Json
$manifest.Engine = 'WindowStop'
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath
Assert-Rejection { & $verify -PackagePath $copy } 'engine'
$manifest.Engine = 'Stock'
$manifest.NoticeHostSha256 = 'a' * 64
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath
Assert-Rejection { & $verify -PackagePath $copy } 'notification'
[IO.File]::WriteAllText($manifestPath, $json)

$latest = "$store/latest.json"
$before = [IO.File]::ReadAllText($latest)
foreach ($item in $package.PackagePath, "$($package.PackagePath).inventory.json", "$($package.PackagePath)/publication.json") {
    $missing = "$item.missing"
    Move-Item -LiteralPath $item -Destination $missing
    try { Assert-Rejection { & $verify } 'build.ps1 -Publish' }
    finally { Move-Item -LiteralPath $missing -Destination $item }
}
try {
    [IO.File]::WriteAllText($latest, $before.Insert(1, '"Current":"ambiguous",'))
    Assert-Rejection { & $verify } 'selection.*-Publish'
    foreach ($field in 'Id','Hash') {
        $at = $before.IndexOf('"' + $field + '"')
        [IO.File]::WriteAllText($latest, $before.Insert($at, '"' + $field + '":"duplicate",'))
        Assert-Rejection { & $verify } 'selection.*-Publish'
    }
} finally { [IO.File]::WriteAllText($latest, $before) }
$marker = "$root/dirty-$([guid]::NewGuid().ToString('N')).txt"
[IO.File]::WriteAllText($marker, 'local edit')
try {
    Assert-Rejection { & $build -Publish -Offline -ReleaseCandidate } 'clean checkout'
} finally { [IO.File]::Move($marker, "$evidence/dirty.txt") }
$vendor = "$root/projects/F10Recorder.Desktop/vendor"
[void][IO.Directory]::CreateDirectory($vendor)
$probe = "$vendor/Probe-$([guid]::NewGuid()).cs"
[IO.File]::WriteAllText($probe, '// ignored compile input')
try {
    Assert-Rejection { & $build -Publish -Offline -ReleaseCandidate } 'untracked publication input'
} finally { [IO.File]::Move($probe, "$evidence/ignored.cs") }
# Exercise both hidden-edit flags without touching the checkout index.
$originalIndex = $env:GIT_INDEX_FILE
try {
    foreach ($flag in 'assume-unchanged','skip-worktree') {
        $env:GIT_INDEX_FILE = "$evidence/$flag.index"
        git -C $root read-tree HEAD
        if ($LASTEXITCODE) { throw 'Cannot prepare test index.' }
        git -C $root update-index "--$flag" -- src/MediaDependency.cs
        if ($LASTEXITCODE) { throw "Cannot set $flag in test index." }
        Assert-Rejection { & $build -Publish -Offline -ReleaseCandidate } 'hidden publication input'
    }
} finally {
    if ($null -eq $originalIndex) { Remove-Item Env:GIT_INDEX_FILE -ErrorAction SilentlyContinue }
    else { $env:GIT_INDEX_FILE = $originalIndex }
}
$manifest = $json | ConvertFrom-Json
$manifest.ReleaseCandidate = $true
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath
Assert-Rejection { & $verify -PackagePath $copy } 'release candidate'
[IO.File]::WriteAllText($manifestPath, $json)
if ([IO.File]::ReadAllText($latest) -cne $before) { throw 'Failed publication replaced the selection.' }

[void][IO.Directory]::CreateDirectory("$fixtureRoot/staging")
$stage = "$fixtureRoot/staging/$([guid]::NewGuid().ToString('N'))"
[IO.Directory]::Move($copy, $stage)
Assert-Rejection { & $verify -PackagePath $stage } 'staging'
if ((& $verify).PackagePath -ne $package.PackagePath) { throw 'Interrupted publication selected.' }

# Bind each simulated failure to this invocation, never a scan of staging.
$expected = @{}
function Invoke-RejectedBuild([string]$Reason, [string]$Log) {
    try { $null = & $build -Publish -Offline | Tee-Object "$evidence/$Log.log" }
    catch {
        $id = $_.Exception.Data['F10PublicationId']
        if ($_.Exception.Message -notmatch $Reason -or $id -cnotmatch '^[a-f0-9]{32}$') { throw }
        $source = if ($Log -eq 'rejected') { "$store/staging/$id" } else { "$store/$id" }
        $held = [HeldPublication]::new($source, $false)
        try { $expected[$id] = Get-FixtureDigest $held }
        finally { $held.Dispose() }
        return $id
    }
    throw "Expected publication rejection: $Reason"
}

# Force a verification failure after a successful copy.
$import = $env:CustomAfterMicrosoftCommonTargets
try {
    $env:CustomAfterMicrosoftCommonTargets = "$evidence/failure.targets"
    Set-Content -LiteralPath $env:CustomAfterMicrosoftCommonTargets -Value '<Project>
        <Target Name="ChangeNotice" AfterTargets="Publish">
            <WriteLinesToFile File="$(PublishDir)LICENSE" Lines="unexpected" Overwrite="true" />
        </Target>
    </Project>'
    $rejectedId = Invoke-RejectedBuild 'notice' 'rejected'
} finally {
    $env:CustomAfterMicrosoftCommonTargets = $import
}
if ([IO.File]::ReadAllText($latest) -cne $before -or (& $verify).PackagePath -ne $package.PackagePath) {
    throw 'Failed verification replaced the previous success.'
}

$pending = @(Get-ChildItem -LiteralPath $store -Filter 'latest.json.*.tmp' | ForEach-Object Name)
$attempts = @('promotion')
# Keep the existing checkout's -Offline budget and comparison package intact.
if (!$Offline) { $attempts += 'blocked-retry' }
$failed = @{}
$lock = [IO.File]::Open($latest, 'Open', 'Read', 'Read')
try {
    foreach ($attempt in $attempts) {
        $id = Invoke-RejectedBuild 'latest.json' $attempt
        if ([IO.File]::ReadAllText($latest) -cne $before -or (& $verify).PackagePath -ne $package.PackagePath) {
            throw 'Failed promotion replaced the previous success.'
        }
        $name = "latest.json.$id.tmp"
        $new = @(Get-ChildItem -LiteralPath $store -Filter 'latest.json.*.tmp' | Where-Object Name -NotIn $pending)
        if ($new.Count -ne 1 -or $new[0].Name -cne $name -or
            (Get-Content -Raw -LiteralPath "$store/$name" | ConvertFrom-Json).Current -cne $id) {
            throw 'Unexpected pending selection. Preserve all attempts.'
        }
        foreach ($prior in $failed.Keys) {
            if ((Get-FileHash -LiteralPath "$latest.$prior.tmp").Hash -cne $failed[$prior]) {
                throw 'Blocked retry disturbed an earlier pending selection.'
            }
        }
        $pending += $name
        $failed.Add($id, (Get-FileHash -LiteralPath "$store/$name").Hash)
        Assert-Rejection { & $verify -PackagePath "$store/$id" } 'Incomplete promotion'
    }
} finally { $lock.Dispose() }

if (!$Offline) {
    $previous = ($before | ConvertFrom-Json).Current
    $null = & $build -Publish -Offline
    $before = [IO.File]::ReadAllText($latest)
    $retry = $before | ConvertFrom-Json
    if ($retry.Current -ceq $previous -or $retry.Previous -cne $previous) {
        throw 'Retry did not advance selection from the last successful publication.'
    }
    $null = & $verify -ExpectedEngine Stock
    $null = & $verify -PackagePath $package.PackagePath
    foreach ($id in $failed.Keys) {
        if ($retry.History.Id -ccontains $id) { throw 'Retry adopted an incomplete promotion.' }
        Assert-Rejection { & $verify -PackagePath "$store/$id" } 'Incomplete promotion'
    }
}
$lock = [IO.File]::Open("$root/.tools/build.lock", 'Open', 'ReadWrite', 'None')
try {
    if ([IO.File]::ReadAllText($latest) -cne $before) { throw 'Concurrent publication.' }
    $paths = @("$store/staging/$rejectedId")
    foreach ($id in $failed.Keys) {
        if ((Get-FileHash -LiteralPath "$latest.$id.tmp").Hash -cne $failed[$id]) {
            throw "Changed pending selection: $id"
        }
        $paths += "$store/$id"
    }
    foreach ($path in $paths) {
        if (Test-Path -LiteralPath "$path.retain","$path.reference","$path.retirement.log","$path.pending" |
            Where-Object { $_ }) { throw "Protected simulation: $path" }
        $id = [IO.Path]::GetFileName($path)
        $destination = Join-Path $fixtureRoot $id
        foreach ($candidate in $path,$destination) {
            if ($candidate -eq $destination) { [IO.Directory]::Move($path, $destination) }
            $held = [HeldPublication]::new($candidate, $true)
            try {
                if ((Get-FixtureDigest $held) -cne $expected[$id]) { throw "Changed simulation: $candidate" }
            } finally { $held.Dispose() }
        }
    }
    $fixtureResult.RejectedNotice = $rejectedId
    $fixtureResult.RejectedPromotions = @($failed.Keys)
    foreach ($id in $failed.Keys) {
        [IO.File]::Move("$latest.$id.tmp", "$evidence/pending-$id.json")
    }
} finally { $lock.Dispose() }
'Passed publication checks.'
