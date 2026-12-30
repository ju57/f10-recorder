param([string]$Dotnet = $env:F10_DOTNET, [switch]$Optional, [switch]$Exact, [switch]$Inspect)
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
    try {
        $process = [Diagnostics.Process]::Start($start)
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(15000)) { $process.Kill(); return }
        if ($process.ExitCode -eq 0) { return $output.Result.Trim() }
    } catch [ComponentModel.Win32Exception] { return }
    finally { if ($process) { $process.Dispose() } }
}

$hostName = if ($IsWindows) { 'dotnet.exe' } else { 'dotnet' }
$systems = @(Get-Command $hostName -CommandType Application -All -ErrorAction SilentlyContinue | ForEach-Object Source)
$local = Join-Path $PSScriptRoot ".tools/dotnet/$hostName"
$shared = Join-Path $policy.Directory $hostName
function Test-SharedReceipt {
    $receiptPath = Join-Path $policy.Directory 'verified.json'
    if (-not $IsWindows -or -not [IO.File]::Exists($receiptPath) -or -not [IO.File]::Exists($shared)) { return $false }
    try { $receipt = Get-Content -Raw -LiteralPath $receiptPath | ConvertFrom-Json } catch { return $false }
    return $policy.Sha512 -match '^[0-9a-f]{128}$' -and $receipt.archive -eq $policy.Sha512 -and
        $receipt.host -eq (Get-FileHash -LiteralPath $shared).Hash
}
$candidates = if ($Dotnet) { $Dotnet } else { @($local, $shared) + $systems }
foreach ($candidate in $candidates) {
    if (-not $candidate) { continue }
    if ($candidate -eq $shared -and -not (Test-SharedReceipt)) { continue }
    $selected = Get-SdkVersion $candidate
    if ((Test-CompatibleVersion $selected) -and ((-not $Exact -and $candidate -ne $shared) -or $selected -eq $policy.Version)) {
        if (-not $Inspect) { Write-Host ".NET SDK $selected ($candidate)" }
        return $candidate
    }
}
if ($Dotnet) { throw "Invalid .NET SDK override $Dotnet. Supply an absolute dotnet host compatible with $minimum." }
if (-not $Optional) { throw "Missing .NET SDK $minimum. Run ./setup-development.ps1 or set F10_DOTNET." }
