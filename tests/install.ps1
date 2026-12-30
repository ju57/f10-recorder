# Requires a current publication in a disposable Windows checkout.
[CmdletBinding()]
param(
    [switch]$Plan,
    [switch]$CheckStartup,
    [string]$OlderPackage
)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    'Verify and install into a fresh artifacts directory. No launch, startup writes or recording.'
    if ($CheckStartup) { 'Compare sign-in registration in the disposable Windows account.' }
    return
}
$root = Split-Path $PSScriptRoot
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
if ($CheckStartup) { $before = Read-Startup }
$package = & "$root/verify-publication.ps1"
$local = "$root/artifacts/install-$([guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($local)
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
    $profileRoot = "$local/F10Recorder"
    $application = "$profileRoot/application"
    & $install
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
    & $install -PackagePath $package.PackagePath
    foreach ($item in $sentinels.GetEnumerator()) {
        if ([IO.File]::ReadAllText("$profileRoot/$($item.Key)") -cne $item.Value) { throw "Changed $($item.Key)." }
    }
    if ($OlderPackage) {
        Assert-Refused { & $install -PackagePath $OlderPackage -WhatIf } 'downgrade'
    }
    $report = "$profileRoot/worker-status.json"
    @{ WorkerProcessId = $PID } | ConvertTo-Json | Set-Content -LiteralPath $report
    try { Assert-Refused { & $install -WhatIf } 'Quit F10' }
    finally { [IO.File]::Move($report, "$local/worker.json") }

    $ready = [Threading.Barrier]::new(2)
    $other = Start-ThreadJob -ScriptBlock {
        if (!($using:ready).SignalAndWait(10000)) { throw 'Preview synchronization timed out.' }
        try { & $using:install -WhatIf; 'accepted' }
        catch { if ($_.Exception.Message -notmatch 'installation in progress') { throw }; 'busy' }
    }
    try {
        if (!$ready.SignalAndWait(10000)) { throw 'Preview synchronization timed out.' }
        try { & $install -WhatIf; $result = 'accepted' }
        catch { if ($_.Exception.Message -notmatch 'installation in progress') { throw }; $result = 'busy' }
        $peer = Receive-Job $other -Wait
        if ($peer -notin 'accepted','busy' -or $result -eq $peer) { throw 'Concurrent checks were not serialized.' }
    } finally { $ready.Dispose() }

    if ($CheckStartup -and $before -cne (Read-Startup)) { throw 'Sign-in registration changed.' }
    if (Get-Process -Name F10Recorder,F10Recorder.Desktop -ErrorAction SilentlyContinue) { throw 'Unexpected launch.' }
    "Verified installation of $($package.Build.BuildId) under $local."
} finally { $env:LOCALAPPDATA = $original }
