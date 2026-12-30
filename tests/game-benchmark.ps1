param(
    [ValidateSet('Start','Status','Pause','Resume','Off','On','Save','Quit')][string]$Action = 'Status',
    [ValidateRange(5,3600)][int]$Seconds = 60,
    [string]$Label = 'trial',
    [switch]$WaitForResume,
    [string]$DataDirectory,
    [string]$ExperimentPlan,
    [switch]$Qualification,
    [switch]$ValidatePlan
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'experiment-runtime.ps1')
. (Join-Path $PSScriptRoot 'confirmation-controller/ProcessController.Storage.ps1')
function Invoke-ExperimentContract([string[]]$Options) {
    $python = (Get-Command python -ErrorAction Stop).Source
    $result = & $python (Join-Path $PSScriptRoot 'experiment_contract.py') @Options
    if ($LASTEXITCODE) { throw ('Experiment contract rejected: ' + ($Options -join ' ')) }
    return (($result -join "`n") | ConvertFrom-Json)
}
if ($ValidatePlan) {
    if (-not $ExperimentPlan) { throw '-ExperimentPlan is required.' }
    Invoke-ExperimentContract @('validate-plan',$ExperimentPlan) | ConvertTo-Json -Depth 10
    return
}
if (-not $DataDirectory) { throw 'Supply a fresh isolated -DataDirectory explicitly.' }
$data = [IO.Path]::GetFullPath($DataDirectory).TrimEnd('\')
$artifactsRoot = [IO.Path]::GetFullPath((Join-Path $root 'artifacts'))
$relativeData = [IO.Path]::GetRelativePath($artifactsRoot,$data)
if ([IO.Path]::IsPathRooted($relativeData) -or $relativeData -eq '..' -or $relativeData.StartsWith('..'+[IO.Path]::DirectorySeparatorChar) -or $relativeData -eq '.') {
    throw 'Benchmark profiles must be isolated beneath this repository artifacts directory.'
}
$evidence = Split-Path -Parent $data
if($evidence -eq $artifactsRoot){throw 'Use an isolated experiment directory containing the profile'}
for($dir=$data;$dir;$dir=[IO.Path]::GetDirectoryName($dir)){
    if((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){
        throw 'Linked experiment paths are unsupported.'
    }
}
& (Join-Path $PSScriptRoot 'sdk-verification.ps1') {
$env:DOTNET_ROOT = Split-Path -Parent (& (Join-Path $PSScriptRoot '../resolve-sdk.ps1') -Inspect)
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$session = [Diagnostics.Process]::GetCurrentProcess().SessionId
$scopeText = '{0}:{1}:{2}' -f $identity.User.Value,$session,$data.ToUpperInvariant()
$sha = [Security.Cryptography.SHA256]::Create()
try { $scope = ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($scopeText)))).Replace('-','').Substring(0,24) } finally { $sha.Dispose() }
function Read-Bytes($stream, [int]$count) {
    $bytes = New-Object byte[] $count
    $offset = 0
    $deadline = New-Object Threading.CancellationTokenSource(5000)
    try {
        while ($offset -lt $count) {
            $read = $stream.ReadAsync($bytes,$offset,$count-$offset,$deadline.Token).GetAwaiter().GetResult()
            if ($read -eq 0) { throw 'Worker closed its reply early.' }
            $offset += $read
        }
    } finally { $deadline.Dispose() }
    return ,$bytes
}
function Call-Worker([string]$command = 'status', [bool]$value = $false, [long]$after = -1) {
    $pipe = New-Object IO.Pipes.NamedPipeClientStream('.',('F10Recorder.v1.'+$scope),[IO.Pipes.PipeDirection]::InOut,[IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $pipe.Connect(5000)
        $protocolVersion = 10
        $request = @{Version=$protocolVersion;Command=$command;Value=$value;AfterEvent=$after} | ConvertTo-Json -Compress
        $bytes = [Text.Encoding]::UTF8.GetBytes($request)
        $header = [BitConverter]::GetBytes([int]$bytes.Length)
        $pipe.Write($header,0,4); $pipe.Write($bytes,0,$bytes.Length); $pipe.Flush()
        $replyHeader = Read-Bytes $pipe 4
        $length = [BitConverter]::ToInt32($replyHeader,0)
        if ($length -le 0 -or $length -gt 1048576) { throw 'Invalid worker reply length.' }
        $reply = [Text.Encoding]::UTF8.GetString((Read-Bytes $pipe $length)) | ConvertFrom-Json
        if ($reply.Version -ne $protocolVersion) { throw 'Recorder protocol version mismatch.' }
        if ($reply.Error) { throw $reply.Error }
        return $reply.Status
    } finally { $pipe.Dispose() }
}
function Save-Replay {
    param([scriptblock]$Observe)
    $sequence = (Call-Worker).Sequence
    $null = Call-Worker 'save'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt 40) {
        $state = Call-Worker 'status' $false $sequence
        if ($Observe) { & $Observe $state }
        $saved = $state.Events | Where-Object { $_.Kind -eq 'saved' } | Select-Object -First 1
        if ($saved) {
            if (-not $saved.Success -or -not (Test-Path -LiteralPath $saved.Message)) { throw ('Replay save failed: '+$saved.Message) }
            [pscustomobject]@{Label=$Label;Utc=[DateTime]::UtcNow.ToString('O');Clip=$saved.Message;CommandToCompletionMs=$clock.Elapsed.TotalMilliseconds;Metrics=$state.Metrics} | ConvertTo-Json -Depth 6 -Compress | Add-Content -LiteralPath (Join-Path $evidence 'saves.jsonl')
            return $saved.Message
        }
        Start-Sleep -Milliseconds 200
    }
    throw 'Replay did not complete within 40 seconds.'
}
$gameScratch=Join-Path $data test-tmp
$blocked=Join-Path $data 'recording-storage-blocked.json'
function Check-GameStorage([switch]$VerifyWorker) {
    if(Test-Path -LiteralPath $blocked){throw 'Prior storage or shutdown failure blocks further trials.'}
    Assert-ExperimentStorage -Plan $plan -Root $evidence
    if(-not [IO.Directory]::Exists($gameScratch) -or -not (Test-Path -LiteralPath (Join-Path $data recording-scratch.json))){throw 'Worker must start with bounded scratch'}
    $identity=Get-Content (Join-Path $data recording-scratch.json) -Raw |ConvertFrom-Json
    if($identity.path -cne $gameScratch -or ($VerifyWorker -and ($identity.workerPid -ne (Call-Worker).WorkerProcessId -or $identity.workerBirth -ne (Get-Process -Id $identity.workerPid).StartTime.ToUniversalTime().Ticks))){throw 'Worker scratch identity changed'}
    $scratchBytes=0L
    foreach($file in Get-RecordingFiles $gameScratch){$scratchBytes+=$file.Length}
    if($scratchBytes -ge $plan.storage.scratch_budget_bytes-$plan.storage.scratch_shutdown_bytes){throw 'Game scratch write budget reached'}
    if($VerifyWorker){
        $profile=Get-Content -LiteralPath (Join-Path $data settings.json) -Raw | ConvertFrom-Json
        if(-not $profile.OutputDirectory -or -not $profile.ScreenshotDirectory){throw 'Explicit experiment outputs required'}
        foreach($outputPath in @($profile.OutputDirectory,$profile.ScreenshotDirectory,$profile.ReplayCacheDirectory)){
            if(-not $outputPath){continue}
            if(-not [IO.Path]::IsPathFullyQualified($outputPath) -or
                -not [IO.Path]::GetFullPath($outputPath).StartsWith($evidence+'\',[StringComparison]::OrdinalIgnoreCase)){
                throw 'Benchmark media and cache must stay inside the experiment.'
            }
        }
        $capacity=Get-RecordingCapacity $evidence
        $scratchVolume=Get-RecordingCapacity $gameScratch
        if($capacity.id -ne $scratchVolume.id){throw 'Game scratch must be inside the budgeted experiment volume'}
        $entry=$plan.storage.trial_reserve_bytes+$plan.storage.poll_growth_reserve_bytes+$plan.storage.finalization_reserve_bytes+($plan.storage.scratch_budget_bytes-$scratchBytes)
        $used=0L
        foreach($file in Get-RecordingFiles $evidence){$used+=$file.Length}
        if($used+$entry -gt $plan.storage.budget_bytes -or $capacity.free -lt $plan.storage.minimum_free_bytes+$entry){throw 'Combined game output and scratch commitments exceeded'}
    }

}
function Save-GameInventory([string]$name,[bool]$closed){
    $rows=foreach($file in Get-RecordingFiles $evidence){
        $relative=[IO.Path]::GetRelativePath($evidence,$file.FullName).Replace('\','/')
        $match=$plan.retention|Where-Object path -ceq $relative|Select-Object -First 1
        $class='protected';$reason='Unclassified recorder or experiment evidence'
        if(-not $closed){$reason='Failed trial or unconfirmed capture shutdown'}
        elseif($match){$class=$match.class;$reason=$match.needed_for}
        [ordered]@{path=$relative;bytes=$file.Length;retention=$class;reason=$reason}
    }
    $report=Join-Path $evidence ($name+'-storage-inventory.json')
    $stream=[IO.File]::Open($report,'CreateNew','Write','Read')
    try{
        $inventory=@{captureClosed=$closed;output=$evidence;scratch=$gameScratch;storage=$plan.storage;
            build=$plan.identity_files;files=@($rows);releaseAfter='Experiment closure and evidence review'}
        $stream.Write([Text.Encoding]::UTF8.GetBytes(($inventory|ConvertTo-Json -Depth 6)))
        $stream.Flush($true)
    }finally{$stream.Dispose()}
}
if ($Action -eq 'Start') {
    if (Test-Path -LiteralPath $data) { throw 'Use a fresh isolated data directory for Start.' }
    New-Item -ItemType Directory -Path $data -Force | Out-Null
    @{ReplayMinutes=1;FramesPerSecond=120;BitrateMbps=20;VideoCodec='h264_nvenc';SystemAudio=$true;DisplayIndex=-1;OutputDirectory=(Join-Path $data 'clips');ScreenshotDirectory=(Join-Path $data 'screenshots');SaveKey=117;SaveModifiers=7;OverlayKey=118;OverlayModifiers=7;ScreenshotKey=119;ScreenshotModifiers=7} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $data 'settings.json') -Encoding UTF8
    $null=New-Item -ItemType Directory -Path $gameScratch
    $launcher = Start-Process -Environment @{TEMP=$gameScratch;TMP=$gameScratch} -FilePath (Join-Path $root 'bin\avalonia\F10Recorder.Desktop.exe') -ArgumentList @('--pause','--data-dir',('"'+$data+'"')) -WindowStyle Hidden -PassThru
    try {
        if (-not $launcher.WaitForExit(20000) -or $launcher.ExitCode -ne 0) { throw 'Paused recorder launch failed.' }
        $state = Call-Worker
        if (-not $state.Paused -or $state.Metrics.CaptureProcessId -ne 0) { throw 'Recorder did not start paused.' }
        @{workerPid=$state.WorkerProcessId;workerBirth=(Get-Process -Id $state.WorkerProcessId).StartTime.ToUniversalTime().Ticks;path=$gameScratch}|ConvertTo-Json|Set-Content (Join-Path $data recording-scratch.json)
        $state.WorkerProcessId | Set-Content -LiteralPath (Join-Path $evidence 'worker-pid.txt')
        $state | ConvertTo-Json -Depth 8
    } finally { $launcher.Dispose() }
    exit
}
if ($Action -eq 'Status') { Call-Worker | ConvertTo-Json -Depth 8; exit }
if ($Action -eq 'Quit') { Call-Worker 'quit' | ConvertTo-Json -Depth 8; exit }
if ($Action -eq 'Pause') { Call-Worker 'pause' $true | ConvertTo-Json -Depth 8; exit }
if ($Action -in 'Resume','Save') {
    if(-not $ExperimentPlan){throw 'A recording storage plan is required'}
    $plan=Invoke-ExperimentContract @('verify-inputs',$ExperimentPlan)
    Assert-ExperimentInputs -Plan $plan -Root $root -DataDirectory $data
    Check-GameStorage -VerifyWorker
    $success=$false
    try {
        if($Action -eq 'Save'){Save-Replay -Observe {Check-GameStorage}}
        else{
            $null=Call-Worker 'pause' $false
            $watch=[Diagnostics.Stopwatch]::StartNew()
            while($watch.Elapsed.TotalSeconds -lt $Seconds -and -not (Call-Worker).Paused){Check-GameStorage;Start-Sleep -Milliseconds 250}
        }
        $success=$true
    }finally{
        $closed=$false
        try{Stop-ExperimentCapture -Pause {Call-Worker 'pause' $true} -ReadStatus {Call-Worker};$closed=$true}
        finally{
            if(-not $success -or -not $closed){@{action=$Action;closed=$closed}|ConvertTo-Json|Set-Content $blocked}
            Save-GameInventory ($Action+'-'+[guid]::NewGuid().ToString('N')) ($closed -and $success)
        }
    }
    return
}
if ($Label -notmatch '^[a-zA-Z0-9_-]+$') { throw 'Label must contain only letters, digits, hyphens or underscores.' }
$csv = Join-Path $evidence ($Label+'-presentmon.csv')
$sampleFile = Join-Path $evidence ($Label+'-samples.jsonl')
foreach ($previous in @($csv,$sampleFile,(Join-Path $evidence ($Label+'-worker.json')),(Join-Path $evidence ($Label+'-failure.json')),(Join-Path $evidence ($Label+'-resume.json')),(Join-Path $evidence ($Label+'-armed.json')),(Join-Path $evidence ($Label+'-ready.json')))) {
    if (Test-Path -LiteralPath $previous) { throw 'Use a new label; previous trial evidence must not be overwritten.' }
}
if (-not $ExperimentPlan) { throw 'Measurement collection requires -ExperimentPlan and a successful qualification before the batch.' }
$plan = Invoke-ExperimentContract @('validate-plan',$ExperimentPlan)
Assert-ExperimentInputs -Plan $plan -Root $root -DataDirectory $data
$initialWindow = Get-TrialForeground
if ((Get-TrialDecision -RequiresForeground -IdleMilliseconds $initialWindow.IdleMilliseconds) -eq 'Wait') {
    throw 'Wait for an idle desktop before admission. Do not take focus from the user.'
}
$admission = @('admit',$ExperimentPlan,'--root',$evidence,'--label',$Label,'--mode',$Action,'--seconds',[string]$Seconds)
if ($Qualification) { $admission += '--qualification' }
$admitted = Invoke-ExperimentContract $admission
$trace = $null
$captureStopped = $false
$trialError = $null
$capture = $false
$samples = [Collections.Generic.List[object]]::new()
$setup = [Collections.Generic.List[object]]::new()
$state = $null
$phase = 'Admission'
function Add-TrialTransition($operation, $window) {
    $setup.Add([pscustomobject]@{
        Action=$operation; Foreground=$window; Ready=$state.Ready; Paused=$state.Paused
        WorkerProcessId=$state.WorkerProcessId; CaptureProcessId=$state.Metrics.CaptureProcessId
    })
}
Add-TrialTransition $phase $initialWindow
try {
    $games = @(Get-Process | Where-Object { $_.ProcessName -eq 'cs2' })
    if ($games.Count -ne 1) { throw 'Expected exactly one running CS2 process.' }
    Check-GameStorage -VerifyWorker
    $capture = $Action -eq 'On'
    $phase = if ($capture) { 'Resume' } else { 'Pause' }
    Add-TrialTransition $phase (Get-TrialForeground)
    $null = Call-Worker 'pause' (-not $capture)
    $readyClock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $state = Call-Worker
        Check-GameStorage
        if (($capture -and $state.Ready -and $state.Metrics.CaptureProgressSeconds -ge 5) -or (-not $capture -and $state.Paused -and $state.Metrics.CaptureProcessId -eq 0)) { break }
        if ($readyClock.Elapsed.TotalSeconds -gt 30) { throw ('Worker did not reach requested mode: '+$state.State) }
        Start-Sleep -Milliseconds 250
    } while ($true)
    $workerExecutable = (Get-Process -Id $state.WorkerProcessId -ErrorAction Stop).MainModule.FileName
    $captureExecutable = if ($capture) { (Get-Process -Id $state.Metrics.CaptureProcessId -ErrorAction Stop).MainModule.FileName } else { $null }
    Assert-ExperimentInputs -Plan $plan -Root $root -DataDirectory $data -ActualWorkerExecutable $workerExecutable -ActualCaptureExecutable $captureExecutable
    if ($WaitForResume) {
        $phase = 'AwaitScene'
        Add-TrialTransition $phase (Get-TrialForeground)
        $resumeFile = Join-Path $evidence ($Label+'-resume.json')
        if (Test-Path -LiteralPath $resumeFile) { throw 'A resume marker already exists for this label.' }
        [pscustomobject]@{Label=$Label;Stage='armed';Mode=$Action;WorkerPid=$state.WorkerProcessId} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidence ($Label+'-armed.json')) -Encoding UTF8
        $armClock = [Diagnostics.Stopwatch]::StartNew()
        while (-not (Test-Path -LiteralPath $resumeFile)) {
            Check-GameStorage
            if ($armClock.Elapsed.TotalSeconds -gt 180) {
                if ($capture) { $null = Call-Worker 'pause' $true }
                throw 'Timed out waiting for the game replay to resume.'
            }
            Start-Sleep -Milliseconds 100
        }
    }
    $phase = 'StartTrace'
    Add-TrialTransition $phase (Get-TrialForeground)
    $tool = Join-Path $root '.tools\presentmon\PresentMon-2.6.0-x64.exe'
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName=$tool
    $info.Arguments='--process_id '+$games[0].Id+' --timed '+$Seconds+' --terminate_after_timed --no_console_stats --track_gpu_video --session_name F10Game'+[Guid]::NewGuid().ToString('N')+' --output_file "'+$csv+'"'
    $info.UseShellExecute=$false; $info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true; $info.RedirectStandardError=$true
    $trace = [Diagnostics.Process]::Start($info)
    $traceStartUtc = [DateTime]::UtcNow.ToString('O')
    [pscustomobject]@{Label=$Label;TracePid=$trace.Id;TraceStartUtc=$traceStartUtc;Mode=$Action} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidence ($Label+'-ready.json')) -Encoding UTF8
    $stdoutTask=$trace.StandardOutput.ReadToEndAsync(); $stderrTask=$trace.StandardError.ReadToEndAsync()
    $measurementClock = [Diagnostics.Stopwatch]::StartNew()
    $nextSave = if ($WaitForResume -and $Seconds -lt 120) { 65 } else { 45 }
    $lastProgress = -1.0
    $progressChangedAt = 0.0
    $observe = {
        param($observedState, $operation='Save')
        $previousSample = if ($samples.Count) { $samples[$samples.Count-1] } else { $null }
        $previousWindow = if ($previousSample) { $previousSample.Foreground.Current } else { $setup[-1].Foreground }
        $focus = New-ForegroundObservation $previousWindow (Get-TrialForeground) $games[0].Id $observedState $operation
        $sample = [pscustomobject]@{ElapsedSeconds=$measurementClock.Elapsed.TotalSeconds;Status=$observedState;Foreground=$focus}
        $samples.Add($sample)
        $sample | ConvertTo-Json -Depth 10 -Compress | Add-Content -LiteralPath $sampleFile
        if ($focus.Interruption -ne 'None') { throw 'Game foreground mismatch. Cause inconclusive. Inspect the retained samples.' }
        Assert-ExperimentSample -Previous $previousSample -Sample $sample -Plan $plan -Mode $Action
        Check-GameStorage
    }
    $phase = 'Measure'
    while (-not $trace.HasExited -and $measurementClock.Elapsed.TotalSeconds -lt $Seconds+15) {
        $state = Call-Worker
        & $observe $state Measure
        if ($capture -and (-not $state.Ready -or $state.Paused)) { throw ('Recording interrupted: '+$state.State) }
        if ($capture) {
            if ($state.Metrics.CaptureProgressSeconds -gt $lastProgress) {
                $lastProgress = $state.Metrics.CaptureProgressSeconds
                $progressChangedAt = $measurementClock.Elapsed.TotalSeconds
            } elseif ($measurementClock.Elapsed.TotalSeconds - $progressChangedAt -gt 10) { throw 'Capture progress stalled for more than 10 seconds.' }
        }
        if ($capture -and $measurementClock.Elapsed.TotalSeconds -ge $nextSave) {
            Add-TrialTransition 'Save' (Get-TrialForeground)
            $null = Save-Replay -Observe $observe
            $nextSave += 60
        }
        Start-Sleep -Milliseconds ([int]($plan.sampling_interval_seconds * 1000))
    }
    if (-not $trace.HasExited) { throw 'PresentMon exceeded its time limit.' }
    if ($trace.ExitCode -ne 0) { throw ('PresentMon failed: '+$trace.ExitCode+' '+$stderrTask.Result) }
    if (-not (Test-Path -LiteralPath $csv) -or (Get-Item -LiteralPath $csv).Length -lt 1000) { throw 'PresentMon produced no useful frame trace.' }
    if ($capture) {
        Add-TrialTransition 'FinalSave' (Get-TrialForeground)
        $null = Save-Replay -Observe $observe
    }
    if ($capture) { Stop-ExperimentCapture -Pause { Call-Worker 'pause' $true } -ReadStatus { Call-Worker }; $captureStopped = $true }
    [pscustomobject]@{Mode=$Action;Label=$Label;Seconds=$Seconds;GamePid=$games[0].Id;TraceStartUtc=$traceStartUtc;PresentMonCSV=$csv;TraceExitCode=$trace.ExitCode;Stdout=$stdoutTask.Result;Stderr=$stderrTask.Result;Samples=$samples;Transitions=$setup;ExperimentPlan=$plan;ExperimentPlanSha256=$admitted.plan_sha256} | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $evidence ($Label+'-worker.json')) -Encoding UTF8
    $null = Invoke-ExperimentContract @('finish',$ExperimentPlan,'--root',$evidence,'--label',$Label,'--trace',(Join-Path $evidence ($Label+'-worker.json')))
    Write-Output ('Completed '+$Label+'; sampled health valid, source/performance acceptance separate.')
} catch {
    $trialError = $_.Exception.ToString()
    try { Add-TrialTransition "Failed during $phase" (Get-TrialForeground) } catch { Write-Warning 'Failure foreground unavailable.' }
    @{label=$Label;error=$trialError}|ConvertTo-Json|Set-Content $blocked
    [pscustomobject]@{Mode=$Action;Label=$Label;Result='failed';Error=$trialError;Seconds=$Seconds;PresentMonCSV=$csv;SamplesFile=$sampleFile;Samples=$samples;Transitions=$setup;ExperimentPlan=$plan;ExperimentPlanSha256=$admitted.plan_sha256} | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $evidence ($Label+'-failure.json')) -Encoding UTF8
    if (Test-Path -LiteralPath (Join-Path $evidence ('experiment-state/'+$Label+'.pending.json'))) {
        try { $null = Invoke-ExperimentContract @('finish',$ExperimentPlan,'--root',$evidence,'--label',$Label,'--error',$trialError) } catch { Write-Warning $_ }
    }
    if ($capture) { try { Stop-ExperimentCapture -Pause { Call-Worker 'pause' $true } -ReadStatus { Call-Worker }; $captureStopped = $true } catch { Write-Warning ('Could not pause test worker after failure: '+$_.Exception.Message) } }
    throw
} finally {
    if ($null -ne $trace) { if (-not $trace.HasExited) { $trace.Kill(); $trace.WaitForExit() }; $trace.Dispose() }
    if ($capture -and -not $captureStopped) {
        try { Stop-ExperimentCapture -Pause { Call-Worker 'pause' $true } -ReadStatus { Call-Worker } } catch { Write-Warning ('Could not pause task-owned capture during finalization: '+$_.Exception.Message) }
    }
    Save-GameInventory $Label (-not $trialError -and (-not $capture -or $captureStopped))
}
}
