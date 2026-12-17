function Assert-ControllerCompleted {
 Assert-ObservedArgumentEvidence
 if($pendingControlImages.Count-or$pendingCreatorImages.Count){throw 'Unresolved creator proof prevents completion'}
 if($a.controllerKind -ceq 'issue19-window-cohort-v1'){
  $expectedLabels = if ($p.FreshCandidateAdmission -ceq 'issue19-selected-window-h03-recovery-v1') { 'H03' } else { 'T01,T02,T03,H02,H01,H03' }
  if($released.Count -ne $expectedLabels.Split(',').Length -or $handoffs.Count -ne $released.Count -or ($handoffs.label -join ',') -cne $expectedLabels){throw 'Incomplete window handoffs'}
  $result=[Text.Encoding]::UTF8.GetString((Read-Bounded (Join-Path $p.Root result.json) 131072))|ConvertFrom-Json
  $review=[Text.Encoding]::UTF8.GetString((Read-Bounded (Join-Path $p.Root window-review.json) 131072))|ConvertFrom-Json
  if($result.result -cne 'window-measurements-pending-independent-review' -or $result.samples.Count -ne 6 -or
     $review.status -cne 'pending-independent-command-lifetime-and-motion-review' -or
     $review.candidate.Sources.Count -ne 6 -or $review.candidate.LegacyOutputs.Count -ne 6){throw 'Missing window pairs or review evidence'}
  return
 }
 if(-not$retained-and($released.Count-ne1-or-not$released.Contains('H03'))){throw 'C00 lacks its current controlled foreground release'}
 if($retained-and$released.Count-ne0){throw 'Retained operation must not acquire foreground'}
 $result=[Text.Encoding]::UTF8.GetString((Read-Bounded (Join-Path $p.Root result.json) 1048576))|ConvertFrom-Json
 $expected=if($retained){'passed-fixed-retained-1m-pair-pending-independent-acceptance'}else{'passed-C00-frozen-union-no-refit-pending-independent-acceptance'}
 if($result.result-cne$expected-or$result.ordinarySavedSamples-ne0-or$result.modelActivated-ne$false){throw 'Missing exact confirmation-helper completion receipt'}
}
function Assert-RecoveryWriterAndModel {
 $writer=[Text.Encoding]::UTF8.GetString((Read-Bounded (Join-Path $p.Root storage-writer.json) 65536))|ConvertFrom-Json
 if(-not$writer.final-or-not$writer.writerAbsent-or$writer.failure-or$writer.enqueued-ne$writer.written-or$writer.bytes-ne$writer.persistedBytes){throw 'Writer did not completely drain'}
}
function Write-GlobalAdmissionMap {
 # Preserve the new operation's actual local roles without relabelling any old
 # receipt. Historical counters remain in their original immutable reports.
 $path=Join-Path $p.Root child-admissions.jsonl
 if(Test-Path -LiteralPath $path){
  $bytes=Read-Bounded $path 65536
  $out=Join-Path $directory operation-child-admissions.jsonl
  $stream=[IO.FileStream]::new($out,'CreateNew','Write','Read')
  try{$stream.Write($bytes);$stream.Flush($true)}finally{$stream.Dispose()}
 }
}
