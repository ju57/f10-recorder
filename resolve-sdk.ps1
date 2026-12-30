param([string]$Dotnet = $env:F10_DOTNET, [switch]$Optional, [switch]$Exact, [switch]$Inspect, [switch]$Details)
$ErrorActionPreference = 'Stop'
$policy = & (Join-Path $PSScriptRoot 'sdk-policy.ps1')
$minimum = [version]$policy.Version
function Test-CompatibleVersion([string]$Value) {
    if ($Value -notmatch '^\d+\.\d+\.\d+$') { return $false }
    $version = [version]$Value
    return $version -ge $minimum -and $version.Major -eq $minimum.Major -and $version.Minor -eq $minimum.Minor -and
        [math]::Floor($version.Build / 100) -eq [math]::Floor($minimum.Build / 100)
}
function Get-SdkVersion([string]$Path) {
    if (-not [IO.Path]::IsPathFullyQualified($Path) -or -not [IO.File]::Exists($Path)) { return }
    if ($Inspect) {
        # Plans and hash-bound launchers must not run an unreviewed host even to identify it.
        $file = Get-Item -LiteralPath $Path
        if ($file.LinkType) { $file = $file.ResolveLinkTarget($true) }
        $sdkRoot = Join-Path $file.DirectoryName 'sdk'
        if (-not [IO.Directory]::Exists($sdkRoot)) { return }
        return (Get-ChildItem -LiteralPath $sdkRoot -Directory |
            Where-Object { (Test-CompatibleVersion $_.Name) -and [IO.File]::Exists((Join-Path $_.FullName 'dotnet.dll')) } |
            Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).Name
    }
    $start = [Diagnostics.ProcessStartInfo]::new($Path, '--version')
    $start.WorkingDirectory = $PSScriptRoot
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment['DOTNET_CLI_HOME'] = Join-Path $PSScriptRoot '.tools/home'
    $start.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $start.Environment['DOTNET_NOLOGO'] = '1'
    $start.Environment['DOTNET_GENERATE_ASPNET_CERTIFICATE'] = 'false'
    $reads = [Collections.Generic.List[Threading.Tasks.Task]]::new()
    try { $process = [Diagnostics.Process]::Start($start) }
    catch [ComponentModel.Win32Exception] { return } # Unlaunchable candidate.
    try {
        try {
            $reads.Add($process.StandardOutput.ReadToEndAsync())
            $reads.Add($process.StandardError.ReadToEndAsync())
            if (-not $process.WaitForExit(15000)) { throw "SDK probe timed out for $Path." }
        } finally {
            try {
                if (-not $process.HasExited) {
                    $process.Kill()
                    if (-not $process.WaitForExit(3000)) { throw "SDK probe shutdown unconfirmed for $Path." }
                }
            } finally {
                if (-not [Threading.Tasks.Task]::WaitAll($reads.ToArray(), 3000)) {
                    throw "SDK probe streams did not close for $Path."
                }
            }
        }
        if ($process.ExitCode -eq 0) { return $reads[0].Result.Trim() }
    } finally { $process.Dispose() }
}

$hostName = if ($IsWindows) { 'dotnet.exe' } else { 'dotnet' }
$systems = @(Get-Command $hostName -CommandType Application -All -ErrorAction SilentlyContinue | ForEach-Object Source)
$local = Join-Path $PSScriptRoot ".tools/dotnet/$hostName"
function Get-HostIdentity([string]$Path) {
    # Resolve links in ancestor directories too, e.g. a worktree junction to the cache.
    $full = [IO.Path]::GetFullPath($Path)
    $current = [IO.Path]::GetPathRoot($full)
    foreach ($part in $full.Substring($current.Length).Split([IO.Path]::DirectorySeparatorChar)) {
        $current = [IO.Path]::Combine($current, $part)
        $item = Get-Item -LiteralPath $current -Force
        if ($item.LinkType -in 'Junction','SymbolicLink') { $current = $item.ResolveLinkTarget($true).FullName }
    }
    return $current
}
$shared = Join-Path $policy.Directory $hostName
$sharedIdentity = if ([IO.File]::Exists($shared)) { Get-HostIdentity $shared }
function Test-SharedReceipt {
    $receiptPath = Join-Path $policy.Directory 'verified.json'
    if (-not $IsWindows -or -not [IO.File]::Exists($receiptPath) -or -not [IO.File]::Exists($shared)) { return $false }
    try { $receipt = Get-Content -Raw -LiteralPath $receiptPath | ConvertFrom-Json } catch { return $false }
    return $policy.Sha512 -match '^[0-9a-f]{128}$' -and $receipt.archive -eq $policy.Sha512 -and
        $receipt.host -eq (Get-FileHash -LiteralPath $shared).Hash
}
$candidates = if ($Dotnet) { $Dotnet } else { @($local, $shared) + $systems }
foreach ($candidate in $candidates) {
    if (-not [IO.Path]::IsPathFullyQualified($candidate) -or -not [IO.File]::Exists($candidate)) { continue }
    $fromWorktree = $candidate -eq $local
    $candidate = Get-HostIdentity $candidate
    $isShared = $candidate -eq $sharedIdentity
    if ($isShared -and -not (Test-SharedReceipt)) { continue }
    $selected = Get-SdkVersion $candidate
    if ((Test-CompatibleVersion $selected) -and ((-not $Exact -and -not $isShared) -or $selected -eq $policy.Version)) {
        if ($Details) {
            $source = if ($Dotnet) { 'override' } elseif ($isShared) { 'shared' } elseif ($fromWorktree) { 'worktree' } else { 'system' }
            return [pscustomobject]@{ Version = $selected; Source = $source }
        }
        if (-not $Inspect) { Write-Host ".NET SDK $selected ($candidate)" }
        return $candidate
    }
}
if ($Dotnet) { throw "Invalid .NET SDK override $Dotnet. Supply an absolute dotnet host compatible with $minimum." }
if (-not $Optional) { throw "Missing .NET SDK $minimum. Run ./setup-development.ps1 or set F10_DOTNET." }
