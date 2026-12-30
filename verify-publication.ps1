<#
.SYNOPSIS
Check a self-contained publication offline without running it. Defaults to the latest selection.
#>
[CmdletBinding()]
param(
    [ValidateNotNullOrWhiteSpace()][string]$PackagePath,
    [ValidateSet('Stock','Queue','WindowClock','WindowStop')][string]$ExpectedEngine,
    [string]$NoticeHostSha256
)
$ErrorActionPreference = 'Stop'
$defaultSelection = -not $PSBoundParameters.ContainsKey('PackagePath')
if ($defaultSelection) {
    $store = Join-Path $PSScriptRoot 'bin/publications'
    if (-not [IO.File]::Exists("$store/latest.json")) { throw 'Run ./build.ps1 -Publish first.' }
    $id = (Get-Content -LiteralPath "$store/latest.json" -Raw | ConvertFrom-Json).Current
    if ($id -isnot [string] -or $id -cnotmatch '\A[a-f0-9]{32}\z') { throw 'Invalid publication selection.' }
    $PackagePath = Join-Path $store $id
}
$directory = Get-Item -LiteralPath $PackagePath
if ($directory.Parent.Name -eq 'staging') { throw 'Cannot select a publication in staging.' }
& "$PSScriptRoot/publication-payload.ps1" -PackagePath $directory.FullName -ExpectedEngine $ExpectedEngine `
    -NoticeHostSha256 $NoticeHostSha256 -DefaultSelection:$defaultSelection
