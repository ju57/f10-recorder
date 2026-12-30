$cache = $env:F10_NUGET_CACHE
if (-not $cache) {
    $base = [Environment]::GetFolderPath('LocalApplicationData', 'DoNotVerify')
    if (-not $base) { $base = Join-Path $HOME '.local/share' }
    $cache = Join-Path $base 'F10Recorder/nuget/packages'
}
if (-not [IO.Path]::IsPathFullyQualified($cache)) { throw 'F10_NUGET_CACHE must be an absolute directory.' }
[IO.Path]::GetFullPath($cache)
