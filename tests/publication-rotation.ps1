# Run in a disposable Windows checkout. No installed application or UI is involved.
[CmdletBinding()]
param([switch]$Offline)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$build = "$root/build.ps1"
$verify = "$root/verify-publication.ps1"
$store = "$root/bin/publications"
$evidence = "$root/artifacts/rotation-$([guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($evidence)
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
    $third = & $verify -AcquireLease
    try {
        $comparison = & $verify -PackagePath $second.PackagePath -AcquireLease
        try { [IO.File]::WriteAllText("$($comparison.PackagePath).retain", "$evidence keeps the second comparison") }
        finally { $comparison.Lease.Dispose() }
        & $build -Publish -Offline | Tee-Object "$evidence/fourth.log"
        if (!(Test-Path -LiteralPath $second.PackagePath)) { throw 'Lost retained comparison.' }
        $fourth = & $verify -AcquireLease
        try { [IO.File]::WriteAllText("$($fourth.PackagePath).reference", "$evidence references the fourth publication") }
        finally { $fourth.Lease.Dispose() }
        & $build -Publish -Offline | Tee-Object "$evidence/fifth.log"
        if (!(Test-Path -LiteralPath $third.PackagePath)) { throw 'Lost active reader.' }
    } finally { $third.Lease.Dispose() }
    & $build -Publish -Offline | Tee-Object "$evidence/sixth.log"
    if ((Test-Path -LiteralPath $third.PackagePath) -or
        !(Test-Path -LiteralPath $second.PackagePath) -or !(Test-Path -LiteralPath $fourth.PackagePath)) {
        throw 'Failed to distinguish released, retained and referenced packages.'
    }
    'Passed publication rotation checks.'
} finally {
    [IO.File]::Move($probe, "$evidence/probe.cs")
}
