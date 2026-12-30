$ErrorActionPreference = 'Stop'
$policy = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'global.json') | ConvertFrom-Json).sdk
if ($policy.rollForward -ne 'latestPatch' -or $policy.allowPrerelease -ne $false -or $policy.version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'Unsupported SDK policy in global.json.'
}
$cache = $env:F10_SDK_CACHE
if (-not $cache) {
    $base = [Environment]::GetFolderPath('LocalApplicationData', 'DoNotVerify')
    if (-not $base) { $base = Join-Path $HOME '.local/share' }
    $cache = Join-Path $base 'F10Recorder/sdk'
}
if (-not [IO.Path]::IsPathFullyQualified($cache)) { throw 'F10_SDK_CACHE must be an absolute directory.' }
$checksums = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'sdk-checksums.json') -Raw | ConvertFrom-Json -AsHashtable
[pscustomobject]@{
    Version = $policy.version
    Directory = Join-Path $cache $policy.version
    Sha512 = $checksums["$($policy.version)-win-x64"]
}
