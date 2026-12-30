<#
.SYNOPSIS
Install a verified Windows x64 development publication without building or changing startup.
.PARAMETER PackagePath
Select a trusted package directory explicitly, including one from another checkout.
Omit to require the current publication matching this checkout. Downgrades are refused.
.PARAMETER Launch
Start the installed recorder normally. Existing preferences and activation rules apply.
.EXAMPLE
./install.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateNotNullOrWhiteSpace()][string]$PackagePath,
    [switch]$Launch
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
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$acquired = $false
$lock = [Threading.Mutex]::new($true, "Global\F10Recorder.Install.$sid", [ref]$acquired)
$package = $null
try {
    if (!$acquired) { throw 'Another installation in progress. Retry after it completes.' }
    $package = Read-Package
    $appRoot = Join-Path $env:LOCALAPPDATA 'F10Recorder'
    $destination = Join-Path $appRoot application
    if ((Test-Path -LiteralPath $appRoot) -and
        ([IO.File]::GetAttributes($appRoot) -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Refusing a redirected F10Recorder directory.'
    }
    Assert-InstallationIdle
    $existing = Test-Path -LiteralPath $destination
    if ($existing) {
        if (!(Test-Path -LiteralPath "$destination/publication.json")) {
            throw 'Legacy or unknown installation. Preserve it and use a separate Windows account for testing.'
        }
        $installed = & { $WhatIfPreference = $false; & "$PSScriptRoot/publication-payload.ps1" -PackagePath $destination -Installed }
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
    $action = "Install $($package.Build.BuildId) from $($package.PackagePath)"
    if ($Launch) { $action += ' and launch F10' }
    if (!$PSCmdlet.ShouldProcess($destination, $action)) { return }
    $stage = Join-Path $appRoot "stage-$([guid]::NewGuid().ToString('N'))"
    foreach ($entry in $package.Files) {
        $target = Join-Path $stage $entry.Path
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy((Join-Path $package.PackagePath $entry.Path), $target)
    }
    [IO.File]::Copy("$($package.PackagePath)/publication.json", "$stage/publication.json")
    $null = & "$PSScriptRoot/publication-payload.ps1" -PackagePath $stage
    [IO.File]::Move("$stage/F10Recorder.Desktop.exe", "$stage/F10Recorder.exe")
    Assert-InstallationIdle
    $previous = Join-Path $appRoot "previous-$([guid]::NewGuid().ToString('N'))"
    if ($existing) { [IO.Directory]::Move($destination, $previous) }
    try { [IO.Directory]::Move($stage, $destination) }
    catch {
        if ($existing) { [IO.Directory]::Move($previous, $destination) }
        throw
    }
    Write-Host "Installed $($package.Build.BuildId) in $destination"
    if ($Launch) { Start-Process -FilePath "$destination/F10Recorder.exe" }
} finally {
    try { if ($package) { $package.Lease.Dispose() } }
    finally {
        if ($acquired) { $lock.ReleaseMutex() }
        $lock.Dispose()
    }
}
