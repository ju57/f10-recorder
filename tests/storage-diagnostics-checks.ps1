$ErrorActionPreference = 'Stop'
$report = Join-Path $PSScriptRoot '../.github/scripts/storage-diagnostics.ps1'
$fixture = Join-Path $PSScriptRoot "../artifacts/storage-diagnostic-$([guid]::NewGuid()).json"
$null = New-Item -ItemType Directory -Force (Split-Path $fixture)
@{checks=@(
    @{passed=$true; name='passing case'}
    @{passed=$false; name='failed case'; error="System.IO.IOException: private C:\secret
 at F10Recorder.Method() in C:\secret\ReplayStorageRuntimeChecks.cs:line 201"}
)} | ConvertTo-Json -Depth 4 | Set-Content $fixture
function Check-Report($path, $code, $pattern) {
    $log = & pwsh -NoProfile -File $report $path $code 2>&1 | Out-String
    if ($LASTEXITCODE -ne $code -or $log -notmatch $pattern -or $log -match 'private|secret|passing case') {
        throw "Unexpected storage diagnostic or status $LASTEXITCODE for $code. $log"
    }
}
Check-Report $fixture 7 'failed case.*System.IO.IOException.*201'
Check-Report "$fixture.missing" 9 'unavailable'
Check-Report $fixture 0 '^\s*$'
'Passed storage diagnostics and exit status checks.'
