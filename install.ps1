<#
.SYNOPSIS
Install a verified Windows x64 development publication without building or changing startup.
.PARAMETER PackagePath
Select a trusted package directory explicitly, including one from another checkout.
Omit to require the current publication matching this checkout. Downgrades are refused.
.PARAMETER Check
Report application, managed engine, pending replacement and sign-in state without writing.
.PARAMETER Recover
Finish a verified interrupted replacement without rebuilding, downloading or launching.
.PARAMETER Reinstall
Replace damaged files only when the installed manifest exactly matches the verified package.
.PARAMETER Launch
Start the installed recorder normally. Existing preferences and activation rules apply.
.EXAMPLE
./install.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess, DefaultParameterSetName="Install")]
param(
    [Parameter(ParameterSetName="Install")][ValidateNotNullOrWhiteSpace()][string]$PackagePath,
    [Parameter(ParameterSetName="Install")][switch]$Reinstall,
    [Parameter(ParameterSetName="Install")][switch]$Launch,
    [Parameter(ParameterSetName="Check", Mandatory)][switch]$Check,
    [Parameter(ParameterSetName="Recovery", Mandatory)][switch]$Recover
)
$ErrorActionPreference = 'Stop'
function Read-Package {
    # Inherited WhatIf suppresses even ForEach-Object projections in the read-only verifier.
    $WhatIfPreference = $false
    & "$PSScriptRoot/verify-publication.ps1" -AcquireLease @selection
}
$selection = @{}
if ($PackagePath) { $selection.PackagePath = $PackagePath }
. "$PSScriptRoot/development-instance.ps1"
function Assert-InstallationIdle {
    if ((Get-Process -Name F10Recorder,F10Recorder.Desktop -ErrorAction SilentlyContinue) -or
        (Get-DevelopmentInstance $appRoot)) {
        throw 'Quit F10 Recorder from its tray menu before reinstalling. Wait for the worker and any accepted saves.'
    }
}

if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'Installation requires x64 Windows.'
}
if (![IO.Path]::IsPathFullyQualified($env:LOCALAPPDATA)) { throw 'Expected an absolute LOCALAPPDATA path.' }
. "$PSScriptRoot/private-storage.ps1"
$policy = Get-Content -Raw -LiteralPath "$PSScriptRoot/engine-checksums.json" | ConvertFrom-Json
$name = "ffmpeg-$($policy.Version)"
$private = Join-Path $env:LOCALAPPDATA F10Recorder.Security
$engine = Join-Path $private $name
$security = [Security.AccessControl.DirectorySecurity]::new()
$security.SetSecurityDescriptorSddlForm("O:$($sid)D:P(A;OICI;FA;;;$sid)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)")
function New-PrivateDirectory([string]$Path) {
    if (!(Test-Path -LiteralPath $Path)) {
        [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($Path), $security)
    }
    Assert-PrivateStorage $Path
}
function Assert-Engine([string]$Path, [string]$Variant) {
    foreach ($relative in '','bin','bin/ffmpeg.exe','bin/ffprobe.exe','LICENSE','README.txt') {
        Assert-PrivateStorage "$Path/$relative"
    }
    if ((Get-FileHash -LiteralPath "$Path/bin/ffmpeg.exe").Hash -ne $policy.Variants.$Variant -or
        (Get-FileHash -LiteralPath "$Path/bin/ffprobe.exe").Hash -ne $policy.Probe -or
        !(Get-Item -LiteralPath "$Path/LICENSE").Length -or !(Get-Item -LiteralPath "$Path/README.txt").Length) {
        throw 'Damaged managed engine.'
    }
}
$pending = Join-Path $private 'pending-install'
function Read-Installed([string]$Path) {
    $WhatIfPreference = $false
    & "$PSScriptRoot/publication-payload.ps1" -PackagePath $Path -Installed
}
function Complete-Replacement([bool]$SwitchApp, [bool]$SwitchEngine) {
    # A rename publishes the entire verified pair as pending before either active
    # directory is moved. Each subsequent rename consumes exactly one source.
    $next = "$pending/application"
    $nextEngine = "$pending/$name"
    $previous = "$pending/previous-application"
    $previousEngine = "$pending/previous-engine"
    try {
        if ($Recover) { Assert-InstallationIdle }
        if ($SwitchApp) {
            # Never move an arrival into history when absence was approved.
            # A conflicting arrival instead makes the new directory rename fail.
            if ($Recover ? [IO.Directory]::Exists($destination) : $existing) {
                [IO.Directory]::Move($destination, $previous)
            }
            if ($SwitchEngine) {
                if ($Recover ? [IO.Directory]::Exists($engine) : ($null -ne $approvedEngine)) {
                    [IO.Directory]::Move($engine, $previousEngine)
                }
                [IO.Directory]::Move($nextEngine, $engine)
            }
            [IO.Directory]::Move($next, $destination)
        }
        [IO.Directory]::Move($pending, "$private/previous-$([guid]::NewGuid().ToString('N'))")
    } catch { throw "Replacement interrupted. Preserve both roots and retry ./install.ps1 -Recover. $($_.Exception.Message)" }
}
function Get-ReplacementIdentity([string]$Path) {
    # File IDs survive a directory rename. A same-version old pair, extra
    # DLL, linked file or changed notice must never stand in for staged files.
    if (!('HeldPublication' -as [type])) { Add-Type -Path "$PSScriptRoot/HeldPublication.cs" }
    $held = [HeldPublication]::new($Path, $false)
    try {
        $held.CheckMembership()
        $json = $held.Inventory | ConvertTo-Json -Compress
        [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($json)))
    } finally { $held.Dispose() }
}
function Get-ActiveIdentity([string]$Path) {
    Assert-LocalPath $Path
    if (Test-Path -LiteralPath $Path) {
        Assert-PrivateStorage $Path
        Get-ReplacementIdentity $Path
    }
}
function Assert-ApprovedInstallation {
    # Reopen the selection to check latest.json, source freshness and new siblings.
    # The original lease protects the approved package files throughout staging.
    $current = Read-Package
    try {
        if ($current.PackagePath -cne $package.PackagePath -or
            $current.Build.BuildId -cne $package.Build.BuildId) {
            throw 'Selected package changed during installation. Preview again.'
        }
    } finally { $current.Lease.Dispose() }
    foreach ($path in $appRoot,$private) {
        if (Test-Path -LiteralPath $path) { Assert-PrivateStorage $path }
    }
    if ((Test-Path -LiteralPath $pending) -or
        $approvedApp -cne (Get-ActiveIdentity $destination) -or
        $approvedEngine -cne (Get-ActiveIdentity $engine)) {
        throw 'Active pair changed during installation. Preview again.'
    }
}
function Read-Replacement {
    $WhatIfPreference = $false
    Assert-PrivateStorage "$pending/receipt.json"
    $receipt = Get-Content -Raw -LiteralPath "$pending/receipt.json" | ConvertFrom-Json
    $app = if ([IO.Directory]::Exists("$pending/application")) { "$pending/application" } else { $destination }
    $tools = if ([IO.Directory]::Exists("$pending/$name")) { "$pending/$name" } else { $engine }
    Assert-PrivateStorage $app
    if ($receipt.EngineDirectory -cne $name -or
        ($app -eq $destination -and $tools -ne $engine) -or
        $receipt.Application -cne (Get-ReplacementIdentity $app) -or
        $receipt.Engine -cne (Get-ReplacementIdentity $tools)) {
        throw 'Unexpected pending installation. Preserve both roots for inspection.'
    }
    $candidate = Read-Installed $app
    Assert-Engine $tools $candidate.Engine
    if ($app -ne $destination -and [IO.Directory]::Exists($destination)) {
        if (!$receipt.Previous -or $receipt.Previous -cne (Get-FileHash -LiteralPath "$destination/publication.json").Hash) {
            throw 'Unexpected active installation during recovery.'
        }
    }
    [pscustomobject]@{
        BuildId = $candidate.Build.BuildId
        Application = $receipt.Application
        Engine = $receipt.Engine
        SwitchApp = $app -ne $destination
        SwitchEngine = $tools -ne $engine
    }
}
function Get-InstallationState {
    $WhatIfPreference = $false
    $state = [ordered]@{
        Application = 'Missing'
        Engine = 'Missing'
        BuildId = $null
        Startup = 'Disabled'
        Interrupted = [IO.Directory]::Exists($pending)
        Problems = @()
    }
    $installed = $null
    if ([IO.Directory]::Exists($destination)) {
        try {
            $installed = Read-Installed $destination
            $state.BuildId = $installed.Build.BuildId
            $state.Application = 'Verified'
        } catch { $state.Application = 'Damaged'; $state.Problems += $_.Exception.Message }
    }
    if ([IO.Directory]::Exists($engine)) {
        try {
            $variant = $installed.Engine
            if (!$variant) {
                Assert-PrivateStorage "$engine/bin"
                Assert-PrivateStorage "$engine/bin/ffmpeg.exe"
                $digest = (Get-FileHash -LiteralPath "$engine/bin/ffmpeg.exe").Hash
                $variant = ($policy.Variants.PSObject.Properties | Where-Object Value -eq $digest).Name
                if (!$variant) { throw 'Unknown engine executable.' }
            }
            Assert-Engine $engine $variant
            $state.Engine = 'Verified'
        } catch { $state.Engine = 'Damaged'; $state.Problems += $_.Exception.Message }
    }
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    try {
        $entry = (Get-ItemProperty -LiteralPath $key -ErrorAction Stop).F10Recorder
        if ($null -ne $entry) {
            $expected = '"' + (Join-Path $destination F10Recorder.exe) + '"'
            $state.Startup = if ($installed -and $entry -eq $expected) { 'Enabled' } else { 'Inconsistent' }
        }
    } catch [Management.Automation.ItemNotFoundException] {
        # An absent Run key also means disabled.
    } catch { $state.Startup = 'Unknown'; $state.Problems += $_.Exception.Message }
    [pscustomobject]$state
}
$acquired = $false
$lock = [Threading.Mutex]::new($true, "Global\F10Recorder.Install.$sid", [ref]$acquired)
$package = $null
try {
    if (!$acquired) { throw 'Another installation in progress. Retry after it completes.' }
    $appRoot = Join-Path $env:LOCALAPPDATA F10Recorder
    $destination = Join-Path $appRoot application
    Assert-LocalPath $engine
    Assert-LocalPath $destination
    foreach ($path in $appRoot,$destination,$private,$engine,$pending) {
        if (Test-Path -LiteralPath $path) { Assert-PrivateStorage $path }
    }
    if ($Check) { return Get-InstallationState }
    Assert-InstallationIdle
    if ($Recover) {
        if (![IO.Directory]::Exists($pending)) { throw 'No interrupted replacement to recover.' }
        $approved = Read-Replacement
        if ($PSCmdlet.ShouldProcess($destination, "Recover $($approved.BuildId)")) {
            Assert-LocalPath $destination
            Assert-LocalPath $engine
            foreach ($path in $appRoot,$private,$pending) { Assert-PrivateStorage $path }
            $current = Read-Replacement
            if ($approved.Application -cne $current.Application -or $approved.Engine -cne $current.Engine -or
                $approved.SwitchApp -ne $current.SwitchApp -or $approved.SwitchEngine -ne $current.SwitchEngine) {
                throw 'Pending replacement changed. Preview recovery again.'
            }
            Complete-Replacement $current.SwitchApp $current.SwitchEngine
            Write-Host "Recovered $($current.BuildId) in $destination"
        }
        return
    }
    if (Test-Path -LiteralPath $pending) { throw 'Interrupted replacement. Run ./install.ps1 -Recover first.' }
    $package = Read-Package
    $approvedApp = Get-ActiveIdentity $destination
    $approvedEngine = Get-ActiveIdentity $engine
    $existing = $null -ne $approvedApp
    if ($existing) {
        if (!(Test-Path -LiteralPath "$destination/publication.json")) {
            throw 'Legacy or unknown installation. Preserve it and use a separate Windows account for testing.'
        }
        Assert-PrivateStorage "$destination/publication.json"
        $previousManifest = (Get-FileHash -LiteralPath "$destination/publication.json").Hash
        if ($Reinstall) {
            if ($previousManifest -cne
                (Get-FileHash -LiteralPath "$($package.PackagePath)/publication.json").Hash) {
                throw 'Reinstallation requires the exact original publication.'
            }
            $installed = $package
        } else {
            $installed = Read-Installed $destination
        }
        $from = $installed.Build
        $to = $package.Build
        if ([version]$package.Runtime -lt [version]$installed.Runtime) {
            throw 'Runtime downgrade refused. Use a separate Windows account for older packages.'
        }
        # Git ancestry cannot prove that unpublished local edits survived.
        if ($from.Modified -and $from.BuildId -cne $to.BuildId) {
            throw 'Installed build is dirty. Possible downgrade. Use a separate Windows account.'
        }
        if ($from.Revision -cne $to.Revision) {
            git --no-lazy-fetch -C $PSScriptRoot merge-base --is-ancestor $from.Revision $to.Revision
            if ($LASTEXITCODE) { throw 'Possible downgrade. Require a verified descendant or use a separate Windows account.' }
        } elseif ($from.BuildId -cne $to.BuildId) {
            throw 'Possible same-revision downgrade. Use a separate Windows account.'
        }
    }
    elseif ($Reinstall) { throw 'No installation to reinstall.' }
    $source = & { $WhatIfPreference = $false; & "$PSScriptRoot/development-engine.ps1" -Variant $package.Engine }
    $tools = 'bin/ffmpeg.exe','bin/ffprobe.exe','LICENSE','README.txt'
    $bytes = ($package.Files.Size | Measure-Object -Sum).Sum
    foreach ($file in $tools) { $bytes += (Get-Item -LiteralPath "$($source.Root)/$name/$file").Length }
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($private))
    if ($drive.DriveType -ne 'Fixed' -or $drive.AvailableFreeSpace -lt ($bytes + 64MB)) {
        throw "Need a fixed drive with at least $($bytes + 64MB) free bytes for staging."
    }
    $action = "Install $($package.Build.BuildId) from $($package.PackagePath)"
    if ($Launch) { $action += ' and launch F10' }
    if (!$PSCmdlet.ShouldProcess($destination, $action)) { return }
    Assert-ApprovedInstallation
    New-PrivateDirectory $appRoot
    New-PrivateDirectory $private
    $stageRoot = Join-Path $private "stage-$([guid]::NewGuid().ToString('N'))"
    try {
        $stage = Join-Path $stageRoot application
        [void][IO.Directory]::CreateDirectory("$stageRoot/$name/bin")
        foreach ($file in $tools) {
            [IO.File]::Copy("$($source.Root)/$name/$file", "$stageRoot/$name/$file")
        }
        Assert-Engine "$stageRoot/$name" $package.Engine
        foreach ($entry in $package.Files) {
            $target = Join-Path $stage $entry.Path
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
            [IO.File]::Copy((Join-Path $package.PackagePath $entry.Path), $target)
        }
        [IO.File]::Copy("$($package.PackagePath)/publication.json", "$stage/publication.json")
        [IO.File]::Move("$stage/F10Recorder.Desktop.exe", "$stage/F10Recorder.exe")
        $null = Read-Installed $stage
        $receipt = @{
            EngineDirectory = $name
            Application = Get-ReplacementIdentity $stage
            Engine = Get-ReplacementIdentity "$stageRoot/$name"
            Previous = if ($existing) { $previousManifest }
        }
        [IO.File]::WriteAllText("$stageRoot/receipt.json", ($receipt | ConvertTo-Json))
    } catch { throw "Staging failed. Preserve $stageRoot and retry installation. $($_.Exception.Message)" }
    Assert-ApprovedInstallation
    Assert-InstallationIdle
    [IO.Directory]::Move($stageRoot, $pending)
    Complete-Replacement $true $true
    Write-Host "Installed $($package.Build.BuildId) in $destination"
    if ($Launch) { Start-Process -FilePath "$destination/F10Recorder.exe" }
} finally {
    try { if ($package) { $package.Lease.Dispose() } }
    finally {
        if ($acquired) { $lock.ReleaseMutex() }
        $lock.Dispose()
    }
}
