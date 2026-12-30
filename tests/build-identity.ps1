# Run in a disposable, prepared worktree. No GUI, profile or capture is opened.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$sdk = Join-Path $root '.tools/dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $sdk)) { $sdk = (Get-Command dotnet).Source }

function Read-BuildIdentity {
    $output = & "$root/build.ps1" -NoRestore
    $line = @($output | Where-Object { $_ -like 'F10 build {*' })
    if ($line.Count -ne 1) { throw 'Expected a single build identity.' }
    $identity = $line[0].Substring('F10 build '.Length) | ConvertFrom-Json
    if ($identity.Revision -cne (git -C $root rev-parse HEAD) -or
        $identity.Configuration -cne 'Release' -or $identity.Target -notmatch '^win-' -or
        $identity.Sdk -cne (& $sdk --version) -or $identity.InputFingerprint -cnotmatch '^[A-F0-9]{64}$' -or
        $identity.BuildId -cnotmatch '^[A-F0-9]{64}$') {
        throw "Unexpected identity $line"
    }
    return $identity
}

$changes = git -C $root status --porcelain
if ($LASTEXITCODE -ne 0) { throw 'Could not determine checkout state.' }
$initial = Read-BuildIdentity
if ($initial.Modified -ne [bool]$changes) { throw 'Build did not reflect the initial checkout state.' }
$source = Join-Path $root "projects/F10Recorder.Desktop/Assets/Identity-$([guid]::NewGuid()).cs"
try {
    $previous = $initial
    foreach ($edit in 1, 2) {
        [IO.File]::WriteAllText($source, "// temporary identity probe $edit")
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
    if (Test-Path -LiteralPath $source) { Remove-Item -LiteralPath $source }
}
$restored = Read-BuildIdentity
if ($initial.BuildId -cne $restored.BuildId) { throw 'Restored inputs changed the build.' }
'Passed build identity, successive edits, reuse and restoration.'
