param([Parameter(Mandatory)][string]$Profile)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/confirmation-controller/ProcessController.Storage.ps1"
$p=Get-Content -LiteralPath $Profile -Raw|ConvertFrom-Json
$actual=Get-RecordingCapacity $p.scratch
if(-not $actual.id -or $actual.free -lt 0){throw 'Missing physical volume identity or available space'}
function Get-RecordingCapacity($Path){
 $role=if($Path -ceq $p.output){'output'}else{'scratch'}
 return @{id=if($role -eq 'output' -or -not $split){'volume-C'}else{'volume-D'};free=$free[$role]}
}
function Expect-Failure([scriptblock]$Operation,[string]$Reason){
 try{& $Operation}catch{if($_.Exception.Message -like "*$Reason*"){return};throw}
 throw "Missing negative control: $Reason"
}
function State {Read-RecordingStorage $Profile $p.output $p.scratch $false}
$split=$false
$free=@{output=90500000000L;scratch=90500000000L}
$s=State
Expect-Failure {Assert-RecordingSpace $s -Admission} 'free space'
$split=$true
$s=State
Assert-RecordingSpace $s -Admission
$free.scratch=60000000000L
$s.lastScan=$null
Expect-Failure {Assert-RecordingSpace $s} 'free space'
$free.scratch=100000000000L
Expect-Failure {Assert-RecordingSpace $s -Admission} 'free space'
$free.output=100000000000L
$split=$false
$s=State
Assert-RecordingSpace $s -Admission
$null=[IO.Directory]::CreateDirectory($p.output)
$free.output=60000000000L
Expect-Failure {Assert-RecordingSpace $s -Final} 'free space'
$free.output=100000000000L
Expect-Failure {Assert-RecordingSpace $s -Admission} 'free space'
$s=State
Assert-RecordingSpace $s -Admission
$partial=Join-Path $p.output 'synthetic.partial'
[IO.File]::WriteAllText($partial,'one synthetic producer write')
Write-RecordingInventory $s $false
$receipt=Get-Content (Join-Path $p.scratch recording-inventory.json) -Raw |ConvertFrom-Json
if($receipt.closureConfirmed -or @($receipt.files | Where-Object retention -ne 'protected').Count -or
   $partial -notin $receipt.files.path){throw 'Unconfirmed producer must retain partial and scratch'}
'Generated recording profile: shared/split volumes, prelaunch, save-wait, latch, and unconfirmed retention passed'
