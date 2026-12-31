# Requires a current publication in a disposable Windows checkout.
[CmdletBinding()]
param(
    [switch]$Plan,
    [switch]$CheckStartup,
    [string]$OlderPackage,
    [string]$DirtyCheckout
)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    'Archive evidence and retire verified fixtures. Keep failed or interrupted attempts for investigation.'
    'Reserve 2 GiB for disposable installation copies plus shutdown and evidence. No real launch or recording.'
    if ($DirtyCheckout) { 'Allow 1 GiB more for a separate dirty publication.' }
    if ($CheckStartup) { 'Compare sign-in registration in the disposable Windows account.' }
    return
}
$root = Split-Path $PSScriptRoot
if ($MyInvocation.ScriptName -ne (Join-Path $PSScriptRoot 'install-fixture.ps1')) {
    & "$PSScriptRoot/install-fixture.ps1" -Test install -Parameters $PSBoundParameters
    return
}
$local = $fixtureRoot
$install = "$root/install.ps1"
if (!(Get-Command $install).Parameters.ContainsKey('WhatIf')) { throw 'No safe installation preview.' }
function Read-Startup {
    [Microsoft.Win32.Registry]::GetValue(
        'HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run', 'F10Recorder', $null)
}
function Assert-Refused([scriptblock]$Action, [string]$Reason) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        return
    }
    throw "Expected refusal matching $Reason."
}
# Intercept the process boundary in this script's scope, including transient launches.
$launches = [Collections.Generic.List[string]]::new()
function Start-Process([string]$FilePath) {
    $launches.Add([IO.Path]::GetFullPath($FilePath))
}
# Fail on even a transient attempt through the old installer's registry writer.
function Set-ItemProperty { throw 'Unexpected property write during installation.' }
if ($CheckStartup) { $before = Read-Startup }
$package = & "$root/verify-publication.ps1"
$fixtureResult.Build = $package.Build.BuildId
$original = $env:LOCALAPPDATA
try {
    $env:LOCALAPPDATA = $local
    & $install -WhatIf -Launch
    if (Get-ChildItem -LiteralPath $local -Force) { throw 'Preview changed the destination.' }
    $marker = "$root/src/test-$([guid]::NewGuid().ToString('N')).txt"
    try {
        foreach ($edit in 'first','second') {
            [IO.File]::WriteAllText($marker, $edit)
            Assert-Refused { & $install -WhatIf } 'Stale publication'
        }
        & $install -PackagePath $package.PackagePath -WhatIf
    } finally { [IO.File]::Move($marker, "$local/edit.txt") }
    if (Test-Path "$local/F10Recorder") { throw 'Preview changed profile.' }
    $extra = "$($package.PackagePath)/extra-$([guid]::NewGuid().ToString('N')).txt"
    [IO.File]::WriteAllText($extra, 'tampered')
    try {
        Assert-Refused { & $install -WhatIf } 'payload|receipt'
        Assert-Refused { & $install -PackagePath $package.PackagePath -WhatIf } 'payload'
    } finally { [IO.File]::Move($extra, "$local/extra.txt") }
    if ($DirtyCheckout) {
        $dirty = & "$DirtyCheckout/verify-publication.ps1"
        if (!$dirty.Build.Modified -or $dirty.Build.BuildId -eq $package.Build.BuildId) {
            throw 'Supply a distinct dirty publication in the other checkout.'
        }
        $env:LOCALAPPDATA = "$local/dirty"
        try {
            & $install -PackagePath $dirty.PackagePath
            Assert-Refused { & $install -WhatIf } 'dirty.*downgrade'
            Assert-Refused { & $install -PackagePath $package.PackagePath -WhatIf } 'dirty.*downgrade'
        } finally { $env:LOCALAPPDATA = $local }
    }
    $profileRoot = "$local/F10Recorder"
    $application = "$profileRoot/application"
    function Assert-ConfirmationDrift([scriptblock]$Change) {
        Assert-Refused {
            & $install -Verbose 4>&1 | ForEach-Object {
                if ($_ -is [Management.Automation.VerboseRecord] -and $_.Message.Contains('Install ')) {
                    & $Change
                }
            }
        } 'changed during installation|Stale publication'
        if (Test-Path -LiteralPath "$local/F10Recorder.Security/pending-install") {
            throw 'Rejected install left an activatable pending replacement.'
        }
    }
    $user = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $sid = $user.User.Value } finally { $user.Dispose() }
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetSecurityDescriptorSddlForm("O:${sid}D:P(A;OICI;FA;;;$sid)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)")
    [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($profileRoot), $acl)
    Assert-ConfirmationDrift {
        [void][IO.Directory]::CreateDirectory($application)
        [IO.File]::WriteAllText("$application/arrival", 'unexpected')
    }
    [IO.Directory]::Move($application, "$local/arrival")
    if (![IO.File]::Exists("$local/arrival/arrival")) { throw 'New installation displaced.' }
    $version = (Get-Content -Raw -LiteralPath "$root/engine-checksums.json" | ConvertFrom-Json).Version
    $securityRoot = "$local/F10Recorder.Security"
    [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($securityRoot), $acl)
    $engine = "$securityRoot/ffmpeg-$version"
    Assert-ConfirmationDrift { [void][IO.Directory]::CreateDirectory($engine) }
    [IO.Directory]::Move($engine, "$local/arrived-engine")
    & $install
    try { Assert-ConfirmationDrift { [IO.File]::WriteAllText($marker, 'changed at confirmation') } }
    finally { if (Test-Path -LiteralPath $marker) { [IO.File]::Move($marker, "$local/changed.txt") } }
    foreach ($active in $application,$engine) {
        Assert-ConfirmationDrift { [IO.File]::WriteAllText("$active/arrival", 'unexpected') }
        [IO.File]::Move("$active/arrival", "$local/$([guid]::NewGuid()).txt")
    }
    if ($CheckStartup -and $before -cne (Read-Startup)) { throw 'Default installation changed sign-in registration.' }
    if (Test-Path "$profileRoot/settings.json") { throw 'Installer seeded a profile.' }
    if (Get-Process -Name F10Recorder,F10Recorder.Desktop -ErrorAction SilentlyContinue) { throw 'Unexpected launch.' }
    foreach ($entry in $package.Files) {
        $path = if ($entry.Path -eq 'F10Recorder.Desktop.exe') { 'F10Recorder.exe' } else { $entry.Path }
        if ((Get-FileHash -LiteralPath "$application/$path").Hash -cne $entry.Sha256) {
            throw "Wrong installed bytes for $path."
        }
    }
    [IO.File]::Move("$application/publication.json", "$local/manifest.json")
    try { Assert-Refused { & $install -WhatIf } 'Legacy or unknown' }
    finally { [IO.File]::Move("$local/manifest.json", "$application/publication.json") }
    $settings = '{"SchemaVersion":1,"SaveKey":123,"SaveModifiers":6,"ReplayMinutes":9}'
    $sentinels = @{ 'settings.json' = $settings; 'worker-state.json' = '{"Paused":true,"UserStopped":true}'
        'profile-migration.json' = 'pending'; 'saved.mp4' = 'keep' }
    foreach ($item in $sentinels.GetEnumerator()) { [IO.File]::WriteAllText("$profileRoot/$($item.Key)", $item.Value) }
    if ($launches.Count) { throw 'Preview or default installation attempted to launch.' }
    & $install -PackagePath $package.PackagePath -Launch
    if ($launches.Count -ne 1 -or $launches[0] -ne [IO.Path]::GetFullPath("$application/F10Recorder.exe")) {
        throw 'Expected exactly one launch of the installed executable.'
    }
    foreach ($item in $sentinels.GetEnumerator()) {
        if ([IO.File]::ReadAllText("$profileRoot/$($item.Key)") -cne $item.Value) { throw "Changed $($item.Key)." }
    }
    if ($OlderPackage) {
        Assert-Refused { & $install -PackagePath $OlderPackage -WhatIf } 'downgrade'
    }
    $report = "$profileRoot/worker-status.json"
    @{ WorkerProcessId = $PID } | ConvertTo-Json | Set-Content -LiteralPath $report
    try { Assert-Refused { & $install -Launch } 'Quit F10' }
    finally { [IO.File]::Move($report, "$local/worker.json") }

    $ready = [Threading.Barrier]::new(2)
    $other = $null
    try {
        $other = Start-ThreadJob -ScriptBlock {
            function Start-Process { throw 'Concurrent preview attempted to launch.' }
            function Set-ItemProperty { throw 'Unexpected property write during preview.' }
            if (!($using:ready).SignalAndWait(10000)) { throw 'Preview synchronization timed out.' }
            try { & $using:install -WhatIf; 'accepted' }
            catch { if ($_.Exception.Message -notmatch 'installation in progress') { throw }; 'busy' }
        }
        if (!$ready.SignalAndWait(10000)) { throw 'Preview synchronization timed out.' }
        try { & $install -WhatIf; $result = 'accepted' }
        catch { if ($_.Exception.Message -notmatch 'installation in progress') { throw }; $result = 'busy' }
        $peer = Receive-Job $other -Wait
        if ($peer -notin 'accepted','busy' -or $result -eq $peer) { throw 'Concurrent checks were not serialized.' }
    } finally {
        if ($other) {
            Stop-Job -Job $other
            $null = Wait-Job -Job $other
            Remove-Job -Job $other
        }
        $ready.Dispose()
    }

    if ($launches.Count -ne 1) { throw 'Refusal or preview attempted to launch.' }
    if ($CheckStartup -and $before -cne (Read-Startup)) { throw 'Sign-in registration changed.' }
    if (Get-Process -Name F10Recorder,F10Recorder.Desktop -ErrorAction SilentlyContinue) { throw 'Unexpected launch.' }
    "Verified installation of $($package.Build.BuildId) under $local."
} finally { $env:LOCALAPPDATA = $original }
