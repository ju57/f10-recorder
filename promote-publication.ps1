# Caller holds the worktree build lock. Only IDs committed in latest.json
# have a known publication outcome. Never sweep orphan packages or staging.
param(
    [Parameter(Mandatory)][string]$Id,
    [Parameter(Mandatory)][IO.FileStream]$BuildLock,
    [Parameter(Mandatory)][string]$ExpectedEngine
)
if (!$BuildLock.CanWrite -or $BuildLock.Name -ne (Join-Path $PSScriptRoot '.tools/build.lock')) {
    throw 'Promotion requires the current build lock.'
}
$ErrorActionPreference = 'Stop'
if ($Id -cnotmatch '\A[a-f0-9]{32}\z') { throw 'Invalid publication ID.' }
$store = Join-Path $PSScriptRoot 'bin/publications'
$selection = "$store/latest.json"
$stage = "$store/staging/$Id"
$history = @()
if (Test-Path -LiteralPath $selection) {
    try { $history = (& "$PSScriptRoot/publication-selection.ps1").History }
    catch {
        Write-Warning "Preserving unrecognized publication history without rotation. $_"
        [IO.File]::Copy($selection, "$selection.$Id.unrecognized")
    }
}
if (-not ('HeldPublication' -as [type])) { Add-Type -Path "$PSScriptRoot/HeldPublication.cs" }
$receipt = "$store/$Id.inventory.json"
$held = [HeldPublication]::new($stage, $false)
try {
    $staged = & "$PSScriptRoot/publication-payload.ps1" -PackagePath $stage -ExpectedEngine $ExpectedEngine -DefaultSelection
    if ($staged.SourceDigest -cne (& "$PSScriptRoot/publication-inputs.ps1")) { throw 'Publication inputs changed. Run ./build.ps1 -Publish again.' }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($held.Inventory | ConvertTo-Json -Compress))
    $output = [IO.File]::Open($receipt, 'CreateNew', 'Write', 'None')
    try { $output.Write($bytes) } finally { $output.Dispose() }
} finally { $held.Dispose() }
$new = @{Id = $Id; Hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))}
$history = @($new) + @($history | Where-Object { Test-Path -LiteralPath "$store/$($_.Id)" })
$pending = "$selection.$Id.tmp"
@{ Current = $Id; Previous = $history[1].Id; History = $history } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $pending
[IO.Directory]::Move($stage, "$store/$Id")
try {
    # Directory moves require releasing the staging handles. Reacquire every
    # file and match the original inventory before committing the selection.
    $destination = [HeldPublication]::new("$store/$Id", $false)
    try {
        if (($destination.Inventory | ConvertTo-Json -Compress) -cne [Text.Encoding]::UTF8.GetString($bytes) -or
            (Get-FileHash -LiteralPath $receipt).Hash -cne $new.Hash) {
            throw 'Publication changed during promotion.'
        }
        [IO.File]::Move($pending, $selection, $true)
    } finally { $destination.Dispose() }
}
catch { throw "Cannot replace $selection. Preserve $pending and $store/$Id for inspection. $_" }

foreach ($entry in $history | Select-Object -Skip 2) {
    $path = "$store/$($entry.Id)"
    $journal = "$path.retirement.log"
    try {
        if (Test-Path -LiteralPath $journal) { throw 'Prior retirement incomplete.' }
        if (Test-Path -LiteralPath "$path.retain","$path.reference" | Where-Object { $_ }) {
            throw 'Retention marker or reference.'
        }
        $receipt = "$path.inventory.json"
        if ((Get-FileHash -LiteralPath $receipt).Hash -cne $entry.Hash) { throw 'Changed inventory.' }
        $held = [HeldPublication]::new($path, $true)
        try {
            $actual = $held.Inventory | ConvertTo-Json -Compress
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($actual))) -cne $entry.Hash) {
                throw 'Changed package.'
            }
            foreach ($folder in Get-ChildItem -LiteralPath $path -Recurse -Directory -Force) {
                if (Get-Item -LiteralPath $folder.FullName -Stream *) { throw 'Directory streams.' }
            }
            if (Get-Item -LiteralPath $path -Stream *) { throw 'Directory streams.' }
            if (Test-Path -LiteralPath "$path.retain","$path.reference","$selection.$($entry.Id).tmp" | Where-Object { $_ }) {
                throw 'Retention marker, reference or pending promotion.'
            }
            $held.Retire($journal)
        } finally { $held.Dispose() }
    } catch {
        if (Test-Path -LiteralPath $journal) {
            Write-Warning "Retirement may be partial for $path. Preserve remaining files and inspect $journal. $_"
        } else { Write-Warning "Retaining $path. $_" }
    }
}
