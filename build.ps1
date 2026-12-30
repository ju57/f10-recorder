param([switch]$Publish, [switch]$NoRestore, [string]$QueueEnginePath, [string]$NoticeHostSha256)
$ErrorActionPreference = 'Stop'
$sdk = & (Join-Path $PSScriptRoot 'resolve-sdk.ps1')
$project = Join-Path $PSScriptRoot 'projects\F10Recorder.Desktop\F10Recorder.Desktop.csproj'
$buildArgs = @('build', $project, '-c', 'Release', '-o', (Join-Path $PSScriptRoot 'bin\avalonia'), '-m:1', '--disable-build-servers', '-p:UseSharedCompilation=false')
$publishPath = Join-Path $PSScriptRoot 'bin\avalonia-publish'
if ($PSBoundParameters.ContainsKey('NoticeHostSha256')) {
    if (-not $Publish -or $NoticeHostSha256 -cnotmatch '\A[0-9a-fA-F]{64}\z') {
        throw 'NoticeHostSha256 requires -Publish and the SHA-256 of the final signed notification host.'
    }
    # Keep the opt-in Desktop and all intermediate files out of the per-user installer.
    $package = Join-Path $PSScriptRoot 'artifacts\notice-package'
    $publishPath = Join-Path $package 'desktop'
    if (Test-Path -LiteralPath $publishPath) { throw 'Notice package output already exists. Preserve or move it first.' }
}
if ($Publish) { $buildArgs = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', $publishPath, '-m:1', '--disable-build-servers', '-p:UseSharedCompilation=false') }
if ($NoticeHostSha256) {
    $buildArgs += @('--artifacts-path', (Join-Path $package 'build'))
}
# Override inherited MSBuild environment values even for ordinary builds.
$buildArgs += "-p:F10NoticeHostSha256=$NoticeHostSha256"
if ($NoRestore) { $buildArgs += '--no-restore' }
if ($QueueEnginePath) {
    $queueEngine = (Get-Item -LiteralPath $QueueEnginePath -ErrorAction Stop).FullName
    $buildArgs += "-p:F10QueueEnginePath=$queueEngine"
}
$settings = @{
    DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.tools/home'
    NUGET_PACKAGES = Join-Path $PSScriptRoot '.tools/packages'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_NOLOGO = '1'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
}
$previous = @{}
Push-Location -LiteralPath $PSScriptRoot
try {
    foreach ($key in $settings.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, $settings[$key])
    }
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
        $info.Configuration -isnot [string] -or $info.Configuration -cnotin 'Release', 'Debug' -or
        $info.Target -isnot [string] -or $info.Target -cnotmatch '^[a-z0-9.-]+-(x64|x86|arm64|arm)$' -or
        $info.Sdk -isnot [string] -or $info.Sdk -cnotmatch '^\d+\.\d+\.\d+$') {
        throw 'Desktop returned an invalid build identity.'
    }
    Write-Output "F10 build $identity"
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
    Pop-Location
}
