<#
.SYNOPSIS
Build F10 Desktop incrementally using locked dependencies and the selected SDK.
.PARAMETER Configuration
Release (default) or Debug. Both write to bin/avalonia.
.PARAMETER Clean
Rebuild the selected configuration using MSBuild. Excludes publications.
.PARAMETER NoRestore
Reuse an existing locked, audited restore for the same target.
.PARAMETER Offline
Reuse the last successful online build's restore without contacting package sources.
Prepare the same configuration and target online first. No fresh vulnerability data.
.PARAMETER Publish
Publish self-contained win-x64 output to bin/avalonia-publish.
.PARAMETER QueueEnginePath
Supply a queue engine verified against the pinned digests.
.PARAMETER NoticeHostSha256
Isolate an opt-in publication bound to this signed notification host digest.
.EXAMPLE
./build.ps1 -Configuration Debug -Verbose
.EXAMPLE
./build.ps1 -Offline -Clean
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [switch]$Clean,
    [switch]$Offline,
    [switch]$Publish,
    [switch]$NoRestore,
    [string]$QueueEnginePath,
    [string]$NoticeHostSha256
)
$Configuration = if ($Configuration -eq 'Debug') { 'Debug' } else { 'Release' }
$ErrorActionPreference = 'Stop'
$timer = [Diagnostics.Stopwatch]::StartNew()
$lease = $null
try {
    # Release, Debug and RID builds share project assets and CLI state.
    $tools = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '.tools'))
    $lock = Join-Path $tools.FullName 'build.lock'
    $waiting = $false
    while (-not $lease) {
        try {
            $lease = [IO.File]::Open($lock, 'OpenOrCreate', 'ReadWrite', 'None')
        } catch [IO.IOException] {
            if ($timer.Elapsed.TotalMinutes -ge 5) { throw "Cannot acquire $lock. Check other builds. $_" }
            if (-not $waiting) { Write-Output 'Waiting for another build in this worktree.' }
            $waiting = $true
            Start-Sleep -Milliseconds 250
        }
    }
    $receipt = Join-Path $PSScriptRoot ".tools/restore.json"
    $sdk = & (Join-Path $PSScriptRoot 'resolve-sdk.ps1')
    $project = Join-Path $PSScriptRoot 'projects\F10Recorder.Desktop\F10Recorder.Desktop.csproj'
    $buildArgs = @('build', $project, '-c', $Configuration, '-o', (Join-Path $PSScriptRoot 'bin\avalonia'), '-m:1', '--disable-build-servers', '-p:UseSharedCompilation=false')
    $publishPath = Join-Path $PSScriptRoot 'bin\avalonia-publish'
    if ($PSBoundParameters.ContainsKey('NoticeHostSha256')) {
        if (-not $Publish -or $NoticeHostSha256 -cnotmatch '\A[0-9a-fA-F]{64}\z') {
            throw 'NoticeHostSha256 requires -Publish and the SHA-256 of the final signed notification host.'
        }
        if ($NoRestore -or $Offline) {
            throw 'Notification host packaging requires a fresh restore. Omit -NoRestore and -Offline.'
        }
        # Keep the opt-in Desktop and all intermediate files out of the per-user installer.
        $package = Join-Path $PSScriptRoot 'artifacts\notice-package'
        $publishPath = Join-Path $package 'desktop'
        if (Test-Path -LiteralPath $publishPath) { throw 'Notice package output already exists. Preserve or move it first.' }
    }
    if ($Publish) { $buildArgs = @('publish', $project, '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true', '-o', $publishPath, '-m:1', '--disable-build-servers', '-p:UseSharedCompilation=false') }
    if ($NoticeHostSha256) {
        $buildArgs += @('--artifacts-path', (Join-Path $package 'build'))
    }
    if ($Clean) {
        if ($Publish) { throw 'Use -Clean for build output only. Publications are preserved.' }
        $buildArgs += '--no-incremental'
    }
    # Override inherited MSBuild environment values even for ordinary builds.
    $buildArgs += "-p:F10NoticeHostSha256=$NoticeHostSha256"
    $buildArgs += '-p:RestoreLockedMode=true', '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-p:TreatWarningsAsErrors=true'
    if ($NoRestore -or $Offline) { $buildArgs += '--no-restore' }
    if ($QueueEnginePath) {
        $queueEngine = (Get-Item -LiteralPath $QueueEnginePath -ErrorAction Stop).FullName
        $buildArgs += "-p:F10QueueEnginePath=$queueEngine"
    }
    $settings = @{
        DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.tools/home'
        NUGET_PACKAGES = & (Join-Path $PSScriptRoot 'nuget-cache.ps1')
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
        DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
        DOTNET_NOLOGO = '1'
        DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    }
    if ($Offline) { $settings.AVALONIA_TELEMETRY_OPTOUT = '1' }
    $previous = @{}
    Push-Location -LiteralPath $PSScriptRoot
    try {
        foreach ($key in $settings.Keys) {
            $previous[$key] = [Environment]::GetEnvironmentVariable($key)
            [Environment]::SetEnvironmentVariable($key, $settings[$key])
        }
        $state = Join-Path $PSScriptRoot 'build-restore-state.ps1'
        if ($Offline) {
            try {
                $saved = Get-Content -LiteralPath $receipt -Raw
                if ($saved -cne (& $state $sdk $Configuration -Publish:$Publish)) {
                    throw 'Restore inputs or target have changed.'
                }
            } catch { throw "Prepare dependencies online with ./build.ps1 for this target. $_" }
            Write-Output 'Offline build using prior locked restore and audit. No fresh vulnerability data.'
        }
        if ($NoRestore -and -not $Offline) {
            try { $null = & $state $sdk $Configuration -Publish:$Publish }
            catch { throw "Avalonia build failed. Run ./build.ps1 for this target without -NoRestore. $_" }
        }
        Write-Verbose "NuGet packages $env:NUGET_PACKAGES"
        Write-Verbose "$sdk $buildArgs"
        & $sdk @buildArgs
        if ($LASTEXITCODE -ne 0) { throw 'Avalonia build failed.' }
        $outputPath = if ($Publish) { $publishPath } else { Join-Path $PSScriptRoot 'bin\avalonia' }
        $identity = & $sdk (Join-Path $outputPath 'F10Recorder.Desktop.dll') --build-info
        if ($LASTEXITCODE -ne 0 -or $identity -isnot [string] -or -not (Test-Json -Json $identity -ErrorAction SilentlyContinue)) {
            throw 'Expected a single JSON response from Desktop --build-info.'
        }
        $info = ConvertFrom-Json -InputObject $identity -AsHashtable -NoEnumerate
        if ($info -isnot [System.Collections.IDictionary] -or $info.Modified -isnot [bool] -or
            $info.Revision -isnot [string] -or $info.Revision -cnotmatch '^[0-9a-f]{40}$' -or
            $info.InputFingerprint -isnot [string] -or $info.InputFingerprint -cnotmatch '^[A-F0-9]{64}$' -or
            $info.BuildId -isnot [string] -or $info.BuildId -cnotmatch '^[A-F0-9]{64}$' -or
            $info.Configuration -isnot [string] -or $info.Configuration -cne $Configuration -or
            $info.Target -isnot [string] -or $info.Target -cnotmatch '^[a-z0-9.-]+-(x64|x86|arm64|arm)$' -or
            $info.Sdk -isnot [string] -or $info.Sdk -cnotmatch '^\d+\.\d+\.\d+$') {
            throw 'Desktop returned an invalid build identity.'
        }
        if (-not ($Offline -or $NoRestore -or $NoticeHostSha256)) {
            & $state $sdk $Configuration -Publish:$Publish | Set-Content -LiteralPath $receipt -NoNewline
        }
        Write-Output "F10 build $identity"
    } finally {
        foreach ($key in $previous.Keys) {
            # PowerShell coerces $null to an empty string in .NET method calls.
            if ($null -eq $previous[$key]) {
                [Environment]::SetEnvironmentVariable($key, [NullString]::Value)
            } else {
                [Environment]::SetEnvironmentVariable($key, $previous[$key])
            }
        }
        Pop-Location
    }
} finally {
    if ($lease) { $lease.Dispose() }
    Write-Host ('Build elapsed {0:n1}s' -f $timer.Elapsed.TotalSeconds)
}
