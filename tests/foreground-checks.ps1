$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/experiment-runtime.ps1"
function Expect-Decision($expected, $actual) {
    if ($expected -ne $actual) { throw "Expected $expected, got $actual" }
}
Expect-Decision Wait (Get-TrialDecision -RequiresForeground -IdleMilliseconds 20)
Expect-Decision Proceed (Get-TrialDecision -IdleMilliseconds 20)
Expect-Decision Proceed (Get-TrialDecision -RequiresForeground -IdleMilliseconds 6000)
Expect-Decision Wait (Get-TrialDecision -RequiresForeground)
Expect-Decision Diagnose (Get-TrialDecision -Interruption Inconclusive)
Expect-Decision Investigate (Get-TrialDecision -Interruption Inconclusive -DiagnosticRetries 1)
Expect-Decision Investigate (Get-TrialDecision -Interruption Technical)
Expect-Decision RetryWhenIdle (Get-TrialDecision -Interruption Human -HumanRetries 1)
Expect-Decision Suspend (Get-TrialDecision -Interruption Human -HumanRetries 2)
$before = @{ProcessId=17; Window=100; IdleMilliseconds=9000}
$after = @{ProcessId=23; Window=200; IdleMilliseconds=10}
$state = @{Ready=$true; Paused=$false; ApplicationName='cs2'}
$event = New-ForegroundObservation $before $after 17 $state Save
Expect-Decision Inconclusive $event.Interruption
Expect-Decision 100 $event.Previous.Window
Expect-Decision 23 $event.Current.ProcessId
Expect-Decision Save $event.Action
Expect-Decision $true $event.Ready
Expect-Decision None (New-ForegroundObservation $before $before 17 $state Measure).Interruption
'Passed foreground observations and retry policy.'
