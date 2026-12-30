<#
.SYNOPSIS
Inspect development prerequisites or prepare the repository SDK or worktree recording engine.
.PARAMETER Check
Report Desktop prerequisites by file inspection without setup, restore or launch.
.PARAMETER Json
Return one JSON report. Implies Check. Inspect the status of each activity.
.PARAMETER ArchivePath
Use a local SDK zip or, with -RecordingEngine, the approved FFmpeg zip. Repository digests still apply.
.PARAMETER RecordingEngine
Prepare only the Windows x64 development engine. Reuse verified files offline.
.PARAMETER QueueEnginePath
Select an approved patched engine by digest, as for build.ps1. Requires -RecordingEngine.
.EXAMPLE
./setup-development.ps1 -Check -Json | ConvertFrom-Json
.EXAMPLE
./setup-development.ps1 -RecordingEngine -ArchivePath C:\downloads\ffmpeg-9.0.2-essentials_build.zip
#>
[CmdletBinding(DefaultParameterSetName='Prepare')]
param(
    [Parameter(ParameterSetName='Prepare')][ValidateNotNullOrEmpty()][string]$ArchivePath,
    [Parameter(ParameterSetName='Prepare')][switch]$RecordingEngine,
    [Parameter(ParameterSetName='Prepare')][ValidateNotNullOrEmpty()][string]$QueueEnginePath,
    [Parameter(ParameterSetName='Check')][switch]$Check,
    [Parameter(ParameterSetName='Check')][switch]$Json
)
$ErrorActionPreference = 'Stop'
if ($PSCmdlet.ParameterSetName -eq 'Check') {
    & (Join-Path $PSScriptRoot 'check-development.ps1') -Json:$Json
    return
}
if ($RecordingEngine) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Write-Verbose 'Verifying the development recording engine.'
    $result = & (Join-Path $PSScriptRoot 'development-engine.ps1') -Prepare -ArchivePath $ArchivePath -QueueEnginePath $QueueEnginePath
    Write-Host "Verified $($result.Variant) engine in $($timer.Elapsed)."
    return $result
}
if ($QueueEnginePath) { throw 'Use -QueueEnginePath with -RecordingEngine.' }

$existing = & (Join-Path $PSScriptRoot 'resolve-sdk.ps1') -Optional
if ($existing) { return }
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'Only Windows x64 has an approved download. Supply a compatible SDK via F10_DOTNET or PATH.'
}
$policy = & (Join-Path $PSScriptRoot 'sdk-policy.ps1')
$version = $policy.Version
if ($policy.Sha512 -notmatch '^[0-9a-f]{128}$') { throw "No approved Windows x64 checksum for $version." }
$cache = [IO.Directory]::CreateDirectory((Split-Path $policy.Directory)).FullName
$timer = [Diagnostics.Stopwatch]::StartNew()
while ($true) {
    try {
        $lease = [IO.File]::Open("$($policy.Directory).lock", 'OpenOrCreate', 'ReadWrite', 'None')
        break
    } catch [IO.IOException] {
        if (($_.Exception.HResult -band 65535) -ne 32 -or $timer.Elapsed.TotalMinutes -ge 5) { throw }
        Start-Sleep -Milliseconds 250
    }
}
try {
    # A peer may have published while we waited. Never repair in place.
    $existing = & (Join-Path $PSScriptRoot 'resolve-sdk.ps1') -Optional
    if ($existing) { return }
    if (Test-Path -LiteralPath $policy.Directory) {
        throw "Unverified SDK at $($policy.Directory). Preserve it and choose a new F10_SDK_CACHE."
    }
    $volume = (Get-Item -LiteralPath $cache).PSDrive
    if ($volume.Free -lt 3GB) { throw "Need 3 GiB free for SDK download and extraction under $cache." }
    $stage = Join-Path $cache "$version-$([guid]::NewGuid())"
    $download = -not $ArchivePath
    if ($download) {
        $ArchivePath = "$stage.zip"
        $url = "https://builds.dotnet.microsoft.com/dotnet/Sdk/$version/dotnet-sdk-$version-win-x64.zip"
        Invoke-WebRequest -Uri $url -OutFile $ArchivePath
    }
    $file = [IO.File]::OpenRead((Get-Item -LiteralPath $ArchivePath).FullName)
    try {
        if ((Get-FileHash -InputStream $file -Algorithm SHA512).Hash -ne $policy.Sha512) {
            throw "SDK SHA-512 verification failed. Preserved $ArchivePath."
        }
        $file.Position = 0
        [IO.Compression.ZipFile]::ExtractToDirectory($file, $stage)
    } finally { $file.Dispose() }
    $hostPath = Join-Path $stage 'dotnet.exe'
    $null = & (Join-Path $PSScriptRoot 'resolve-sdk.ps1') -Dotnet $hostPath -Exact
    @{ archive = $policy.Sha512; host = (Get-FileHash -LiteralPath $hostPath).Hash } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'verified.json')
    [IO.Directory]::Move($stage, $policy.Directory)
    $null = & (Join-Path $PSScriptRoot 'resolve-sdk.ps1')
    if ($download -and (Get-FileHash -LiteralPath $ArchivePath -Algorithm SHA512).Hash -eq $policy.Sha512) {
        Remove-Item -LiteralPath $ArchivePath
    }
} finally { $lease.Dispose() }
