<#
.SYNOPSIS
Report F10 development storage or retire one verified category on Windows.
.PARAMETER Report
Show logical file bytes and eligible paths without changes. This is the default.
.PARAMETER Build
Retire the idle Desktop build in this checkout only.
.PARAMETER Publish
Retire eligible older ordinary packages beyond the selected pair.
.PARAMETER PublicationId
With -Publish, reassess only this ordinary publication after its final reader releases it.
.PARAMETER Dependencies
Retire the private NuGet HTTP download cache. Shared SDKs and packages are retained.
.PARAMETER CloseBuild
After owner release, retire verified ordinary build products with durable evidence.
.PARAMETER HoldBuild
Protect local build outputs until the named consumer releases this purpose.
.PARAMETER ReleaseBuild
Release one consumer purpose. Reassess pending closeout on the last release.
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
    [Parameter(ParameterSetName='Publish')][ValidatePattern('\A[a-f0-9]{32}\z')][string]$PublicationId,
    [Parameter(ParameterSetName='Build',Mandatory)][switch]$Build,
    [Parameter(ParameterSetName='Dependencies',Mandatory)][switch]$Dependencies,
    [Parameter(ParameterSetName='Close',Mandatory)][switch]$CloseBuild,
    [Parameter(ParameterSetName='Close',Mandatory)][ValidateRange(1,2147483647)][int]$Issue,
    [Parameter(ParameterSetName='Close',Mandatory)][string]$EvidenceStore,
    [Parameter(ParameterSetName='Hold',Mandatory)][switch]$HoldBuild,
    [Parameter(ParameterSetName='Release',Mandatory)][switch]$ReleaseBuild,
    [Parameter(ParameterSetName='Hold',Mandatory)]
    [Parameter(ParameterSetName='Release',Mandatory)][string]$Consumer,
    [Parameter(ParameterSetName='Hold',Mandatory)]
    [Parameter(ParameterSetName='Release',Mandatory)][ValidatePattern('^[a-zA-Z0-9._-]{1,80}$')][string]$Purpose
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Development cleanup requires Windows file identities.' }
if ($PSCmdlet.ParameterSetName -ne 'Report' -and !($Build -or $Publish -or $Dependencies -or $HoldBuild -or $ReleaseBuild -or $CloseBuild)) {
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
    Consumers = @()
    Evidence = [Collections.Generic.List[string]]::new()
    ClosePending = $false
}
$pending = Join-Path $PSScriptRoot '.tools/build-close.pending'
$transfer = "$pending.journal"
$intermediates = foreach ($name in 'Desktop','Core','Windows') {
    $scope = "Intermediate$name"
    $summary[$scope] = Measure-Storage "$PSScriptRoot/projects/F10Recorder.$name/obj" 'Successful inventoried project intermediates.'
    $scope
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
function Read-BuildConsumers {
    foreach ($file in Get-ChildItem -LiteralPath "$PSScriptRoot/.tools" -Filter 'build-consumer-*.json' -Force) {
        Assert-DirectStoragePath $file.FullName
        $reference = Get-Content -Raw -LiteralPath $file.FullName | ConvertFrom-Json
        if (!$reference.Consumer -or !$reference.Purpose) { throw "Unverified consumer $file." }
        [pscustomobject]@{ Consumer=$reference.Consumer; Purpose=$reference.Purpose; Path=$file.FullName }
    }
}
function Update-BuildConsumers {
    if (![IO.Path]::IsPathFullyQualified($Consumer)) { throw 'Use an absolute checkout path.' }
    $checkout = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Consumer))
    $match = @($summary.Consumers | Where-Object { $_.Consumer -eq $checkout -and $_.Purpose -ceq $Purpose })
    if ($HoldBuild) {
        Assert-DirectStoragePath $checkout
        $top = git -C $checkout rev-parse --show-toplevel
        if ($LASTEXITCODE -or [IO.Path]::GetFullPath($top) -ne $checkout -or $match.Count) {
            throw 'Expected a checkout and a new consumer purpose.'
        }
        if ($PSCmdlet.ShouldProcess($checkout, "Hold build for $Purpose")) {
            $path = "$PSScriptRoot/.tools/build-consumer-$([guid]::NewGuid().ToString('N')).json"
            $record = @{ Consumer=$checkout; Purpose=$Purpose } | ConvertTo-Json -Compress
            $stream = [IO.File]::Open($path, 'CreateNew', 'Write', 'None')
            try { $stream.Write([Text.Encoding]::UTF8.GetBytes($record)); $stream.Flush($true) }
            finally { $stream.Dispose() }
        }
    } else {
        if ($match.Count -ne 1) { throw 'No unique matching build consumer.' }
        if ($PSCmdlet.ShouldProcess($checkout, "Release build for $Purpose")) {
            [IO.File]::Move($match[0].Path, "$($match[0].Path).released")
        }
    }
    $summary.Consumers = @(Read-BuildConsumers)
}
function Save-BuildEvidence([string]$Path, [string]$Text, [string]$Outcome, [string]$BuildId,
                            [string]$Execution = "build-$([guid]::NewGuid().ToString('N'))") {
    if ($Execution -cnotmatch '\Abuild-[a-f0-9]{32}\z') { throw 'Invalid build evidence identity.' }
    $source = Join-Path $PSScriptRoot ".tools/$execution"
    Assert-DirectStoragePath $source
    [void][IO.Directory]::CreateDirectory($source)
    $manifest = Join-Path $source 'manifest.json'
    Assert-DirectStoragePath $manifest
    $content = [ordered]@{ Output=$Path; Record=$Text } | ConvertTo-Json -Compress
    if ([IO.File]::Exists($manifest)) {
        if ([IO.File]::ReadAllText($manifest) -cne $content) { throw 'Pending journal content changed.' }
    } else {
        $stream = [IO.File]::Open($manifest, 'CreateNew', 'Write', 'None')
        try { $stream.Write([Text.Encoding]::UTF8.GetBytes($content)); $stream.Flush($true) }
        finally { $stream.Dispose() }
    }
    $reference = @('--store',$EvidenceStore,'--issue',$Issue,'--execution',$execution,'--source',$source)
    if (Test-Path -LiteralPath "$EvidenceStore/$Issue/$execution") {
        $result = & python -B "$PSScriptRoot/tests/artifact_evidence.py" verify @reference
    } else {
        $result = & python -B "$PSScriptRoot/tests/artifact_evidence.py" capture @reference --record $manifest --build $BuildId --outcome $Outcome
    }
    if ($LASTEXITCODE) { throw "Unverified evidence at $source." }
    $archive = $result | ConvertFrom-Json
    if (!$archive.verified -or ($Outcome -eq 'passed' -and !$archive.retirementReady)) {
        throw "Evidence incomplete at $source."
    }
    if ($archive.warnings) { Write-Warning "Review archived evidence limits at $($archive.path)." }
    $summary.Evidence.Add($archive.path)
}
function Update-RetirementStatus([string]$Action) {
    Push-Location $PSScriptRoot
    try {
        & python -B "$PSScriptRoot/tests/artifact_reservations.py" $Action
        if ($LASTEXITCODE) { throw "Cannot update retirement status for $pending." }
    } finally { Pop-Location }
}
function Publish-RetirementJournal {
    Assert-DirectStoragePath $transfer
    $job = Get-Content -Raw -LiteralPath $transfer | ConvertFrom-Json
    if ($job.Output -notin $scopes.ForEach({ $summary[$_].Path }) -or
        $job.Generation -cnotmatch '^[a-f0-9]{32}$' -or $job.BuildId -cnotmatch '^[A-F0-9]{64}$') {
        throw 'Invalid pending retirement evidence.'
    }
    $log = "$(Get-OutputRecordPath $job.Output).$($job.Generation).retirement.log"
    $stream = Open-StorageRecord $log
    try {
        $text = [IO.StreamReader]::new($stream).ReadToEnd()
        $complete = $text -cmatch '(?m)^Complete\. Free \d+\s*\z' -and !(Test-Path -LiteralPath $job.Output)
        $outcome = if ($complete) { 'passed' } else { 'partial' }
        Save-BuildEvidence $job.Output $text $outcome $job.BuildId $job.Execution
        if (!$complete) { throw "Reconcile partial retirement at $log." }
        [IO.File]::Move($transfer, "$PSScriptRoot/.tools/build-$([guid]::NewGuid().ToString('N')).json")
    } finally { $stream.Dispose() }
}
function Test-StorageTarget([string]$Path, [string]$Hash, [string]$Generation, [string]$BuildId) {
    $target = [IO.Path]::GetFullPath($Path) + '\'
    foreach ($sharedRoot in $summary.SharedSdk.Path,$summary.SharedPackages.Path) {
        Assert-DirectStoragePath $sharedRoot
        $prefix = $sharedRoot.TrimEnd('\') + '\'
        if ($target.StartsWith($prefix, 'OrdinalIgnoreCase') -or $prefix.StartsWith($target, 'OrdinalIgnoreCase')) {
            throw 'Overlapping shared cache.'
        }
    }
    $prefix = if ($Generation) { "$(Get-OutputRecordPath $Path).$Generation" } else { $Path }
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
            if ($Generation -and (Read-BuildConsumers)) { throw 'Active build consumer.' }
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
                } elseif ($Path -ne $summary.Dependencies.Path) {
                    '\A(?:project\.(?:assets\.json|nuget\.cache)|F10Recorder\.\w+\.csproj\.nuget\.(?:dgspec\.json|g\.props|g\.targets)|(?:Debug|Release)/net10\.0(?:-windows)?/(?:win-x64/)?(?:(?:ref|refint|en)/)?(?:F10Recorder\.\w+[.\w-]*\.(?:dll|pdb|cs|resources|cache|editorconfig|sha256|FileListAbsolute\.txt)|ReplayStorageGenerator\.dll|F10Recor\.\w+\.Up2Date|apphost\.exe|build\.inputs|Avalonia/(?:references|resources|Resources.Inputs.cache)|\.NETCoreApp,Version=v10\.0\.AssemblyAttributes\.cs))\z'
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
            if ($closing) {
                if (!$BuildId) { throw 'Missing verified build identity.' }
                Save-BuildEvidence $Path $inventory 'passed' $BuildId
                Assert-Released
                $job = @{ Output=$Path; Generation=$Generation; BuildId=$BuildId
                          Execution="build-$([guid]::NewGuid().ToString('N'))" } | ConvertTo-Json -Compress
                $writer = [IO.File]::Open($transfer, 'CreateNew', 'Write', 'None')
                try { $writer.Write([Text.Encoding]::UTF8.GetBytes($job)); $writer.Flush($true) }
                finally { $writer.Dispose() }
            }
            try {
                if ($Generation) { $held.RetireLocal($PSScriptRoot, $Generation) }
                else { $held.Retire("$Path.retirement.log") }
            } catch {
                $summary.RemovedBytes = $null
                $summary.Failures.Add("Retirement may be partial. Inspect $prefix.retirement.log. $_")
                if ($closing) { Publish-RetirementJournal }
                throw
            }
            if ($closing) {
                try { Publish-RetirementJournal }
                catch {
                    $summary.Failures.Add("Pending retirement evidence. $_")
                    throw
                }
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
            if ($file.Name -cmatch '^(avalonia|nuget-http|obj-(?:Core|Windows|Desktop))\.(?:[a-f0-9]{32}\.)?(owner|retirement\.log|inventory\.json)$') {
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
        Assert-DirectStoragePath $pending
        $summary.ClosePending = Test-Path -LiteralPath $pending
        $summary.Consumers = @(Read-BuildConsumers)
        if ($HoldBuild -or $ReleaseBuild) { Update-BuildConsumers }
        $closing = $CloseBuild -or ($ReleaseBuild -and $summary.ClosePending -and !$summary.Consumers)
        if ($closing) {
            if ($summary.ClosePending) {
                $prior = Get-Content -Raw -LiteralPath $pending | ConvertFrom-Json
                if ($CloseBuild -and ($Issue -ne $prior.Issue -or $EvidenceStore -ne $prior.Store)) {
                    throw 'Pending build closeout has a different issue or store.'
                }
                $Issue = $prior.Issue
                $EvidenceStore = $prior.Store
                $closeId = $prior.CloseId
                if ($closeId -cnotmatch '^[0-9a-f]{32}$') { throw 'Reconcile unregistered closeout.' }
            }
            $destination = [IO.Path]::GetFullPath($EvidenceStore)
            Assert-DirectStoragePath $destination
            $common = git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir
            if ($LASTEXITCODE -or !$common -or (Split-Path $common -Leaf) -ne '.git') {
                throw 'Expected a verified Git common directory.'
            }
            Assert-DirectStoragePath $common
            $primary = [IO.Directory]::GetParent($common).FullName
            $expected = Join-Path $primary 'artifacts/evidence'
            if (!$Issue -or ![IO.Path]::IsPathFullyQualified($EvidenceStore) -or
                [IO.Path]::TrimEndingDirectorySeparator($destination) -ne $expected -or
                (Test-Path -LiteralPath "$primary/artifacts/.git") -or (Test-Path -LiteralPath "$expected/.git")) {
                throw 'Expected an issue and the primary checkout artifacts/evidence store.'
            }
            if (!$summary.ClosePending -and $PSCmdlet.ShouldProcess($PSScriptRoot, 'Register build closeout')) {
                $closeId = Update-RetirementStatus build-close
                $request = @{ Issue=$Issue; Store=$EvidenceStore; CloseId=$closeId } | ConvertTo-Json -Compress
                $writer = [IO.File]::Open($pending, 'CreateNew', 'Write', 'None')
                try { $writer.Write([Text.Encoding]::UTF8.GetBytes($request)); $writer.Flush($true) }
                finally { $writer.Dispose() }
                $summary.ClosePending = $true
            }
            if (!$summary.ClosePending -and !$WhatIfPreference) { $closing = $false }
        } elseif ($summary.ClosePending -and ($Build -or $Dependencies)) {
            throw 'Pending closeout requires evidence capture. Retry -CloseBuild.'
        }
        $scopes = @('Build','Dependencies') + $intermediates
        if ($closing -and (Test-Path -LiteralPath $transfer) -and !$WhatIfPreference) {
            Publish-RetirementJournal
        }
        foreach ($scope in $scopes) {
            if ($summary.Failures.Count) { break }
            if (!$closing -and $PSCmdlet.ParameterSetName -notin 'Report',$scope) { continue }
            $path = $summary[$scope].Path
            if (Test-Path -LiteralPath $path) {
                $owner = $null
                try {
                    if ($scope -eq 'Build') {
                        . "$PSScriptRoot/development-instance.ps1"
                        Assert-DesktopOutputIdle (Join-Path $path 'F10Recorder.Desktop.exe')
                    }
                    $owner = Open-StorageRecord "$(Get-OutputRecordPath $path).owner"
                    $line = [IO.StreamReader]::new($owner).ReadToEnd()
                    $receipt = Read-OutputOwner $line
                    Test-StorageTarget $path $receipt.Hash $receipt.Generation $receipt.BuildId
                } catch { $excluded.Add("Retaining remaining files at $path. $_") }
                finally { if ($owner) { $owner.Dispose() } }
            }
        }
        if ($closing -and $summary.ClosePending -and !$summary.Consumers -and !$excluded.Count -and
            !(Test-Path -LiteralPath $transfer) -and
            !$summary.Failures.Count -and !$WhatIfPreference -and
            !($scopes | Where-Object { Test-Path -LiteralPath $summary[$_].Path })) {
            [IO.File]::Move($pending, "$pending.$closeId.complete")
            Update-RetirementStatus build-settled
            $summary.ClosePending = $false
        }
        if ($PSCmdlet.ParameterSetName -in 'Report','Publish' -and (Test-Path -LiteralPath "$store/latest.json")) {
            $selectionPin = Open-StorageRecord "$store/latest.json"
            $selection = & "$PSScriptRoot/publication-selection.ps1"
            foreach ($entry in $selection.History | Select-Object -Skip 2) {
                if ($PublicationId -and $entry.Id -cne $PublicationId) { continue }
                $path = "$store/$($entry.Id)"
                if (!(Test-Path -LiteralPath $path)) { continue }
                try { Test-StorageTarget $path $entry.Hash }
                catch { $excluded.Add("Retaining remaining files at $path. $_") }
                if ($summary.Failures.Count) { break }
            }
        }
    } catch {
        if ($HoldBuild -or $ReleaseBuild -or $CloseBuild) { throw }
        $excluded.Add("Cannot verify idle build or selection. $_")
    }
    finally {
        if ($selectionPin) { $selectionPin.Dispose() }
        if ($lease) { $lease.Dispose() }
    }
} elseif ($HoldBuild -or $ReleaseBuild -or $CloseBuild) { throw 'No build lock. No verified outputs.' }
else { $excluded.Add('No build lock. No verified outputs.') }
[pscustomobject]$summary
if ($summary.Failures.Count) { throw ($summary.Failures -join [Environment]::NewLine) }
