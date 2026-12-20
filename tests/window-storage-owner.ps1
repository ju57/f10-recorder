param(
    [Parameter(Mandatory)][string]$PlanFile,
    [Parameter(Mandatory)][string]$ExpectedPlanSha256,
    [switch]$Plan,
    [switch]$Run
)
# One fresh duration. The shared process owner handles bounded observations,
# explicit per-fixture release, stop, producer closure and inventory.
$ErrorActionPreference = 'Stop'
if ($Plan -eq $Run) { throw 'Choose exactly one of -Plan or -Run.' }
$clock = [Diagnostics.Stopwatch]::StartNew()
$entryUtc = [DateTime]::UtcNow
$planPath = (Resolve-Path -LiteralPath $PlanFile).Path
$directory = Split-Path -Parent $planPath
$shared = Join-Path $PSScriptRoot 'confirmation-controller'
$modules = @('Operations','CreatorProof','UnheldControls','Common','Arguments','Storage','State','Result','Flow')
if ((Get-Item -LiteralPath $planPath).Length -gt 65536) { throw 'Final plan exceeds 64 KiB.' }
$raw = [IO.File]::ReadAllBytes($planPath)
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($raw))
if ($hash -cne $ExpectedPlanSha256) { throw 'Reviewed plan hash changed.' }
$a = [Text.Encoding]::UTF8.GetString($raw) | ConvertFrom-Json
if ($Run -and $a.previewOnly) { throw 'A preview cannot authorize capture.' }
$p = $a.plan
$whole = if ($p.ReplayMinutes -eq 30) { 30000 } else { 7200 }
$recovery = $p.FreshCandidateAdmission -ceq 'issue19-selected-window-h03-recovery-v1'
$nativeWindow = $p.FreshCandidateAdmission -ceq 'selected-window-native-1600x900-fresh-v2'
$captures = if ($recovery) { 1 } else { 6 }
if ($nativeWindow) {
    if ($a.effects.fixture.clientWidth -ne 1600 -or $a.effects.fixture.clientHeight -ne 900 -or
        $a.effects.fixture.selector -cne '--replay-native-window-fixture' -or
        $a.recipe.version -cne 'selected-window-native-1600x900-fresh-v2' -or
        @($a.recipe.captureArguments | Where-Object {
            $_ -clike 'gfxcapture=hwnd=<window>:capture_cursor=1:capture_border=0:width=1600:height=900:resize_mode=scale_aspect:max_framerate=120,*'
        }).Count -ne 1 -or @($a.recipe.analysisArguments | Where-Object {
            $_ -clike '*,crop=1600:804:0:96,scale=64:36:flags=neighbor,format=rgb24'
        }).Count -ne 1) { throw 'Native client, acquisition or decoder size changed.' }
} elseif ($a.effects.fixture.PSObject.Properties.Name -contains 'selector' -or
    $a.effects.fixture.PSObject.Properties.Name -contains 'clientWidth' -or
    $a.effects.fixture.PSObject.Properties.Name -contains 'clientHeight') {
    throw 'Only the reviewed Native plan may request an alternate size.'
}
if ($recovery) {
    if ($p.ReplayMinutes -ne 30 -or ($p.Order -join ',') -cne 'H03' -or $p.RetainedChildren -ne 41 -or
        $p.ValidationChildren -ne 3 -or $p.RetainedBudgetBytes -ne 90000000000L -or
        $p.RetainedElapsedSeconds -le 0 -or $p.RetainedElapsedSeconds -ge $whole -or
        $p.RetainedOfflineSeconds -le 0 -or $p.RetainedOfflineSeconds -ge $p.OfflineDeadlineSeconds -or
        $p.RetainedOfflineSeconds -gt $p.RetainedElapsedSeconds -or
        $p.EvidenceRoles.'window-recovery' -cne (Join-Path $directory 'window-recovery.json')) { throw 'Incorrect H03 recovery accounting.' }
} elseif ((!$nativeWindow -and $p.FreshCandidateAdmission -cne 'issue19-selected-window-fresh-v1') -or
    ($p.Order -join ',') -cne 'T01,T02,T03,H02,H01,H03' -or $p.RetainedChildren -ne 0 -or
    $p.RetainedElapsedSeconds -ne 0 -or $p.RetainedOfflineSeconds -ne 0) { throw 'Expected six fresh releases.' }
$remaining = [Math]::Floor($whole - $p.RetainedElapsedSeconds)
$seconds = 120 + 60 * $p.ReplayMinutes
$proofMs = if ($p.ReplayMinutes -eq 30) { 1200000 } else { 130000 }
$budget = switch ($p.ReplayMinutes) { 1 {19000000000L} 5 {33000000000L} 30 {131000000000L} default {throw 'Unsupported window duration.'} }
if ($a.controllerKind -cne 'issue19-window-cohort-v1' -or $a.operation -cne 'selected-window-storage' -or
    $p.DeadlineSeconds -ne $whole -or $p.CompositeTrainingRoot -or $a.effects.sources -ne $captures -or
    !$p.CompositeQualification -or !$p.CompositeExplicitForegroundRelease -or !$p.CompositeManualForegroundHandoff -or
    $a.effects.realPrimaryMonitor -ne $false -or !$a.effects.selectedFixtureWindow -or !$a.effects.realDefaultSystemAudio -or
    $a.effects.fixture.foregroundHandoffs -ne $captures -or $a.effects.fixture.lifetimeSecondsPerSource -ne ($seconds + 195) -or
    $a.creatorProofPolicy -cne 'qualification-child-creator-v1' -or $a.creatorProofMilliseconds -ne $proofMs -or
    $p.MaximumChildren -ne 61 -or $a.maximumManagedRoles -ne 61 -or $a.maximumOuterRoles -ne 1 -or $a.maximumSupportChildren -ne 1 -or
    $a.PSObject.Properties.Name -contains 'fault' -or $a.PSObject.Properties.Name -contains 'lifecycleMode') {
    throw 'Expected the exact selected-window cohort with explicit releases.'
}
$artifactPrefix = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../artifacts')) + '\'
$footprint = $p.RecordingFootprint
foreach ($path in @($directory,$p.Root,$footprint.Scratch)) {
    if ([IO.Path]::GetFullPath($path) -cne $path -or !$path.StartsWith($artifactPrefix,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Use isolated, canonical artifact paths.'
    }
    foreach ($other in @($directory,$p.Root,$footprint.Scratch)) {
        if ($path.StartsWith($other+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Overlapping artifact paths.' }
    }
    for ($parent = $path; $parent; $parent = [IO.Path]::GetDirectoryName($parent)) {
        if ((Test-Path -LiteralPath $parent) -and ((Get-Item -LiteralPath $parent -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Linked storage parent.'
        }
    }
}
if ((Test-Path -LiteralPath $p.Root) -or (Test-Path -LiteralPath $footprint.Scratch) -or
    $footprint.Output -cne $p.Root -or $footprint.OutputBudget -ne $budget -or $footprint.MinimumFree -ne 60000000000L -or
    $footprint.OutputShutdown -ne 1000000000L -or $footprint.ScratchBudget -ne 67108864 -or
    $a.entryPath -cne $PSCommandPath -or $a.stopFile -cne (Join-Path $directory STOP.REQUEST) -or
    $a.watchStatusFile -cne (Join-Path $directory NEXT-HANDOFF.json)) { throw 'Changed owner, footprint or pre-existing output.' }
function Get-WindowBinding([string]$Name) {
    $values = @($p.Files.PSObject.Properties.Name | Where-Object { [IO.Path]::GetFileName($_) -ceq $Name })
    if ($values.Count -ne 1) { throw "One bound $Name is required." }
    $values[0]
}
$runtime = @(Get-WindowBinding 'dotnet.exe')
$helper = @(Get-WindowBinding 'F10Recorder.WorkerChecks.dll')
$engine = @(Get-WindowBinding 'ffmpeg.exe')
$consoleImage = Join-Path ([Environment]::SystemDirectory) conhost.exe
$dependencies = @($PSCommandPath,$consoleImage,$a.runtimeManifest,$a.controllerRuntimeManifest,$a.controllerRuntime,
    (Join-Path (Split-Path -Parent $helper[0]) F10Recorder.WorkerChecks.exe))
foreach ($module in $modules) { $dependencies += Join-Path $shared "ProcessController.$module.ps1" }
foreach ($file in $dependencies) {
    if ($p.Files.PSObject.Properties.Name -notcontains $file) { throw "Unbound controller dependency $file" }
}
foreach ($file in $p.Files.PSObject.Properties) {
    if ((Get-FileHash -LiteralPath $file.Name).Hash -cne $file.Value) { throw "Changed binding $($file.Name)" }
}
foreach ($module in $modules[0..5]) { . (Join-Path $shared "ProcessController.$module.ps1") }
foreach ($path in @($a.runtimeManifest,$a.controllerRuntimeManifest)) {
    $members = [Text.Encoding]::UTF8.GetString((Read-Bounded $path 524288)) | ConvertFrom-Json
    $count = @($members.PSObject.Properties).Count
    if ($count -lt 1 -or $count -gt 1024 -or ($path -eq $a.runtimeManifest -and $count -ne 475)) { throw 'Unexpected runtime file count.' }
    foreach ($file in $members.PSObject.Properties) {
        if ((Get-FileHash -LiteralPath $file.Name).Hash -cne $file.Value) { throw "Changed runtime member $($file.Name)" }
    }
}
$rawChildRowLimit = 4 * ([int][Math]::Ceiling($whole / .5) + 2)
$rawChildRowBytes = 4096
$rawChildByteLimit = [Math]::Min(768MB,[long]$rawChildRowLimit * $rawChildRowBytes)
$script:pendingRawBytes = 0L
if ($a.rawChildByteLimit -ne $rawChildByteLimit) { throw 'Unexpected child observation reserve.' }
$rawPreviewLimit=$rawChildByteLimit
$forecastPath=$p.EvidenceRoles.'outside-outstanding-writes'
if($forecastPath -cne (Join-Path $directory 'outside-outstanding-writes.json')){throw 'Wrong owner metadata forecast'}
$forecastBytes=Read-Bounded $forecastPath 65536
if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($forecastBytes)) -cne $p.Files.$forecastPath){throw 'Unbound owner metadata forecast'}
$forecast=[Text.Encoding]::UTF8.GetString($forecastBytes) | ConvertFrom-Json
$rawChildByteLimit=Get-WindowObservationLimit $forecast $directory $rawPreviewLimit
$phase = $directory
$phaseByteLimit = 1000000000L
$recordingStorage = @{profile=@{output=$p.Root; scratch=$directory; outputBudget=$budget; scratchBudget=$phaseByteLimit
    minimumFree=60000000000L; outputShutdown=1000000000L; scratchShutdown=64000000L}
    volumes=@{}; lastScan=$null; failure=$null; windowCohort=$true}
if ($Plan) {
    [ordered]@{planSha256=$hash; effects=$a.effects; captures=$captures; outputs=(2*$captures); wholeSeconds=$remaining; cumulativeSeconds=$whole
        owner=$recordingStorage.profile; helper=$footprint; rawChildByteLimit=$rawChildByteLimit; rawPreviewLimit=$rawPreviewLimit; ownerMetadataLimit=500000000L
        terminalReserveSeconds=25; captureStarted=$false} | ConvertTo-Json -Depth 8
    return
}
if ((Get-Process -Id $PID).Path -ine $a.controllerRuntime) { throw 'Wrong PowerShell host.' }
if ((Get-RecordingCapacity $directory).id -ne (Get-RecordingCapacity $p.Root).id) { throw 'Keep owner evidence on the output volume.' }
if ((Get-ChildItem -LiteralPath $directory -File -Recurse -Force | Measure-Object Length -Sum).Sum -gt 120000000L) {
    throw 'Insufficient owner budget for raw observations, logs and final inventory.'
}
$deadline = ([DateTimeOffset]$a.expiresUtc).UtcDateTime
$purposeDeadline = ([DateTimeOffset]$a.originalPurposeDeadlineUtc).UtcDateTime
$wholeLimitSeconds = [Math]::Min([double]$remaining,($purposeDeadline-$entryUtc).TotalSeconds)
if ($wholeLimitSeconds -lt 3600 -or $entryUtc.AddSeconds($remaining) -ge $deadline) { throw 'Review window expired or too short.' }
$preflight = [Text.Encoding]::UTF8.GetString((Read-Bounded (Join-Path $directory PREFLIGHT.json) 8192)) | ConvertFrom-Json
$grant = [Text.Encoding]::UTF8.GetString((Read-Bounded (Join-Path $directory current-authorization.json) 8192)) | ConvertFrom-Json
if ($preflight.planSha256 -cne $hash -or $preflight.result -cne 'passed' -or $grant.approvedPlanSha256 -cne $hash -or
    $grant.approvedCaptures -ne $captures -or !$grant.questionItemId) { throw 'Matching preflight and recording authorization required.' }
# The managed collector checks the complete signed-off inputs again before any fixture.
$stdout = Join-Path $directory stdout.txt
$stderr = Join-Path $directory stderr.txt
$receipt = Join-Path $directory controller.json
$private = Join-Path $directory cohort-private
foreach ($file in @($stdout,$stderr,$receipt,$private,$a.stopFile,$a.watchStatusFile)) {
    if (Test-Path -LiteralPath $file) { throw 'Existing attempt or stop request. Preserve the evidence.' }
}
$envNames = @('DOTNET_CLI_HOME','TEMP','TMP','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_NOLOGO')
$old = @{}
foreach ($name in $envNames) { $old[$name] = [Environment]::GetEnvironmentVariable($name) }
$retained = $same = $false
$controllerArguments = @($helper[0],'--replay-calibration-run',$planPath,$hash)
$a | Add-Member -NotePropertyMembers @{priorFailedManagedRoles=0;retainedManagedRoles=$p.RetainedChildren;cumulativeManagedRoleCeiling=61} -Force
. (Join-Path $shared 'ProcessController.State.ps1')
. (Join-Path $shared 'ProcessController.Result.ps1')
. (Join-Path $shared 'ProcessController.Flow.ps1')
