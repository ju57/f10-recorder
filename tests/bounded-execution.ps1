# Dot-source from the checkout root with the reviewed Release WorkerChecks build.
# Keep the batch GUID, sequence, reason and original checkout across handoffs.
# $batch = [guid]::NewGuid()
# $why = 'Verify acquisition during publication'
# $plan = Get-BoundedSequence $batch active-save $why
# Review $plan.Preview, effects and cumulative decision. Follow experiment-contract.md.
# Prepare with New-BoundedTurn. Follow the independent review and confirmation
# steps in test-effects.md before invoking once. Never assemble receipts by hand.
# Invoke-BoundedStep $batch active-save $why -Turn $receipt -NoticeGiven -Confirmed
# Retry with a new preview, output and receipt. Supply -Correction with evidence.
# After a technical failure, also supply -Diagnosis. Start a fresh scenario only.
# Confirm shutdown via Stop-BoundedTurn and release via Close-BoundedTurn. Preserve every attempt and result under artifacts/.
. "$PSScriptRoot/experiment-runtime.ps1"

function Get-BoundedWorker {
    if ((Get-Location).Path -ne (Split-Path $PSScriptRoot)) { throw 'Run from the checkout root.' }
    $folder = 'projects/F10Recorder.WorkerChecks/bin/Release/net10.0-windows'
    (Get-Item -LiteralPath "$folder/F10Recorder.WorkerChecks.exe" -ErrorAction Stop).FullName
}

# Optional B3 only. Use the same pinned SDK, locked restore and F10QueueEnginePath
# as WorkerChecks. Keep the existing paused acceptance build independent.
function Build-BoundedDesktop {
    param([Parameter(Mandatory)][string]$QueueEnginePath)
    $ErrorActionPreference = 'Stop'
    $worker = Get-BoundedWorker
    $product = Join-Path $PWD 'projects/F10Recorder.Desktop/bin/Release/net10.0-windows'
    $hostPath = Join-Path (Split-Path $worker) 'desktop'
    $engine = (Get-Item -LiteralPath $QueueEnginePath).FullName
    $sdk = & "$PSScriptRoot/../resolve-sdk.ps1"
    & $sdk build projects/F10Recorder.Desktop -c Release --no-restore -p:F10QueueEnginePath=$engine -m:1
    if ($LASTEXITCODE) { throw 'Matching Desktop build failed.' }
    & $sdk build projects/F10Recorder.AcceptanceUi -c Release --no-restore -m:1 -o $hostPath -p:BoundedDesktop=true -p:ContinuousIntegrationBuild=true -p:QualificationProductDirectory=$product
    if ($LASTEXITCODE) { throw 'Desktop acceptance build failed.' }
}

function Read-BoundedRecord($Path) {
    # Retry only Win32 sharing/lock contention, before consuming a coordinator turn.
    for ($retry=0; $retry -le 2; $retry++) {
        try {
            return [IO.File]::ReadAllText($Path) | ConvertFrom-Json -ErrorAction Stop
        } catch [IO.IOException] {
            if (($_.Exception.GetBaseException().HResult -band 65535) -notin 32,33) { throw }
            if ($retry -eq 2) { throw "Checkpoint contention persists. Preserve $Path." }
            Start-Sleep -Milliseconds 250
        }
    }
}

function Get-BoundedBatch {
    param([guid]$Batch, [string[]]$Scenario, [string]$Reason)
    Set-StrictMode -Version Latest
    if ($Batch -eq [guid]::Empty -or [string]::IsNullOrWhiteSpace($Reason) -or $Reason.Length -gt 512) {
        throw 'Identify and justify this batch.'
    }
    if ($Scenario.Count -notin 1..3) { throw 'Sequence exceeds the reviewed acquisition limit.' }
    # Only combinations with reviewed, non-overlapping effects belong here.
    $costs = @(foreach ($step in $Scenario) {
        switch -CaseSensitive ($step) {
            active-save { 1 }
            desktop-save { 1 }
            window-interruption { 2 }
            desktop-warning { 2 }
            audio-save {
                if ($Scenario.Count -ne 1) { throw 'Keep audible checks separate.' }
                1
            }
            default { throw "Unsupported operation $step" }
        }
    })
    $captures = ($costs | Measure-Object -Sum).Sum
    if ($captures -gt 3) { throw 'Combined acquisition limit exceeded.' }
    $history = @()
    foreach ($index in 0..5) {
        $prefix = Join-Path $PWD "artifacts/$Batch-$index"
        $attempt = "$prefix.attempt.json"
        $result = "$prefix.result.json"
        if (!(Test-Path -LiteralPath $attempt -ErrorAction Stop)) {
            if (Test-Path -LiteralPath "$prefix.issued.json" -ErrorAction Stop) {
                throw "Incomplete issued preflight. Reconcile $prefix."
            }
            if (Test-Path -LiteralPath $result -ErrorAction Stop) { throw 'Missing start checkpoint.' }
            continue
        }
        $start = Read-BoundedRecord $attempt
        if ($index -ne $history.Count -or $start.Output -cne $prefix -or $start.Reason -cne $Reason -or
            ($start.Scenario -join ',') -cne ($Scenario -join ',')) { throw 'Batch changed across handoff.' }
        if (![IO.File]::Exists($result)) { throw "Incomplete attempt. Verify shutdown and retain $prefix." }
        $row = Read-BoundedRecord $result
        if ($row.Evidence -cne $prefix -or $row.CommitmentBytes -ne $start.Bytes) { throw 'Invalid result.' }
        $history += $row
    }
    $output = Join-Path $PWD "artifacts/$Batch-$($history.Count)"
    [pscustomobject]@{
        Batch=$Batch; Scenario=$Scenario; Reason=$Reason; Mode='Background'; Costs=$costs
        Output=$output; History=$history; Decision=(Get-BoundedDecision $history $Scenario.Count 1GB $costs)
        Saves=$captures
    }
}

function Get-BoundedSequence {
    param([guid]$Batch, [string[]]$Scenario, [string]$Reason)
    Get-BoundedPreview (Get-BoundedBatch $Batch $Scenario $Reason)
}

function Get-BoundedPreview($Request) {
    Set-StrictMode -Version Latest
    $Scenario = $Request.Scenario
    $output = $Request.Output
    $costs = $Request.Costs
    $decision = $Request.Decision
    $worker = Get-BoundedWorker
    $bytes = 0L
    $plans = @(for ($i=0; $i -lt $Scenario.Count; $i++) {
        $step = $Scenario[$i]
        $preview = & $worker --bounded-recording-plan $output $step | ConvertFrom-Json -ErrorAction Stop
        if ($step -in 'desktop-save','desktop-warning' -and !$preview.Desktop.Ready) {
            throw "Desktop host unavailable. $($preview.Desktop.Refusal)"
        }
        if ($LASTEXITCODE -ne 0 -or !$preview -or $preview.Output -cne $output -or
            $preview.Scenario -cne $step -or $preview.ForegroundRequired -or $preview.Audio -ne ($step -eq 'audio-save') -or
            ($preview.PSObject.Properties['Acquisitions'] -and $preview.Acquisitions -ne $costs[$i]) -or
            $preview.Saves -ne $costs[$i] -or $preview.CaptureSeconds -ne 30 -or $preview.ReplayMinutes -ne 1 -or
            $preview.IssuesCalibration -or $preview.ProductionAdmission -or $preview.Volumes.Count -ne 1 -or
            $preview.ControllerSeconds -gt 25 -or $preview.DecoderSeconds -gt 15) {
            throw 'Unsupported preview or effects.'
        }
        $cost = $preview.Volumes[0].CommitmentBytes
        if ($cost -le 0 -or $cost -gt 1GB*$costs[$i]) { throw 'Unsupported storage commitment.' }
        $bytes += $cost
        $preview
    })
    [pscustomobject]@{
        Batch=$Request.Batch; Scenario=$Scenario; Reason=$Request.Reason; Mode=$Request.Mode; Effects=$plans.Effects; Steps=$plans
        MaxAcquisitions=3; MaxPreflightFailures=3; MaxSeconds=540; MaxCommitmentBytes=6GB
        CaptureSeconds=$Scenario.Count * 30; Saves=$Request.Saves; CommitmentBytes=$bytes; Costs=$costs
        Output=$output; Preview=$plans[[Math]::Min($decision.Passed,$Scenario.Count-1)]; History=$Request.History
        Decision=$decision
    }
}

function Write-BoundedRecord($Path,$Value) {
    $stream = [IO.File]::Open($Path,'CreateNew','Write','None')
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($Value | ConvertTo-Json -Depth 24 -Compress))
        $stream.Write($bytes,0,$bytes.Length)
        $stream.Flush($true)
    } finally { $stream.Dispose() }
}

function Write-BoundedCheckpoint($Plan,$Result,[string]$Correction,[string]$Turn,[string]$Diagnosis,
    [long]$Bytes=$Plan.Preview.Volumes[0].CommitmentBytes, [string]$Revision=$Plan.Preview.Revision,
    [datetime]$StartedUtc=[datetime]::UtcNow) {
    Write-BoundedRecord "$($Plan.Output).attempt.json" @{
        Output=$Plan.Output; Scenario=$Plan.Scenario; Reason=$Plan.Reason; Owner=$env:CODEX_THREAD_ID
        Bytes=$Bytes; Revision=$Revision
        StartedUtc=$StartedUtc; Turn=$Turn; Correction=$Correction; Retry=$Plan.Decision.Action
        Diagnosis=$Diagnosis
    }
    if ($Result) { Write-BoundedRecord "$($Plan.Output).result.json" $Result }
}

function Get-BoundedDecision {
    param([object[]]$History, [int]$Steps, [long]$NextBytes, [int[]]$Costs=(@(1)*$Steps))
    $preflight = $captures = $human = $diagnostics = $passed = 0
    $seconds = 0.0
    $bytes = 0L
    $action = 'Proceed'
    $technical = $false
    foreach ($row in $History) {
        if ($row.TotalSeconds -le 0 -or $row.CommitmentBytes -lt 1) {
            $action = 'Stop'
            break
        }
        $bytes += $row.CommitmentBytes
        $seconds += $row.TotalSeconds
        if ($row.Attempted -is [bool]) {
            if (!$row.Attempted) { $preflight++ }
            elseif ($row.PSObject.Properties['Acquisitions']) {
                if ($row.Acquisitions -notin 1,2) { throw 'Uncertain capture count.' }
                $captures += $row.Acquisitions
            } else { $captures++ }
        }
        if ($row.Released -isnot [bool] -or !$row.Released -or $row.Attempted -isnot [bool] -or
            ($row.PSObject.Properties['RestorationAttempted'] -and $row.RestorationAttempted -isnot [bool]) -or
            $row.Category -eq 'Safety' -or $row.TotalSeconds -gt 90) {
            $action = 'Stop'
            break
        }
        if ($row.Retry -eq 'Diagnose') { $diagnostics++ }
        if ($row.Retry -eq 'RetryWhenIdle') { $human++ } else { $human = 0 }
        # Older manifests labelled rejected and failed product saves inconclusive.
        $technical = $row.Category -eq 'Technical' -or ($row.SaveSubmitted -and
            $row.PSObject.Properties['Stage'] -and
            $row.Stage -in 'save','retained-save','decode','decode-retained','decode-fresh','audio and video timing' -and
            $row.PSObject.Properties['Verdict'] -and $row.Verdict -eq 'failed')
        if ($technical) {
            $action = Get-TrialDecision -Interruption Technical
            continue
        }
        $action = switch ($row.Category) {
            Passed {
                if (!$row.Attempted) { throw 'Success without acquisition.' }
                $passed++
                'Proceed'
            }
            Human { Get-TrialDecision -Interruption Human -HumanRetries $human }
            Inconclusive { Get-TrialDecision -Interruption Inconclusive -DiagnosticRetries $diagnostics }
            Capacity { 'ReassessStorage' }
            Configuration { 'CorrectConfiguration' }
            Contention { 'RetryWhenClear' }
            Product { 'RepairProduct' }
            Fixture { 'RepairFixture' }
            default { 'Investigate' }
        }
        if ($row.SaveSubmitted -and $action -in 'RetryWhenIdle','RetryWhenClear') { $action='Investigate' }
    }
    # Debit the entire worst-case allocation even when preflight refused.
    # No rotation, disposal or handoff grants new credit.
    $remaining = $Steps - $passed
    if ($action -ne 'Stop') {
        if ($remaining -eq 0) { $action='Complete' }
        else {
            $needed = ($Costs | Select-Object -Skip $passed | Measure-Object -Sum).Sum
            if ($preflight -ge 3 -or $captures+$needed -gt 3 -or $seconds+90*$remaining -gt 540 -or
                $bytes+$NextBytes*$needed -gt 6GB) { $action='Exhausted' }
        }
    }
    [pscustomobject]@{
        Action=$action; Acquisitions=$captures; PreflightFailures=$preflight; Passed=$passed
        Technical=$technical
        Seconds=$seconds; Bytes=$bytes; HumanRetries=$human; DiagnosticRetries=$diagnostics
    }
}

# Planning gate only. No focus manipulation, input recording or automatic restoration.
function Get-BoundedReadiness {
    param([ValidateSet('Offline','Background','Foreground','Attended')][string]$Mode,
        [string]$Reason, [Nullable[long]]$IdleMilliseconds, [switch]$NoticeGiven,
        [object[]]$Checks, [switch]$Rehearsed, [switch]$Ready)
    $seconds = 0
    $instructions = @()
    if ($Mode -eq 'Attended') {
        if (!$Checks) { throw 'Declare attended observations.' }
        foreach ($check in $Checks) {
            if (!$check.Group -or $check.Group -ne $Checks[0].Group -or $check.Mode -ne 'Attended' -or
                !$check.Reason -or !$check.Action -or !$check.Stop -or $check.Seconds -notin 1..60) {
                throw 'Specify timing and stop conditions. Keep dependent checks separate.'
            }
            $seconds += $check.Seconds
            $instructions += "$($check.Action) for $($check.Seconds)s. Stop on $($check.Stop)."
        }
    }
    $action = if ($Mode -eq 'Offline') { 'Proceed' }
    elseif ($Mode -eq 'Foreground' -and [string]::IsNullOrWhiteSpace($Reason)) { throw 'Justify foreground.' }
    elseif ($Mode -eq 'Attended' -and !$Rehearsed) { 'Rehearse' }
    elseif (!$NoticeGiven) { 'Announce' }
    elseif ($Mode -eq 'Attended' -and !$Ready) { 'AwaitReadiness' }
    else { Get-TrialDecision -RequiresForeground:($Mode -eq 'Foreground') -IdleMilliseconds $IdleMilliseconds }
    [pscustomobject]@{ Action=$action; Seconds=$seconds; Instructions=$instructions }
}

function Get-BoundedPreflight($Volume, $Output, $Report) {
    $required = $Volume.MinimumFreeBytes + $Volume.CommitmentBytes
    if ($null -ne $Report) {
        $category='Configuration'
        $expected='No FFREPORT output outside the trial'
        $actual='FFREPORT present'
    } elseif ($Volume.Capacity.AvailableBytes -lt $required) {
        $category='Capacity'
        $expected=$required
        $actual=$Volume.Capacity.AvailableBytes
    } else { return }
    [pscustomobject]@{
        Stage='preflight'; Expected=$expected; Actual=$actual; Category=$category; Attempted=$false
        Released=$true; SaveSubmitted=$false; CommitmentBytes=$Volume.CommitmentBytes; Evidence=$Output
    }
}

# One freshly confirmed coordinator turn per invocation. Never loop around a product save.
function Invoke-BoundedStep {
    param([guid]$Batch, [string[]]$Scenario, [string]$Reason, [string]$Turn,
        [switch]$NoticeGiven, [switch]$Confirmed, [ValidateLength(1,512)][string]$Correction,
        [ValidateLength(1,512)][string]$Diagnosis)
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $plan = Get-BoundedBatch $Batch $Scenario $Reason
    $gate = Get-BoundedReadiness $plan.Mode -NoticeGiven:$NoticeGiven
    if ($gate.Action -ne 'Proceed' -or !$Confirmed) { throw 'Verify notice, permissions, holds and exclusive turn.' }
    $retry = $plan.Decision.Action
    if ($retry -eq 'Investigate' -and $plan.Decision.Technical) {
        if ([string]::IsNullOrWhiteSpace($Diagnosis)) { throw 'Record a technical diagnosis before a fresh scenario.' }
    } elseif ($retry -in 'Complete','Exhausted','Stop','Suspend','Investigate') { throw "Batch halted ($retry)." }
    if ($retry -ne 'Proceed' -and [string]::IsNullOrWhiteSpace($Correction)) {
        throw "Record the correction or additional observation for $retry."
    }
    if ($retry -eq 'RetryWhenIdle' -and (Get-TrialDecision -RequiresForeground -IdleMilliseconds (
        Get-TrialForeground).IdleMilliseconds) -ne 'Proceed') { throw 'Wait for idle.' }
    if (![IO.Path]::IsPathFullyQualified($Turn) -or ![IO.File]::Exists($Turn) -or
        [IO.File]::Exists("$Turn.used") -or (Get-Item -LiteralPath $Turn).Length -gt 8192) {
        throw 'Fresh coordinator receipt required.'
    }
    if ((Split-Path $Turn) -cne (Get-BoundedScope)) { throw 'Invalid receipt scope.' }
    $lease = [IO.File]::Open("$Turn.running",'OpenOrCreate','ReadWrite','None')
    try {
        Invoke-ConfirmedStep $plan $Turn $Correction $Diagnosis $clock -Confirmed:$Confirmed -NoticeGiven:$NoticeGiven
    } finally { $lease.Dispose() }
}

function Invoke-ConfirmedStep($plan,$Turn,$Correction,$Diagnosis,$clock,[switch]$Confirmed,[switch]$NoticeGiven) {
    if (!$Confirmed -or !$NoticeGiven) { throw 'Executor confirmation required.' }
    $Batch = $plan.Batch
    $Scenario = $plan.Scenario
    $retry = $plan.Decision.Action
    $approvalId = [IO.Path]::GetFileNameWithoutExtension($Turn)
    $admission = Invoke-TurnUpdate {
        Assert-CurrentTurn $approvalId Confirmed
        if ($current.Receipt -cne $Turn -or $current.Owner -ne $actor -or $current.Batch -ne $Batch -or
            $current.ReceiptHash -cne (Get-FileHash -LiteralPath $Turn).Hash) { throw 'Changed receipt.' }
        $current
    }
    $approval = Read-BoundedRecord $Turn
    $output = $plan.Output
    if ($approval.Output -cne $output -or $approval.Owner -ne $env:CODEX_THREAD_ID -or
        $approval.Scenario -cne $Scenario[$plan.Decision.Passed] -or $approval.Host -cne [Environment]::MachineName -or
        !$approval.Authorized -or !$approval.ResourcesChecked -or !$approval.NoticeGiven -or !$approval.HoldsChecked -or !$approval.Reviewed -or
        [DateTimeOffset]$approval.ExpiresUtc -lt [DateTimeOffset]::UtcNow.AddSeconds(90)) {
        throw 'Receipt no longer covers this attempt.'
    }
    # Claim the attempt before refreshing volatile inputs. An interrupted refresh
    # blocks handoff until reconciled, even if no volume estimate was available.
    Invoke-TurnUpdate {
        Assert-CurrentTurn $approvalId Confirmed
        $current.Phase = 'Issued'
        $current | Add-Member -NotePropertyName ExecutorConfirmedUtc -NotePropertyValue ([datetime]::UtcNow)
        Write-BoundedRecord "$output.issued.json" @{ Turn=$Turn; StartedUtc=[DateTime]::UtcNow; Output=$output }
    }
    $category = 'Configuration'
    try {
        $basis = $admission.Basis | ConvertFrom-Json
        foreach ($binary in $basis.Binaries) {
            if ((Get-FileHash -LiteralPath $binary.File).Hash -cne $binary.Hash) { throw 'Reviewed binary changed.' }
        }
        $plan = Get-BoundedPreview $plan
        if ((Get-ReviewBasis $plan $admission.PermissionScope $Correction $Diagnosis) -cne $admission.Basis) {
            throw 'Renew review for changed scope.'
        }
        $preview = $plan.Preview
        if ($approval.Revision -cne $preview.Revision -or $approval.Build -ne $preview.Build) {
            throw 'Receipt no longer covers this build.'
        }
        $worker = Get-BoundedWorker
        if ($preview.Scenario -eq 'audio-save') {
            & $worker --bounded-recording-audio-readiness | Out-Host
            if ($LASTEXITCODE -ne 0) {
                $category = 'Contention'
                throw 'Defer audio-save until host and endpoint readiness are confirmed.'
            }
        }
        if ($clock.Elapsed.TotalSeconds -gt 10) { throw 'Refresh the expired preflight.' }
    } catch {
        $bytes = 1GB * $plan.Costs[$plan.Decision.Passed]
        $result = [pscustomobject]@{
            Stage='preflight'; Expected='Current reviewed build and ready host within ten seconds'
            Actual=$_.Exception.Message; Category=$category; Attempted=$false; Released=$true
            SaveSubmitted=$false; CommitmentBytes=$bytes; Evidence=$output; Retry=$retry
            TotalSeconds=$clock.Elapsed.TotalSeconds
        }
        Write-BoundedCheckpoint $plan $result $Correction $Turn $Diagnosis $bytes $approval.Revision
        return Get-BoundedDecision ($plan.History + @($result)) $Scenario.Count 1GB $plan.Costs
    }
    Write-BoundedCheckpoint $plan $null $Correction $Turn $Diagnosis
    $volume = $preview.Volumes[0]
    $result = Get-BoundedPreflight $volume $output $env:FFREPORT
    if (!$result) {
        Invoke-TurnUpdate {
            Assert-CurrentTurn $approvalId Issued
            $current.Phase = 'Launching'
        }
        if ($preview.Scenario -eq 'audio-save') {
            # A render thread can outlive a failed constructor. Check controller
            # exit independently and never infer a ledger release from it.
            $start = [Diagnostics.ProcessStartInfo]::new($worker)
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            foreach ($arg in '--bounded-recording-run',$output,$preview.Scenario,'--reviewed-turn',$Turn,'--notice-given') {
                $start.ArgumentList.Add($arg)
            }
            $controller = [Diagnostics.Process]::Start($start)
            try {
                $pidExpected = $controller.Id
                if (!$controller.WaitForExit(70000) -or !$controller.HasExited) {
                    throw "Unconfirmed audio controller exit for PID $pidExpected. Retain the turn."
                }
                $exit = $controller.ExitCode
            } finally { $controller.Dispose() }
        } else {
            & $worker --bounded-recording-run $output $preview.Scenario --reviewed-turn $Turn --notice-given | Out-Host
            $exit = $LASTEXITCODE
        }
        $result = [IO.File]::ReadAllText("$output/manifest.json") | ConvertFrom-Json
        if ($preview.Scenario -eq 'audio-save') {
            if ($result.controller -ne $pidExpected -or $result.renderClosed -isnot [bool] -or !$result.renderClosed) {
                throw 'Unconfirmed playback closure. Retain the turn and reconcile the reservation.'
            }
            $result | Add-Member -NotePropertyName ControllerExited -NotePropertyValue $true
        }
        if ($result.turn.Turn -ne $approval.Turn -or $result.evidence -cne $output -or
            $result.scenario -cne $preview.Scenario -or $result.CommitmentBytes -ne $volume.CommitmentBytes -or
            ($result.category -eq 'Passed') -ne ($exit -eq 0)) { throw 'Reconcile worker and manifest.' }
    }
    $result | Add-Member -NotePropertyName Retry -NotePropertyValue $retry
    $result | Add-Member -Force -NotePropertyName TotalSeconds -NotePropertyValue $clock.Elapsed.TotalSeconds
    Write-BoundedRecord "$output.result.json" $result
    Get-BoundedDecision ($plan.History + @($result)) $Scenario.Count 1GB $plan.Costs
}
. "$PSScriptRoot/bounded-coordination.ps1"
