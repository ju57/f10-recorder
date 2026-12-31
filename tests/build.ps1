# Private working files and indexes, one mutation-only package cache.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if ($MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test build -Parameters @{}
    return
}
$repo = Split-Path $PSScriptRoot
$scenario = $fixtureRoot
$root, $other = foreach ($name in 'a', 'b') {
    $tree = Join-Path $scenario $name
    New-TestCheckout $tree
    # Exercise current development scripts, including edits before commit.
    foreach ($file in 'build.ps1','build-restore-state.ps1','nuget-cache.ps1','clean.ps1',
             'HeldPublication.cs','build-output.ps1','tests/development_command.py') {
        Copy-Item -LiteralPath "$repo/$file" -Destination "$tree/$file"
        $checkouts[$tree].Changes[$file] = (Get-FileHash -LiteralPath "$tree/$file").Hash
    }
    $tree
}
$build = Join-Path $root 'build.ps1'
$priorSdk, $priorCache = $env:F10_DOTNET, $env:F10_NUGET_CACHE
$env:F10_DOTNET = & "$repo/resolve-sdk.ps1"
$env:F10_NUGET_CACHE = Join-Path $scenario 'packages'
try {
    function Assert-BuildFailure([string]$Expected, [string[]]$Options) {
        $log = & pwsh -NoProfile -File $build @Options 2>&1 | Out-String
        if ($LASTEXITCODE -eq 0 -or $log -notmatch $Expected) {
            throw "Expected build failure matching $Expected. Got $log"
        }
    }

    Assert-BuildFailure 'prepare.*online' @('-Offline')

    Assert-BuildFailure 'requires a fresh restore' @('-Publish','-NoticeHostSha256',('a' * 64),'-NoRestore')
    $desktop = "$root/projects/F10Recorder.Desktop"
    $project = "$desktop/F10Recorder.Desktop.csproj"
    $lock = "$desktop/packages.lock.json"
    $original = [IO.File]::ReadAllBytes($project)
    $before = (Get-FileHash $lock).Hash
    try {
        [IO.File]::WriteAllText($project, ([IO.File]::ReadAllText($project) -replace 'Version="([0-9.]+)"', 'Version="[$1]"'))
        Assert-BuildFailure 'NU1004' @()
        if ((Get-FileHash $lock).Hash -ne $before) { throw 'Build modified a lock file.' }
    } finally { [IO.File]::WriteAllBytes($project, $original) }
    $otherJob = Start-Job -ScriptBlock { param($script) & $script } -ArgumentList "$other/build.ps1"
    $priorHome, $priorPackages, $location = $env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $PWD.Path
    $release = & $build
    $otherLog = $otherJob | Wait-Job | Receive-Job
    if (-not ($otherLog -match '^F10 build ') -or -not (Test-Path "$other/bin/avalonia/F10Recorder.Desktop.dll")) {
        throw 'Concurrent checkout failed.'
    }
    if ($priorHome -cne $env:DOTNET_CLI_HOME -or $priorPackages -cne $env:NUGET_PACKAGES -or $location -cne $PWD.Path) {
        throw 'Release build changed the calling environment.'
    }
    if (-not ($release -match '^F10 build .*"Configuration":"Release"')) {
        throw 'Missing Release build identity.'
    }
    $cleanup = "$other/clean.ps1"
    foreach ($name in 'Desktop','Windows','Core') {
        if (!(Test-Path -LiteralPath "$other/.tools/obj-$name.owner")) {
            throw "Expected inventoried intermediates for $name."
        }
    }
    $preview = & $cleanup -Build -WhatIf
    if (!$preview.ReclaimableBytes -or $preview.Build.Bytes -ne $preview.ReclaimableBytes) {
        throw "Expected inventoried Desktop output. $($preview.Exclusions)"
    }
    $retired = & $cleanup -Build
    if ($retired.RemovedBytes -ne $preview.ReclaimableBytes -or (Test-Path -LiteralPath "$other/bin/avalonia")) {
        throw 'Second checkout cleanup disagreed with preview.'
    }
    $cache = & $cleanup -Dependencies -WhatIf
    if (!$cache.ReclaimableBytes -or $cache.ReclaimableBytes -ne (& $cleanup -Dependencies).RemovedBytes) {
        throw "Expected a removable private HTTP cache. $($cache.Exclusions)"
    }
    $fingerprint = & "$other/publication-inputs.ps1"
    $otherDll = "$other/bin/avalonia/F10Recorder.Desktop.dll"
    $null = & "$other/build.ps1" -Offline
    $timestamp = (Get-Item $otherDll).LastWriteTimeUtc
    $cycles = foreach ($cycle in 1..10) {
        $null = & "$other/build.ps1" -Offline
        $report = & $cleanup -Report
        $digest = foreach ($prefix in 'bin/avalonia','.tools/obj-Desktop','.tools/obj-Core','.tools/obj-Windows') {
            $owner = [IO.File]::ReadAllText("$other/$prefix.owner").Split(' ')
            # MSBuild may replace a reference assembly with identical bytes
            # and a new file ID. Compare names, sizes and content hashes.
            $record = "$other/$prefix.$($owner[0]).inventory.json"
            if ((Get-Item $record).Length -ne 77 -or (Get-FileHash $record).Hash -cne $owner[1]) {
                throw 'Expected compact build receipt.'
            }
            $output = $prefix -replace '^\.tools/obj-(.+)$', 'projects/F10Recorder.$1/obj'
            $held = [HeldPublication]::new("$other/$output", $false)
            try {
                $inventory = $held.Inventory
                $bytes = [Text.Encoding]::UTF8.GetBytes(($inventory | ConvertTo-Json -Compress))
                if ((Get-Content -Raw $record | ConvertFrom-Json).sha256 -cne
                    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))) {
                    throw 'Receipt does not match the live inventory.'
                }
            } finally { $held.Dispose() }
            $contents = foreach ($item in $inventory.GetEnumerator()) {
                "$($item.Key) $($item.Value.Substring(48))"
            }
            [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($contents -join "`n"))))
        }
        if ((Get-Item $otherDll).LastWriteTimeUtc -ne $timestamp -or $fingerprint -cne (& "$other/publication-inputs.ps1")) {
            throw 'Incremental rebuild or publication input drift.'
        }
        [pscustomobject]@{ Cycle=$cycle; Payload=$report.ReclaimableBytes; Records=$report.AuditBytes; Contents=$digest -join ',' }
    }
    $cycles | ConvertTo-Json | Set-Content "$fixtureRecords/cycles.json"
    # Each offline build adds four generation receipts and owner records.
    for ($i = 1; $i -lt $cycles.Count; $i++) {
        if ($cycles[$i].Records - $cycles[$i - 1].Records -gt 1KB) {
            throw 'Unexpected growth in build ownership records.'
        }
    }
    if (@($cycles.Payload | Sort-Object -Unique).Count -ne 1 -or @($cycles.Contents | Sort-Object -Unique).Count -ne 1) {
        throw "Unexplained growth or content drift. Inspect $fixtureRecords/cycles.json"
    }
    $consumer = @{ Consumer=$root; Purpose='build-test' }
    $null = & $cleanup -HoldBuild @consumer
    $held = & $cleanup -CloseBuild -Issue 286 -EvidenceStore "$other/artifacts/evidence"
    if (!$held.ClosePending -or !(Test-Path $otherDll)) { throw 'Producer close lost active build.' }
    $settled = & $cleanup -ReleaseBuild @consumer
    if ($settled.ClosePending -or $settled.RemovedBytes -ne $cycles[0].Payload -or
        $settled.Evidence.Count -ne 8 -or (Test-Path $otherDll)) {
        throw "Did not settle all build products. $($settled.Exclusions)"
    }
    $assets = Get-Content "$desktop/obj/project.assets.json" -Raw | ConvertFrom-Json
    if ($assets.project.restore.packagesPath.TrimEnd('\','/') -ne $env:F10_NUGET_CACHE) { throw 'Wrong shared package path.' }

    $dll = "$root/bin/avalonia/F10Recorder.Desktop.dll"
    $written = (Get-Item $dll).LastWriteTimeUtc
    Assert-BuildFailure 'Prepare dependencies online' @('-Offline','-Configuration','Debug')
    $offline = & $build -Offline
    if (-not ($offline -match 'prior.*audit') -or (Get-Item $dll).LastWriteTimeUtc -ne $written) {
        throw 'Expected an incremental build using prior audited inputs.'
    }
    $marker = "$root/bin/avalonia-publish/keep.txt"
    [IO.Directory]::CreateDirectory((Split-Path $marker)) | Out-Null
    [IO.File]::WriteAllText($marker, 'preserve')
    $probe = Join-Path $scenario 'offline.targets'
    Set-Content $probe '<Project>
      <Target Name="CheckOfflineEnvironment" BeforeTargets="CoreCompile">
        <Error Condition="&apos;$(AVALONIA_TELEMETRY_OPTOUT)&apos; != &apos;1&apos;" Text="Avalonia telemetry not disabled" />
      </Target>
    </Project>'
    $previousImport = $env:CustomAfterMicrosoftCommonTargets
    $previousOptOut = $env:AVALONIA_TELEMETRY_OPTOUT
    try {
        $env:CustomAfterMicrosoftCommonTargets = $probe
        $clean = & $build -Clean -Offline
        if ($env:AVALONIA_TELEMETRY_OPTOUT -cne $previousOptOut) { throw 'Changed telemetry preference.' }
    } finally { $env:CustomAfterMicrosoftCommonTargets = $previousImport }
    if ([IO.File]::ReadAllText($marker) -ne 'preserve') { throw 'Clean touched a publication.' }
    if ((Get-Item $dll).LastWriteTimeUtc -le $written) { throw 'Clean did not rebuild Desktop.' }
    $debugBuild = & $build -NoRestore -Configuration Debug
    if (-not ($debugBuild -match '^F10 build .*"Configuration":"Debug"')) { throw 'Expected Debug.' }
    $jobs = 1..2 | ForEach-Object {
        Start-Job -ScriptBlock { param($script) & $script -Offline } -ArgumentList $build
    }
    $parallel = $jobs | Wait-Job | Receive-Job
    if (@($parallel -match '^F10 build ').Count -ne 2 -or -not ($parallel -match 'Waiting for')) {
        throw 'Concurrent builds did not report serialization and both complete.'
    }
    Assert-BuildFailure 'matching locked' @('-NoRestore', '-Publish')
    $targets = Get-Item "$env:F10_NUGET_CACHE/avalonia/*/buildTransitive/Avalonia.targets"
    Rename-Item -LiteralPath $targets.FullName -NewName 'held.targets'
    try { Assert-BuildFailure 'Missing cached package' @('-Offline') }
    finally { Rename-Item -LiteralPath (Join-Path $targets.DirectoryName 'held.targets') -NewName 'Avalonia.targets' }
    Set-Content "$desktop/Broken.cs" '#error deliberate build failure'
    $checkouts[$root].Changes['projects/F10Recorder.Desktop/Broken.cs'] = (Get-FileHash "$desktop/Broken.cs").Hash
    $failed = $false
    $compilerLog = Join-Path $fixtureRecords 'compiler.log'
    try { & $build -Offline | Out-File $compilerLog }
    catch {
        $failed = $_.Exception.Message -match 'build failed' -and
            (Select-String -Quiet -LiteralPath $compilerLog -Pattern 'CS1029')
    }
    if (-not $failed -or $priorHome -cne $env:DOTNET_CLI_HOME -or $priorPackages -cne $env:NUGET_PACKAGES -or
        $location -cne $PWD.Path) { throw 'Compiler failure was lost or changed the caller.' }
    $entry = (Get-Content "$desktop/obj/project.nuget.cache" -Raw | ConvertFrom-Json).expectedPackageFiles[0]
    if (-not $entry.StartsWith($env:F10_NUGET_CACHE + [IO.Path]::DirectorySeparatorChar)) { throw 'Unexpected cache.' }
    Rename-Item -LiteralPath $entry -NewName 'held.sha512'
    Assert-BuildFailure 'Missing cached package' @('-Offline')
    'Passed build checks.'
} finally {
    $env:F10_DOTNET, $env:F10_NUGET_CACHE = $priorSdk, $priorCache
}
