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
Publish self-contained win-x64 output to a fresh directory under bin/publications.
.PARAMETER ReleaseCandidate
Require -Publish, Release configuration and a clean Git checkout. Keep outside ordinary selection.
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
    [switch]$ReleaseCandidate,
    [switch]$NoRestore,
    [string]$QueueEnginePath,
    [string]$NoticeHostSha256
)
$Configuration = if ($Configuration -eq 'Debug') { 'Debug' } else { 'Release' }
$ErrorActionPreference = 'Stop'
$id = $publishPath = $null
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
    if ((Get-ChildItem -LiteralPath $tools.FullName -Filter 'build-consumer-*.json' -Force) -or
        (Test-Path -LiteralPath "$PSScriptRoot/.tools/build-close.pending")) {
        throw 'A consumer or pending closeout protects this build. Check ./clean.ps1 -Report.'
    }
    if (-not $Publish) {
        . "$PSScriptRoot/development-instance.ps1"
        Assert-DesktopOutputIdle (Join-Path $PSScriptRoot 'bin/avalonia/F10Recorder.Desktop.exe')
    }
    $receipt = Join-Path $PSScriptRoot ".tools/restore.json"
    if ($ReleaseCandidate) {
        if (-not $Publish -or $Configuration -ne 'Release') { throw 'ReleaseCandidate requires -Publish and Release.' }
        $sourceDigest = & "$PSScriptRoot/publication-inputs.ps1" -RequireTracked
        $changes = git -C $PSScriptRoot --no-optional-locks status --porcelain --untracked-files=normal
        if ($LASTEXITCODE -or $changes) { throw 'Release candidates require a clean checkout.' }
    }
    $intermediates = @(
        if (!$NoticeHostSha256) {
            foreach ($name in 'Desktop','Core','Windows') {
                Join-Path $PSScriptRoot "projects/F10Recorder.$name/obj"
            }
        }
    )
    $protectedRoots = @(
        $intermediates
        if (!$Publish) { Join-Path $PSScriptRoot 'bin/avalonia' }
        if (!$Offline -and !$NoRestore) { Join-Path $PSScriptRoot '.tools/nuget-http' }
    )
    foreach ($path in $protectedRoots) {
        foreach ($marker in "$path.reference","$path.retain") {
            if (Test-Path -LiteralPath $marker) { throw "Protected by $marker." }
        }
    }
    $sdk = & (Join-Path $PSScriptRoot 'resolve-sdk.ps1')
    $project = Join-Path $PSScriptRoot 'projects\F10Recorder.Desktop\F10Recorder.Desktop.csproj'
    $buildArgs = @('build', $project, '-c', $Configuration, '-o', (Join-Path $PSScriptRoot 'bin\avalonia'), '-m:1', '--disable-build-servers', '-p:UseSharedCompilation=false')
    if ($Publish) {
        $store = Join-Path $PSScriptRoot 'bin/publications'
        $id = [guid]::NewGuid().ToString('N')
        $publishPath = Join-Path $store "staging/$id"
    }
    if ($PSBoundParameters.ContainsKey('NoticeHostSha256')) {
        if (-not $Publish -or $NoticeHostSha256 -cnotmatch '\A[0-9a-fA-F]{64}\z') {
            throw 'NoticeHostSha256 requires -Publish and the SHA-256 of the final signed notification host.'
        }
        if ($NoRestore -or $Offline) {
            throw 'Notification host packaging requires a fresh restore. Omit -NoRestore and -Offline.'
        }
        # Keep the opt-in Desktop and all intermediate files out of the per-user installer.
        $package = Join-Path $PSScriptRoot 'artifacts\notice-package'
        $publishPath = Join-Path $package "staging/$id"
        if (Test-Path -LiteralPath "$package/desktop") { throw 'Notice package output already exists. Preserve or move it first.' }
    }
    if ($Publish) {
        $parent = [IO.DirectoryInfo]::new($publishPath).Parent
        while ($parent) {
            if ($parent.Exists -and ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Refusing redirected publication directory $parent."
            }
            $parent = $parent.Parent
        }
        if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($publishPath)).AvailableFreeSpace -lt 3GB) {
            throw 'Publication needs 3 GiB free in the checkout. Preserve existing publications and evidence.'
        }
        if (Test-Path -LiteralPath $publishPath) { throw 'Expected a fresh publication directory.' }
        $buildArgs = @('publish', $project, '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true',
            '-o', $publishPath, '-m:1', '--disable-build-servers', '-p:UseSharedCompilation=false')
    }
    if ($NoticeHostSha256) {
        $buildArgs += @('--artifacts-path', (Join-Path $package "build/$id"))
    }
    if ($Clean) {
        if ($Publish) { throw 'Use -Clean for build output only. Publications are preserved.' }
        $buildArgs += '--no-incremental'
    }
    # Override inherited MSBuild environment values even for ordinary builds.
    $buildArgs += "-p:F10NoticeHostSha256=$NoticeHostSha256"
    $buildArgs += '-p:RestoreLockedMode=true', '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-p:TreatWarningsAsErrors=true'
    if ($NoRestore -or $Offline) { $buildArgs += '--no-restore' }
    $engine = 'Stock'
    if ($QueueEnginePath) {
        $queueEngine = (Get-Item -LiteralPath $QueueEnginePath -ErrorAction Stop).FullName
        $buildArgs += "-p:F10QueueEnginePath=$queueEngine"
        if ($Publish) {
            $digest = (Get-FileHash -LiteralPath $queueEngine).Hash
            $pins = (Get-Content -Raw -LiteralPath "$PSScriptRoot/engine-checksums.json" | ConvertFrom-Json).Variants
            $engine = $pins.PSObject.Properties | Where-Object { $_.Name -ne 'Stock' -and $_.Value -eq $digest } |
                Select-Object -ExpandProperty Name
            if (-not $engine) { throw 'Expected an approved queue engine.' }
        }
    } else {
        $buildArgs += '-p:F10QueueEnginePath='
    }
    $settings = @{
        DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.tools/home'
        NUGET_PACKAGES = & (Join-Path $PSScriptRoot 'nuget-cache.ps1')
        NUGET_HTTP_CACHE_PATH = Join-Path $PSScriptRoot '.tools/nuget-http'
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
        if ($Publish -and !$ReleaseCandidate) { $sourceDigest = & "$PSScriptRoot/publication-inputs.ps1" }
        . "$PSScriptRoot/build-output.ps1"
        $inventories = foreach ($path in $protectedRoots) { Start-OutputInventory $path }
        $roots = @(
            if ($Publish) { $publishPath } else { Join-Path $PSScriptRoot 'bin/avalonia' }
            if ($NoticeHostSha256) { Join-Path $package "build/$id" }
            $intermediates
            $settings.NUGET_HTTP_CACHE_PATH
            $settings.DOTNET_CLI_HOME
        )
        function New-BuildBudget([string]$Path, [string]$Purpose, [long]$Bytes) {
            $parent = [IO.DirectoryInfo]::new($Path)
            while (!$parent.Exists) {
                $parent = $parent.Parent
                if (!$parent) { throw "Cannot locate storage for $Path." }
            }
            @{ parent=$parent.FullName; budget=$Bytes+64MB; reserve=3GB; shutdown=64MB; outputs=@{$Purpose=@{bytes=$Bytes}} }
        }
        $budget = @(
            New-BuildBudget $PSScriptRoot 'Build, intermediates, HTTP cache, reports and staging' 1GB
            New-BuildBudget ([IO.Path]::GetTempPath()) 'SDK temporary files' 512MB
            if (!$Offline -and !$NoRestore) {
                New-BuildBudget $settings.NUGET_PACKAGES 'Shared locked package downloads and extraction' 2GB
            }
        )
        $plan = Join-Path $tools.FullName "build-$([guid]::NewGuid().ToString('N')).json"
        $budget | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $plan
        $paths = foreach ($rootPath in $roots) { '--remaining'; $rootPath }
        foreach ($candidate in $inventories) {
            if ($candidate.Owner) { $paths += '--build-owner', $candidate.Location, $candidate.Owner }
        }
        # Keep NuGet's inter-process locks shared across F10 builds without
        # traversing unrelated TEMP or the entire shared package cache.
        $paths += '--scratch', (Join-Path ([IO.Path]::GetTempPath()) 'F10Recorder-SDK')
        if (!$Offline -and !$NoRestore) {
            $lockName = if ($Publish) { 'packages.win-x64.lock.json' } else { 'packages.lock.json' }
            $versions = foreach ($name in 'Desktop','Core','Windows') {
                $lockPath = Join-Path $PSScriptRoot "projects/F10Recorder.$name/$lockName"
                $locked = Get-Content -Raw -LiteralPath $lockPath | ConvertFrom-Json -AsHashtable
                foreach ($target in $locked.dependencies.Values) {
                    foreach ($entry in $target.GetEnumerator()) {
                        if ($entry.Value.type -eq 'Project') { continue }
                        if ($entry.Key -notmatch '^[a-z0-9_][a-z0-9_.-]*$' -or
                            $entry.Value.resolved -notmatch '^[0-9][a-z0-9.+-]*$') { throw 'Invalid package lock.' }
                        "$($entry.Key)/$($entry.Value.resolved)".ToLowerInvariant()
                    }
                }
            }
            foreach ($version in $versions | Sort-Object -Unique) {
                $paths += '--package', (Join-Path $settings.NUGET_PACKAGES $version)
            }
        }
        & python -B "$PSScriptRoot/tests/development_command.py" --plan $plan @paths -- $sdk @buildArgs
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
        if ($Publish) {
            $revision = git -C $PSScriptRoot rev-parse HEAD
            if ($LASTEXITCODE -or $revision -cne $info.Revision) { throw 'Source revision changed. Publish again.' }
            $changes = git -C $PSScriptRoot --no-optional-locks status --porcelain --untracked-files=normal
            if ($LASTEXITCODE -or [bool]$changes -ne $info.Modified) { throw 'Source state changed. Publish again.' }
            $version = & $sdk --version
            if ($LASTEXITCODE -or $version -cne $info.Sdk) { throw 'Publication SDK mismatch.' }
            foreach ($notice in 'LICENSE','THIRD_PARTY_NOTICES') {
                if ((Get-FileHash -LiteralPath "$PSScriptRoot/$notice").Hash -ne
                    (Get-FileHash -LiteralPath "$publishPath/$notice").Hash) {
                    throw "Mismatched publication notice $notice."
                }
            }
            $runtime = Get-Content -Raw -LiteralPath "$publishPath/F10Recorder.Desktop.runtimeconfig.json" | ConvertFrom-Json
            $files = foreach ($file in Get-ChildItem -LiteralPath $publishPath -Recurse -File -Force) {
                [ordered]@{
                    Path = [IO.Path]::GetRelativePath($publishPath, $file.FullName).Replace('\','/')
                    Size = $file.Length
                    Sha256 = (Get-FileHash -LiteralPath $file.FullName).Hash
                }
            }
            $manifest = [ordered]@{
                Schema = 1
                Build = $info
                SourceDigest = $sourceDigest
                Runtime = $runtime.runtimeOptions.includedFrameworks[0].version
                Engine = $engine
                NoticeHostSha256 = $NoticeHostSha256
                ReleaseCandidate = $ReleaseCandidate.IsPresent
                Notices = @('LICENSE','THIRD_PARTY_NOTICES')
                Files = $files
            }
            $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$publishPath/publication.json"
            if ($NoticeHostSha256 -or $ReleaseCandidate) {
                $null = & "$PSScriptRoot/publication-payload.ps1" -PackagePath $publishPath -ExpectedEngine $engine -NoticeHostSha256 $NoticeHostSha256
                if ($sourceDigest -cne (& "$PSScriptRoot/publication-inputs.ps1" -RequireTracked:$ReleaseCandidate)) {
                    throw 'Publication inputs changed. Run ./build.ps1 -Publish again.'
                }
            }
            if ($NoticeHostSha256) {
                $destination = Join-Path $package 'desktop'
                [IO.Directory]::Move($publishPath, $destination)
            } elseif ($ReleaseCandidate) {
                [void][IO.Directory]::CreateDirectory("$store/candidates")
                $destination = Join-Path $store "candidates/$id"
                [IO.Directory]::Move($publishPath, $destination)
            } else {
                $destination = Join-Path $store $id
                & "$PSScriptRoot/promote-publication.ps1" -Id $id -BuildLock $lease -ExpectedEngine $engine
            }
            Write-Output "F10 publication $destination"
        }
        if (!$QueueEnginePath -and !$ReleaseCandidate -and !$NoticeHostSha256) {
            foreach ($candidate in $inventories) { Complete-OutputInventory $candidate.Path $info.BuildId }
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
} catch {
    if ($Publish -and $publishPath -and $id -and !$ReleaseCandidate -and !$NoticeHostSha256) {
        $_.Exception.Data['F10PublicationId'] = $id
    }
    throw
} finally {
    if ($lease) { $lease.Dispose() }
    Write-Host ('Build elapsed {0:n1}s' -f $timer.Elapsed.TotalSeconds)
}
