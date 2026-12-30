# Readers share the old file through an atomic replacement. Never infer order from timestamps.
$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot 'bin/publications/latest.json'
try {
    $stream = [IO.File]::Open($path, 'Open', 'Read', 'Read,Delete')
    try { $json = [Text.Json.JsonDocument]::Parse($stream) }
    finally { $stream.Dispose() }
    try {
        $names = @($json.RootElement.EnumerateObject() | ForEach-Object { $_.Name })
        if ($names.Count -ne 3 -or $names -cnotcontains 'Current' -or
            $names -cnotcontains 'Previous' -or $names -cnotcontains 'History') { throw 'Unexpected selection fields.' }
        foreach ($raw in $json.RootElement.GetProperty('History').EnumerateArray()) {
            $fields = @($raw.EnumerateObject() | ForEach-Object { $_.Name })
            if ($fields.Count -ne 2 -or $fields -cnotcontains 'Id' -or $fields -cnotcontains 'Hash') {
                throw 'Unexpected history fields.'
            }
        }
        $state = $json.RootElement.GetRawText() | ConvertFrom-Json -AsHashtable
    } finally { $json.Dispose() }
    if ($state.History -isnot [array] -or !$state.History.Count) { throw 'No publication history.' }
    $seen = @{}
    foreach ($entry in $state.History) {
        if ($entry -isnot [Collections.IDictionary] -or $entry.Id -isnot [string] -or
            $entry.Id -cnotmatch '\A[a-f0-9]{32}\z' -or $entry.Hash -isnot [string] -or
            $entry.Hash -cnotmatch '\A[A-F0-9]{64}\z') { throw 'Invalid receipt.' }
        $seen.Add($entry.Id, $true)
    }
    if ($state.Current -isnot [string] -or $state.Current -cne $state.History[0].Id -or
        ($state.History.Count -eq 1 -and $null -ne $state.Previous) -or
        ($state.History.Count -gt 1 -and ($state.Previous -isnot [string] -or
            $state.Previous -cne $state.History[1].Id))) { throw 'Ambiguous selection.' }
    $state
} catch { throw "Invalid publication selection. Run ./build.ps1 -Publish or supply -PackagePath. $_" }
