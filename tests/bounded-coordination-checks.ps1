$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/bounded-execution.ps1"

function Assert-Blocked([scriptblock]$Action, $Message) {
    try { & $Action }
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
    Write-BoundedRecord "$out/reservation.json" @{ run=$run; owner=$delegated; reserved=$true }
    Write-BoundedRecord "$out/release.json" @{ run=$run; owner=$delegated; released=$true }
    Write-BoundedRecord "$out/released-status.json" @{ active=@($other) }
    Write-BoundedRecord "$out/manifest.json" @{
        turn=$approval; owner=$delegated; evidence=$out; scenario='active-save'; stage='save'
        category='Technical'; attempted=$true; acquisitions=1; saveSubmitted=$true; released=$true
        controller=2147483647; renderClosed=$true; totalSeconds=19; retainedBytes=100
        peakObservedBytes=150; commitmentBytes=$plan.CommitmentBytes
    }
    if ((Get-BoundedTurn).Outcome -ne 'Technical') { throw 'Lost manifest after interruption.' }
    Assert-Blocked { Stop-BoundedTurn $live.Turn -ShutdownConfirmed -Recover } 'reservation'
    $ledger = @($other)
    Assert-Blocked { Stop-BoundedTurn $live.Turn -ShutdownConfirmed } 'recover'
    Stop-BoundedTurn $live.Turn -ShutdownConfirmed -Recover
    if (!(Get-BoundedTurn).ReleaseReady) { throw 'Unrelated reservation blocked release.' }
    $env:CODEX_THREAD_ID = $coordinator
    Close-BoundedTurn $live.Turn -Release
    $resume = Get-BoundedSequence $fresh active-save $why
    if (!$resume.Decision.Technical -or $resume.Decision.Acquisitions -ne 1) { throw 'Lost interrupted budget.' }
    Assert-Blocked { New-BoundedTurn $fresh active-save $why $delegated -Assignment Delegated } 'diagnosis'
    $repair = New-BoundedTurn $fresh active-save $why $delegated -Assignment Delegated -Diagnosis 'offline fault' -Correction 'fix'
    if ($repair.Review) { throw 'Technical repair inherited review.' }
    $env:CODEX_THREAD_ID = $delegated
    Stop-BoundedTurn $repair.Turn -Cancelled
    $env:CODEX_THREAD_ID = $coordinator
    Close-BoundedTurn $repair.Turn -Release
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
    $snapshot = Read-BoundedRecord $checkpoint
    $snapshot.Active.Phase = 'Issued'
    $snapshot | ConvertTo-Json -Depth 24 | Set-Content -LiteralPath $checkpoint
    Write-BoundedRecord "$($draft.Output).issued.json" @{ Turn=$issued; Output=$draft.Output; StartedUtc=[datetime]::UtcNow }
    Stop-BoundedTurn $draft.Turn -Recover -ShutdownConfirmed
    Close-BoundedTurn $draft.Turn -Release
    if ((Get-BoundedSequence $batch active-save $why).Decision.PreflightFailures -ne 2) { throw 'Lost interrupted preflight.' }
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
