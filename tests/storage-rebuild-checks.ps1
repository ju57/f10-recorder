param([switch]$Plan)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    Write-Output 'Seven isolated Release builds. Synthetic one-minute monitor and window receipts, changed Git revision, Core presentation, Windows styles, historical proof, changed storage limits, unknown code, extension blocks, dependencies and file tampering. No devices, media, UI, account catalog or installation. Allow 512 MiB on local NTFS for builds, scratch, evidence and inventory. Keep all results for review.'
    return
}
$sdk = & (Join-Path $PSScriptRoot '../resolve-sdk.ps1')
& (Join-Path $PSScriptRoot 'sdk-verification.ps1') -AtRoot {
$run = Join-Path (Get-Location) ('artifacts/storage-rebuild-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $run 'trial'
$scratch = Join-Path $run 'scratch'
New-Item -ItemType Directory -Path $run | Out-Null
New-Item -ItemType Directory -Path $root,$scratch | Out-Null
$budget = Join-Path $root 'budget.json'
'[{"parent":"artifacts","budget":536870912,"reserve":5000000000,"shutdown":16777216,"outputs":{"sources and builds":{"bytes":380000000},"receipts":{"bytes":8000000},"compiler scratch":{"bytes":90000000},"audit records":{"bytes":16000000}}}]' |
    Set-Content -LiteralPath $budget -Encoding utf8NoBOM
python -B tests/artifact_preflight.py $budget | Tee-Object -FilePath (Join-Path $root 'preflight.txt')
if ($LASTEXITCODE) { throw 'Insufficient build budget.' }

# Compile only the isolated copy. Keep the same source paths between builds.
$source = Join-Path $root 'source'
function Copy-StorageSource {
    foreach ($directory in 'src','projects/F10Recorder.Core','projects/F10Recorder.Windows','projects/F10Recorder.WorkerChecks','projects/F10Recorder.CoreChecks') {
        $target = Join-Path $source $directory
        New-Item -ItemType Directory -Path $target -Force | Out-Null
        Get-ChildItem -LiteralPath $directory -Recurse -File |
            Where-Object { $_.FullName -notmatch '[\\/](obj|bin)[\\/]' -and $_.Extension -in '.cs','.csproj','.json','.resx','.props','.targets' } |
            ForEach-Object {
                $dest = Join-Path $source ([IO.Path]::GetRelativePath((Get-Location).Path, $_.FullName))
                New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
                Copy-Item -LiteralPath $_.FullName -Destination $dest
            }
    }
    Copy-Item -LiteralPath projects/Directory.Build.props,projects/Directory.Build.targets,projects/ReplayStorageGenerator.cs -Destination (Join-Path $source 'projects')
}
function Invoke-StorageCheck([string]$build, [string[]]$arguments) {
    Assert-StorageBudget "$build-check"
    $output = & $sdk (Join-Path $root "$build/F10Recorder.WorkerChecks.dll") @arguments 2>&1
    $exitCode = $LASTEXITCODE
    [pscustomobject]@{build=$build; action=$arguments[0]; exit=$exitCode; output=($output -join [Environment]::NewLine)} |
        ConvertTo-Json -Compress | Add-Content -LiteralPath (Join-Path $root 'checks.jsonl')
    if ($exitCode) { throw "Storage check failed for $build. $output" }
    $output
}
function Assert-StorageBudget([string]$stage) {
    $used = (Get-ChildItem -LiteralPath $run -Recurse -Force -File | Measure-Object Length -Sum).Sum
    $free = (Get-Item -LiteralPath $root).PSDrive.Free
    [pscustomobject]@{stage=$stage; used=$used; free=$free; utc=[DateTime]::UtcNow} |
        ConvertTo-Json -Compress | Add-Content -LiteralPath (Join-Path $root 'manifest.jsonl')
    if ($used -gt 380000000 -or $free -lt 5536870912) { throw 'Build budget exhausted.' }
}
function Build-StorageCandidate([string]$name, [string]$revision) {
    Assert-StorageBudget "$name-start"
    $project = Join-Path $source 'projects/F10Recorder.WorkerChecks'
    $output = Join-Path $root $name
    $arguments = @('build', "`"$project`"", '-p:RestoreLockedMode=true', '-c', 'Release', '-m:1',
        '--disable-build-servers', '-p:UseSharedCompilation=false', "-p:SourceRevisionId=$revision", '-o', "`"$output`"")
    $build = Start-Process -FilePath $sdk -WindowStyle Hidden -PassThru -ArgumentList $arguments `
        -RedirectStandardOutput "$output.log" -RedirectStandardError "$output.err"
    try {
        while (-not $build.WaitForExit(2000)) { Assert-StorageBudget $name }
        if ($build.ExitCode) { throw "Failed to build $name. See $output.log and $output.err." }
    } finally {
        if (-not $build.HasExited) { $build.Kill($true); $build.WaitForExit() }
        $build.Dispose()
        Assert-StorageBudget "$name-end"
    }
}
$fixture = Join-Path $root 'fixture'
$old = Join-Path $root 'historical'
function Update-FixtureSource([string]$path, [string]$from, [string]$to) {
    $file = Join-Path $source $path
    $before = [IO.File]::ReadAllText($file)
    $after = $before.Replace($from, $to)
    if ($before -eq $after) { throw "Mutation no longer applies to $path." }
    [IO.File]::WriteAllText($file, $after)
}
$previousTemp, $previousTmp = $env:TEMP, $env:TMP
$verdict = 'failed or incomplete'
try {
    $env:TEMP = $env:TMP = $scratch
    Copy-StorageSource
    Build-StorageCandidate measured ('1' * 40)
    Invoke-StorageCheck measured @('--storage-rebuild-check','issue',$fixture)
    Invoke-StorageCheck measured @('--storage-rebuild-check','historical',$old)
    Invoke-StorageCheck measured @('--storage-rebuild-check','assessment',$old)
    Update-FixtureSource 'projects/F10Recorder.Core/NoticeTitles.en.resx' 'Replay recording active' 'Changed presentation fixture'
    Update-FixtureSource 'src/ReplayStatus.cs' '"Replay paused"' '"Changed pause heading fixture"'
    Update-FixtureSource 'projects/F10Recorder.Windows/WindowStyles.cs' 'Layered | Transparent);' 'Layered | Transparent | 1u);'
    Build-StorageCandidate consumer ('2' * 40)
    Invoke-StorageCheck consumer @('--storage-notice-check','Changed presentation fixture','Changed pause heading fixture')
    Invoke-StorageCheck consumer @('--storage-rebuild-check','reuse',$fixture)
    Invoke-StorageCheck consumer @('--storage-rebuild-check','missing-proof',$old)
    $receipt = (Get-Content (Get-ChildItem $old -File -Filter 'playback*.json').FullName -Raw | ConvertFrom-Json).Measurement
    $proof = Invoke-StorageCheck consumer @('--storage-build-proof',(Join-Path $root 'measured'),$receipt.ExporterIdentity) | ConvertFrom-Json
    Copy-Item -LiteralPath (Join-Path $root 'measured/F10Recorder.Windows.dll') -Destination (Join-Path $old $proof.Windows)
    Copy-Item -LiteralPath (Join-Path $root 'measured/F10Recorder.Windows.storage.sha256') -Destination (Join-Path $old $proof.WindowsDigest)
    Copy-Item -LiteralPath (Join-Path $root 'consumer/F10Recorder.Core.storage.sha256') -Destination (Join-Path $old $proof.CoreDigest)
    Invoke-StorageCheck consumer @('--storage-rebuild-check','incompatible',$old)
    Copy-Item -LiteralPath (Join-Path $root 'measured/F10Recorder.Core.storage.sha256') -Destination (Join-Path $old $proof.CoreDigest)
    Copy-Item -LiteralPath (Join-Path $root 'consumer/F10Recorder.Core.dll') -Destination (Join-Path $old $proof.Core)
    Invoke-StorageCheck consumer @('--storage-rebuild-check','incompatible',$old)
    Copy-Item -LiteralPath (Join-Path $root 'measured/F10Recorder.Core.dll') -Destination (Join-Path $old $proof.Core)
    Invoke-StorageCheck consumer @('--storage-rebuild-check','reuse',$old)
    # A missing consumer digest is a package repair on either side of a rebuild.
    foreach ($candidate in 'measured','consumer') {
        $incomplete = Join-Path $root "incomplete-$candidate"
        New-Item -ItemType Directory -Path $incomplete | Out-Null
        Get-ChildItem -LiteralPath (Join-Path $root $candidate) |
            Where-Object Name -ne 'F10Recorder.Core.storage.sha256' |
            Copy-Item -Destination $incomplete -Recurse
        Invoke-StorageCheck "incomplete-$candidate" @('--storage-rebuild-check','missing-package',$fixture)
    }
    # Even a loadable binary with an intact identity needs its build-time hash.
    Copy-Item -LiteralPath (Join-Path $root 'consumer') -Destination (Join-Path $root 'tampered') -Recurse
    $altered = Join-Path $root 'tampered/F10Recorder.Core.dll'
    $stream = [IO.File]::Open($altered, [IO.FileMode]::Append)
    try { $stream.WriteByte(1) } finally { $stream.Dispose() }
    Invoke-StorageCheck tampered @('--storage-rebuild-check','reject',$fixture)
    $unsupported = Join-Path $root 'unverified'
    Invoke-StorageCheck tampered @('--storage-rebuild-check','unverified',$unsupported)
    Invoke-StorageCheck consumer @('--storage-rebuild-check','incompatible',$unsupported)
    $windows = 'projects/F10Recorder.Windows/ReplayReferenceCalibration.cs'
    Update-FixtureSource $windows 'const long Guard = 16 *' 'const long Guard = 17 *'
    Build-StorageCandidate changed ('2' * 40)
    Invoke-StorageCheck changed @('--storage-rebuild-check','reject',$fixture)
    Invoke-StorageCheck changed @('--storage-rebuild-check','reject',$old)
    Update-FixtureSource $windows 'const long Guard = 17 *' 'const long Guard = 16 *'
    $safety = 'projects/F10Recorder.Core/ReplayStorageSafety.cs'
    Update-FixtureSource $safety 'MinimumBytes = 2_000_000_000' 'MinimumBytes = 2_000_000_001'
    Build-StorageCandidate safety ('2' * 40)
    Invoke-StorageCheck safety @('--storage-rebuild-check','reject',$fixture)
    Update-FixtureSource $safety 'MinimumBytes = 2_000_000_001' 'MinimumBytes = 2_000_000_000'
    # An otherwise unused new type, even inside a presentation file, is covered.
    $styles = 'projects/F10Recorder.Windows/WindowStyles.cs'
    $extra = 'internal static class UnknownStorageInput { public const int Limit = 1; }'
    Add-Content -LiteralPath (Join-Path $source $styles) -Value $extra
    Build-StorageCandidate unknown ('2' * 40)
    Invoke-StorageCheck unknown @('--storage-rebuild-check','reject',$fixture)
    Update-FixtureSource $styles $extra ''
    # C# extension blocks can redirect calls without naming the containing class.
    $extension = 'extension(string[] paths) { internal int Sum(Func<string,int> length) => System.Linq.Enumerable.Sum(paths, length); internal long Sum(Func<string,long> length) => System.Linq.Enumerable.Sum(paths, length) + 1L; }'
    $anchor = 'const uint NoActivate'
    Update-FixtureSource $styles $anchor "$extension $anchor"
    Build-StorageCandidate extension ('2' * 40)
    Invoke-StorageCheck extension @('--storage-rebuild-check','unsupported',$fixture)
    Update-FixtureSource $styles "$extension $anchor" $anchor
    # A new dependency from Windows to a presentation type in Core revokes proof.
    Update-FixtureSource $windows 'minutes is 1 or 5 or 30;' 'minutes is 1 or 5 or 30 && typeof(ReplayPresentation).IsSealed;'
    Build-StorageCandidate coupled ('2' * 40)
    Invoke-StorageCheck coupled @('--storage-rebuild-check','unsupported',$fixture)
    Assert-StorageBudget 'final'
    $verdict = 'passed'
} finally {
    $env:TEMP, $env:TMP = $previousTemp, $previousTmp
    [pscustomobject]@{verdict=$verdict; utc=[DateTime]::UtcNow; retention='Keep audit and both trees for review. No automatic retirement.'} |
        ConvertTo-Json -Compress | Add-Content -LiteralPath (Join-Path $root 'manifest.jsonl')
    python -B tests/artifact_inventory.py --hash-files $root $scratch |
        Set-Content -LiteralPath (Join-Path $run 'inventory.json') -Encoding utf8NoBOM
    if ($LASTEXITCODE) { throw "Incomplete inventory. Preserve $run for reconciliation." }
}
Write-Output "Storage compatibility checks passed in $run"
}
