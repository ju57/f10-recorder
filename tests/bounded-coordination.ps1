# One host checkpoint alongside the existing shared reservation ledger.
function Get-BoundedScope {
    $common = git rev-parse --path-format=absolute --git-common-dir
    if ($LASTEXITCODE -or (Split-Path $common -Leaf) -ne '.git') { throw 'Unknown coordination scope.' }
    $root = Get-Item -LiteralPath (Join-Path (Split-Path $common) artifacts) -ErrorAction Stop
    for ($dir=$root; $dir; $dir=$dir.Parent) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected coordination scope.' }
    }
    $root.FullName
}

function Read-TurnState($Path) {
    $checkpoint = Read-BoundedRecord $Path
    $entry = $checkpoint.Active
    if (!$entry -or $entry.Host -cne [Environment]::MachineName) { throw 'Conflicting checkpoint host.' }
    # Exclusive issue creation precedes atomic publication. A crash here still costs a preflight.
    if ($entry.Phase -eq 'Confirmed' -and (Test-Path -LiteralPath "$($entry.Output).issued.json")) {
        $issued = Read-BoundedRecord "$($entry.Output).issued.json"
        if ($issued.Turn -cne $entry.Receipt -or $issued.Output -cne $entry.Output) { throw 'Conflicting issue record.' }
        $entry.Phase = 'Issued'
        $entry | Add-Member -NotePropertyName ExecutorConfirmedUtc -NotePropertyValue $issued.StartedUtc
    }
    $checkpoint
}

function Invoke-TurnUpdate([scriptblock]$Change) {
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    $scope = Get-BoundedScope
    $path = Join-Path $scope "bounded-$([Environment]::MachineName).json"
    $actor = [guid]$env:CODEX_THREAD_ID
    if ($actor -eq [guid]::Empty) { throw 'Identify the acting session.' }
    $gate = [IO.File]::Open("$path.lock",'OpenOrCreate','ReadWrite','None')
    try {
        if ($gate.Length -and !(Test-Path -LiteralPath $path)) { throw 'Missing shared checkpoint. Reconcile ownership.' }
        $state = if (Test-Path -LiteralPath $path) {
            Read-TurnState $path
        } else { [pscustomobject]@{ Active=$null; History=@() } }
        $current = $state.Active
        & $Change
        if ($state.Active) {
            $temp = "$path.$([guid]::NewGuid()).tmp"
            Write-BoundedRecord $temp $state
            if (!$gate.Length) {
                $gate.WriteByte(1)
                $gate.Flush($true)
            }
            [IO.File]::Move($temp,$path,$true)
        }
    } finally { $gate.Dispose() }
}

function New-BoundedTurn {
    param([guid]$Batch,[string[]]$Scenario,[string]$Reason,[guid]$Executor,
        [ValidateSet('Standalone','Delegated',IgnoreCase=$false)][string]$Assignment,
        [string]$PermissionScope='Previewed sources and limits only',[string]$Correction,[string]$Diagnosis)
    Invoke-TurnUpdate {
        if (!$Assignment -or !$Executor -or $Executor -eq [guid]::Empty -or
            ($actor -eq $Executor) -ne ($Assignment -eq 'Standalone')) { throw 'Verify assignment and coordinator.' }
        if ($current -and ($current.Phase -ne 'Released' -or !$current.Release -or !$current.Shutdown)) { throw 'Host occupied.' }
        if ($current) { $state.History += $current }
        $previous = $state.History | Where-Object Owner -eq $Executor | Select-Object -Last 1
        if ($previous -and $previous.Assignment -eq 'Delegated' -and $Assignment -eq 'Standalone') {
            throw 'Delegation requires explicit reassignment.'
        }
        $prior = $state.History | Where-Object Batch -eq $Batch | Select-Object -Last 1
        if ($prior -and (Split-Path $prior.Output) -cne (Join-Path $PWD artifacts)) {
            throw 'Resume the original batch checkout.'
        }
        $plan = Get-BoundedSequence $Batch $Scenario $Reason
        if ($prior -and $plan.History.Count -ne ($prior.Attempt + [int](!$prior.Shutdown.Cancelled))) {
            throw 'Reconcile batch history before retrying.'
        }
        if ($plan.Decision.Action -in 'Complete','Exhausted','Stop','Suspend' -or
            ($plan.Decision.Action -eq 'Investigate' -and !$plan.Decision.Technical)) { throw 'Batch halted.' }
        if ($plan.Decision.Technical -and (!$Correction.Trim() -or !$Diagnosis.Trim())) { throw 'Review diagnosis and correction.' }
        $basis = Get-ReviewBasis $plan $PermissionScope $Correction $Diagnosis
        $review = if ($prior -and $prior.Owner -eq $Executor -and $prior.Basis -ceq $basis -and
            $prior.Review -and $prior.Review.Outcome -eq 'Approved' -and $prior.Review.Reviewer -ne $actor -and
            (!$plan.Decision.Technical -or $prior.Output -eq $plan.Output)) { $prior.Review }
        $state.Active = [pscustomobject]@{
            Host=[Environment]::MachineName; Turn=[guid]::NewGuid(); Owner=$Executor
            Attempt=$plan.History.Count; Steps=$Scenario; Retry=$plan.Decision.Action; WorstBytes=1GB * $plan.Costs[$plan.Decision.Passed]
            Basis=$basis; Review=$review; PermissionScope=$PermissionScope; Correction=$Correction; Diagnosis=$Diagnosis
            Receipt=$null; ReceiptHash=$null; ConfirmedUtc=$null; Shutdown=$null; Release=$null
            Coordinator=$actor; Assignment=$Assignment; Transfers=@(); Phase='Draft'; Batch=$Batch
            Output=$plan.Output; Scenario=$plan.Preview.Scenario; Reason=$Reason
        }
        $state.Active
    }
}

function Set-BoundedCoordinator([guid]$Turn,[guid]$Coordinator,[string]$Reassignment) {
    Invoke-TurnUpdate {
        Assert-CurrentTurn $Turn @('Draft','Confirmed','Issued','Launching','Stopped')
        if (!$Coordinator -or $actor -ne $current.Owner -or $current.Assignment -ne 'Delegated' -or
            $Coordinator -in $actor,$current.Coordinator,[guid]::Empty -or !$Reassignment.Trim() -or
            ($current.Review -and $Coordinator -eq $current.Review.Reviewer)) {
            throw 'Record explicit reassignment. No self-promotion or reviewer takeover.'
        }
        $current.Transfers += [ordered]@{
            Previous=$current.Coordinator; New=$Coordinator; Evidence=$Reassignment; Utc=[datetime]::UtcNow
        }
        $current.Coordinator = $Coordinator
        if ($current.Phase -eq 'Confirmed') {
            # The replacement can release this turn after cancellation, never inherit confirmation.
            $current.Phase = 'CancelOnly'
        }
    }
}

function Get-BoundedTurn {
    Set-StrictMode -Version Latest
    $ErrorActionPreference = 'Stop'
    $file = Join-Path (Get-BoundedScope) "bounded-$([Environment]::MachineName).json"
    $turn = (Read-TurnState $file).Active
    try { $facts = Get-TurnEvidence $turn }
    catch {
        $facts = [pscustomobject]@{ Outcome='Unknown'; Observation=$null; Unresolved=@($_.Exception.Message) }
    }
    $turn | Add-Member -NotePropertyMembers @{
        ReviewedScope=($turn.Basis | ConvertFrom-Json); Outcome=$facts.Outcome; Observation=$facts.Observation; Unresolved=$facts.Unresolved
        ReleaseReady=(!$facts.Unresolved.Count -and $turn.Phase -eq 'Stopped' -and !!$turn.Shutdown)
        Summary="$($turn.Scenario) $($turn.Turn) on $($turn.Host) for $($turn.Owner) - $($turn.Phase), $($facts.Outcome). $($facts.Unresolved -join ', ')"
    } -PassThru
}

function Get-ReviewBasis($Plan,$PermissionScope,$Correction,$Diagnosis) {
    # Keep every reviewed step. Exclude only the fresh destination and volatile capacity.
    $steps = foreach ($step in $Plan.Steps) {
        $copy = $step | Select-Object -ExcludeProperty Output,Profile,Scratch,RunArguments,Refusals,Volumes
        $volume = $step.Volumes[0]
        [ordered]@{
            Plan=$copy; Volume=$volume.Capacity.Volume; Unit=$volume.Capacity.AllocationUnit
            Limits=($volume | Select-Object -ExcludeProperty Capacity)
        }
    }
    $worker = Get-BoundedWorker
    $files = Get-ChildItem -LiteralPath (Split-Path $worker) -File | Where-Object Extension -in '.dll','.exe','.json'
    $hashes = foreach ($file in ($files | Sort-Object Name)) {
        [ordered]@{ File=$file.FullName; Hash=(Get-FileHash -LiteralPath $file.FullName).Hash }
    }
    [ordered]@{
        Reason=$Plan.Reason; Steps=@($steps); Binaries=@($hashes); Permission=$PermissionScope
        Limits=@($Plan.MaxAcquisitions,$Plan.MaxPreflightFailures,$Plan.MaxSeconds,$Plan.MaxCommitmentBytes)
        Technical=$Plan.Decision.Technical
        Repair=if ($Plan.Decision.Technical) { @($Correction,$Diagnosis) }
    } | ConvertTo-Json -Depth 16 -Compress
}

function Assert-CurrentTurn($Id,$Phase) {
    if (!$current -or $current.Turn -ne $Id -or $current.Phase -cnotin $Phase -or
        $current.Host -cne [Environment]::MachineName) { throw 'Stale or conflicting turn.' }
}

function Set-BoundedReview([guid]$Turn,[ValidateSet('Approved','Rejected',IgnoreCase=$false)]$Outcome,[string]$Evidence,[guid]$Reviewer) {
    Invoke-TurnUpdate {
        Assert-CurrentTurn $Turn Draft
        if (!$Reviewer -or $actor -ne $current.Coordinator -or $Reviewer -in $current.Owner,$current.Coordinator,[guid]::Empty -or
            !$Outcome -or !$Evidence.Trim() -or $current.Review) {
            throw 'Require one independent review with evidence.'
        }
        $current.Review = [ordered]@{ Reviewer=$Reviewer; Outcome=$Outcome; Evidence=$Evidence
            Turn=$Turn; ReviewedUtc=[datetime]::UtcNow }
    }
}

function Confirm-BoundedTurn {
    param([guid]$Turn,[switch]$Authorized,[switch]$HoldsChecked,[switch]$ResourcesChecked,[switch]$NoticeGiven)
    Invoke-TurnUpdate {
        Assert-CurrentTurn $Turn Draft
        if ($actor -ne $current.Coordinator -or !$current.Review -or $current.Review.Outcome -ne 'Approved' -or
            !$Authorized -or !$HoldsChecked -or !$ResourcesChecked -or !$NoticeGiven) {
            throw 'Coordinator must verify review, permission, holds, resources and notice.'
        }
        $step = ($current.Basis | ConvertFrom-Json).Steps | Where-Object { $_.Plan.Scenario -eq $current.Scenario } |
            Select-Object -First 1
        $current.Receipt = Join-Path $scope "$Turn.json"
        $current.ConfirmedUtc = [datetime]::UtcNow
        Write-BoundedRecord $current.Receipt ([ordered]@{
            Turn=$Turn; Owner=$current.Owner; Host=$current.Host; Output=$current.Output; Scenario=$current.Scenario
            Executables=$step.Plan.Executables; Build=$step.Plan.Build; Revision=$step.Plan.Revision; ExpiresUtc=$current.ConfirmedUtc.AddMinutes(5)
            Reviewed=$true; NoticeGiven=$true; HoldsChecked=$true; Authorized=$true; ResourcesChecked=$true
        })
        $current.ReceiptHash = (Get-FileHash -LiteralPath $current.Receipt).Hash
        $current.Phase = 'Confirmed'
        $current.Receipt
    }
}

function Stop-BoundedTurn {
    param([guid]$Turn,[switch]$Cancelled,[switch]$ShutdownConfirmed,[switch]$Recover)
    Invoke-TurnUpdate {
        Assert-CurrentTurn $Turn @('Draft','Confirmed','CancelOnly','Issued','Launching')
        if ($actor -ne $current.Owner -or $Cancelled -eq $ShutdownConfirmed -or
            $Cancelled.IsPresent -ne ($current.Phase -in 'Draft','Confirmed','CancelOnly')) { throw 'Executor must confirm shutdown or cancellation.' }
        $facts = Get-TurnEvidence $current
        if ($facts.Unresolved.Count) { throw "Unresolved resources: $($facts.Unresolved)" }
        if ($facts.Interrupted) {
            if ($current.Receipt) {
                try {
                    $lease = [IO.File]::Open("$($current.Receipt).running",'OpenOrCreate','ReadWrite','None')
                    $lease.Dispose()
                } catch [IO.IOException] { throw 'Executor may still be running. Preserve the turn.' }
            }
            if (!$Recover) { throw 'Explicit recovery required.' }
            # Charge the entire time allowance when controller timing was lost.
            $row = $facts.Observation
            $row.TotalSeconds = [Math]::Max(90.0,[double]$row.TotalSeconds)
            if ($row.Stage -eq 'preflight' -and !(Test-Path -LiteralPath "$($current.Output).attempt.json")) {
                $receipt = Read-BoundedRecord $current.Receipt
                $request = [pscustomobject]@{
                    Output=$current.Output; Scenario=$current.Steps; Reason=$current.Reason
                    Decision=[pscustomobject]@{ Action=$current.Retry }
                }
                $issued = Read-BoundedRecord "$($current.Output).issued.json"
                Write-BoundedCheckpoint $request $null $current.Correction $current.Receipt $current.Diagnosis `
                    $current.WorstBytes $receipt.Revision $issued.StartedUtc
            }
            $row | Add-Member -NotePropertyName Retry -NotePropertyValue (Read-BoundedRecord "$($current.Output).attempt.json").Retry
            Write-BoundedRecord "$($current.Output).result.json" $row
        }
        $current.Shutdown = [ordered]@{ Executor=$actor; Cancelled=$Cancelled.IsPresent; Recovered=$Recover.IsPresent; Utc=[datetime]::UtcNow }
        $current.Phase = 'Stopped'
    }
}

function Close-BoundedTurn {
    param([guid]$Turn,[switch]$Release)
    Invoke-TurnUpdate {
        if (!$current.Shutdown) { throw 'Require executor shutdown confirmation.' }
        Assert-CurrentTurn $Turn Stopped
        if ($actor -ne $current.Coordinator -or !$Release) { throw 'Require coordinator release.' }
        $facts = Get-TurnEvidence $current
        if ($facts.Unresolved.Count) { throw "Unresolved resources: $($facts.Unresolved)" }
        $current.Release = [ordered]@{ Coordinator=$actor; Utc=[datetime]::UtcNow; Evidence=$facts }
        $current.Phase = 'Released'
    }
}

function Get-TurnEvidence($Entry) {
    $out = $Entry.Output
    $facts = [pscustomobject]@{ Outcome='Pending'; Interrupted=$false; Observation=$null; Unresolved=@() }
    if ($Entry.Phase -in 'Draft','Confirmed','CancelOnly' -or ($Entry.Shutdown -and $Entry.Shutdown.Cancelled)) {
        if ($Entry.Receipt -and (Test-Path -LiteralPath "$($Entry.Receipt).used")) { $facts.Unresolved += 'receipt used' }
        if ($Entry.Shutdown) { $facts.Outcome='Cancelled' }
        return $facts
    }
    $facts.Interrupted = !(Test-Path -LiteralPath "$out.result.json")
    if ($facts.Interrupted -and !(Test-Path -LiteralPath "$out/manifest.json")) {
        # Stop holds the same gate as ScenarioTurn.Consume and also requires an idle executor lease.
        if ($Entry.Phase -in 'Issued','Launching' -and !(Test-Path -LiteralPath $out) -and
            !(Test-Path -LiteralPath "$($Entry.Receipt).used")) {
            $issued = Read-BoundedRecord "$out.issued.json"
            if ($issued.Turn -cne $Entry.Receipt -or $issued.Output -cne $out) { throw 'Conflicting issued attempt.' }
            $bytes = if (Test-Path -LiteralPath "$out.attempt.json") {
                (Read-BoundedRecord "$out.attempt.json").Bytes
            } else { $Entry.WorstBytes }
            $facts.Outcome = 'Configuration'
            $facts.Observation = [pscustomobject]@{
                Evidence=$out; Stage='preflight'; Actual='Interrupted before receipt consumption'; Expected='Finished preflight'
                Category='Configuration'; Released=$true; Attempted=$false; SaveSubmitted=$false
                CommitmentBytes=$bytes; TotalSeconds=90
            }
            return $facts
        }
        $facts.Unresolved += 'missing result and manifest'
        return $facts
    }
    $result = if ($facts.Interrupted) { Read-BoundedRecord "$out/manifest.json" }
        else { Read-BoundedRecord "$out.result.json" }
    $start = Read-BoundedRecord "$out.attempt.json"
    $facts.Outcome = $result.Category
    $facts.Observation = $result
    if ($start.Turn -cne $Entry.Receipt -or $start.Owner -ne $Entry.Owner -or $start.Output -cne $out -or
        $result.Evidence -cne $out -or $start.Bytes -ne $result.CommitmentBytes -or $result.TotalSeconds -le 0 -or
        $result.Released -isnot [bool] -or !$result.Released) { $facts.Unresolved += 'attempt or shutdown' }
    if ($result.Stage -eq 'preflight' -and !$result.Attempted -and !(Test-Path -LiteralPath $out) -and
        !(Test-Path -LiteralPath "$($Entry.Receipt).used")) { return $facts }
    if (!(Test-Path -LiteralPath "$out/manifest.json") -or !(Test-Path -LiteralPath "$($Entry.Receipt).used")) {
        $facts.Unresolved += 'missing launch evidence'
        return $facts
    }
    $manifest = Read-BoundedRecord "$out/manifest.json"
    $claim = Read-BoundedRecord "$($Entry.Receipt).used"
    foreach ($field in 'Attempted','Acquisitions','SaveSubmitted','RetainedBytes','PeakObservedBytes',
        'Stage','Controller','ControllerStartedUtcTicks','RenderClosed','Owner','Scenario') {
        if ($manifest.$field -cne $result.$field) { $facts.Unresolved += "manifest mismatch for $field" }
    }
    if ($result.TotalSeconds -lt $manifest.totalSeconds -or $manifest.retainedBytes -gt $start.Bytes -or
        $manifest.peakObservedBytes -gt $start.Bytes) { $facts.Unresolved += 'resource accounting' }
    if ($claim.Turn -ne $Entry.Turn -or $manifest.turn.Turn -ne $Entry.Turn -or $manifest.owner -ne $Entry.Owner -or
        $manifest.evidence -cne $out -or $manifest.scenario -cne $Entry.Scenario -or
        $manifest.category -cne $result.Category -or $manifest.commitmentBytes -ne $start.Bytes -or
        $manifest.retainedBytes -lt 0 -or $manifest.peakObservedBytes -lt 0 -or
        $manifest.released -isnot [bool] -or !$manifest.released -or $manifest.renderClosed -isnot [bool] -or
        !$manifest.renderClosed -or $manifest.controller -le 0 -or
        (Test-ControllerRunning $manifest)) {
        $facts.Unresolved += 'manifest, process or device shutdown'
    }
    $run = 'active-save-' + ([guid]$Entry.Turn).ToString('N')
    if (@(Get-BoundedReservations | Where-Object run -eq $run).Count) { $facts.Unresolved += 'active reservation' }
    if (Test-Path -LiteralPath "$out/reservation.json") {
        $reserve = Read-BoundedRecord "$out/reservation.json"
        if ($reserve.run -ne $run -or $reserve.owner -ne $Entry.Owner -or $reserve.reserved -isnot [bool]) {
            $facts.Unresolved += 'reservation identity'
        } elseif ($reserve.reserved) {
            $volumes = @($reserve.volumes.PSObject.Properties)
            if ($volumes.Count -ne 1 -or $volumes[0].Value.committed -ne $start.Bytes) {
                $facts.Unresolved += 'reservation commitment'
            }
            $release = Read-BoundedRecord "$out/release.json"
            $status = Read-BoundedRecord "$out/released-status.json"
            if ($release.run -ne $run -or $release.owner -ne $Entry.Owner -or $release.released -isnot [bool] -or
                !$release.released -or @($status.active | Where-Object run -eq $run).Count) {
                $facts.Unresolved += 'reservation release'
            }
        } elseif ($result.Category -ne 'Capacity') { $facts.Unresolved += 'unexpected reservation refusal' }
    } elseif ($result.Category -ne 'Capacity' -or !(Test-Path -LiteralPath "$out/preflight.json") -or
        (Read-BoundedRecord "$out/preflight.json").estimateFits -ne $false) {
        $facts.Unresolved += 'missing reservation'
    }
    $facts
}

function Test-ControllerRunning($Manifest) {
    $started = $Manifest.ControllerStartedUtcTicks
    if ($started -isnot [long] -or $started -le 0) { throw 'Unknown controller lifetime.' }
    try { $process = [Diagnostics.Process]::GetProcessById($Manifest.Controller) }
    catch [ArgumentException] { return $false } # No process with this ID.
    try { $process.StartTime.ToUniversalTime().Ticks -eq $started }
    finally { $process.Dispose() }
}

function Get-BoundedReservations {
    $status = python -B "$PSScriptRoot/artifact_reservations.py" status | ConvertFrom-Json -ErrorAction Stop
    if ($LASTEXITCODE -or $status.active -isnot [array]) { throw 'Cannot reconcile reservation ledger.' }
    $status.active
}
