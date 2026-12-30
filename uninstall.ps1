<#
.SYNOPSIS
Uninstall verified F10 files for this user. Use -WhatIf to preview removal.
.PARAMETER RemoveSettings
Also remove settings.json. Keep media, recovery data, backups and unknown files.
#>
[CmdletBinding(SupportsShouldProcess)]
param([switch]$RemoveSettings)
$ErrorActionPreference = 'Stop'
if (![IO.Path]::IsPathFullyQualified($env:LOCALAPPDATA)) { throw 'Expected an absolute LOCALAPPDATA path.' }
. "$PSScriptRoot/private-storage.ps1"
. "$PSScriptRoot/development-instance.ps1"
$appRoot = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA F10Recorder))
$privateRoot = Join-Path $env:LOCALAPPDATA F10Recorder.Security
$application = Join-Path $appRoot application
$settings = Join-Path $appRoot settings.json
$policy = Get-Content -LiteralPath "$PSScriptRoot/engine-checksums.json" -Raw | ConvertFrom-Json
$engine = Join-Path $privateRoot "ffmpeg-$($policy.Version)"

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Read-StartupEntry {
    try { $run = Get-Item -LiteralPath $runKey -ErrorAction Stop }
    catch [Management.Automation.ItemNotFoundException] { return }
    try {
        if ('F10Recorder' -notin $run.GetValueNames()) { return }
        $type = $run.GetValueKind('F10Recorder')
        $value = $run.GetValue('F10Recorder', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($null -eq $value) { throw 'Cannot verify F10Recorder sign-in entry.' }
        ConvertTo-Json -InputObject ([ordered]@{ Type = $type.ToString(); Value = $value }) -Compress
    } finally { $run.Dispose() }
}

function Get-RemovalPlan([switch]$CheckLocks) {
    $WhatIfPreference = $false
    Assert-LocalPath $appRoot
    Assert-LocalPath $privateRoot
    foreach ($path in $appRoot,$privateRoot,$application,$engine) {
        if (Test-Path -LiteralPath $path) { Assert-PrivateStorage $path }
    }
    if (Test-Path -LiteralPath "$privateRoot/pending-install") { throw 'Run ./install.ps1 -Recover before uninstalling.' }
    $files = [Collections.Generic.List[string]]::new()
    $directories = [Collections.Generic.List[string]]::new()
    if (Test-Path -LiteralPath $application) {
        $manifest = & "$PSScriptRoot/publication-payload.ps1" -PackagePath $application -Installed
        foreach ($entry in $manifest.Files) {
            $name = if ($entry.Path -eq 'F10Recorder.Desktop.exe') { 'F10Recorder.exe' } else { $entry.Path }
            $files.Add((Join-Path $application $name))
        }
        $files.Add("$application/publication.json")
        # Only prune now-empty parents of verified files, deepest first.
        $parents = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($file in $files) {
            for ($dir = [IO.FileInfo]::new($file).Directory; $dir.FullName -ne $appRoot; $dir = $dir.Parent) {
                if (!$parents.Add($dir.FullName)) { break }
                Assert-PrivateStorage $dir.FullName
            }
        }
        foreach ($dir in $parents | Sort-Object Length -Descending) { $directories.Add($dir) }
        if (Test-Path -LiteralPath $engine) {
            Assert-PrivateStorage "$engine/bin"
            foreach ($tool in 'bin/ffmpeg.exe','bin/ffprobe.exe','README.txt','LICENSE') {
                $files.Add("$engine/$tool")
            }
            if ((Get-FileHash -LiteralPath "$engine/bin/ffmpeg.exe").Hash -ne $policy.Variants.($manifest.Engine) -or
                (Get-FileHash -LiteralPath "$engine/bin/ffprobe.exe").Hash -ne $policy.Probe) {
                throw 'Unverified managed engine. Preserve it for inspection.'
            }
            $directories.Add("$engine/bin")
            $directories.Add($engine)
        }
    }
    if ($RemoveSettings -and (Test-Path -LiteralPath $settings)) { $files.Add($settings) }
    foreach ($path in $files) {
        Assert-PrivateStorage $path
        if (![IO.File]::Exists($path)) { throw "Expected an ordinary file at $path." }
    }
    $roots = @($application,$engine | Where-Object { $directories.Contains($_) })
    $known = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($path in $files + $directories) { [void]$known.Add([IO.Path]::GetFullPath($path)) }
    foreach ($path in $roots) {
        foreach ($child in Get-ChildItem -LiteralPath $path -Recurse -Force) {
            if (!$known.Contains($child.FullName)) { throw "Unexpected installation content. Preserve $child before retrying." }
        }
    }
    if ($CheckLocks -and $roots.Count) {
        if (!('HeldPublication' -as [type])) { Add-Type -Path "$PSScriptRoot/HeldPublication.cs" }
        foreach ($path in $roots) {
            # Demand delete access and exclusive file handles before any change.
            $lease = [HeldPublication]::new($path, $true)
            $lease.Dispose()
        }
    }
    $digests = foreach ($path in $files) { (Get-FileHash -LiteralPath $path).Hash }
    if ((Get-Process -Name F10Recorder,F10Recorder.Desktop -ErrorAction SilentlyContinue) -or
        (Get-DevelopmentInstance $appRoot)) { throw 'Quit F10 Recorder from its tray menu first.' }
    [pscustomobject]@{ Roots = $roots; Files = $files; Directories = $directories; Digests = $digests; Startup = Read-StartupEntry }
}
$acquired = $false
$lock = [Threading.Mutex]::new($true, "Global\F10Recorder.Install.$sid", [ref]$acquired)
try {
    if (!$acquired) { throw 'Another installation in progress.' }
    $plan = Get-RemovalPlan
    $targets = "F10Recorder sign-in entry, verified files in $application and $engine"
    if ($RemoveSettings) { $targets += ", $settings" }
    if (!$PSCmdlet.ShouldProcess($targets, 'Remove')) { return }
    $current = Get-RemovalPlan -CheckLocks
    if ($current.Startup -cne $plan.Startup -or
        ($current.Files -join '|') -cne ($plan.Files -join '|') -or
        ($current.Digests -join '|') -cne ($plan.Digests -join '|')) {
        throw 'Removal targets changed. Preview again.'
    }
    # Never prune a live installation. If either rename fails, restore
    # intact directories before returning. A later cleanup failure leaves
    # only detached remnants and does not obstruct a fresh installation.
    $detached = [ordered]@{}
    $id = [guid]::NewGuid().ToString('N')
    try {
        foreach ($path in $current.Roots) {
            [IO.Directory]::Move($path, "$path.removed-$id")
            $detached[$path] = "$path.removed-$id"
        }
        if ($null -ne $current.Startup) {
            Remove-ItemProperty -LiteralPath $runKey -Name F10Recorder -ErrorAction Stop -Confirm:$false
        }
    } catch {
        foreach ($path in $detached.Keys) { [IO.Directory]::Move($detached[$path], $path) }
        throw
    }
    function Get-DetachedPath([string]$Path) {
        if ($Path -eq $settings) { return $settings }
        foreach ($root in $detached.Keys) {
            $relative = [IO.Path]::GetRelativePath($root, $Path)
            if (!$relative.StartsWith('..')) { return [IO.Path]::GetFullPath($relative, $detached[$root]) }
        }
        throw "Unexpected removal target $Path."
    }
    try {
        foreach ($path in $current.Files) { [IO.File]::Delete((Get-DetachedPath $path)) }
        foreach ($path in $current.Directories) { [IO.Directory]::Delete((Get-DetachedPath $path)) }
    } catch {
        throw "Removal incomplete. Preserve detached files ($($detached.Values -join ', ')). You can reinstall. $($_.Exception.Message)"
    }
    Write-Host 'Removed verified F10 files. Media, recovery data and backups were preserved.'
} finally {
    if ($acquired) { $lock.ReleaseMutex() }
    $lock.Dispose()
}
