<#
.SYNOPSIS
Check a self-contained publication offline without running it. Defaults to the latest selection.
.PARAMETER AcquireLease
Hold all verified files against replacement through use. Dispose the returned Lease in finally.
#>
[CmdletBinding()]
param(
    [ValidateNotNullOrWhiteSpace()][string]$PackagePath,
    [ValidateSet('Stock','Queue','WindowClock','WindowStop')][string]$ExpectedEngine,
    [switch]$AcquireLease,
    [string]$NoticeHostSha256
)
$ErrorActionPreference = 'Stop'
$defaultSelection = -not $PSBoundParameters.ContainsKey('PackagePath')
if ($defaultSelection) {
    $store = Join-Path $PSScriptRoot 'bin/publications'
    if (-not [IO.File]::Exists("$store/latest.json")) { throw 'Run ./build.ps1 -Publish first.' }
    $state = & "$PSScriptRoot/publication-selection.ps1"
    $id = $state.Current
    $PackagePath = Join-Path $store $id
    if (![IO.File]::Exists("$PackagePath/publication.json") -or ![IO.File]::Exists("$PackagePath.inventory.json")) {
        throw 'Incomplete selection. Run ./build.ps1 -Publish or supply an explicit -PackagePath.'
    }
}
$directory = Get-Item -LiteralPath $PackagePath
if ($directory.Parent.Name -eq 'staging') { throw 'Cannot select a publication in staging.' }
if (Test-Path -LiteralPath "$($directory.Parent.FullName)/latest.json.$($directory.Name).tmp") {
    throw 'Incomplete promotion. Preserve the package and run ./build.ps1 -Publish again.'
}
if (-not ('HeldPublication' -as [type])) { Add-Type -Path "$PSScriptRoot/HeldPublication.cs" }
$lease = [HeldPublication]::new($directory.FullName, $false)
try {
    $result = & "$PSScriptRoot/publication-payload.ps1" -PackagePath $directory.FullName -ExpectedEngine $ExpectedEngine `
        -NoticeHostSha256 $NoticeHostSha256 -DefaultSelection:$defaultSelection
    if ($defaultSelection) {
        $receipt = [IO.File]::ReadAllBytes("$store/$id.inventory.json")
        if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($receipt)) -cne $state.History[0].Hash -or
            ($lease.Inventory | ConvertTo-Json -Compress) -cne [Text.Encoding]::UTF8.GetString($receipt)) {
            throw 'Invalid publication receipt. Run ./build.ps1 -Publish.'
        }
        $revision = git -C $PSScriptRoot rev-parse HEAD
        if ($LASTEXITCODE -or $result.Build.Revision -cne $revision -or
            $result.SourceDigest -isnot [string] -or $result.SourceDigest -cne (& "$PSScriptRoot/publication-inputs.ps1")) {
            throw 'Stale publication. Run ./build.ps1 -Publish or supply an explicit -PackagePath.'
        }
    }
    if ($AcquireLease) {
        $result | Add-Member -NotePropertyName Lease -NotePropertyValue $lease
        $lease = $null
    }
    $result
} finally {
    if ($lease) { $lease.Dispose() }
}
