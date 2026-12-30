<#
.SYNOPSIS
Uninstall F10 for this user. Use -WhatIf to preview all removal targets without changing them.
#>
[CmdletBinding(SupportsShouldProcess)]
param([switch]$RemoveSettings)
$ErrorActionPreference = 'Stop'
if (![IO.Path]::IsPathFullyQualified($env:LOCALAPPDATA)) { throw 'Expected an absolute LOCALAPPDATA path.' }
. "$PSScriptRoot/private-storage.ps1"
. "$PSScriptRoot/development-instance.ps1"
$acquired = $false
$lock = [Threading.Mutex]::new($true, "Global\F10Recorder.Install.$sid", [ref]$acquired)
try {
    if (!$acquired) { throw 'Another installation in progress.' }
    $appRoot = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'F10Recorder'))
    $expected = [IO.Path]::GetFullPath($env:LOCALAPPDATA) + [IO.Path]::DirectorySeparatorChar
    if (-not $appRoot.StartsWith($expected, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($appRoot) -ne 'F10Recorder') { throw 'Unexpected application directory.' }
    $target = if ($RemoveSettings) { $appRoot } else { Join-Path $appRoot 'application' }
    $privateRoot = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'F10Recorder.Security'))
    if (-not $privateRoot.StartsWith($expected, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($privateRoot) -ne 'F10Recorder.Security') { throw 'Unexpected private storage directory.' }
    Assert-LocalPath $appRoot
    Assert-LocalPath $privateRoot
    if (Test-Path -LiteralPath "$privateRoot/pending-install") { throw 'Run ./install.ps1 -Recover before uninstalling.' }
    if ((Get-Process -Name F10Recorder,F10Recorder.Desktop -ErrorAction SilentlyContinue) -or
        (Get-DevelopmentInstance $appRoot)) { throw 'Quit F10 Recorder from its tray menu first.' }
    if (Test-Path -LiteralPath $privateRoot) {
        $privateAncestor = Get-Item -LiteralPath $privateRoot
        while ($null -ne $privateAncestor) {
            if ($privateAncestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Private storage path contains a reparse point; automatic cleanup refused.' }
            $privateAncestor = $privateAncestor.Parent
        }
        $privateDirectories = @(Get-Item -LiteralPath $privateRoot) + @(Get-ChildItem -LiteralPath $privateRoot -Directory -Recurse -Force)
        if ($privateDirectories | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) { throw 'Private storage contains a reparse point; automatic cleanup refused.' }
    }
    $targets = "$target, $privateRoot (including previous installations), F10Recorder sign-in entry"
    if (!$RemoveSettings) { $targets += ", $appRoot/runtime, $appRoot/media-engine.json" }
    if (!$PSCmdlet.ShouldProcess($targets, 'Remove')) { return }
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    Remove-ItemProperty -LiteralPath $runKey -Name F10Recorder -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
    if (-not $RemoveSettings) {
        $runtime = [IO.Path]::GetFullPath((Join-Path $appRoot 'runtime'))
        if (-not $runtime.StartsWith($appRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected runtime directory.' }
        if (Test-Path -LiteralPath $runtime) { Remove-Item -LiteralPath $runtime -Recurse -Force }
        $engineMetadata = Join-Path $appRoot 'media-engine.json'
        if (Test-Path -LiteralPath $engineMetadata) { Remove-Item -LiteralPath $engineMetadata -Force }
    }
    if (Test-Path -LiteralPath $privateRoot) {
        Remove-Item -LiteralPath $privateRoot -Recurse -Force
    }
    Write-Host 'F10 Recorder uninstalled. Saved clips were preserved.'
} finally {
    if ($acquired) { $lock.ReleaseMutex() }
    $lock.Dispose()
}
