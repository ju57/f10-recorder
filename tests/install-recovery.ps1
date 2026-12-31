# Requires a disposable checkout, a publication and its prepared engine.
[CmdletBinding()]
param([switch]$Plan, [switch]$CheckStartup)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    'Archive evidence and retire verified fixtures. Keep failed or interrupted attempts for investigation.'
    'Reserve 3 GiB for staging, installation and recovery plus shutdown and evidence.'
    'No real launch, recording, registry writes or uninstall.'
    if ($CheckStartup) { 'Compare startup on a disposable Windows account.' }
    return
}
$root = Split-Path $PSScriptRoot
if ($MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test install-recovery -Parameters $PSBoundParameters
    return
}
$local = $fixtureRoot
$install = "$root/install.ps1"
$uninstall = "$root/uninstall.ps1"
function Start-Process { throw 'Unexpected launch.' }
function Remove-ItemProperty { throw 'Unexpected registry removal.' }
function Set-ItemProperty { throw 'Unexpected registry write.' }
function Assert-Refused([scriptblock]$Action, [string]$Reason) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        return
    }
    throw "Expected refusal matching $Reason."
}
$original = $env:LOCALAPPDATA
try {
    $env:LOCALAPPDATA = $local
    $profileRoot = "$local/F10Recorder"
    $application = "$profileRoot/application"
    $private = "$local/F10Recorder.Security"
    $policy = Get-Content -Raw -LiteralPath "$root/engine-checksums.json" | ConvertFrom-Json
    $engine = "$private/ffmpeg-$($policy.Version)"
    if (!$CheckStartup) {
        # Emulate only the registry read. Never inspect a personal sign-in entry.
        function Get-Item {
            [CmdletBinding()]
            param([string]$LiteralPath, [switch]$Force)
            if ($LiteralPath -like 'HKCU:*') { throw [Management.Automation.ItemNotFoundException]::new() }
            Microsoft.PowerShell.Management\Get-Item @PSBoundParameters
        }
        function Get-ItemProperty { [pscustomobject]@{ F10Recorder = '"C:\old\F10Recorder.exe"' } }
    } else {
        $key = 'HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run'
        $before = [Microsoft.Win32.Registry]::GetValue($key, 'F10Recorder', $null)
    }
    if (!(Get-Command $uninstall).Parameters.ContainsKey('WhatIf')) { throw 'No safe uninstall preview.' }
    $missing = & $install -Check
    if ($missing.Application -ne 'Missing' -or $missing.Engine -ne 'Missing' -or
        (!$CheckStartup -and $missing.Startup -ne 'Inconsistent') -or
        (Get-ChildItem -LiteralPath $local -Force)) { throw 'Incorrect missing installation diagnosis.' }
    $package = & "$root/verify-publication.ps1"
    $fixtureResult.Build = $package.Build.BuildId
    Assert-Refused {
        & $install -Verbose 4>&1 | ForEach-Object {
            if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message.StartsWith('Staging application in ')) {
                $stageRoot = Split-Path $_.Message.Substring('Staging application in '.Length)
                [IO.File]::WriteAllText("$stageRoot/ffmpeg-$($policy.Version)/bin/ffmpeg.exe", 'changed')
            }
        }
    } 'Damaged managed engine|Unexpected pending'
    if ((Test-Path -LiteralPath $application) -or (Test-Path -LiteralPath "$private/pending-install")) {
        throw 'Changed staging was published.'
    }
    & $install
    if (![IO.File]::Exists("$engine/bin/ffmpeg.exe") -or
        (Get-FileHash -LiteralPath "$engine/bin/ffmpeg.exe").Hash -ne $policy.Variants.($package.Engine) -or
        (Get-FileHash -LiteralPath "$engine/bin/ffprobe.exe").Hash -ne $policy.Probe) {
        throw 'Missing or incompatible managed recording engine.'
    }
    # Hold the last staged notice open. Metadata remains readable, copying fails.
    $source = & "$root/development-engine.ps1" -Variant $package.Engine
    $notice = [IO.File]::Open("$($source.Root)/ffmpeg-$($policy.Version)/README.txt", 'Open', 'Read', 'None')
    try { Assert-Refused { & $install } 'Staging failed' }
    finally { $notice.Dispose() }
    $preserved = & $install -Check
    if ($preserved.Interrupted -or $preserved.BuildId -ne $package.Build.BuildId -or
        $preserved.Engine -ne 'Verified') { throw 'Staging failure disturbed the active installation.' }
    [IO.File]::WriteAllText("$application/F10Recorder.exe", 'damaged')
    [IO.File]::WriteAllText("$engine/bin/ffmpeg.exe", 'damaged')
    $damaged = & $install -Check
    if ($damaged.Application -ne 'Damaged' -or $damaged.Engine -ne 'Damaged') { throw 'Damage not reported.' }
    Assert-Refused { & $install } 'payload|Reinstall'
    & $install -Reinstall
    function Get-FixtureInventory {
        foreach ($file in Get-ChildItem -LiteralPath $local -Recurse -Force -File) {
            "$($file.FullName) $($file.LastWriteTimeUtc.Ticks) $((Get-FileHash -LiteralPath $file.FullName).Hash)"
        }
    }
    $inventory = Get-FixtureInventory
    foreach ($remove in $false,$true) {
        & $uninstall -RemoveSettings:$remove -WhatIf
    }
    if (Compare-Object $inventory (Get-FixtureInventory)) { throw 'Uninstall preview changed the fixture.' }
    $healthy = & $install -Check
    if ($healthy.Application -ne 'Verified' -or $healthy.Engine -ne 'Verified' -or
        $healthy.BuildId -ne $package.Build.BuildId) { throw 'Incorrect installed identity.' }
    $sentinels = @{ 'settings.json' = '{"ReplayMinutes":7}'; 'worker-state.json' = '{"UserStopped":true}'
        'unfinished.mkv' = 'recover'; 'saved.mp4' = 'keep' }
    foreach ($pair in $sentinels.GetEnumerator()) { [IO.File]::WriteAllText("$profileRoot/$($pair.Key)", $pair.Value) }
    [IO.File]::WriteAllText("$engine/obsolete", 'previous version')
    # Hold a real directory handle without FILE_SHARE_DELETE across activation and one recovery.
    if (!('RecoveryFixture' -as [type])) {
        Add-Type -TypeDefinition @"
using System.Runtime.InteropServices;
public static class RecoveryFixture {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
        string path, uint access, uint share, int security, uint disposition, uint flags, int template);
}
"@
    }
    $pin = [RecoveryFixture]::CreateFile($engine, 0x81, 3, 0, 3, 0x02000000, 0)
    try {
        if ($pin.IsInvalid) { throw 'Cannot lock fixture engine.' }
        Assert-Refused { & $install } 'Recover'
        Assert-Refused { & $install -Recover } 'Recover'
        Assert-Refused { & $install -Launch } 'Recover'
    } finally { $pin.Dispose() }
    if (!(& $install -Check).Interrupted) { throw 'Interrupted switch was not reported.' }
    Assert-Refused { & $uninstall -WhatIf } 'Recover'
    $injected = "$private/pending-install/ffmpeg-$($policy.Version)/bin/extra.dll"
    [IO.File]::WriteAllText($injected, 'unexpected')
    try { Assert-Refused { & $install -Recover -WhatIf } 'Unexpected pending' }
    finally { [IO.File]::Move($injected, "$local/injected.txt") }
    & $install -Recover -WhatIf
    if (Test-Path -LiteralPath $application) { throw 'Preview activated an application.' }
    $stagedEngine = "$private/pending-install/ffmpeg-$($policy.Version)"
    $arrival = "$engine/arrival"
    Assert-Refused {
        & $install -Recover -Verbose 4>&1 | ForEach-Object {
            if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message.Contains('Recover ')) {
                [IO.File]::WriteAllText($arrival, 'unexpected')
            }
        }
    } 'Unexpected active engine'
    if (!(Test-Path -LiteralPath $arrival) -or (Test-Path -LiteralPath $application)) {
        throw 'Recovery displaced a changed active engine.'
    }
    [IO.File]::Move($arrival, "$local/arrival")
    try {
        Assert-Refused {
            & $install -Recover -Verbose 4>&1 | ForEach-Object {
                if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message.Contains('Recover ')) {
                    [IO.Directory]::Move($stagedEngine, "$local/withheld")
                }
            }
        } 'Unexpected pending|changed'
        if (!(Test-Path -LiteralPath "$local/withheld") -or (Test-Path -LiteralPath $application)) {
            throw 'Recovery did not reject a missing engine at confirmation.'
        }
    } finally {
        if ((Test-Path -LiteralPath "$local/withheld") -and (Test-Path -LiteralPath "$private/pending-install")) {
            [IO.Directory]::Move("$local/withheld", $stagedEngine)
        }
    }
    & $install -Recover
    $recovered = & $install -Check
    if ($recovered.Interrupted -or $recovered.Engine -ne 'Verified' -or
        $recovered.BuildId -ne $package.Build.BuildId) { throw 'Recovered pair not verified.' }
    if (!(Test-Path -LiteralPath "$application/F10Recorder.exe") -or
        (Test-Path -LiteralPath "$engine/obsolete")) { throw 'Activation failed or mixed old files.' }
    foreach ($pair in $sentinels.GetEnumerator()) {
        if ([IO.File]::ReadAllText("$profileRoot/$($pair.Key)") -cne $pair.Value) { throw "Changed $($pair.Key)." }
    }
    if ($CheckStartup -and $before -cne [Microsoft.Win32.Registry]::GetValue($key, 'F10Recorder', $null)) {
        throw 'Startup changed.'
    }
} finally { $env:LOCALAPPDATA = $original }
