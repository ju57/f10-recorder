# Run in a disposable, prepared worktree. No GUI, profile or capture is opened.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$resolver = Join-Path $root 'resolve-sdk.ps1'
$sdk = if (Test-Path -LiteralPath $resolver) { & $resolver } else {
    $local = Join-Path $root '.tools/dotnet/dotnet.exe'
    if (Test-Path -LiteralPath $local) { $local } else { (Get-Command dotnet).Source }
}

function Read-BuildIdentity {
    $output = & "$root/build.ps1" -NoRestore
    $line = @($output | Where-Object { $_ -like 'F10 build {*' })
    if ($line.Count -ne 1) { throw 'Expected a single build identity.' }
    $identity = $line[0].Substring('F10 build '.Length) | ConvertFrom-Json
    $revision = git -C $root rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Could not read the Git revision.' }
    $version = & $sdk --version
    if ($LASTEXITCODE -ne 0) { throw 'Could not read the SDK version.' }
    if ($identity.Revision -cne $revision -or
        $identity.Configuration -cne 'Release' -or $identity.Target -notmatch '^win-' -or
        $identity.Sdk -cne $version -or $identity.InputFingerprint -cnotmatch '^[A-F0-9]{64}$' -or
        $identity.BuildId -cnotmatch '^[A-F0-9]{64}$') {
        throw "Unexpected identity $line"
    }
    return $identity
}

$changes = git -C $root status --porcelain
if ($LASTEXITCODE -ne 0) { throw 'Could not determine checkout state.' }
$inherited = $env:F10QueueEnginePath
try {
    $env:F10QueueEnginePath = Join-Path $root "artifacts/missing-$([guid]::NewGuid()).exe"
    $initial = Read-BuildIdentity
} finally { $env:F10QueueEnginePath = $inherited }
if ($initial.Modified -ne [bool]$changes) { throw 'Build did not reflect the initial checkout state.' }
$probe = Join-Path $root "projects/F10Recorder.Desktop/Assets/Identity-$([guid]::NewGuid())"
try {
    $previous = $initial
    foreach ($edit in 1, 2, 3, 4) {
        if ($edit -le 2) {
            [IO.File]::WriteAllText("$probe.cs", "// temporary identity probe $edit")
        } else {
            [IO.File]::WriteAllText("$probe.resx", "<root><data name='Probe'><value>$edit</value></data></root>")
        }
        $reused = & $sdk "$root/bin/avalonia/F10Recorder.Desktop.dll" --build-info | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or $reused.BuildId -cne $previous.BuildId -or
            $reused.InputFingerprint -cne $previous.InputFingerprint -or $reused.Modified -ne $previous.Modified) {
            throw 'A source edit relabelled existing output.'
        }
        $next = Read-BuildIdentity
        if ($next.Modified -ne $true -or $next.InputFingerprint -ceq $previous.InputFingerprint -or
            $next.BuildId -ceq $previous.BuildId) { throw "Edit $edit was not distinguished." }
        $previous = $next
    }
} finally {
    foreach ($source in "$probe.cs", "$probe.resx") {
        if (Test-Path -LiteralPath $source) { Remove-Item -LiteralPath $source }
    }
}
$restored = Read-BuildIdentity
if ($initial.BuildId -cne $restored.BuildId) { throw 'Restored inputs changed the build.' }
'Passed build identity, successive edits, reuse and restoration.'
