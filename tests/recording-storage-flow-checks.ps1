param([string]$Profile,[ValidateSet('prelaunch','save-wait','shutdown-unconfirmed','success')][string]$Scenario)
$ErrorActionPreference='Stop'
$shared=Join-Path $PSScriptRoot confirmation-controller
. "$shared/ProcessController.Operations.ps1"
. "$shared/ProcessController.Storage.ps1"
. "$shared/ProcessController.State.ps1"
$p=Get-Content -LiteralPath $Profile -Raw|ConvertFrom-Json
$recordingStorage=Read-RecordingStorage $Profile $p.output $p.scratch $false
$directory=$p.scratch;$private=Join-Path $directory cohort-private
$receipt=Join-Path $directory controller.json
$partial=Join-Path $p.output 'save-pending.partial'
$stdout=Join-Path $directory stdout.txt;$stderr=Join-Path $directory stderr.txt
$runtime=@((Get-Process -Id $PID).Path)
$clock=[Diagnostics.Stopwatch]::StartNew();$wholeLimitSeconds=60
$deadline=$purposeDeadline=[DateTime]::UtcNow.AddMinutes(2)
$a=@{stopFile=(Join-Path $directory STOP.REQUEST);parentHandleBudget=49152;operation='C00'}
$envNames=@();$old=@{}
function Get-RecordingCapacity($path){
 $low=$scenario -eq 'prelaunch' -or ($scenario -ne 'success' -and (Test-Path -LiteralPath $partial))
 @{id='C-volume';free=if($low){60000000000L}else{200000000000L}}
}
function Write-Terminal($row){$row|ConvertTo-Json -Depth 6|Set-Content -LiteralPath $receipt}
# These probes normally inspect FFmpeg, worker protocol handoffs and child admission.
# The synthetic helper has no children, recorder, or capture endpoint.
function Observe-Children {}
function Complete-Handoffs {}
function Write-CollectorIdentityBinding {}
function Write-ControllerRawReport($stream){}
function Write-GlobalAdmissionMap {}
function Resolve-PendingControlImages {}
function Resolve-PendingCreatorImages {}
function Assert-ControllerCompleted {}
function Assert-RecoveryWriterAndModel {}
function Bounds([switch]$Full,[switch]$Final){}
function Join-ControllerProcess($process,[int]$ms,$stage){
 $closed=$process.WaitForExit($ms)
 if($stage -eq 'cleanup' -and $Scenario -eq 'shutdown-unconfirmed'){return $false}
 return $closed
}
$null=[IO.Directory]::CreateDirectory($p.output)
$controllerArguments=@('-NoProfile','-NonInteractive','-Command',
 '& { param($file); [IO.File]::WriteAllText($file,"synthetic"); Start-Sleep -Seconds 40 }',("'"+$partial.Replace("'","''")+"'"))
if($Scenario -eq 'success'){
 $controllerArguments[3]=$controllerArguments[3].Replace('Start-Sleep -Seconds 40','Start-Sleep -Milliseconds 100')
 $hash=(Get-FileHash -LiteralPath $Profile).Hash
 . "$shared/ProcessController.Flow.ps1" | Out-Null
 $t=Get-Content -LiteralPath $receipt -Raw|ConvertFrom-Json
 $i=Get-Content (Join-Path $directory recording-inventory.json) -Raw|ConvertFrom-Json
 if(-not $t.postDisposal -or -not $t.absent -or $t.error -or -not $i.closureConfirmed -or
    $i.planSha256 -ne $hash -or $partial -notin $i.files.path){throw 'Successful storage closure missing'}
 'Generated owner: success passed'
 return
}
try{. "$shared/ProcessController.Flow.ps1";throw 'Guard failed to stop synthetic operation'}
catch{if($_.Exception.Message -notlike '*Volume free space below*'){throw}}
$t=Get-Content -LiteralPath $receipt -Raw|ConvertFrom-Json
$i=Get-Content (Join-Path $directory recording-inventory.json) -Raw|ConvertFrom-Json
if(-not $t.postDisposal -or -not $t.absent -or $i.closureConfirmed -or @($i.files|Where-Object retention -ne 'protected').Count){throw 'Failure closure or retention receipt missing'}
if($Scenario -eq 'prelaunch'){
 if($t.pid -or (Test-Path $partial)){throw 'Prelaunch capacity breach admitted a producer'}
}else{
 if(-not $t.pid -or $partial -notin $i.files.path){throw 'Save-wait producer or partial missing'}
}
if($Scenario -eq 'shutdown-unconfirmed' -and $t.error -notlike '*absence unconfirmed*'){throw 'Lost shutdown uncertainty'}
try{Assert-RecordingSpace $recordingStorage -Admission;throw 'Permitted another trial after breach'}
catch{if($_.Exception.Message -notlike '*Volume free space below*'){throw}}
"Generated owner: $Scenario passed"
