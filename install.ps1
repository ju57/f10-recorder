param([switch]$NoLaunch)
$ErrorActionPreference = 'Stop'
$package = & "$PSScriptRoot/verify-publication.ps1" -AcquireLease
try {
    $publish = $package.PackagePath
    $appRoot = Join-Path $env:LOCALAPPDATA 'F10Recorder'
    $destination = Join-Path $appRoot 'application'
    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    $executable = Join-Path $destination 'F10Recorder.exe'
    if (Get-Process -Name F10Recorder,F10Recorder.Desktop -ErrorAction SilentlyContinue) { throw 'Quit F10 Recorder from its tray menu before reinstalling.' }
    # A read lease pins verified files but cannot prevent additions.
    foreach ($entry in $package.Files) {
        $source = Join-Path $publish $entry.Path
        $target = if ($entry.Path -eq 'F10Recorder.Desktop.exe') { $executable } else {
            Join-Path $destination $entry.Path
        }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy($source, $target, $true)
    }
} finally { $package.Lease.Dispose() }
$config = Join-Path $appRoot 'settings.json'
if (-not (Test-Path -LiteralPath $config)) {
    $initialSettings = [ordered]@{
        ReplayMinutes = 5; FramesPerSecond = 60; BitrateMbps = 20
        SystemAudio = $true; DisplayIndex = -1
        OutputDirectory = Join-Path ([Environment]::GetFolderPath('MyVideos')) 'F10 Recorder'
        SaveKey = 121; SaveModifiers = 6
        OverlayKey = 120; OverlayModifiers = 6
        ScreenshotKey = 119; ScreenshotModifiers = 6
        ScreenshotDirectory = Join-Path ([Environment]::GetFolderPath('MyPictures')) 'F10 Recorder'
    }
    $initialSettings | ConvertTo-Json | Set-Content -LiteralPath $config -Encoding UTF8
}
Write-Host 'Preparing the approved recording engine. Setup downloads a verified private copy when needed.'
$engineSetup = Start-Process -FilePath $executable -ArgumentList @('--ensure-media','--data-dir',('"' + $appRoot + '"')) -WindowStyle Hidden -PassThru -Wait
if ($engineSetup.ExitCode -ne 0) {
    $errorFile = Join-Path $appRoot 'media-install-error.txt'
    $detail = if (Test-Path -LiteralPath $errorFile) { Get-Content -LiteralPath $errorFile -Raw } else { 'Recording engine setup failed.' }
    throw $detail
}
Write-Host 'Approved recording engine ready. Verified offline reuse is available.'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (-not (Test-Path -LiteralPath $runKey)) { New-Item -Path $runKey | Out-Null }
Set-ItemProperty -LiteralPath $runKey -Name F10Recorder -Value ('"' + $executable + '"')
if (-not $NoLaunch) { Start-Process -FilePath $executable -WindowStyle Hidden }
Write-Host "Installed $executable"
Write-Host 'Windows sign-in startup enabled. Ctrl+Shift+F10 saves the rolling replay.'
