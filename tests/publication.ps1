# Run in a disposable Windows checkout. Retain all publications and failure evidence.
[CmdletBinding()]
param([switch]$Offline)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$build = "$root/build.ps1"
$verify = "$root/verify-publication.ps1"
$store = "$root/bin/publications"
$evidence = "$root/artifacts/publication-$([guid]::NewGuid().ToString('N'))"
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

$copy = "$evidence/fixture"
Copy-Item -LiteralPath $package.PackagePath -Destination $copy -Recurse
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
$manifest = $json | ConvertFrom-Json
$changed = $original.Clone()
$offset = [BitConverter]::ToInt32($changed, 60) + 4
$changed[$offset] = 0x4c
$changed[$offset + 1] = 1
[IO.File]::WriteAllBytes($exe, $changed)
($manifest.Files | Where-Object Path -eq 'F10Recorder.Desktop.exe').Sha256 = (Get-FileHash $exe).Hash
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath
Assert-Rejection { & $verify -PackagePath $copy } 'architecture'
[IO.File]::WriteAllBytes($exe, $original)
[IO.File]::WriteAllText($manifestPath, $json)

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
$marker = "$root/dirty-$([guid]::NewGuid().ToString('N')).txt"
[IO.File]::WriteAllText($marker, 'local edit')
try {
    Assert-Rejection { & $build -Publish -Offline -ReleaseCandidate } 'clean checkout'
} finally { [IO.File]::Move($marker, "$evidence/dirty.txt") }
$manifest = $json | ConvertFrom-Json
$manifest.ReleaseCandidate = $true
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath
Assert-Rejection { & $verify -PackagePath $copy } 'release candidate'
[IO.File]::WriteAllText($manifestPath, $json)
if ([IO.File]::ReadAllText($latest) -cne $before) { throw 'Failed publication replaced the selection.' }

$stage = "$store/staging/$([guid]::NewGuid().ToString('N'))"
[IO.Directory]::Move($copy, $stage)
Assert-Rejection { & $verify -PackagePath $stage } 'staging'
if ((& $verify).PackagePath -ne $package.PackagePath) { throw 'Interrupted publication selected.' }

# Force a verification failure after a successful copy.
$import = $env:CustomAfterMicrosoftCommonTargets
try {
    $env:CustomAfterMicrosoftCommonTargets = "$evidence/failure.targets"
    Set-Content -LiteralPath $env:CustomAfterMicrosoftCommonTargets -Value '<Project>
        <Target Name="ChangeNotice" AfterTargets="Publish">
            <WriteLinesToFile File="$(PublishDir)LICENSE" Lines="unexpected" Overwrite="true" />
        </Target>
    </Project>'
    Assert-Rejection { & $build -Publish -Offline | Tee-Object "$evidence/rejected.log" } 'notice'
} finally {
    $env:CustomAfterMicrosoftCommonTargets = $import
}
if ([IO.File]::ReadAllText($latest) -cne $before -or (& $verify).PackagePath -ne $package.PackagePath) {
    throw 'Failed verification replaced the previous success.'
}

$lock = [IO.File]::Open($latest, 'Open', 'Read', 'Read')
try {
    Assert-Rejection { & $build -Publish -Offline | Tee-Object "$evidence/promotion.log" } 'latest.json'
} finally { $lock.Dispose() }
if ([IO.File]::ReadAllText($latest) -cne $before -or (& $verify).PackagePath -ne $package.PackagePath) {
    throw 'Failed promotion replaced the previous success.'
}
'Passed publication checks.'
