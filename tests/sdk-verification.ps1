param([scriptblock]$Verification, [switch]$AtRoot)
$ErrorActionPreference = 'Stop'

# Only the SDK command needs global.json discovery. Keep caller-relative inputs
# relative to the original location in the surrounding verification script.
function Invoke-FromSdkRoot([scriptblock]$Operation) {
    Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
    try { & $Operation } finally { Pop-Location }
}

$previous = @{}
foreach ($key in 'DOTNET_ROOT','DOTNET_ROOT_X64','DOTNET_CLI_HOME','NUGET_PACKAGES',
    'DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_NOLOGO','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH') {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}
try {
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    if ($AtRoot) { Invoke-FromSdkRoot $Verification } else { & $Verification }
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
