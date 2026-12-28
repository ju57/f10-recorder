param([switch]$Plan,[Parameter(Mandatory)][string]$OutputFile)
$ErrorActionPreference='Stop'
if($Plan){'Pure generated controller/control-receipt facts; no process launch, native inventory, media, UI, audio or devices. One PowerShell; <=30s; <=1MiB fresh ignored report.';return}
if(Test-Path -LiteralPath $OutputFile){throw 'Preserve prior check report'}
$watch=[Diagnostics.Stopwatch]::StartNew()
$runtime=@('D:\dummy\dotnet.exe');$engine=@('D:\dummy\ffmpeg.exe');$consoleImage='D:\dummy\conhost.exe'
. (Join-Path $PSScriptRoot 'confirmation-controller/ProcessController.Common.ps1')
. (Join-Path $PSScriptRoot 'confirmation-controller/ProcessController.CreatorProof.ps1')
. (Join-Path $PSScriptRoot 'confirmation-controller/ProcessController.Arguments.ps1')
$passed=[Collections.Generic.List[string]]::new()
function Need([bool]$Value,[string]$Name){if(-not$Value){throw $Name};$passed.Add($Name)}
function Rejected([scriptblock]$Action){try{&$Action|Out-Null;return $false}catch{return $true}}
$outside=[pscustomobject]@{kind='owned-history-outside-future-v1';charges=@([pscustomobject]@{name='window-owner-metadata';root='C:\fixture';maximumBytes=500000000L})}
Need ((Get-WindowObservationLimit $outside 'C:\fixture' 768MB) -eq 300000000L) 'window-30m-observation-limit'
Need ((Get-WindowObservationLimit $outside 'C:\fixture' 235962368L) -eq 235962368L) 'window-shorter-row-limit'
Need (Rejected {Get-WindowObservationLimit $outside 'C:\other' 768MB}) 'window-foreign-writer-charge'
$outside.charges[0].maximumBytes=500000001L
Need (Rejected {Get-WindowObservationLimit $outside 'C:\fixture' 768MB}) 'window-inflated-writer-charge'
Assert-WindowMetadataSpace 136000000 300000000
Need (Rejected {Assert-WindowMetadataSpace 136000001 300000000}) 'window-preserve-shutdown'
Need (Rejected {Assert-WindowMetadataSpace 436000000 1}) 'window-count-pending-raw'
Need (Rejected {Assert-WindowMetadataSpace 500000000 0 1}) 'window-count-final-inventory'
Assert-WindowMetadataSpace 500000000 0 0
$birth=[DateTime]::SpecifyKind([DateTime]'2026-11-14T12:00:00',[DateTimeKind]::Utc)
$fact=[pscustomobject]@{ProcessId=42;CreationDate=$birth.AddMilliseconds(1);ExecutablePath=$engine[0]}
Need (Test-LookupAbsenceSnapshot $fact $birth $true 'Process.GetProcessById(Int32)' 'System.ArgumentException') 'typed-local-lookup-absence-accepted'
Need (-not(Test-LookupAbsenceSnapshot $fact $birth $false 'Process.GetProcessById(Int32)' 'System.ArgumentException')) 'dead-parent-rejected'
Need (-not(Test-LookupAbsenceSnapshot $fact $birth $true 'other' 'System.ArgumentException')) 'wrong-call-rejected'
Need (-not(Test-LookupAbsenceSnapshot $fact $birth $true 'Process.GetProcessById(Int32)' 'System.InvalidOperationException')) 'wrong-exception-rejected'
$fact.CreationDate=$birth.AddSeconds(-1)
Need (-not(Test-LookupAbsenceSnapshot $fact $birth $true 'Process.GetProcessById(Int32)' 'System.ArgumentException')) 'old-birth-rejected'
$fact.CreationDate=$birth.AddMilliseconds(1);$fact.ExecutablePath='D:\unknown.exe'
Need (-not(Test-LookupAbsenceSnapshot $fact $birth $true 'Process.GetProcessById(Int32)' 'System.ArgumentException')) 'unknown-image-rejected'
$fact.ExecutablePath=''
Need (-not(Test-LookupAbsenceSnapshot $fact $birth $true 'Process.GetProcessById(Int32)' 'System.ArgumentException')) 'blank-image-not-pid-authority'
foreach($name in @('version','nonzero','timeout','output-limit')){
 $childExit=if($name-eq'nonzero'){1}else{0}
 $args=switch($name){'version'{@('-version')};'nonzero'{@('-this-option-is-not-real')};'timeout'{@('-hide_banner','-nostdin','-re','-f','lavfi','-i','sine','-t','10','-f','null','-')};'output-limit'{@('-version')}}
 $receipt=[pscustomobject]@{ProcessId=42;ProcessStartedUtc=$birth;ExitCode=$childExit;ProducerAbsent=$true;ActualExitObserved=$true;ResourcesFinal=$true;ResourceError=$null;
  CapturedBytes=0;Success=($name-eq'version');Failure=$(switch($name){'version'{$null};'nonzero'{'exit-nonzero'};'timeout'{'timeout'};'output-limit'{'output-limit'}});
  CaptureComplete=$true;TimedOut=($name-eq'timeout');OutputLimitExceeded=($name-eq'output-limit')}
 $doc=[pscustomobject]@{receipt=$receipt;arguments=@($args)}
 Need (Test-ControlReceipt $doc $name 42 $birth $childExit) ($name+'-exact-creator-outcome')
 Need (-not(Test-ControlReceipt $doc $name 43 $birth $childExit)) ($name+'-wrong-pid-rejected')
 $receipt.ProducerAbsent=$false
 Need (Rejected {Test-ControlReceipt $doc $name 42 $birth $childExit}) ($name+'-incomplete-closure-rejected')
 $receipt.ProducerAbsent=$true;$doc.arguments=@('unreviewed')
 Need (Rejected {Test-ControlReceipt $doc $name 42 $birth $childExit}) ($name+'-changed-arguments-rejected')
}
$a=[pscustomobject]@{creatorProofPolicy='qualification-child-creator-v1';creatorProofMilliseconds=130000};$p=[pscustomobject]@{ReplayMinutes=1}
Need (Test-CreatorProofMode) 'retained-fixed-creator-window'
$a.creatorProofMilliseconds=1200000
Need (-not(Test-CreatorProofMode)) 'old30minute-creator-window-rejected'
$retained=$true;$p=[pscustomobject]@{Root='D:\nonexistent-dummy-root'}
Need ($null-eq(Get-CreatorCase)) 'retained-creator-needs-admitted-plan'
Need (Same-ControllerArguments (Split-ControllerArguments '"D:\with space\ffmpeg.exe" -i "D:\in path\input.ts" ""') @('D:\with space\ffmpeg.exe','-i','D:\in path\input.ts','')) 'windows-quoted-path-and-empty-argument'
Need (Same-ControllerArguments (Split-ControllerArguments 'tool one\ two') @('tool','one\','two')) 'windows-backslash-before-delimiter'
Need (Same-ControllerArguments (Split-ControllerArguments 'tool "a\\\"b"') @('tool','a\"b')) 'windows-backslashes-before-literal-quote'
Need (Rejected {Split-ControllerArguments 'tool "unclosed'}) 'unclosed-quote-rejected'
Need (-not(Same-ControllerArguments @('a','b') @('a','c'))) 'changed-child-argument-rejected'
Need (-not(Same-ControllerArguments @('a') @('a',''))) 'extra-empty-child-argument-rejected'
Need ((Get-ControllerFixtureImage) -ceq $runtime[0]) 'monitor-keeps-dotnet-fixture'
$a=[pscustomobject]@{controllerKind='issue19-window-cohort-v1'}
$clock=$watch
$wholeLimitSeconds=7200
$p=[pscustomobject]@{Root=(Join-Path $PSScriptRoot 'dummy output');Order=@('T01','T02','T03','H02','H01','H03');ReplayMinutes=1;FreshCandidateAdmission='issue19-selected-window-fresh-v1'}
$helper=@((Join-Path $PSScriptRoot 'F10Recorder.WorkerChecks.dll'))
$fixture=Get-ControllerFixtureImage
Need ($fixture -ceq (Join-Path $PSScriptRoot 'F10Recorder.WorkerChecks.exe')) 'window-uses-bound-apphost'
$children=@{}
foreach($minutes in 1,5,30){
 $p.ReplayMinutes=$minutes
 $rawChildren=@(foreach($label in $p.Order){
  [pscustomobject]@{bornAfterHeldParent=$true;path=$fixture;pid=[array]::IndexOf($p.Order,$label)+10;birth=$birth
   arguments='"{0}" --replay-calibration-duration-fixture "{1}" {2} {3}' -f $fixture,(Join-Path $p.Root $label),$label,$minutes}
 })
 $rawChildren+=$rawChildren[0].PSObject.Copy()
 Assert-ObservedArgumentEvidence
 Need ($rawChildren.Count -eq 7) "window-six-cases-and-repeat-${minutes}m"
 $p.FreshCandidateAdmission='selected-window-native-1600x900-fresh-v2'
 Need (Rejected {Assert-ObservedArgumentEvidence}) "window-native-rejects-hd-fixture-${minutes}m"
 foreach($child in $rawChildren){
  $child.arguments=$child.arguments.Replace('--replay-calibration-duration-fixture','--replay-native-window-fixture')
 }
 Assert-ObservedArgumentEvidence
 Need ($rawChildren.Count -eq 7) "window-native-six-cases-and-repeat-${minutes}m"
 $p.FreshCandidateAdmission='issue19-selected-window-fresh-v1'
 Need (Rejected {Assert-ObservedArgumentEvidence}) "window-hd-rejects-native-fixture-${minutes}m"
 foreach($child in $rawChildren){
  $child.arguments=$child.arguments.Replace('--replay-native-window-fixture','--replay-calibration-duration-fixture')
 }
 $rawChildren[6].arguments+=' -extra'
 Need (Rejected {Assert-ObservedArgumentEvidence}) "window-repeated-instance-changed-${minutes}m"
 $rawChildren=@($rawChildren[0])
 $rawChildren[0].arguments=$rawChildren[0].arguments.Replace('T01','T04')
 Need (Rejected {Assert-ObservedArgumentEvidence}) "window-unknown-label-${minutes}m"
 $rawChildren[0].path=$runtime[0]
 $rawChildren[0].arguments='"'+$runtime[0]+'" --unreviewed'
 Need (Rejected {Assert-ObservedArgumentEvidence}) "window-unexpected-host-${minutes}m"
}
# Windows may omit both CIM fields on the final poll after a held
# process exits. Its cached image is not evidence of its arguments.
function Test-WindowExitObservation([string]$Scenario) {
 $a=[pscustomobject]@{controllerKind='issue19-window-cohort-v1';creatorProofPolicy='qualification-child-creator-v1';creatorProofMilliseconds=130000}
 $p=[pscustomobject]@{ReplayMinutes=5;MaximumChildren=61;RetainedChildren=0}
 $owned=[pscustomobject]@{Id=77}
 $created=$birth.AddSeconds(1)
 $key="42/$($created.Ticks)"
 $snapshot=[pscustomobject]@{ProcessId=42;ParentProcessId=77;CreationDate=$created;ExecutablePath=$null;Name='ffmpeg.exe';CommandLine=$null;WorkingSetSize=12345}
 $tracked=@{};$tracked[$key]=@{process=[pscustomobject]@{HasExited=$true}}
 $children=@{};$children[$key]=@{pid=42;birth=$created;path=$engine[0];heldImageObserved=$true;creatorReceiptVerified=$false;consoleSupport=$false;peakWorkingSet=0}
 $observedInstances=@{};$pendingCreatorImages=@{};$pendingControlImages=@{}
 $rawChildren=@([pscustomobject]@{pid=42;birth=$created;path=$null;arguments=$null;bornAfterHeldParent=$true})
 function Get-ControllerFacts { $snapshot }
 function Add-ControllerRawObservation {}
 function Test-ControllerParentAlive { $true }
 function Get-ControllerPolicyMilliseconds { 1234 }
 function Get-CreatorCase { if($Scenario -ne 'no-release'){'T03'} }
 switch($Scenario){
  'populated' {$snapshot.CommandLine='ffmpeg.exe -version'}
  'monitor' {$a.controllerKind='monitor'}
  'already-proved' {$children[$key].creatorReceiptVerified=$true}
  'different-image' {$snapshot.ExecutablePath=Get-ControllerFixtureImage}
  'wrong-parent' {$snapshot.ParentProcessId=78}
  'no-held-image' {$snapshot.ExecutablePath=$engine[0];$children[$key].heldImageObserved=$false}
 }
 Observe-Children
 if($Scenario -eq 'blank'){
  Need ($pendingCreatorImages.Count -eq 1 -and $pendingCreatorImages[$key].label -ceq 'T03' -and !$pendingCreatorImages[$key].unheld -and $pendingCreatorImages[$key].started -eq 1234) 'window-blank-exit-queues-creator-proof'
  Need (Rejected {Assert-ObservedArgumentEvidence}) 'window-blank-exit-still-needs-completed-proof'
  $children[$key].creatorReceiptVerified=$true
  Assert-ObservedArgumentEvidence
  Need ($rawChildren.Count -eq 1 -and $null -eq $rawChildren[0].arguments) 'window-blank-exit-retains-raw-observation'
 }else{Need ($pendingCreatorImages.Count -eq 0) "window-no-extra-creator-proof-$Scenario"}
}
foreach($scenario in 'blank','populated','monitor','already-proved','different-image','wrong-parent','no-release','no-held-image'){
 Test-WindowExitObservation $scenario
}
# Exercise the real pending-proof resolver with generated files in memory.
function Test-CaptureProofScenario([string]$Scenario) {
 $stamp=$birth.AddSeconds(5)
 $key="42/$($stamp.Ticks)"
 $owned=[pscustomobject]@{Id=77}
 $held=@{pid=42;birth=$stamp.AddTicks(4);process=@{HasExited=$true;ExitCode=0}}
 $tracked=@{};$tracked[$key]=$held
 $children=@{};$children[$key]=[ordered]@{heldImageObserved=$true;path=$engine[0];creatorReceiptVerified=$false}
 $a=[pscustomobject]@{controllerKind='issue19-window-cohort-v1';creatorProofMilliseconds=1200000}
 $released=@('H01')
 $handoffs=[Collections.Generic.List[object]]::new()
 $handoffs.Add([ordered]@{label='H01';releaseStartedUtc=$stamp.AddSeconds(-1);releasedUtc=$stamp.AddSeconds(1);ack=@{Hwnd=1234}})
 $cell=Join-Path $p.Root H01
 $session=Join-Path $cell 'buffer\session-12345678123456781234567812345678'
 $closure=@{pid=42;startedUtc=$held.birth;exited=$true;producersAbsent=$true;exit=0;sessionDirectory=$session}
 $command=@('-hide_banner','gfxcapture=hwnd=1234:capture_cursor=1',(Join-Path $session 'chunk-%09d.ts'))
 $line='"'+((@($engine[0])+$command) -join '" "')+'"'
 $rawChildren=@([pscustomobject]@{pid=42;parentPid=77;name='ffmpeg.exe';path=$engine[0];arguments=$line;birth=$stamp;bornAfterHeldParent=$true})
 $blank=$rawChildren[0].PSObject.Copy();$blank.arguments=$null;$blank.path=$null
 $rawChildren+=$blank
 $fact=@{Name='ffmpeg.exe';ProcessId=42;ParentProcessId=77;CommandLine=$null;CreationDate=$stamp}
 $pendingCreatorImages=@{}
 $pendingCreatorImages[$key]=@{label='H01';fact=$fact;unheld=$false;started=0}
 $admission=@{ordinal=35;role='capture:H01';utc=$stamp}
 $same=$retained=$false
 function Get-ControllerPolicyMilliseconds { 1000 }
 function Test-Path { !($args -join ' ' -like '*controls*') }
 function Get-Item { @{Attributes=0} }
 function Get-ChildItem {}
 function Read-ControllerProofBytes([string]$Path) {
  $json=if($Path.EndsWith('capture-exit.json')){$closure|ConvertTo-Json}else{$command|ConvertTo-Json}
  return ,[Text.Encoding]::UTF8.GetBytes($json)
 }
 function Read-Bounded([string]$Path) {
  if($Path.EndsWith('child-admissions.jsonl')){
   $text=($admission|ConvertTo-Json -Compress)+"`n"+$tail
   return ,[Text.Encoding]::UTF8.GetBytes($text)
  }
  Read-ControllerProofBytes $Path
 }
 switch($Scenario){
  'partial' {$tail='{'}
  'unheld' {$pendingCreatorImages[$key].unheld=$true}
  'no-image' {$children[$key].heldImageObserved=$false}
  'wrong-owner' {$fact.ParentProcessId=99}
  'different-window' {$handoffs[0].ack.Hwnd=987}
  'missing-command' {$rawChildren=@($blank)}
  'changed-command' {$rawChildren[0].arguments+=' -extra'}
  'changed-birth' {$closure.startedUtc=$held.birth.AddTicks(1)}
  'not-closed' {$closure.producersAbsent=$false}
  'bad-exit' {$closure.exit=1}
  'wrong-session' {$closure.sessionDirectory=Join-Path $cell other}
  'wrong-role' {$admission.role='export:H01'}
  'late-admission' {$admission.utc=$stamp.AddSeconds(1)}
  'monitor' {$a.controllerKind='monitor'}
 }
 Resolve-PendingCreatorImages
 if($Scenario -eq 'valid'){
  Need (!$pendingCreatorImages.Count -and $children[$key].captureProof.ordinal -eq 35 -and !$children[$key].creatorReceiptVerified) 'capture-verified-before-next-handoff'
  Assert-ObservedArgumentEvidence
  $tail='{"role":"export:H01","ordinal":36}'+"`n"
  Assert-ObservedArgumentEvidence
  $admission.ordinal=24
  Need (Rejected {Assert-ObservedArgumentEvidence}) 'capture-reject-changed-admission'
  $admission.ordinal=35
  $command[0]='-changed'
  Need (Rejected {Assert-ObservedArgumentEvidence}) 'capture-reject-changed-arguments'
  $command[0]='-hide_banner'
  $closure.exit=1
  Need (Rejected {Assert-ObservedArgumentEvidence}) 'capture-reject-changed-closure'
 }else{
  Need ($pendingCreatorImages.Count -eq 1 -and !$children[$key].captureProof) "capture-remains-pending-$Scenario"
 }
}
foreach($scenario in 'valid','partial','unheld','no-image','wrong-owner','different-window','missing-command','changed-command','changed-birth','not-closed','bad-exit','wrong-session','wrong-role','late-admission','monitor'){
 Test-CaptureProofScenario $scenario
}
function Test-WindowCompletion {
 . (Join-Path $PSScriptRoot 'confirmation-controller/ProcessController.Result.ps1')
 function Assert-ObservedArgumentEvidence {}
 function Read-Bounded($file,$limit) {
  $record=if([IO.Path]::GetFileName($file) -eq 'result.json'){$outcome}else{$candidate}
  return ,([Text.Encoding]::UTF8.GetBytes(($record|ConvertTo-Json -Compress -Depth 6)))
 }
 $a=@{controllerKind='issue19-window-cohort-v1'}
 $p=@{Root=$PSScriptRoot;FreshCandidateAdmission='issue19-selected-window-h03-recovery-v1'}
 $pendingControlImages=@{};$pendingCreatorImages=@{}
 $outcome=@{result='window-measurements-pending-independent-review';samples=@(1..6)}
 $candidate=@{status='pending-independent-command-lifetime-and-motion-review';candidate=@{Sources=@(1..6);LegacyOutputs=@(1..6)}}
 $released=@('H03');$handoffs=@([pscustomobject]@{label='H03'})
 Assert-ControllerCompleted
 Need ($true) 'recovery-single-release-six-pairs'
 $candidate.candidate.LegacyOutputs=@(1..5)
 Need (Rejected {Assert-ControllerCompleted}) 'recovery-requires-six-legacy'
 $candidate.candidate.LegacyOutputs=@(1..6)
 $outcome.samples=@(1)
 Need (Rejected {Assert-ControllerCompleted}) 'recovery-requires-all-samples'
 $outcome.samples=@(1..6)
 $handoffs=@([pscustomobject]@{label='H02'})
 Need (Rejected {Assert-ControllerCompleted}) 'recovery-wrong-release'
 $handoffs=@([pscustomobject]@{label='H03'})
 $p.FreshCandidateAdmission='issue19-selected-window-fresh-v1'
 Need (Rejected {Assert-ControllerCompleted}) 'fresh-still-needs-six-releases'
 $released=@('T01','T02','T03','H02','H01','H03')
 $handoffs=@($released|ForEach-Object {[pscustomobject]@{label=$_}})
 Assert-ControllerCompleted
 Need ($true) 'fresh-all-six-pairs'
}
Test-WindowCompletion
Need ($watch.Elapsed.TotalSeconds-lt30) 'pure-check-time-bound'
$result=[ordered]@{result='passed';count=$passed.Count;passed=$passed.ToArray();seconds=$watch.Elapsed.TotalSeconds;processesLaunched=0;mediaRead=$false}
$bytes=[Text.Encoding]::UTF8.GetBytes(($result|ConvertTo-Json -Depth 5));if($bytes.Length-gt1048576){throw 'Report1MiB bound'}
$stream=[IO.FileStream]::new([IO.Path]::GetFullPath($OutputFile),'CreateNew','Write','Read');try{$stream.Write($bytes)}finally{$stream.Dispose()}
"Passed $($passed.Count) pure controller checks"
