# Match a successful locked restore without asking NuGet to consult its sources.
param([string]$Sdk, [string]$Configuration, [switch]$Publish)
$ErrorActionPreference = 'Stop'
$version = & $Sdk --version
if ($LASTEXITCODE) { throw 'Unable to identify the SDK.' }
$inputs = @('global.json', 'projects/Directory.Build.props', 'projects/Directory.Build.targets')
$lock = if ($Publish) { 'packages.win-x64.lock.json' } else { 'packages.lock.json' }
foreach ($name in 'Core', 'Windows', 'Desktop') {
    $project = "projects/F10Recorder.$name"
    $inputs += "$project/F10Recorder.$name.csproj", "$project/$lock", "$project/obj/project.assets.json",
        "$project/obj/F10Recorder.$name.csproj.nuget.g.props", "$project/obj/F10Recorder.$name.csproj.nuget.g.targets",
        "$project/obj/project.nuget.cache"
    $assets = Get-Content -Raw -LiteralPath "$project/obj/project.assets.json" | ConvertFrom-Json -AsHashtable
    $restore = $assets.project.restore
    $locks = $restore.restoreLockProperties
    $audit = $restore.restoreAuditProperties
    if (-not $locks.restoreLockedMode -or ($locks.nuGetLockFilePath -and $locks.nuGetLockFilePath -ne $lock) -or
        ($Publish -and -not $locks.nuGetLockFilePath) -or -not $restore.warningProperties.allWarningsAsErrors -or
        $audit.enableAudit -ne 'true' -or $audit.auditMode -ne 'all') {
        throw "Expected a matching locked restore with audit and warnings as errors for $project."
    }
    # NuGet guards imports with Exists(). A surviving marker alone can silently
    # omit a missing buildTransitive target and still produce a successful build.
    foreach ($library in $assets.libraries.Values) {
        if ($library.type -ne 'package') { continue }
        foreach ($file in $library.files) {
            $path = [IO.Path]::Combine($restore.packagesPath, $library.path, $file)
            if (-not [IO.File]::Exists($path)) { throw "Missing cached package file $path." }
        }
    }
    $cache = Get-Content -Raw -LiteralPath "$project/obj/project.nuget.cache" | ConvertFrom-Json
    if (-not $cache.success) { throw "Unsuccessful restore for $project." }
    foreach ($file in $cache.expectedPackageFiles) {
        if (-not [IO.File]::Exists($file)) { throw "Missing cached package $file." }
    }
}
[ordered]@{
    sdk = $Sdk
    version = $version
    packages = $env:NUGET_PACKAGES
    configuration = $Configuration
    publish = $Publish.IsPresent
    hashes = (Get-FileHash -LiteralPath $inputs).Hash
} | ConvertTo-Json -Compress
