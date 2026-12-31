# Windows only. All deletions target synthetic data in the new fixture.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
if ($MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test clean -Parameters @{}
    return
}
$root = $fixtureRoot
$tool = "$root/clean.ps1"
$store = "$root/bin/publications"
$priorSdk, $priorPackages = $env:F10_SDK_CACHE, $env:F10_NUGET_CACHE
try {
    $env:F10_SDK_CACHE = "$root/shared/sdk"
    $env:F10_NUGET_CACHE = "$root/shared/packages"
    foreach ($path in '.tools','bin/avalonia','bin/publications','shared/sdk','shared/packages','artifacts','profiles') {
        [void][IO.Directory]::CreateDirectory("$root/$path")
    }
    foreach ($file in 'clean.ps1','build-output.ps1','development-instance.ps1','HeldPublication.cs','publication-selection.ps1','sdk-policy.ps1','sdk-checksums.json','global.json','nuget-cache.ps1') {
        Copy-Item -LiteralPath "$repo/$file" -Destination $root
    }
    [IO.File]::WriteAllText("$root/.tools/build.lock", '')
    [IO.File]::WriteAllText("$root/bin/avalonia/F10Recorder.Desktop.dll", '123')
    [IO.File]::WriteAllText("$store/orphan", '1234')
    [IO.File]::WriteAllText("$root/shared/sdk/host", '12345')
    [IO.File]::WriteAllText("$root/shared/packages/library", '123456')
    [IO.File]::WriteAllText("$root/artifacts/keep", 'retain')
    [IO.File]::WriteAllText("$root/profiles/media", 'retain')
    $link = @{Root=$fixtureRoot; Path="$root/shared/packages/link"; Destination="$root/shared/sdk/host"; Kind="HardLink"}
    $linkId = & "$PSScriptRoot/fixture-link.ps1" @link
    $report = & $tool -Report
    if ($report.Build.Bytes -ne 3 -or $report.Publish.Bytes -ne 4 -or $report.SharedSdk.Bytes -ne 5 -or
        $report.SharedPackages.Bytes -ne 6 -or !$report.SharedPackages.Reason -or $report.ReclaimableBytes -ne 0) {
        throw 'Incorrect inventory, explanation or duplicate hardlink.'
    }
    & "$PSScriptRoot/fixture-link.ps1" @link -RemoveIdentity $linkId
    $history = foreach ($index in 1..6) {
        $id = [guid]::NewGuid().ToString('N')
        $path = "$store/$id"
        [void][IO.Directory]::CreateDirectory($path)
        [IO.File]::WriteAllText("$path/publication.json", '1234567')
        $lease = [HeldPublication]::new($path, $false)
        try { [IO.File]::WriteAllText("$path.inventory.json", ($lease.Inventory | ConvertTo-Json -Compress)) }
        finally { $lease.Dispose() }
        @{ Id=$id; Hash=(Get-FileHash -LiteralPath "$path.inventory.json").Hash }
    }
    @{ Current=$history[0].Id; Previous=$history[1].Id; History=$history } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$store/latest.json"
    $retained = "$store/$($history[5].Id)"
    [IO.File]::WriteAllText("$retained.reference", 'Other worktree')
    $third = "$store/$($history[2].Id)"
    $partial = "$store/$($history[4].Id)"
    [IO.File]::WriteAllText("$partial.retirement.log", 'Failed. Retirement may be partial.')
    [IO.File]::WriteAllText("$third.reference", 'Other worktree')
    $before = (Get-ChildItem -LiteralPath $root -File -Recurse -Force | Get-FileHash).Hash -join ','
    $preview = & $tool -Publish -WhatIf
    if ($preview.ReclaimableBytes -ne 7 -or
        $before -cne ((Get-ChildItem -LiteralPath $root -File -Recurse -Force | Get-FileHash).Hash -join ',')) {
        throw 'Preview changed files or included referenced or selected packages.'
    }
    $tail = "$store/$($history[3].Id)"
    $target = @{ Publish=$true; PublicationId=$history[2].Id }
    if ((& $tool @target).RemovedBytes -or !(Test-Path $tail)) {
        throw 'A referenced comparison or unrelated package was retired.'
    }
    [IO.File]::Move("$third.reference", "$root/released-reference.txt")
    [IO.File]::WriteAllText("$third/publication.json", 'changed')
    if ((& $tool @target).RemovedBytes -or !(Test-Path $third)) { throw 'Changed package retired.' }
    [IO.File]::WriteAllText("$third/publication.json", '1234567')
    $reader = [IO.File]::OpenRead("$third/publication.json")
    try {
        if ((& $tool @target).RemovedBytes) { throw 'Locked comparison retired.' }
    } finally { $reader.Dispose() }
    if ((& $tool @target).RemovedBytes -ne 7 -or (Test-Path $third) -or !(Test-Path $tail)) {
        throw 'Final release failed to recheck the selected package.'
    }
    foreach ($file in "$root/.tools/build.lock","$tail/publication.json") {
        $reader = [IO.File]::OpenRead($file)
        try {
            $blocked = & $tool -Publish
            if ($blocked.ReclaimableBytes -or !(Test-Path -LiteralPath $tail)) { throw 'Active files not protected.' }
        } finally { $reader.Dispose() }
    }
    $result = & $tool -Publish
    if ((Test-Path -LiteralPath $tail) -or !(Test-Path -LiteralPath $retained) -or
        !(Test-Path -LiteralPath $partial) -or !($result.Exclusions -match 'retirement.log') -or
        $result.RemovedBytes -ne 7 -or !(Test-Path -LiteralPath "$tail.inventory.json") -or
        !(Select-String -LiteralPath "$tail.retirement.log" -Pattern '^Complete') -or
        (& $tool).ReclaimableBytes -ne 0) { throw 'Publication accounting or audit failure.' }
    # Interrupt a real package retirement after the first file. A retry
    # must leave the journal and the late arrival available for recovery.
    $interruptedId = [guid]::NewGuid().ToString('N')
    $interrupted = "$store/$interruptedId"
    [void][IO.Directory]::CreateDirectory($interrupted)
    [IO.File]::WriteAllText("$interrupted/publication.json", 'simulation')
    $lease = [HeldPublication]::new($interrupted, $false)
    try { [IO.File]::WriteAllText("$interrupted.inventory.json", ($lease.Inventory | ConvertTo-Json -Compress)) }
    finally { $lease.Dispose() }
    $history += @{ Id=$interruptedId; Hash=(Get-FileHash -LiteralPath "$interrupted.inventory.json").Hash }
    @{ Current=$history[0].Id; Previous=$history[1].Id; History=$history } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$store/latest.json"
    try {
        & $tool -Publish -PublicationId $interruptedId -Verbose 4>&1 | ForEach-Object {
            if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message -like 'Removed *publication.json') {
                [IO.File]::WriteAllText("$interrupted/arrival", 'unexpected')
            }
        }
        throw 'Expected interrupted publication retirement.'
    } catch { if ($_.Exception.Message -notmatch 'may be partial') { throw } }
    $journal = "$interrupted.retirement.log"
    $hash = (Get-FileHash $journal).Hash
    if ((& $tool -Publish -PublicationId $interruptedId).RemovedBytes -or
        !(Select-String -LiteralPath $journal -Pattern '^Failed') -or (Get-FileHash $journal).Hash -cne $hash -or
        [IO.File]::ReadAllText("$interrupted/arrival") -cne 'unexpected') {
        throw 'Interrupted rotation was not preserved.'
    }
    $build = "$root/bin/avalonia"
    $cache = "$root/.tools/nuget-http"
    [void][IO.Directory]::CreateDirectory($cache)
    [IO.File]::WriteAllText("$cache/clip.mp4", 'personal')
    $held = [HeldPublication]::new($cache, $false)
    $id = [guid]::NewGuid().ToString('N')
    try { [IO.File]::WriteAllText("$cache.$id.inventory.json", ($held.Inventory | ConvertTo-Json -Compress)) }
    finally { $held.Dispose() }
    [IO.File]::WriteAllText("$cache.owner", "$id $((Get-FileHash "$cache.$id.inventory.json").Hash)")
    if ((& $tool -Dependencies -WhatIf).ReclaimableBytes) { throw 'Unexpected media in cache considered disposable.' }
    [IO.Directory]::Move($cache, "$cache.protected")
    [IO.File]::Move("$cache.owner", "$cache.protected.owner")
    [void][IO.Directory]::CreateDirectory($cache)
    $feed = [IO.Directory]::CreateDirectory("$cache/$('a'*40)`$feed")
    [IO.File]::WriteAllText("$($feed.FullName)/index.dat", 'download')
    foreach ($path in $build,$cache) {
        $lease = [HeldPublication]::new($path, $false)
        $id = [guid]::NewGuid().ToString('N')
        try { [IO.File]::WriteAllText("$path.$id.inventory.json", ($lease.Inventory | ConvertTo-Json -Compress)) }
        finally { $lease.Dispose() }
        [IO.File]::WriteAllText("$path.owner", "$id $((Get-FileHash "$path.$id.inventory.json").Hash)")
    }
    $preview = & $tool -Dependencies -WhatIf
    if ($preview.ReclaimableBytes -ne 8 -or !(Test-Path -LiteralPath $cache)) { throw 'Dependency preview.' }
    $result = & $tool -Dependencies
    if ($result.RemovedBytes -ne 8 -or (Test-Path -LiteralPath $cache) -or !(Test-Path -LiteralPath $build)) {
        throw 'Dependency scope failure.'
    }
    $env:F10_NUGET_CACHE = "$root/bin"
    if ((& $tool -Build).RemovedBytes) { throw 'Overlapping shared dependency retired.' }
    $env:F10_NUGET_CACHE = "$root/alias"
    $link = @{Root=$fixtureRoot; Path=$env:F10_NUGET_CACHE; Destination=$build; Kind="Junction"}
    $linkId = & "$PSScriptRoot/fixture-link.ps1" @link
    if ((& $tool -Build -WhatIf).ReclaimableBytes) { throw 'Redirected shared cache alias.' }
    & "$PSScriptRoot/fixture-link.ps1" @link -RemoveIdentity $linkId
    $env:F10_NUGET_CACHE = "$root/shared/packages"
    $preview = & $tool -Build -WhatIf
    if ($preview.ReclaimableBytes -ne 3) { throw 'Build preview.' }
    $consumer = "$root/consumer"
    New-EmptyTestRepository $consumer
    $reference = @{ Consumer=$consumer; Purpose='verification' }
    $null = & $tool -HoldBuild @reference
    if ((& $tool -Build).RemovedBytes -or !((& $tool).Consumers.Purpose -contains 'verification')) {
        throw 'Reader in a second checkout was not protected.'
    }
    $null = & $tool -ReleaseBuild @reference
    if (!(& $tool -Build -WhatIf).ReclaimableBytes) { throw 'Release did not clear dependency.' }
    $separate = "$root/producer"
    $env:F10_NUGET_CACHE = "$root/shared/producer-packages"
    [void][IO.Directory]::CreateDirectory($env:F10_NUGET_CACHE)
    New-EmptyTestRepository $root
    Push-Location $root
    try {
        $null = & python -B "$PSScriptRoot/artifact_reservations.py" init
        if ($LASTEXITCODE) { throw 'Failed to initialize isolated ledger.' }
    } finally { Pop-Location }
    function Get-PendingRetirement {
        $state = & python -SB "$PSScriptRoot/artifact_startup.py" "$root/.git" | ConvertFrom-Json
        if ($LASTEXITCODE) { throw 'Could not inspect fixture startup.' }
        $state.pending
    }
    [void][IO.Directory]::CreateDirectory("$separate/tests")
    [void][IO.Directory]::CreateDirectory("$separate/.tools")
    [IO.File]::WriteAllText("$separate/.tools/build.lock", '')
    foreach ($script in Get-ChildItem -LiteralPath $root -File) {
        Copy-Item -LiteralPath $script.FullName -Destination $separate
    }
    Copy-Item "$PSScriptRoot/artifact_evidence.py","$PSScriptRoot/artifact_inventory.py" "$separate/tests"
    foreach ($module in 'artifact_startup','artifact_reservations','artifact_preflight') {
        Copy-Item "$PSScriptRoot/$module.py" "$separate/tests"
    }
    $producer = "$separate/clean.ps1"
    function New-IntermediateFixture([string]$Name) {
        $path = "$separate/projects/F10Recorder.$Name/obj"
        [void][IO.Directory]::CreateDirectory($path)
        [IO.File]::WriteAllText("$path/project.assets.json", '{}')
        $held = [HeldPublication]::new($path, $false)
        $generation = [guid]::NewGuid().ToString('N')
        $record = "$separate/.tools/obj-$Name"
        try { [IO.File]::WriteAllText("$record.$generation.inventory.json", ($held.Inventory | ConvertTo-Json -Compress)) }
        finally { $held.Dispose() }
        $hash = (Get-FileHash "$record.$generation.inventory.json").Hash
        [IO.File]::WriteAllText("$record.owner", "$generation $hash $('B'*64)")
        $path
    }
    $output = New-IntermediateFixture Core
    $null = & $producer -HoldBuild @reference
    $closing = & $producer -CloseBuild -Issue 286 -EvidenceStore "$root/artifacts/evidence"
    if (!$closing.Consumers -or !(Test-Path $output)) { throw 'Closeout ignored consumer.' }
    if ((Get-PendingRetirement).cwd -ne [IO.Path]::GetFullPath($separate)) { throw 'Startup lost pending build.' }
    $reader = [IO.File]::OpenRead("$output/project.assets.json")
    try {
        $blocked = & $producer -ReleaseBuild @reference
        if (!$blocked.ClosePending -or $blocked.RemovedBytes) { throw 'Final release ignored an active reader.' }
    } finally { $reader.Dispose() }
    [IO.File]::WriteAllText("$output/project.assets.json", '[]')
    $drift = & $producer -CloseBuild -Issue 286 -EvidenceStore "$root/artifacts/evidence"
    if (!$drift.ClosePending -or $drift.RemovedBytes) { throw 'Retry ignored changed output.' }
    [IO.File]::WriteAllText("$output/project.assets.json", '{}')
    $released = & $producer -CloseBuild -Issue 286 -EvidenceStore "$root/artifacts/evidence"
    if (Get-PendingRetirement) { throw 'Startup reports settled build.' }
    if ((Test-Path $output) -or $released.RemovedBytes -ne 2 -or
        !(Test-Path "$root/artifacts/evidence/286/*/*.json")) {
        throw "Missing retirement or evidence. $($released.Exclusions)"
    }
    # Lose the evidence writer after retirement starts. Retry with no output tree.
    $output = New-IntermediateFixture Core
    $later = New-IntermediateFixture Windows
    $capture = "$separate/tests/artifact_evidence.py"
    try {
        & $producer -CloseBuild -Issue 286 -EvidenceStore "$root/artifacts/evidence" -Verbose 4>&1 2>$null |
            ForEach-Object {
                if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message -match '^Removed .*project.assets.json$') {
                    [IO.File]::Move($capture, "$capture.offline")
                }
            }
    } catch { if ($_ -notmatch 'evidence') { throw } }
    if ((Test-Path $output) -or !(& $producer -Report).ClosePending) { throw 'Lost incomplete transfer.' }
    if (!(Test-Path "$later/project.assets.json")) { throw 'Continued after failed journal transfer.' }
    Push-Location $separate
    try {
        & python -B "$separate/tests/artifact_reservations.py" build-settled 2>$null
        if (!$LASTEXITCODE -or !(Get-PendingRetirement)) { throw 'Unfinished closeout bypassed startup.' }
    } finally { Pop-Location }
    [IO.File]::Move("$capture.offline", $capture)
    $retry = & $producer -CloseBuild -Issue 286 -EvidenceStore "$root/artifacts/evidence"
    if ($retry.ClosePending -or !$retry.Evidence -or
        !(Select-String -LiteralPath $retry.Evidence[0] -SimpleMatch 'Complete. Free')) {
        throw 'Retry completed without archiving the retirement journal.'
    }
    foreach ($manifest in Get-ChildItem "$separate/.tools/build-*/manifest.json") {
        if (!(Test-Path "$root/artifacts/evidence/286/$($manifest.Directory.Name)/*.json")) {
            throw 'Retry left unverified local build metadata.'
        }
    }
    $dll = "$build/F10Recorder.Desktop.dll"
    $env:F10_NUGET_CACHE = "$root/shared/packages"
    New-EmptyTestRepository "$root/artifacts/nested"
    try {
        $null = & $tool -CloseBuild -Issue 286 -EvidenceStore "$root/artifacts/nested/archive" -WhatIf
        throw 'Nested clone accepted as primary evidence store.'
    } catch { if ($_ -notmatch 'Expected an issue') { throw } }
    $primary = & $tool -CloseBuild -Issue 286 -EvidenceStore "$root/artifacts/evidence" -WhatIf
    if (!$primary.ReclaimableBytes) { throw 'Primary evidence location was denied.' }
    [IO.File]::WriteAllText($dll, '321')
    if ((& $tool -Build).RemovedBytes -or !(Test-Path -LiteralPath $dll)) { throw 'Changed build retired.' }
    [IO.File]::WriteAllText($dll, '123')
    & $tool -Build -Verbose 4>&1 | ForEach-Object {
        if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message.Contains('Retire 3 bytes')) {
            [IO.File]::WriteAllText("$build/late.txt", 'arrived during confirmation')
        }
    }
    if (!(Test-Path -LiteralPath "$build/late.txt") -or !(Test-Path -LiteralPath $dll)) {
        throw 'Confirmation drift damaged output.'
    }
    [IO.File]::Move("$build/late.txt", "$root/late.txt")
    $result = & $tool -Build
    if ($result.RemovedBytes -ne 3 -or (Test-Path -LiteralPath $build) -or (& $tool).Build.Bytes -ne 0) {
        throw 'Build cleanup or post-cleanup accounting failed.'
    }
    $records = Get-ChildItem -File -LiteralPath "$root/bin","$root/.tools" |
        Where-Object Name -Match '^(avalonia|nuget-http)\.(?:[a-f0-9]{32}\.)?(owner|retirement\.log|inventory\.json)$'
    if ((& $tool).AuditBytes -ne ($records | Measure-Object Length -Sum).Sum) { throw 'Missing audit bytes.' }
    $link = @{Root=$fixtureRoot; Path=$build; Destination="$root/profiles"; Kind="Junction"}
    $linkId = & "$PSScriptRoot/fixture-link.ps1" @link
    $redirect = & $tool -Build
    if ($redirect.RemovedBytes -or !($redirect.Exclusions -match 'Redirected')) { throw 'Junction refusal.' }
    foreach ($path in "$root/profiles/media","$root/artifacts/keep") {
        if ([IO.File]::ReadAllText($path) -cne 'retain') { throw "Protected data changed at $path" }
    }
    & "$PSScriptRoot/fixture-link.ps1" @link -RemoveIdentity $linkId
    # A concurrent writer adds an ordinary file or named stream after
    # the first removal. Keep each partial result in a separate checkout.
    foreach ($kind in 'file','stream') {
        $trial = "$root/$kind"
        $trialTool = "$trial/clean.ps1"
        $cache = "$trial/.tools/nuget-http"
        [void][IO.Directory]::CreateDirectory("$trial/.tools")
        [IO.File]::WriteAllText("$trial/.tools/build.lock", '')
        foreach ($script in Get-ChildItem -LiteralPath $root -File) {
            Copy-Item -LiteralPath $script.FullName -Destination $trial
        }
        $feed = [IO.Directory]::CreateDirectory("$cache/$('b'*40)`$feed")
        $arrival = if ($kind -eq 'file') { "$($feed.FullName)/arrived" } else { "$($feed.FullName):arrived" }
        [IO.File]::WriteAllText("$($feed.FullName)/index.dat", 'download')
        $lease = [HeldPublication]::new($cache, $false)
        $feedIdentity = $lease.Inventory[$feed.Name]
        $id = [guid]::NewGuid().ToString('N')
        try { [IO.File]::WriteAllText("$cache.$id.inventory.json", ($lease.Inventory | ConvertTo-Json -Compress)) }
        finally { $lease.Dispose() }
        [IO.File]::WriteAllText("$cache.owner", "$id $((Get-FileHash "$cache.$id.inventory.json").Hash)")
        $failure = $null
        try {
            & $trialTool -Dependencies -Verbose 4>&1 | ForEach-Object {
                if ($_ -is [Management.Automation.VerboseRecord]) {
                    if ($_.Message -match '^Removed .*index\.dat$') {
                        $writer = [IO.File]::Open($arrival, 'CreateNew', 'Write', 'ReadWrite,Delete')
                        try { $writer.Write([Text.Encoding]::ASCII.GetBytes('new')) }
                        finally { $writer.Dispose() }
                    }
                } else { $failure = $_ }
            }
            throw 'Expected partial retirement.'
        } catch { if ($_.Exception.Message -notmatch 'may be partial') { throw } }
        if (!$failure.Failures.Count -or $null -ne $failure.RemovedBytes -or
            [IO.File]::ReadAllText($arrival) -cne 'new' -or
            !(Select-String -LiteralPath "$cache.$id.retirement.log" -Pattern '^Failed') -or
            (Test-Path -LiteralPath "$($feed.FullName)/index.dat") -or (& $trialTool -Dependencies).RemovedBytes) {
            throw 'Incorrect partial retirement accounting or recovery.'
        }
        if ($kind -eq 'stream') {
            # Reopen the exact feed directory before unlinking the synthetic stream.
            $current = [HeldPublication]::new($cache, $false)
            try {
                if ($current.Inventory[$feed.Name] -cne $feedIdentity -or
                    [IO.File]::ReadAllText($arrival) -cne 'new') { throw 'Changed stream fixture.' }
                Remove-Item -LiteralPath $feed.FullName -Stream arrived -ErrorAction Stop
            } finally { $current.Dispose() }
        }
    }
    # Automatic rotation calls Retire directly after comparing the inventory.
    $late = "$store/$([guid]::NewGuid().ToString('N'))"
    [void][IO.Directory]::CreateDirectory($late)
    [IO.File]::WriteAllText("$late/publication.json", 'original')
    $held = [HeldPublication]::new($late, $true)
    try {
        [IO.File]::WriteAllText("$late/arrival", 'unexpected')
        try { $held.Retire("$late.retirement.log"); throw 'Accepted a changed publication.' }
        catch { if ($_.Exception.Message -notmatch 'New entry') { throw } }
    } finally { $held.Dispose() }
    if ((Test-Path -LiteralPath "$late.retirement.log") -or
        [IO.File]::ReadAllText("$late/publication.json") -cne 'original') {
        throw 'Retirement began after a late arrival.'
    }
    'Passed cleanup checks.'
} finally {
    $env:F10_SDK_CACHE, $env:F10_NUGET_CACHE = $priorSdk, $priorPackages
}
