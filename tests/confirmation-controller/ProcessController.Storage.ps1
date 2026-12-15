# The owner pins this module and profile in the operation plan.
function Read-RecordingStorage($Path,$OutputRoot,$ScratchRoot,[bool]$Retained){
 $p=Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
 $expectedOutput=if($Retained){13000000000L}else{30000000000L}
 if($p.version -ne 1 -or $p.output -cne $OutputRoot -or $p.scratch -cne $ScratchRoot -or
    $p.outputBudget -ne $expectedOutput -or $p.scratchBudget -ne 1000000000L -or
    $p.minimumFree -ne 60000000000L -or $p.outputShutdown -ne 1256000000L -or $p.scratchShutdown -ne 64000000L -or
    $p.retention.output -cne 'protected' -or $p.retention.default -cne 'protected' -or
    $p.retention.privateTemp -cne 'protected' -or $p.retention.privateCli -cne 'protected'){
  throw 'Recording storage profile incomplete or substituted'
 }
 foreach($root in @($p.output,$p.scratch)){
  if([IO.Path]::GetFullPath($root) -cne $root){throw 'Absolute canonical storage roots required'}
  for($dir=$root;$dir;$dir=[IO.Path]::GetDirectoryName($dir)){
   if((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Linked storage root: $dir"}
  }
 }
 if($p.output.StartsWith($p.scratch+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or
    $p.scratch.StartsWith($p.output+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or $p.output -eq $p.scratch){throw 'Overlapping recording roots'}
 return @{profile=$p;volumes=@{};lastScan=$null;failure=$null}
}

function Get-RecordingCapacity([string]$Path){
 if(-not ('RecordingVolumeIdentity' -as [type])){
  Add-Type -TypeDefinition @"
using System.Runtime.InteropServices;
using System.Text;
public static class RecordingVolumeIdentity {
 [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]
 public static extern bool GetVolumeNameForVolumeMountPoint(string root,StringBuilder name,int chars);
}
"@
 }
 $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($Path))
 $id=[Text.StringBuilder]::new(128)
 if(-not [RecordingVolumeIdentity]::GetVolumeNameForVolumeMountPoint($drive.Name,$id,128)){throw "Cannot resolve volume for $Path"}
 return @{id=$id.ToString();free=$drive.AvailableFreeSpace}
}

function Get-RecordingFiles([string]$Root,[int]$EntryLimit=16384){
 if(-not [IO.Directory]::Exists($Root)){return}
 $pending=[Collections.Generic.Stack[string]]::new()
 $pending.Push($Root)
 $count=0
 while($pending.Count){
  $folder=Get-Item -LiteralPath ($pending.Pop()) -Force -ErrorAction Stop
  if($folder.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Linked recording directory: $folder"}
  foreach($entry in $folder.EnumerateFileSystemInfos()){
   if(++$count -gt $EntryLimit -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Recording inventory entry bound or link: $entry"}
   if($entry -is [IO.DirectoryInfo]){$pending.Push($entry.FullName)}
   else{$entry}
  }
 }
}

function Assert-RecordingSpace($State,[switch]$Admission,[switch]$Final){
 if($State.failure){throw $State.failure}
 if(-not $Admission -and -not $Final -and $State.lastScan -and $State.lastScan.ElapsedMilliseconds -lt 1000){return}
 try{
  $scan=[Diagnostics.Stopwatch]::StartNew()
  $p=$State.profile
  $commitments=@{}
  foreach($role in 'output','scratch'){
   $capacity=Get-RecordingCapacity $p.$role
   if(-not $capacity.id -or $capacity.free -lt 0){throw "Invalid $role capacity"}
   if($State.volumes.ContainsKey($role) -and $State.volumes[$role] -ne $capacity.id){throw "Changed $role volume"}
   $State.volumes[$role]=$capacity.id
   $budget=[long]$p."${role}Budget"
   $reserve=[long]$p."${role}Shutdown"
   $used=0L
   $entries=if($role -eq 'output' -and $State.windowCohort){53248}else{16384}
   foreach($file in Get-RecordingFiles $p.$role $entries){$used+=$file.Length}
   if($used -ge $budget-$reserve){throw "$role write budget reached"}
   if(-not $commitments.ContainsKey($capacity.id)){$commitments[$capacity.id]=@{free=$capacity.free;required=[long]$p.minimumFree}}
   $v=$commitments[$capacity.id]
   $v.free=[Math]::Min([long]$v.free,[long]$capacity.free)
   $v.required+=if($Admission){$budget-$used}else{$reserve}
  }
  foreach($v in $commitments.Values){if($v.free -lt $v.required){throw "Volume free space below $($v.required) bytes"}}
  if(-not $Admission -and $scan.ElapsedMilliseconds -gt 1000){throw 'Recording usage scan exceeded one second'}
  $State.lastScan=$scan
 }catch{$State.failure=$_.Exception.Message;throw}
}

function Write-RecordingInventory($State,[bool]$Clean,[string]$PlanSha256){
 $p=$State.profile
 $Clean=$Clean -and -not $State.failure
 $rows=foreach($role in 'output','scratch'){
  $entries=if($role -eq 'output' -and $State.windowCohort){53248}else{16384}
  foreach($file in Get-RecordingFiles $p.$role $entries){
   $class='protected';$reason='Recording, report, or dependency with unproven regeneration'
   if(-not $Clean){$reason='Failed run or unconfirmed closure'}
   # A pathname inside TEMP or CLI home does not establish writer ownership.
   [ordered]@{path=$file.FullName;bytes=$file.Length;retention=$class;reason=$reason}
  }
 }
 $report=Join-Path $p.scratch recording-inventory.json
 $bytes=[Text.Encoding]::UTF8.GetBytes((@{closureConfirmed=$Clean;files=@($rows);profile=$p;
   planSha256=$PlanSha256;volumes=$State.volumes;storageFailure=$State.failure;
   releaseAfter='Review of the final hashed inventory and all dependent trials'}|ConvertTo-Json -Depth 6))
 if($State.windowCohort){
  $used=0L
  foreach($entry in Get-RecordingFiles $p.scratch 16384){$used+=$entry.Length}
  # Include the inventory itself and allow one more terminal receipt.
  Assert-WindowMetadataSpace $used $bytes.Length 262144L
 }
 $s=[IO.File]::Open($report,'CreateNew','Write','Read')
 try{$s.Write($bytes);$s.Flush($true)}finally{$s.Dispose()}
}
