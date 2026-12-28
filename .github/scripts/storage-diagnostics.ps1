param([string]$Report, [int]$ExitCode)
$ErrorActionPreference = 'Stop'
if ($ExitCode) {
    try {
        $summary = Get-Content -LiteralPath $Report -Raw | ConvertFrom-Json
        $failed = @($summary.checks | Where-Object { $_.passed -eq $false })
        if (!$failed.Count) { throw 'No failure details' }
        foreach ($case in $failed) {
            # Never forward exception messages, arbitrary stack text or runner paths.
            $name = $case.name -replace '[^a-zA-Z0-9 -]', '?'
            $type = [regex]::Match($case.error, '^[\w.]+Exception\b').Value
            if (!$type) { $type = 'unknown error' }
            $lines = [regex]::Matches($case.error, 'ReplayStorageRuntimeChecks\.cs:line (\d+)') |
                ForEach-Object { $_.Groups[1].Value }
            "Storage failure [$name] $type (ReplayStorageRuntimeChecks.cs lines $($lines -join ', '))"
        }
    } catch { 'Storage failure details unavailable. Check the preceding worker output.' }
}
exit $ExitCode
