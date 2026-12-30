# Dispose only synthetic settings under a fresh private fixture. No account changes.
[CmdletBinding()]
param([switch]$Plan, [switch]$Installed)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    'Exercise uninstall against synthetic profile files and an intercepted registry.'
    if ($Installed) { 'Install and remove a verified disposable application and engine. Allow 1 GiB.' }
    return
}
$root = Split-Path $PSScriptRoot
$local = "$root/artifacts/uninstall-$([guid]::NewGuid().ToString('N'))"
$profileRoot = "$local/F10Recorder"
$private = "$local/F10Recorder.Security"
$original = $env:LOCALAPPDATA
$registry = @{ F10Recorder = 'old' }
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
    }
    & "$root/uninstall.ps1" -RemoveSettings
    if ($Installed -and ((Test-Path -LiteralPath "$profileRoot/application") -or
        (Get-ChildItem -LiteralPath $private -Directory -Filter 'ffmpeg-*'))) { throw 'Installation still present.' }
    if ($registry.Count -or [IO.File]::Exists("$profileRoot/settings.json")) { throw 'Uninstall incomplete.' }
    foreach ($path in $preserve) {
        if (![IO.File]::Exists($path) -or [IO.File]::ReadAllText($path) -cne 'keep') { throw "Lost $path." }
    }
} finally { $env:LOCALAPPDATA = $original }
