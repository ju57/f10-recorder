# Run in a disposable Windows checkout. No installed application or UI is involved.
[CmdletBinding()]
param([switch]$Offline, [string]$ConsumerCheckout, [switch]$Plan)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    'Publish six times and release verified comparisons. No UI or capture.'
    'Default uses an owned 4 GiB snapshot. -Offline or -ConsumerCheckout uses your prepared disposable checkout.'
    'Use -ConsumerCheckout for a trusted second worktree that can verify the explicit package.'
    return
}
$isolated = !$Offline -and !$ConsumerCheckout
if ($isolated -and $MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test publication-rotation -Parameters $PSBoundParameters
    return
}
$root = Split-Path $PSScriptRoot
$common = git -C $root rev-parse --path-format=absolute --git-common-dir
if ($LASTEXITCODE) { throw 'Cannot locate shared evidence store.' }
$archive = Join-Path (Split-Path $common) 'artifacts/evidence'
if ($isolated) {
    $root = Join-Path $fixtureRoot 'publisher'
    New-TestCheckout $root
}
if ($ConsumerCheckout) {
    $consumerCommon = git -C $ConsumerCheckout rev-parse --path-format=absolute --git-common-dir
    if ($LASTEXITCODE -or $consumerCommon -ne $common) { throw 'Expected a linked consumer.' }
} else { $ConsumerCheckout = $root }
$build = "$root/build.ps1"
$verify = "$root/verify-publication.ps1"
$store = "$root/bin/publications"
$evidence = if ($isolated) { Join-Path $fixtureRecords 'rotation' }
else { "$root/artifacts/rotation-$([guid]::NewGuid().ToString('N'))" }
[void][IO.Directory]::CreateDirectory($evidence)
function Save-Comparison($Package, [string]$Kind) {
    $marker = "$($Package.PackagePath).$Kind"
    $text = "$evidence keeps $Kind for publication rotation"
    $stream = [IO.File]::Open($marker, 'CreateNew', 'Write', 'None')
    try { $stream.Write([Text.Encoding]::UTF8.GetBytes($text)) }
    finally { $stream.Dispose() }
    return $text
}

function Release-Comparison($Package, [string]$Kind, [string]$Owner) {
    $path = $Package.PackagePath
    $id = [IO.Path]::GetFileName($path)
    $receipt = & python -B "$PSScriptRoot/artifact_evidence.py" capture --store $archive --issue 288 `
        --execution "comparison-$id" --outcome passed --build $Package.Build.BuildId `
        --source $path --record "$path/publication.json"
    if ($LASTEXITCODE) { throw "Cannot archive $path." }
    $result = $receipt | ConvertFrom-Json
    if (!$result.retirementReady) { throw "Unverified comparison: $path" }
    if ($result.warnings) { Write-Warning "Review comparison thresholds: $receipt" }
    $receipt | Out-File "$evidence/$Kind.json" -NoClobber
    if ([IO.File]::ReadAllText("$path.$Kind") -cne $Owner) { throw "Changed $Kind marker." }
    [IO.File]::Move("$path.$Kind", "$evidence/$Kind.released")
    $review = & "$root/clean.ps1" -Publish -PublicationId $id
    if ((Test-Path -LiteralPath $path) -or !$review.RemovedBytes) {
        throw "Comparison still protected: $path. $($review.Exclusions)"
    }
}

$probe = "$root/projects/F10Recorder.Desktop/Assets/Rotation-$([guid]::NewGuid()).cs"
try {
    [IO.File]::WriteAllText($probe, '// edit 1')
    & $build -Publish -Offline:$Offline | Tee-Object "$evidence/first.log"
    $first = & $verify -AcquireLease
    $secondReader = $null
    try {
        $secondReader = & $verify -AcquireLease
        $manifest = Join-Path $first.PackagePath 'publication.json'
        try { [IO.File]::Open($manifest, 'Open', 'Read', 'None').Dispose(); throw 'Reader unprotected.' }
        catch [IO.IOException] {}
        $dll = Join-Path $first.PackagePath 'F10Recorder.Desktop.dll'
        try { [IO.File]::Open($dll, 'Open', 'Write', 'Read').Dispose(); throw 'Leased payload writable.' }
        catch [IO.IOException] {}
    } finally {
        if ($secondReader) { $secondReader.Lease.Dispose() }
        $first.Lease.Dispose()
    }
    [IO.File]::Open($manifest, 'Open', 'Read', 'None').Dispose()
    [IO.File]::Open($dll, 'Open', 'Write', 'Read').Dispose()
    [IO.File]::WriteAllText($probe, '// edit 2')
    try { $null = & $verify; throw 'Accepted stale output.' }
    catch { if ($_.Exception.Message -notmatch 'stale.*-Publish') { throw } }
    if ((& $verify -PackagePath $first.PackagePath).Build.BuildId -cne $first.Build.BuildId) {
        throw 'Explicit selection did not preserve the original identity.'
    }
    & $build -Publish -Offline | Tee-Object "$evidence/second.log"
    $second = & $verify
    & $build -Publish -Offline | Tee-Object "$evidence/third.log"
    if ((Test-Path -LiteralPath $first.PackagePath) -or
        (& $verify -PackagePath $second.PackagePath).PackagePath -ne $second.PackagePath -or
        (& $verify).PackagePath -eq $second.PackagePath) { throw 'Expected exactly the latest pair.' }
    $thirdPath = (& $verify).PackagePath
    $third = & "$ConsumerCheckout/verify-publication.ps1" -PackagePath $thirdPath -AcquireLease
    try {
        $comparison = & $verify -PackagePath $second.PackagePath -AcquireLease
        try { $retention = Save-Comparison $comparison retain }
        finally { $comparison.Lease.Dispose() }
        & $build -Publish -Offline | Tee-Object "$evidence/fourth.log"
        if (!(Test-Path -LiteralPath $second.PackagePath)) { throw 'Lost retained comparison.' }
        $fourth = & $verify -AcquireLease
        try { $reference = Save-Comparison $fourth reference }
        finally { $fourth.Lease.Dispose() }
        & $build -Publish -Offline | Tee-Object "$evidence/fifth.log"
        if (!(Test-Path -LiteralPath $third.PackagePath)) { throw 'Lost active reader.' }
    } finally { $third.Lease.Dispose() }
    & $build -Publish -Offline | Tee-Object "$evidence/sixth.log"
    if ((Test-Path -LiteralPath $third.PackagePath) -or
        !(Test-Path -LiteralPath $second.PackagePath) -or !(Test-Path -LiteralPath $fourth.PackagePath)) {
        throw 'Failed to distinguish released, retained and referenced packages.'
    }
    Release-Comparison $second retain $retention
    Release-Comparison $fourth reference $reference
    'Passed publication rotation checks.'
} finally {
    [IO.File]::Move($probe, "$evidence/probe.cs")
}
