<#
.SYNOPSIS
Report F10 development storage or retire one verified category on Windows.
.PARAMETER Report
Show logical file bytes and eligible paths without changes. This is the default.
.PARAMETER Build
Retire the idle Desktop build in this checkout only.
.PARAMETER Publish
Retire eligible older ordinary packages beyond the selected pair.
.PARAMETER Dependencies
Retire the private NuGet HTTP download cache. Shared SDKs and packages are retained.
.EXAMPLE
./clean.ps1 -Report | ConvertTo-Json -Depth 4
.EXAMPLE
./clean.ps1 -Build -WhatIf
.EXAMPLE
./clean.ps1 -Publish -Confirm
#>
[CmdletBinding(SupportsShouldProcess, DefaultParameterSetName='Report')]
param(
    [Parameter(ParameterSetName='Report')][switch]$Report,
    [Parameter(ParameterSetName='Publish',Mandatory)][switch]$Publish,
    [Parameter(ParameterSetName='Build',Mandatory)][switch]$Build,
    [Parameter(ParameterSetName='Dependencies',Mandatory)][switch]$Dependencies
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Development cleanup requires Windows file identities.' }
if ($PSCmdlet.ParameterSetName -ne 'Report' -and !($Build -or $Publish -or $Dependencies)) {
    throw 'Select exactly one cleanup scope.'
}
if (!('HeldPublication' -as [type])) { Add-Type -Path "$PSScriptRoot/HeldPublication.cs" }
. "$PSScriptRoot/build-output.ps1"
$seen = [Collections.Generic.HashSet[string]]::new()
$excluded = [Collections.Generic.List[string]]::new()
function Measure-Storage([string]$Path, [string]$Reason) {
    [pscustomobject]@{
        Path = [IO.Path]::GetFullPath($Path)
        Bytes = [HeldPublication]::Measure($Path, $seen, $excluded)
        Reason = $Reason
    }
}
$shared = 'Shared dependency. Other worktrees may need this cache.'
$store = Join-Path $PSScriptRoot 'bin/publications'
$summary = [ordered]@{
    Build = Measure-Storage "$PSScriptRoot/bin/avalonia" 'Only successful inventoried Desktop output.'
    Publish = Measure-Storage $store 'Retain latest pair, candidates, staging, unknown packages and audit records.'
    Dependencies = Measure-Storage "$PSScriptRoot/.tools/nuget-http" 'Only successful inventoried HTTP downloads.'
    LocalSdk = Measure-Storage "$PSScriptRoot/.tools/dotnet" 'Worktree SDK. May be required offline.'
    SharedSdk = Measure-Storage (Split-Path (& "$PSScriptRoot/sdk-policy.ps1").Directory) $shared
    SharedPackages = Measure-Storage (& "$PSScriptRoot/nuget-cache.ps1") $shared
    Exclusions = $excluded
    ReclaimableBytes = 0L
    RemovedBytes = 0L
    AuditBytes = 0L
    Failures = [Collections.Generic.List[string]]::new()
    Eligible = [Collections.Generic.List[string]]::new()
}
function Assert-DirectStoragePath([string]$Path) {
    $item = [IO.FileInfo]::new($Path)
    while ($item) {
        if ($item.Attributes -ne -1 -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Redirected $Path"
        }
        $item = if ($item -is [IO.FileInfo]) { $item.Directory } else { $item.Parent }
    }
}
function Open-StorageRecord([string]$Path) {
    Assert-DirectStoragePath $Path
    [IO.File]::OpenRead($Path)
}
function Test-StorageTarget([string]$Path, [string]$Hash, [string]$Generation) {
    $target = [IO.Path]::GetFullPath($Path) + '\'
    foreach ($sharedRoot in $summary.SharedSdk.Path,$summary.SharedPackages.Path) {
        Assert-DirectStoragePath $sharedRoot
        $prefix = $sharedRoot.TrimEnd('\') + '\'
        if ($target.StartsWith($prefix, 'OrdinalIgnoreCase') -or $prefix.StartsWith($target, 'OrdinalIgnoreCase')) {
            throw 'Overlapping shared cache.'
        }
    }
    $prefix = if ($Generation) { "$Path.$Generation" } else { $Path }
    $receipt = "$prefix.inventory.json"
    $held = [HeldPublication]::new($Path, $true)
    $record = $null
    try {
        $record = Open-StorageRecord $receipt
        if ($Path -eq $summary.Build.Path -and !$held.Inventory.ContainsKey('F10Recorder.Desktop.dll')) {
            throw 'Incomplete Desktop build.'
        }
        $inventory = $held.Inventory | ConvertTo-Json -Compress
        $digest = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($inventory))
        if ([Convert]::ToHexString($digest) -cne $Hash -or (Get-FileHash -InputStream $record).Hash -cne $Hash) {
            throw 'Changed package or inventory.'
        }
        $markers = "$Path.reference","$Path.retain","$prefix.retirement.log","$Path.pending"
        if (!$Generation) {
            if (!$held.Inventory.ContainsKey('publication.json')) { throw 'Missing publication manifest.' }
            $markers += "$store/latest.json.$([IO.Path]::GetFileName($Path)).tmp"
        }
        function Assert-Released {
            $held.CheckMembership()
            foreach ($folder in Get-ChildItem -LiteralPath $Path -Recurse -Directory -Force) {
                if (Get-Item -LiteralPath $folder.FullName -Stream *) { throw 'Directory streams.' }
            }
            if (Get-Item -LiteralPath $Path -Stream *) { throw 'Directory streams.' }
            foreach ($marker in $markers) {
                if (Test-Path -LiteralPath $marker) { throw "Retention or incomplete operation at $marker" }
            }
        }
        Assert-Released
        $bytes = 0L
        foreach ($item in $held.Inventory.GetEnumerator()) {
            if (!$item.Value.Contains(' ')) { continue }
            if ($Generation) {
                $allowed = if ($Path -eq $summary.Build.Path) {
                    '\A(?:LICENSE|THIRD_PARTY_NOTICES|F10Recorder\.Desktop\.exe|F10Recorder\.\w+\.(?:deps\.json|runtimeconfig\.json|storage\.sha256)|.+\.(?:dll|pdb|so|dylib))\z'
                } else {
                    '\A[a-f0-9]{40}\$[^/]+/[^/]+\.dat\z'
                }
                if ($item.Key -cnotmatch $allowed) { throw "Unexpected output $($item.Key)" }
            }
            $bytes += [long]($item.Value.Split(' ')[1])
        }
        $summary.ReclaimableBytes += $bytes
        $summary.Eligible.Add($Path)
        if ($PSCmdlet.ParameterSetName -ne 'Report' -and $PSCmdlet.ShouldProcess($Path, "Retire $bytes bytes")) {
            Assert-Released
            if ($VerbosePreference -eq 'Continue') {
                $held.Removed = { param($removedPath) Write-Verbose "Removed $removedPath" }
            }
            try {
                if ($Generation) { $held.RetireLocal($PSScriptRoot, $Generation) }
                else { $held.Retire("$Path.retirement.log") }
            } catch {
                $summary.RemovedBytes = $null
                $summary.Failures.Add("Retirement may be partial. Inspect $prefix.retirement.log. $_")
                throw
            }
            if (!$summary.Failures.Count) { $summary.RemovedBytes += $bytes }
        }
    } finally {
        if ($record) { $record.Dispose() }
        $held.Dispose()
    }
}
foreach ($dir in 'bin','.tools') {
    $parent = Join-Path $PSScriptRoot $dir
    try {
        Assert-DirectStoragePath $parent
        if (![IO.Directory]::Exists($parent)) { continue }
        foreach ($file in Get-ChildItem -LiteralPath $parent -File -Force) {
            if ($file.Name -cmatch '^(avalonia|nuget-http)\.(?:[a-f0-9]{32}\.)?(owner|retirement\.log|inventory\.json)$') {
                $summary.AuditBytes += [HeldPublication]::Measure($file.FullName, $seen, $excluded)
            }
        }
    } catch { $excluded.Add("Cannot measure records under $parent. $_") }
}
$lock = Join-Path $PSScriptRoot '.tools/build.lock'
if (Test-Path -LiteralPath $lock) {
    $lease = $selectionPin = $null
    try {
        Assert-DirectStoragePath $lock
        $lease = [IO.File]::Open($lock, 'Open', 'ReadWrite', 'None')
        foreach ($scope in 'Build','Dependencies') {
            if ($PSCmdlet.ParameterSetName -notin 'Report',$scope) { continue }
            $path = $summary[$scope].Path
            if (Test-Path -LiteralPath $path) {
                $owner = $null
                try {
                    if ($scope -eq 'Build') {
                        . "$PSScriptRoot/development-instance.ps1"
                        Assert-DesktopOutputIdle (Join-Path $path 'F10Recorder.Desktop.exe')
                    }
                    $owner = Open-StorageRecord "$path.owner"
                    $line = [IO.StreamReader]::new($owner).ReadToEnd()
                    $receipt = Read-OutputOwner $line
                    Test-StorageTarget $path $receipt.Hash $receipt.Generation
                } catch { $excluded.Add("Retaining remaining files at $path. $_") }
                finally { if ($owner) { $owner.Dispose() } }
            }
        }
        if (!$Build -and !$Dependencies -and (Test-Path -LiteralPath "$store/latest.json")) {
            $selectionPin = Open-StorageRecord "$store/latest.json"
            $selection = & "$PSScriptRoot/publication-selection.ps1"
            foreach ($entry in $selection.History | Select-Object -Skip 2) {
                $path = "$store/$($entry.Id)"
                if (!(Test-Path -LiteralPath $path)) { continue }
                try { Test-StorageTarget $path $entry.Hash }
                catch { $excluded.Add("Retaining remaining files at $path. $_") }
                if ($summary.Failures.Count) { break }
            }
        }
    } catch { $excluded.Add("Cannot verify idle build or selection. $_") }
    finally {
        if ($selectionPin) { $selectionPin.Dispose() }
        if ($lease) { $lease.Dispose() }
    }
} else { $excluded.Add('No build lock. No verified outputs.') }
[pscustomobject]$summary
if ($summary.Failures.Count) { throw ($summary.Failures -join [Environment]::NewLine) }
