# Called only while build.ps1 owns build.lock. A pre-existing tree must still
# match its last successful inventory. Never adopt old or failed output.
function Read-OutputOwner([string]$Line) {
    if ($Line -cnotmatch '\A([a-f0-9]{32}) ([A-F0-9]{64})(?: ([A-F0-9]{64}))?\z') { throw 'Invalid owner.' }
    [pscustomobject]@{ Generation = $Matches[1]; Hash = $Matches[2]; BuildId = $Matches[3] }
}

function Get-OutputRecordPath([string]$Path) {
    if ($Path -match '[\\/]F10Recorder\.(Desktop|Core|Windows)[\\/]obj$') {
        return Join-Path $PSScriptRoot ".tools/obj-$($Matches[1])"
    }
    return $Path
}

function Start-OutputInventory([string]$Path) {
    if (!$IsWindows) { return }
    try {
        if (!('HeldPublication' -as [type])) { Add-Type -Path "$PSScriptRoot/HeldPublication.cs" }
        $location = Get-OutputRecordPath $Path
        $line = $null
        if (Test-Path -LiteralPath "$location.owner") {
            $line = [IO.File]::ReadAllText("$location.owner")
            $receipt = Read-OutputOwner $line
            $previous = "$location.$($receipt.Generation)"
            $hash = $receipt.Hash
            if ((Get-FileHash -LiteralPath "$previous.inventory.json").Hash -cne $hash) { throw 'Inventory changed.' }
            if (Test-Path -LiteralPath $Path) {
                if (Test-Path -LiteralPath "$previous.retirement.log") { throw 'Prior retirement incomplete.' }
                $held = [HeldPublication]::new($Path, $false)
                try {
                    $bytes = [Text.Encoding]::UTF8.GetBytes(($held.Inventory | ConvertTo-Json -Compress))
                    if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -cne $hash) {
                        throw 'Unrecognized contents.'
                    }
                } finally { $held.Dispose() }
            } elseif (!(Select-String -LiteralPath "$previous.retirement.log" -Pattern '^Complete' -Quiet)) {
                throw 'No completed retirement.'
            }
            # The admitted writer archives this exact generation before launch.
        } elseif (Test-Path -LiteralPath $Path) { throw 'No prior ownership receipt.' }
        [pscustomobject]@{ Path=$Path; Location=$location; Owner=$line }
    } catch { Write-Warning "Cleanup unavailable for $Path. $_" }
}

function Complete-OutputInventory([string]$Path, [string]$BuildId) {
    if (!$Path -or !(Test-Path -LiteralPath $Path)) { return }
    try {
        $held = [HeldPublication]::new($Path, $false)
        try {
            $id = [guid]::NewGuid().ToString('N')
            $bytes = [Text.Encoding]::UTF8.GetBytes(($held.Inventory | ConvertTo-Json -Compress))
            $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
            $location = Get-OutputRecordPath $Path
            $stream = [IO.File]::Open("$location.$id.inventory.json", 'CreateNew', 'Write', 'None')
            try { $stream.Write($bytes); $stream.Flush($true) } finally { $stream.Dispose() }
            $stream = [IO.File]::Open("$location.owner", 'CreateNew', 'Write', 'None')
            try { $stream.Write([Text.Encoding]::ASCII.GetBytes("$id $hash $BuildId")) } finally { $stream.Dispose() }
        } finally { $held.Dispose() }
    } catch { Write-Warning "Cleanup unavailable for $Path. $_" }
}
