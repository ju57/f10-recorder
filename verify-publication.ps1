<#
.SYNOPSIS
Check a self-contained publication offline without running it. Defaults to the latest selection.
.PARAMETER AcquireLease
Keep the ordinary publication protected through use. Dispose the returned Lease in finally.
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
}
$directory = Get-Item -LiteralPath $PackagePath
if ($directory.Parent.Name -eq 'staging') { throw 'Cannot select a publication in staging.' }
if (Test-Path -LiteralPath "$($directory.Parent.FullName)/latest.json.$($directory.Name).tmp") {
    throw 'Incomplete promotion. Preserve the package and run ./build.ps1 -Publish again.'
}
$lease = [IO.File]::Open("$($directory.FullName)/publication.json", 'Open', 'Read', 'Read')
try {
    $result = & "$PSScriptRoot/publication-payload.ps1" -PackagePath $directory.FullName -ExpectedEngine $ExpectedEngine `
        -NoticeHostSha256 $NoticeHostSha256 -DefaultSelection:$defaultSelection
    if ($defaultSelection) {
        $receipt = "$store/$id.inventory.json"
        if ((Get-FileHash -LiteralPath $receipt).Hash -cne $state.History[0].Hash -or
            ((Get-Content -Raw -LiteralPath $receipt | ConvertFrom-Json -AsHashtable)['publication.json'] -split ' ')[-1] -cne
                (Get-FileHash -LiteralPath $lease.Name).Hash) {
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
