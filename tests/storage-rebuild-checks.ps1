param([switch]$Plan)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    Write-Output 'Three Release builds from isolated sources. Synthetic one-minute monitor and window receipts, changed Git revision and notice title, historical proof, changed storage guard. No devices, media, UI, account catalog or installation. Allow 512 MiB and a fresh artifacts directory on local NTFS.'
    return
}
$root = Join-Path (Get-Location) ('artifacts/storage-rebuild-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$budget = Join-Path $root 'budget.json'
'[{"parent":"artifacts","budget":536870912,"reserve":5000000000,"shutdown":16777216,"outputs":{"sources and builds":{"bytes":480000000},"receipts":{"bytes":8000000}}}]' |
    Set-Content -LiteralPath $budget -Encoding utf8NoBOM
python tests/artifact_preflight.py $budget | Tee-Object -FilePath (Join-Path $root 'preflight.txt')
if ($LASTEXITCODE) { throw 'Insufficient build budget.' }

# Compile only the isolated copy. Keep the same source paths between builds.
$source = Join-Path $root 'source'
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
Copy-Item -LiteralPath projects/Directory.Build.props -Destination (Join-Path $source 'projects')
function Invoke-StorageCheck([string]$build, [string[]]$arguments) {
    dotnet (Join-Path $root "$build/F10Recorder.WorkerChecks.dll") @arguments
    if ($LASTEXITCODE) { throw "Storage check failed for $build." }
}
function Assert-StorageBudget([string]$stage) {
    $used = (Get-ChildItem -LiteralPath $root -Recurse -File | Measure-Object Length -Sum).Sum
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
    $build = Start-Process -FilePath (Get-Command dotnet).Source -WindowStyle Hidden -PassThru -ArgumentList $arguments `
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
try {
    Build-StorageCandidate measured ('1' * 40)
    Invoke-StorageCheck measured @('--storage-rebuild-check','issue',$fixture)
    Invoke-StorageCheck measured @('--storage-rebuild-check','historical',$old)
    $titles = Join-Path $source 'projects/F10Recorder.Core/NoticeTitles.en.resx'
    $text = [IO.File]::ReadAllText($titles)
    [IO.File]::WriteAllText($titles, $text.Replace('Replay recording active', 'Changed presentation fixture'))
    Build-StorageCandidate consumer ('2' * 40)
    Invoke-StorageCheck consumer @('--storage-notice-check','Changed presentation fixture')
    Invoke-StorageCheck consumer @('--storage-rebuild-check','reuse',$fixture)
    Invoke-StorageCheck consumer @('--storage-rebuild-check','reject',$old)
    $receipt = (Get-Content (Get-ChildItem $old -Filter 'playback*.json').FullName -Raw | ConvertFrom-Json).Measurement
    $proof = Invoke-StorageCheck consumer @('--storage-build-proof',(Join-Path $root 'measured'),$receipt.ExporterIdentity)
    Set-Content -LiteralPath (Join-Path $old "storage-build-$($receipt.ReceiptHash).json") -Value $proof -Encoding utf8NoBOM
    Invoke-StorageCheck consumer @('--storage-rebuild-check','reuse',$old)
    $file = Join-Path $source 'projects/F10Recorder.Windows/ReplayReferenceCalibration.cs'
    $before = [IO.File]::ReadAllText($file)
    $after = $before.Replace('const long Guard = 16 *', 'const long Guard = 17 *')
    if ($before -eq $after) { throw 'Storage mutation no longer applies.' }
    [IO.File]::WriteAllText($file, $after)
    Build-StorageCandidate changed ('2' * 40)
    Invoke-StorageCheck changed @('--storage-rebuild-check','reject',$fixture)
    Invoke-StorageCheck changed @('--storage-rebuild-check','reject',$old)
    Write-Output "Storage compatibility checks passed in $root"
} finally {
    Assert-StorageBudget 'final'
    $files = Get-ChildItem -LiteralPath $root -File -Recurse |
        Where-Object { $_.Extension -in '.dll','.json','.cs','.resx','.csproj','.props','.targets','.log','.err' }
    $files | Get-FileHash -Algorithm SHA256 |
        Select-Object Hash, @{Name='File';Expression={[IO.Path]::GetRelativePath($root, $_.Path)}} |
        Export-Csv -LiteralPath (Join-Path $root 'hashes.csv') -NoTypeInformation
}
