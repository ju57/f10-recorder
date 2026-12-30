$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/bounded-execution.ps1"

function Expect-Refusal([scriptblock]$Action, [string]$Reason) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -like "*$Reason*") { return }
        throw
    }
    throw "Accepted $Reason"
}

$batch = [guid]::NewGuid()
$why = 'Verify repeated private warm-up saves in separate sessions'
$plan = Get-BoundedSequence -Batch $batch -Scenario active-save,active-save -Reason $why
if ($plan.CaptureSeconds -ne 60 -or $plan.Saves -ne 2 -or $plan.CommitmentBytes -lt 2*900MB -or
    $plan.Mode -ne 'Background' -or (Test-Path $plan.Output)) { throw 'Incorrect combined preview' }
$audio = Get-BoundedSequence $batch audio-save 'Verify synchronized playback after shutdown'
if (!$audio.Preview.Audio -or $audio.Preview.Acquisitions -ne 1 -or $audio.Saves -ne 1 -or
    $audio.Preview.RunArguments[2] -cne 'audio-save' -or (Test-Path $audio.Output)) {
    throw 'Incorrect standalone audio preview'
}
$desktop = & (Get-BoundedWorker) --bounded-recording-plan $plan.Output desktop-save | ConvertFrom-Json
if ($desktop.Desktop.Ready) {
    $b3 = Get-BoundedSequence $batch desktop-save $why
    if ($b3.Preview.Scenario -ne 'desktop-save' -or $b3.Saves -ne 1 -or $b3.Mode -ne 'Background') {
        throw 'Incorrect Desktop preview'
    }
} else {
    Expect-Refusal { Get-BoundedSequence $batch desktop-save $why } 'Desktop host unavailable'
}
Expect-Refusal { Get-BoundedSequence $batch active-save,microphone $why } 'unsupported'
Expect-Refusal { Get-BoundedSequence $batch (@('active-save')*4) $why } 'limit'

# Simulate a host disappearing after approval. No controller or endpoint is touched.
& {
    $isolated = [IO.Directory]::CreateDirectory((Join-Path $PWD "artifacts/check-$([guid]::NewGuid())")).FullName
    function Get-BoundedScope { $isolated }
    $workerPath = Get-BoundedWorker
    function Get-BoundedWorker {
        if ($missing) { throw 'Desktop host unavailable' }
        $workerPath
    }
    $issued = [guid]::NewGuid()
    $missing = $true
    Expect-Refusal { Get-BoundedSequence $issued desktop-save $why } 'Desktop host unavailable'
    $original = $env:CODEX_THREAD_ID
    try {
        $env:CODEX_THREAD_ID = [guid]::NewGuid()
        $owner = $env:CODEX_THREAD_ID
        foreach ($index in 0..2) {
            $missing = $false
            $draft = New-BoundedTurn $issued active-save $why $owner -Assignment Standalone
            $output = $draft.Output
            if (!$draft.Review) {
                if ($index) { throw 'Repeated unchanged review.' }
                Set-BoundedReview $draft.Turn Approved 'Offline host disappearance' -Reviewer ([guid]::NewGuid())
            }
            $receipt = Confirm-BoundedTurn $draft.Turn -Authorized -HoldsChecked -ResourcesChecked -NoticeGiven
            $missing = $true
            $next = Invoke-BoundedStep $issued active-save $why -Turn $receipt -NoticeGiven -Confirmed -Correction 'Rechecked host'
            Stop-BoundedTurn $draft.Turn -ShutdownConfirmed
            Close-BoundedTurn $draft.Turn -Release
            if ($next.PreflightFailures -ne $index+1 -or $next.Acquisitions -or $next.Seconds -le 0 -or
                $next.Bytes -ne ($index+1)*1GB -or (Test-Path $output)) { throw 'Lost issued preflight.' }
        }
        if ($next.Action -ne 'Exhausted') { throw 'Unlimited issued preflights.' }
        Expect-Refusal { Invoke-BoundedStep $issued active-save $why -Turn $receipt -NoticeGiven -Confirmed } 'Exhausted'
    } finally { $env:CODEX_THREAD_ID = $original }
}

# A failed preflight consumes elapsed time and storage but no acquisition.
function New-Observation($category, $acquired, $seconds=12) {
    [pscustomobject]@{
        Category=$category; Attempted=$acquired; TotalSeconds=$seconds; CommitmentBytes=1GB
        Released=$true; Retry='None'; Evidence="fixture-$category"; SaveSubmitted=$false
    }
}
$capacity = New-Observation Capacity $false
$human = New-Observation Human $true
$pass = New-Observation Passed $true
$history = @($capacity,$human) | ConvertTo-Json | ConvertFrom-Json
$next = Get-BoundedDecision $history 1 1GB
if ($next.Action -ne 'RetryWhenIdle' -or $next.PreflightFailures -ne 1 -or $next.Acquisitions -ne 1 -or
    $next.Seconds -ne 24 -or $next.Bytes -ne 2GB) { throw 'Incorrect handoff' }
if ((Get-BoundedDecision @($capacity,$capacity,$capacity) 1 1GB).Action -ne 'Exhausted' -or
    (Get-BoundedDecision @($human,$human,$human) 1 1GB).Action -ne 'Exhausted' -or
    (Get-BoundedDecision @($capacity,$human,$pass) 1 1GB).Action -ne 'Complete') { throw 'Budget mismatch' }
$unknown = New-Observation Inconclusive $null
if ((Get-BoundedDecision @($unknown) 1 1GB).Action -ne 'Stop') { throw 'Unknown producer state' }
$human.SaveSubmitted=$true
if ((Get-BoundedDecision @($human) 1 1GB).Action -ne 'Investigate') { throw 'Retried failed product save' }

$checks = @(
    @{ Mode='Attended'; Reason='Physical observation'; Seconds=8; Action='Observe banner'; Stop='Dismissal'; Group='UI' },
    @{ Mode='Attended'; Reason='Physical observation'; Seconds=5; Action='Observe status'; Stop='Stable'; Group='UI' })
if ((Get-BoundedReadiness Offline).Action -ne 'Proceed' -or
    (Get-BoundedReadiness Background -IdleMilliseconds 0 -NoticeGiven).Action -ne 'Proceed' -or
    (Get-BoundedReadiness Foreground -Reason 'Requires focus' -IdleMilliseconds 0 -NoticeGiven).Action -ne 'Wait' -or
    (Get-BoundedReadiness Foreground -Reason 'Requires focus' -IdleMilliseconds 6000).Action -ne 'Announce' -or
    (Get-BoundedReadiness Foreground -Reason 'Requires focus' -IdleMilliseconds 6000 -NoticeGiven).Action -ne 'Proceed' -or
    (Get-BoundedReadiness Attended -Checks $checks).Action -ne 'Rehearse') { throw 'Incorrect effects gate' }
$group = Get-BoundedReadiness Attended -Checks $checks -Rehearsed -NoticeGiven
if ($group.Action -ne 'AwaitReadiness' -or $group.Seconds -ne 13 -or $group.Instructions.Count -ne 2) {
    throw 'Missing grouped instructions'
}
$checks[1].Group='Dependent'
Expect-Refusal { Get-BoundedReadiness Attended -Checks $checks -Rehearsed } 'separate'

# Rehearse a capacity refusal and successful correction using the real preview and retained journal.
function Save-Fixture($plan,$row) {
    $row.Evidence = $plan.Output
    $row.CommitmentBytes = $plan.Preview.Volumes[0].CommitmentBytes
    Write-BoundedCheckpoint $plan $row
}
Save-Fixture $plan $capacity
$resume = Get-BoundedSequence $batch active-save,active-save $why
if ($resume.Decision.Action -ne 'ReassessStorage' -or $resume.Output -eq $plan.Output) { throw 'Lost refusal' }
Expect-Refusal { Get-BoundedSequence $batch active-save $why } 'changed'
Expect-Refusal { Save-Fixture $plan $pass } 'exists'
Save-Fixture $resume $pass
$remaining = Get-BoundedSequence $batch active-save,active-save $why
if ($remaining.Decision.Passed -ne 1 -or $remaining.Decision.Acquisitions -ne 1) { throw 'Lost success' }
Write-BoundedCheckpoint $remaining $null
Expect-Refusal { Get-BoundedSequence $batch active-save,active-save $why } 'incomplete'

$single = [guid]::NewGuid()
$preview = Get-BoundedSequence $single active-save $why
Expect-Refusal { Invoke-BoundedStep $single active-save $why -Turn 'missing' } 'notice'
Expect-Refusal { Invoke-BoundedStep $single active-save $why -Turn 'missing' -NoticeGiven -Confirmed } 'receipt'
if (Test-Path "$($preview.Output).attempt.json") { throw 'Consumed a turn without approval.' }
$failure = New-Observation Inconclusive $true
$failure.SaveSubmitted = $true
$failure | Add-Member -NotePropertyMembers @{ Stage='retained-save'; Verdict='failed' }
if ((Get-BoundedDecision @($failure) 1 1GB).Action -ne 'Investigate') { throw 'Legacy failed save retried' }
$failure.Stage = 'audio and video timing'
if (!(Get-BoundedDecision @($failure) 1 1GB).Technical) { throw 'Legacy failed audio export retried' }
$failure.Category = 'Technical'
$failure.Stage = 'save'
Save-Fixture $preview $failure
$restart = Get-BoundedSequence $single active-save $why
if ($restart.Decision.Action -ne 'Investigate' -or $restart.Output -eq $preview.Output) { throw 'Lost save failure' }
$request = @{ Batch=$single; Scenario='active-save'; Reason=$why; NoticeGiven=$true; Confirmed=$true; Turn='missing' }
Expect-Refusal { Invoke-BoundedStep @request -Correction 'new build' } 'diagnosis'
Expect-Refusal { Invoke-BoundedStep @request -Diagnosis 'offline worker' } 'correction'
Expect-Refusal { Invoke-BoundedStep @request -Diagnosis 'offline worker' -Correction 'verified worker fix' } 'receipt'
if (Test-Path "$($restart.Output).attempt.json") { throw 'Consumed unconfirmed retry.' }
$corrected = New-Observation Passed $true
$corrected.Evidence = $restart.Output
$corrected.CommitmentBytes = $restart.CommitmentBytes
$corrected.Retry = 'Investigate'
Write-BoundedCheckpoint $restart $corrected 'verified worker fix' 'offline-fixture' 'offline worker'
$completed = Get-BoundedSequence $single active-save $why
$record = Read-BoundedRecord "$($restart.Output).attempt.json"
if ($record.Diagnosis -ne 'offline worker' -or $record.Correction -ne 'verified worker fix' -or
    $completed.Decision.Action -ne 'Complete' -or $completed.Decision.Acquisitions -ne 2 -or
    $completed.Decision.Seconds -ne 24 -or $completed.Decision.Bytes -ne 2*$restart.CommitmentBytes -or
    $completed.History[0].Category -ne 'Technical') { throw 'Lost diagnosis, evidence or retry charges.' }
$refused = New-Observation Inconclusive $false
$refused | Add-Member -NotePropertyMembers @{ RestorationAttempted=$false; Acquisitions=0 }
$early = Get-BoundedDecision @($refused) 1 1GB
if ($early.Action -ne 'Diagnose' -or $early.PreflightFailures -ne 1 -or $early.Acquisitions -ne 0 -or
    (Get-BoundedDecision @($capacity,$capacity,$refused) 1 1GB).Action -ne 'Exhausted' -or
    (Get-BoundedDecision @($failure,$failure,$failure) 1 1GB).Action -ne 'Exhausted' -or
    (Get-BoundedDecision @($failure,$failure) 1 1GB @(2)).Action -ne 'Exhausted') {
    throw 'Correction bypassed preflight or acquisition limits.'
}
$expensive = New-Observation Technical $true
$expensive.CommitmentBytes = 2GB
if ((Get-BoundedDecision @($capacity,$capacity,$expensive,$expensive) 1 1GB).Action -ne 'Exhausted' -or
    (Get-BoundedDecision @((New-Observation Technical $true 91)) 1 1GB).Action -ne 'Stop') {
    throw 'Correction bypassed storage or time limits.'
}
$broken = New-Observation Safety $true
if ((Get-BoundedDecision @($broken) 1 1GB).Acquisitions -ne 1) { throw 'Lost a stopped producer' }

Expect-Refusal { Get-BoundedSequence $batch window-interruption,window-interruption $why } 'limit'
Expect-Refusal { Get-BoundedSequence $batch desktop-warning,window-interruption $why } 'limit'
Expect-Refusal { Get-BoundedSequence $batch active-save,audio-save $why } 'separate'
$twice = New-Observation Passed $true
$twice | Add-Member -NotePropertyName Acquisitions -NotePropertyValue 2
if ((Get-BoundedDecision @($twice) 1 2GB).Acquisitions -ne 2) { throw 'Restoration not charged' }

# Exercise a real sharing violation, then recover without repeating a worker launch.
$locked = [IO.File]::Open("$($plan.Output).result.json",'Open','Read','None')
try {
    Expect-Refusal { Get-BoundedSequence $batch active-save,active-save $why } 'contention'
} finally { $locked.Dispose() }
$held = [IO.File]::Open("$($plan.Output).result.json",'Open','Read','None')
try {
    $release = [PowerShell]::Create()
    [void]$release.AddScript('param($handle) Start-Sleep -Milliseconds 180; $handle.Dispose()').AddArgument($held)
    $pending = $release.BeginInvoke()
    Expect-Refusal { Get-BoundedSequence $batch active-save,active-save $why } 'incomplete'
    $release.EndInvoke($pending)
} finally {
    $held.Dispose()
    $release.Dispose()
}

$low = $preview.Preview.Volumes[0] | ConvertTo-Json -Depth 10 | ConvertFrom-Json
$low.Capacity.AvailableBytes = $low.MinimumFreeBytes
$denial = Get-BoundedPreflight $low $preview.Output $null
if ($denial.Category -ne 'Capacity' -or $denial.Attempted) { throw 'Capacity preflight' }
$low.Capacity.AvailableBytes += $low.CommitmentBytes
if ((Get-BoundedPreflight $low $preview.Output 'unsafe').Category -ne 'Configuration') { throw 'Unsafe environment' }
if (Get-BoundedPreflight $low $preview.Output $null) { throw 'Corrected inputs still refused' }
$partial = New-Observation Inconclusive $true
$partial | Add-Member -NotePropertyName RestorationAttempted -NotePropertyValue $null
if ((Get-BoundedDecision @($partial) 1 1GB).Action -ne 'Stop') { throw 'Unconfirmed restoration' }
$noEvidence = New-Observation Inconclusive $true
$noEvidence.Retry='Diagnose'
if ((Get-BoundedDecision @($noEvidence) 1 1GB).Action -ne 'Investigate') { throw 'Repeated diagnosis' }
Write-Output 'Passed bounded sequence, readiness, intervention, handoff, preflight and checkpoint contention checks.'
