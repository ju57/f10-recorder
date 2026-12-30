$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/bounded-execution.ps1"

function Assert-Blocked([scriptblock]$Action, $Message) {
    try { & $Action | Out-Null }
    catch {
        if ($_.Exception.Message -like "*$Message*") { return }
        throw
    }
    throw "Expected refusal for $Message"
}

# Substitute only external boundaries. Never claim the shared host in a rehearsal.
$directory = [IO.Directory]::CreateDirectory((Join-Path $PWD "artifacts/check-$([guid]::NewGuid())")).FullName
function Get-BoundedScope { $directory }
$executor = [guid]::NewGuid()
$coordinator = [guid]::NewGuid()
$reviewer = [guid]::NewGuid()
$batch = [guid]::NewGuid()
$why = 'Observe acquisition during save'
$report = $env:FFREPORT
$env:FFREPORT = 'offline-only'
$original = $env:CODEX_THREAD_ID
try {
    $env:CODEX_THREAD_ID = $executor
    Assert-Blocked { New-BoundedTurn $batch active-save $why $executor -Assignment Delegated } 'coordinator'
    $draft = New-BoundedTurn $batch active-save $why $executor -Assignment Standalone
    Assert-Blocked { New-BoundedTurn ([guid]::NewGuid()) active-save $why $executor -Assignment Standalone } 'occupied'
    if ((Get-BoundedTurn).Turn -ne $draft.Turn) { throw 'Lost the active turn.' }
    Assert-Blocked { Set-BoundedReview $draft.Turn Approved 'Meets plan' -Reviewer $executor } 'independent'
    Set-BoundedReview $draft.Turn Approved 'Acquisition witness and shutdown reviewed' -Reviewer $reviewer
    $env:CODEX_THREAD_ID = $executor
    Assert-Blocked { Confirm-BoundedTurn $draft.Turn -Authorized -NoticeGiven } 'holds'
    $receipt = Confirm-BoundedTurn $draft.Turn -Authorized -NoticeGiven -HoldsChecked -ResourcesChecked
    if ((Read-BoundedRecord $receipt).Turn -ne $draft.Turn) { throw 'Wrong receipt' }
    Assert-Blocked { Close-BoundedTurn $draft.Turn -Release } 'shutdown'
    Stop-BoundedTurn $draft.Turn -Cancelled
    Close-BoundedTurn $draft.Turn -Release
    $retry = New-BoundedTurn $batch active-save $why $executor -Assignment Standalone
    if ($retry.Review.Turn -ne $draft.Turn -or $retry.Turn -eq $draft.Turn) { throw 'Review reuse failed.' }
    Assert-Blocked { Invoke-BoundedStep $batch active-save $why -Turn $receipt -NoticeGiven -Confirmed } 'stale'
    $second = Confirm-BoundedTurn $retry.Turn -Authorized -NoticeGiven -HoldsChecked -ResourcesChecked
    $decision = Invoke-BoundedStep $batch active-save $why -Turn $second -NoticeGiven -Confirmed
    $status = Get-BoundedTurn
    if ($decision.PreflightFailures -ne 1 -or $status.Outcome -ne 'Configuration' -or
        $status.ReleaseReady -or $status.Observation.Actual -ne 'FFREPORT present') { throw 'Incorrect preflight status.' }
    Stop-BoundedTurn $retry.Turn -ShutdownConfirmed
    Close-BoundedTurn $retry.Turn -Release
    $delegated = [guid]::NewGuid()
    $env:CODEX_THREAD_ID = $coordinator
    $next = New-BoundedTurn $batch active-save $why $delegated -Assignment Delegated
    if ($next.Review) { throw 'Changed executor inherited review.' }
    Assert-Blocked { Stop-BoundedTurn $next.Turn -Cancelled } 'executor'
    $env:CODEX_THREAD_ID = $delegated
    Stop-BoundedTurn $next.Turn -Cancelled
    Assert-Blocked { Close-BoundedTurn $next.Turn -Release } 'coordinator'
    $env:CODEX_THREAD_ID = $coordinator
    Close-BoundedTurn $next.Turn -Release
    $env:CODEX_THREAD_ID = $delegated
    Assert-Blocked { New-BoundedTurn $batch active-save $why $delegated -Assignment Standalone } 'reassignment'
    $env:CODEX_THREAD_ID = $coordinator
    foreach ($elapsed in 19,91) {
        $fresh = [guid]::NewGuid()
        $live = New-BoundedTurn $fresh active-save $why $delegated -Assignment Delegated
        Set-BoundedReview $live.Turn Approved 'Offline interrupted launch' -Reviewer $reviewer
        $env:CODEX_THREAD_ID = $coordinator
        $issued = Confirm-BoundedTurn $live.Turn -Authorized -NoticeGiven -HoldsChecked -ResourcesChecked
        $env:CODEX_THREAD_ID = $delegated
        # Crash fixture after manifest publication and before the PowerShell result.
        $out = $live.Output
        $plan = Get-BoundedSequence $fresh active-save $why
        Write-BoundedCheckpoint $plan $null '' $issued ''
        $checkpoint = Join-Path $directory "bounded-$([Environment]::MachineName).json"
        $snapshot = Read-BoundedRecord $checkpoint
        $snapshot.Active.Phase = 'Launching'
        $snapshot | ConvertTo-Json -Depth 24 | Set-Content -LiteralPath $checkpoint
        $null = [IO.Directory]::CreateDirectory($out)
        $approval = Read-BoundedRecord $issued
        Write-BoundedRecord "$issued.used" $approval
        $run = 'active-save-' + $live.Turn.ToString('N')
        $other = @{ run='another'; owner=$delegated }
        $ours = @{ run=$run; owner=$delegated }
        $ledger = @($other,$ours)
        function Get-BoundedReservations { $ledger }
        $reservation = @{ run=$run; owner=$delegated; reserved=$true; volumes=@{ disk=@{ committed=1 } } }
        Write-BoundedRecord "$out/reservation.json" $reservation
        Write-BoundedRecord "$out/release.json" @{ run=$run; owner=$delegated; released=$true }
        Write-BoundedRecord "$out/released-status.json" @{ active=@($other) }
        Write-BoundedRecord "$out/manifest.json" @{
            turn=$approval; owner=$delegated; evidence=$out; scenario='active-save'; stage='save'
            category='Technical'; attempted=$true; acquisitions=1; saveSubmitted=$true; released=$true
            controller=$PID; controllerStartedUtcTicks=(Get-Process -Id $PID).StartTime.ToUniversalTime().Ticks;
            renderClosed=$true; totalSeconds=$elapsed; retainedBytes=100
            peakObservedBytes=150; commitmentBytes=$plan.CommitmentBytes
        }
        if ((Get-BoundedTurn).Outcome -ne 'Technical') { throw 'Lost manifest after interruption.' }
        Assert-Blocked { Stop-BoundedTurn $live.Turn -ShutdownConfirmed -Recover } 'reservation'
        $ledger = @($other)
        Assert-Blocked { Stop-BoundedTurn $live.Turn -ShutdownConfirmed -Recover } 'commitment'
        $reservation.volumes.disk.committed = $plan.CommitmentBytes
        $reservation | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$out/reservation.json"
        Assert-Blocked { Stop-BoundedTurn $live.Turn -ShutdownConfirmed -Recover } 'process'
        # Simulate the recorded controller exiting and Windows recycling its PID.
        $manifest = Read-BoundedRecord "$out/manifest.json"
        if ($elapsed -eq 19) { $manifest.controllerStartedUtcTicks -= [TimeSpan]::TicksPerMinute }
        else { $manifest.controller = [int]::MaxValue }
        $manifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath "$out/manifest.json"
        Assert-Blocked { Stop-BoundedTurn $live.Turn -ShutdownConfirmed } 'recover'
        Stop-BoundedTurn $live.Turn -ShutdownConfirmed -Recover
        if (!(Get-BoundedTurn).ReleaseReady) { throw 'Unrelated reservation blocked release.' }
        $env:CODEX_THREAD_ID = $coordinator
        $result = Read-BoundedRecord "$out.result.json"
        $result.acquisitions = 0
        $result | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath "$out.result.json"
        Assert-Blocked { Close-BoundedTurn $live.Turn -Release } 'manifest'
        $result.acquisitions = 1
        $result | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath "$out.result.json"
        Close-BoundedTurn $live.Turn -Release
        $resume = Get-BoundedSequence $fresh active-save $why
        if ($elapsed -gt 90) {
            if ($resume.Decision.Action -ne 'Stop' -or $resume.Decision.Seconds -ne 91) { throw 'Lost overrun.' }
            continue
        }
        if (!$resume.Decision.Technical -or $resume.Decision.Acquisitions -ne 1) { throw 'Lost interrupted budget.' }
        Assert-Blocked { New-BoundedTurn $fresh active-save $why $delegated -Assignment Delegated } 'diagnosis'
        $repair = New-BoundedTurn $fresh active-save $why $delegated -Assignment Delegated -Diagnosis 'offline fault' -Correction 'fix'
        if ($repair.Review) { throw 'Technical repair inherited review.' }
        $env:CODEX_THREAD_ID = $delegated
        Stop-BoundedTurn $repair.Turn -Cancelled
        $env:CODEX_THREAD_ID = $coordinator
        Close-BoundedTurn $repair.Turn -Release
    }
    $env:CODEX_THREAD_ID = $executor
    $expanded = New-BoundedTurn $batch active-save $why $executor -Assignment Standalone -PermissionScope 'changed'
    if ($expanded.Review) { throw 'Scope expansion inherited review.' }
    Set-BoundedReview $expanded.Turn Approved 'Changed scope checked' -Reviewer $reviewer
    $env:CODEX_THREAD_ID = $executor
    $path = Confirm-BoundedTurn $expanded.Turn -Authorized -NoticeGiven -HoldsChecked -ResourcesChecked
    Add-Content -LiteralPath $path ' '
    Assert-Blocked { Invoke-BoundedStep $batch active-save $why -Correction 'configuration' -Turn $path -Confirmed -NoticeGiven } 'changed receipt'
    Stop-BoundedTurn $expanded.Turn -Cancelled
    Close-BoundedTurn $expanded.Turn -Release
    $draft = New-BoundedTurn $batch active-save $why $executor -Assignment Standalone -PermissionScope 'changed'
    $issued = Confirm-BoundedTurn $draft.Turn -Authorized -NoticeGiven -HoldsChecked -ResourcesChecked
    # Interruption between exclusive issue creation and checkpoint publication.
    Write-BoundedRecord "$($draft.Output).issued.json" @{ Turn=$issued; Output=$draft.Output; StartedUtc=[datetime]::UtcNow }
    Assert-Blocked { Stop-BoundedTurn $draft.Turn -Cancelled } 'shutdown'
    Stop-BoundedTurn $draft.Turn -Recover -ShutdownConfirmed
    Close-BoundedTurn $draft.Turn -Release
    if ((Get-BoundedSequence $batch active-save $why).Decision.PreflightFailures -ne 2) { throw 'Lost interrupted preflight.' }
    $snapshot = Read-BoundedRecord $checkpoint
    $previousOutput = $snapshot.Active.Output
    $snapshot.Active.Output = Join-Path $directory "$batch-1"
    $snapshot | ConvertTo-Json -Depth 24 | Set-Content -LiteralPath $checkpoint
    Assert-Blocked { New-BoundedTurn $batch active-save $why $executor -Assignment Standalone } 'checkout'
    $snapshot.Active.Output = $previousOutput
    $snapshot | ConvertTo-Json -Depth 24 | Set-Content -LiteralPath $checkpoint
    $first = [guid]::NewGuid()
    $env:CODEX_THREAD_ID = $coordinator
    $pending = New-BoundedTurn $first active-save $why $delegated -Assignment Delegated
    $env:CODEX_THREAD_ID = $delegated
    Assert-Blocked { Set-BoundedCoordinator $pending.Turn $delegated -Reassignment 'parent lost' } 'self'
    $replacement = [guid]::NewGuid()
    Set-BoundedCoordinator $pending.Turn $replacement -Reassignment 'Owner explicitly designated replacement'
    Stop-BoundedTurn $pending.Turn -Cancelled
    $env:CODEX_THREAD_ID = $coordinator
    Assert-Blocked { Close-BoundedTurn $pending.Turn -Release } 'coordinator'
    $env:CODEX_THREAD_ID = $replacement
    Close-BoundedTurn $pending.Turn -Release

    $env:CODEX_THREAD_ID = $executor
    $changed = New-BoundedTurn $batch active-save $why $executor -Assignment Standalone -PermissionScope 'expanded again'
    if ($changed.Review) { throw 'Reused review for expanded permissions.' }
    Set-BoundedReview $changed.Turn Rejected 'Isolation unclear' -Reviewer $reviewer
    Assert-Blocked {
        Confirm-BoundedTurn $changed.Turn -Authorized -NoticeGiven -HoldsChecked -ResourcesChecked
    } 'review'
    Stop-BoundedTurn $changed.Turn -Cancelled
    Close-BoundedTurn $changed.Turn -Release

    # Exercise B3 when its matching host is available. FFREPORT prevents execution.
    $desktopBatch = [guid]::NewGuid()
    $preview = & (Get-BoundedWorker) --bounded-recording-plan (Join-Path $directory 'preview') desktop-save |
        ConvertFrom-Json
    if ($LASTEXITCODE) { throw 'Desktop preview failed.' }
    if ($preview.Desktop.Ready) {
        $desktop = New-BoundedTurn $desktopBatch desktop-save $why $executor -Assignment Standalone
        Set-BoundedReview $desktop.Turn Approved 'Offline Desktop preflight' -Reviewer $reviewer
        $receipt = Confirm-BoundedTurn $desktop.Turn -Authorized -NoticeGiven -HoldsChecked -ResourcesChecked
        $result = Invoke-BoundedStep $desktopBatch desktop-save $why -Turn $receipt -NoticeGiven -Confirmed
        if ($result.PreflightFailures -ne 1 -or (Get-BoundedTurn).Observation.Actual -ne 'FFREPORT present') {
            throw 'Desktop evidence did not match its approved preview.'
        }
        Stop-BoundedTurn $desktop.Turn -ShutdownConfirmed
        Close-BoundedTurn $desktop.Turn -Release
    }

    $launchBatch = [guid]::NewGuid()
    $lost = New-BoundedTurn $launchBatch active-save $why $executor -Assignment Standalone
    Set-BoundedReview $lost.Turn Approved 'Interrupted before the runner claimed the receipt' -Reviewer $reviewer
    $receipt = Confirm-BoundedTurn $lost.Turn -Authorized -NoticeGiven -HoldsChecked -ResourcesChecked
    $request = Get-BoundedSequence $launchBatch active-save $why
    Write-BoundedRecord "$($lost.Output).issued.json" @{ Turn=$receipt; Output=$lost.Output; StartedUtc=[datetime]::UtcNow }
    Write-BoundedCheckpoint $request $null '' $receipt ''
    $snapshot = Read-BoundedRecord $checkpoint
    $snapshot.Active.Phase = 'Launching'
    $snapshot | ConvertTo-Json -Depth 24 | Set-Content -LiteralPath $checkpoint
    $lease = [IO.File]::Open("$receipt.running",'OpenOrCreate','ReadWrite','None')
    try {
        Assert-Blocked { Stop-BoundedTurn $lost.Turn -Recover -ShutdownConfirmed } 'running'
    } finally { $lease.Dispose() }
    Stop-BoundedTurn $lost.Turn -Recover -ShutdownConfirmed
    Close-BoundedTurn $lost.Turn -Release
    $recovered = Get-BoundedSequence $launchBatch active-save $why
    if ($recovered.Decision.PreflightFailures -ne 1 -or $recovered.Decision.Seconds -ne 90 -or
        $recovered.Decision.Acquisitions) { throw 'Incorrect unclaimed launch accounting.' }

    $claims = 1..2 | ForEach-Object -Parallel {
        Set-Location $using:PWD
        . ./tests/bounded-execution.ps1
        $isolated = $using:directory
        function Get-BoundedScope { $isolated }
        try {
            (New-BoundedTurn ([guid]::NewGuid()) active-save 'race' $using:delegated -Assignment Delegated).Turn
        } catch [IO.IOException] { 'busy' }
        catch {
            if ($_.Exception.Message -notlike '*occupied*') { throw }
            'busy'
        }
    }
    if (@($claims | Where-Object { $_ -eq 'busy' }).Count -ne 1 -or
        (Get-BoundedTurn).Turn -notin $claims) { throw 'Expected one claim winner.' }
    'Passed offline coordination, competing claims, review, recovery and release checks.'
} finally { $env:CODEX_THREAD_ID = $original; $env:FFREPORT = $report }
