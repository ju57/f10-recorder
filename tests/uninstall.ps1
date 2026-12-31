# Dispose only synthetic settings under a fresh private fixture. No account changes.
[CmdletBinding()]
param([switch]$Plan, [switch]$Installed)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    'Archive evidence and retire verified fixtures. Keep failed or interrupted attempts for investigation.'
    'Exercise uninstall against synthetic profile files and an intercepted registry.'
    if ($Installed) { 'Install and remove a verified disposable application and engine. Allow 1 GiB.' }
    return
}
$root = Split-Path $PSScriptRoot
if ($MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test uninstall -Parameters $PSBoundParameters
    return
}
$local = $fixtureRoot
$profileRoot = "$local/F10Recorder"
$private = "$local/F10Recorder.Security"
$original = $env:LOCALAPPDATA
$fixtureResult.Build = 'synthetic-profile'
$registry = @{ F10Recorder = 'old' }
$kind = @{ Current = 'String' }
$key = [pscustomobject]@{}
$key | Add-Member ScriptMethod GetValueNames { @($registry.Keys) }
$key | Add-Member ScriptMethod GetValueKind { $kind.Current }
$key | Add-Member ScriptMethod GetValue { $registry.F10Recorder }
$key | Add-Member ScriptMethod Dispose {}
function Get-Item {
    [CmdletBinding()]
    param([string]$LiteralPath, [switch]$Force)
    if ($LiteralPath -like 'HKCU:*') { return $key }
    Microsoft.PowerShell.Management\Get-Item @PSBoundParameters
}
function Get-ItemProperty { [pscustomobject]$registry }
function Remove-ItemProperty {
    if ($denyWrite) { throw 'Registry removal denied.' }
    $registry.Remove('F10Recorder')
}
function Assert-Refused([scriptblock]$Action, [string]$Reason) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        if (!$registry.Count -or ![IO.File]::Exists("$profileRoot/settings.json")) { throw 'Partial removal.' }
        return
    }
    throw "Expected refusal matching $Reason."
}
try {
    $env:LOCALAPPDATA = $local
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetSecurityDescriptorSddlForm("O:$($sid)D:P(A;OICI;FA;;;$sid)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)")
    foreach ($path in $profileRoot,$private) { [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($path), $acl) }
    $preserve = "$profileRoot/saved.mp4","$profileRoot/unfinished.mkv","$profileRoot/worker-state.json",
        "$profileRoot/other.txt","$private/recovery.json"
    foreach ($path in $preserve) { [IO.File]::WriteAllText($path, 'keep') }
    [IO.File]::WriteAllText("$profileRoot/settings.json", '{}')
    $denyWrite = $true
    Assert-Refused { & "$root/uninstall.ps1" -RemoveSettings } 'Registry removal denied'
    $denyWrite = $false
    foreach ($change in 'Value','Type','Created') {
        if ($change -eq 'Created') { $registry.Remove('F10Recorder') }
        Assert-Refused {
            & "$root/uninstall.ps1" -RemoveSettings -Verbose 4>&1 | ForEach-Object {
                if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message.Contains('F10Recorder sign-in entry')) {
                    if ($change -eq 'Type') { $kind.Current = 'ExpandString' }
                    else { $registry.F10Recorder = 'new' }
                }
            }
        } 'changed'
        $registry.F10Recorder = 'old'
        $kind.Current = 'String'
    }
    $report = "$profileRoot/worker-status.json"
    Assert-Refused {
        & "$root/uninstall.ps1" -RemoveSettings -Verbose 4>&1 | ForEach-Object {
            if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message.Contains('F10Recorder sign-in entry')) {
                [IO.File]::WriteAllText($report, (@{ WorkerProcessId = $PID } | ConvertTo-Json))
            }
        }
    } 'Quit F10'
    [IO.File]::Move($report, "$local/worker.json")
    Assert-Refused {
        & "$root/uninstall.ps1" -RemoveSettings -Verbose 4>&1 | ForEach-Object {
            if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message.Contains('F10Recorder sign-in entry')) {
                [IO.File]::WriteAllText("$profileRoot/settings.json", '{"ReplayMinutes":4}')
            }
        }
    } 'changed'
    if ($Installed) {
        function Start-Process { throw 'Unexpected launch.' }
        function Set-ItemProperty { throw 'Unexpected registry write.' }
        & "$root/install.ps1"
        $fixtureResult.Build = (& "$root/install.ps1" -Check).BuildId
        $engine = (Get-ChildItem -LiteralPath $private -Directory -Filter 'ffmpeg-*').FullName
        $reader = [IO.File]::OpenRead("$engine/bin/ffmpeg.exe")
        try { Assert-Refused { & "$root/uninstall.ps1" -RemoveSettings } 'in use|locked' }
        finally { $reader.Dispose() }
        $unknown = "$profileRoot/application/empty"
        [void][IO.Directory]::CreateDirectory($unknown)
        Assert-Refused { & "$root/uninstall.ps1" -RemoveSettings } 'unexpected'
        [IO.Directory]::Move($unknown, "$local/preserved")
        $denyWrite = $true
        Assert-Refused { & "$root/uninstall.ps1" -RemoveSettings } 'Registry removal denied'
        $denyWrite = $false
        if (![IO.File]::Exists("$engine/bin/ffmpeg.exe")) { throw 'Lost managed engine.' }
        if (!([IO.File]::Exists("$profileRoot/application/publication.json"))) { throw 'Lost installed manifest.' }
    }
    & "$root/uninstall.ps1" -RemoveSettings
    if ($Installed -and ((Test-Path -LiteralPath "$profileRoot/application") -or
        (Get-ChildItem -LiteralPath $private -Directory -Filter 'ffmpeg-*'))) { throw 'Installation still present.' }
    if ($registry.Count -or [IO.File]::Exists("$profileRoot/settings.json")) { throw 'Uninstall incomplete.' }
    foreach ($path in $preserve) {
        if (![IO.File]::Exists($path) -or [IO.File]::ReadAllText($path) -cne 'keep') { throw "Lost $path." }
    }
} finally { $env:LOCALAPPDATA = $original }
