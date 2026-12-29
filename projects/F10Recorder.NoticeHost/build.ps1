param([Parameter(Mandatory)][string]$Zig, [switch]$Plan)
$ErrorActionPreference = 'Stop'
if ($Plan) {
    Write-Output 'Build unsigned x64 normal and UIAccess hosts in a fresh directory under artifacts/notice-host. Run only offline parser, token and card rendering checks with uiAccess=false. No windows, signing, installation or capture.'
    return
}
$compiler = (Get-Item -LiteralPath $Zig).FullName
$version = & $compiler version
if ($LASTEXITCODE -ne 0 -or $version -cne '0.15.2') { throw 'Expected Zig 0.15.2.' }
$root = Join-Path $PSScriptRoot '../../artifacts/notice-host'
$output = Join-Path $root ([guid]::NewGuid().ToString('N'))
$output = (New-Item -ItemType Directory -Path $output -ErrorAction Stop).FullName
Write-Output "Host outputs in $output"
$flags = @('-target','x86_64-windows-gnu','-std=c++17','-Os','-nostdlib','-isystem',
    "$(Split-Path $compiler)/lib/libc/include/any-windows-any",'-fno-exceptions','-fno-rtti',
    '-Wall','-Wextra','-Werror','-Wl,--entry,entry','-Wl,--subsystem,windows',
    '-lkernel32','-luser32','-ladvapi32','-lgdi32','-ld3d11','-ldcomp','-s')
Push-Location $output
try {
    foreach ($n in 0,1) {
        $ui = @('false','true')[$n]
        $manifest = (Get-Content "$PSScriptRoot/host.manifest.in" -Raw).Replace('@UI@',$ui)
        Set-Content "$ui.manifest" $manifest -Encoding ascii
        Set-Content "$ui.rc" ('1 24 "' + $ui + '.manifest"') -Encoding ascii
        $source = Join-Path $PSScriptRoot 'host.cpp'
        & $compiler c++ @flags "-DEXPECT_UI=$n" $source "$ui.rc" -o "host-$ui.exe"
        if ($LASTEXITCODE) { throw "Host build $ui" }
        & $compiler c++ @flags "-DEXPECT_UI=$n" -DOFFLINE $source false.rc -o "check-$ui.exe"
        if ($LASTEXITCODE) { throw "Offline build $ui" }
        foreach ($file in "host-$ui.exe","check-$ui.exe") {
            $bytes = [IO.File]::ReadAllBytes((Join-Path $output $file))
            $expected = if ($file.StartsWith('check-')) { 'false' } else { $ui }
            $levels = [regex]::Matches([Text.Encoding]::ASCII.GetString($bytes), '<requestedExecutionLevel[^>]+>')
            if ($levels.Count -ne 1 -or $levels[0].Value -cne ('<requestedExecutionLevel level="asInvoker" uiAccess="' + $expected + '"/>')) {
                throw "Unexpected manifest in $file"
            }
        }
        $test = Start-Process -FilePath "$output/check-$ui.exe" -WindowStyle Hidden -PassThru
        try {
            if (!$test.WaitForExit(12000)) { throw "Offline check $ui timed out." }
            if ($test.ExitCode -ne 0) { throw "Offline check $ui failed with exit code $($test.ExitCode)." }
        } finally {
            try {
                if (!$test.HasExited) {
                    $test.Kill()
                    if (!$test.WaitForExit(5000)) { throw "Could not confirm offline check $ui stopped." }
                }
            } finally { $test.Dispose() }
        }
        Write-Output "Passed offline checks for expected UIAccess $ui."
    }
} finally { Pop-Location }
