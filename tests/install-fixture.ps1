# The parent owns admission, receipts and the fresh generation. No path supplied by a saved inventory.
[CmdletBinding()]
param(
    [ValidatePattern('^[a-f0-9]{32}$')][string]$Generation,
    [ValidateSet('install','install-recovery','uninstall','publication')][string]$Test,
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
    $held = [HeldPublication]::new($fixtureRoot, $true)
    try {
        if ((Get-FixtureDigest $held) -cne $Expected) { throw 'Fixture changed since verification.' }
        $held.RetireFixture($PWD.Path, $Generation)
    } finally { $held.Dispose() }
    return
}
$optionsMap = ConvertFrom-Json -AsHashtable -InputObject $Options
$fixtureResult = @{ Build = 'unverified'; Passed = $false }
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
        $fixtureResult | ConvertTo-Json | Out-File -LiteralPath $Result -NoClobber
    } finally { $held.Dispose() }
}
