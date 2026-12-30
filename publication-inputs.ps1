# Cover the Desktop stamp inputs plus notices and project-local build imports.
# Include new files even when ignored by Git. Never run MSBuild to select a package.
param([switch]$RequireTracked)
$ErrorActionPreference = 'Stop'
$paths = [Collections.Generic.List[string]]::new()
foreach ($directory in 'src','projects/F10Recorder.Core','projects/F10Recorder.Windows','projects/F10Recorder.Desktop') {
    $base = Join-Path $PSScriptRoot $directory
    foreach ($item in Get-ChildItem -LiteralPath $base -Recurse -Force -Exclude bin,obj) {
        $path = [IO.Path]::GetRelativePath($base, $item.FullName).Replace('\','/')
        if ($path -match '^(bin|obj)/') { continue }
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Redirected input $item." }
        if (!$item.PSIsContainer) { $paths.Add("$directory/$path") }
    }
}
foreach ($item in Get-ChildItem -LiteralPath "$PSScriptRoot/projects" -File -Force) {
    $paths.Add("projects/$($item.Name)")
}
$paths.AddRange([string[]]@('LICENSE','THIRD_PARTY_NOTICES','global.json','engine-checksums.json'))
$paths.Sort([StringComparer]::Ordinal)
if ($RequireTracked) {
    # Git status hides ignored files, including sources consumed by SDK globs.
    $tracked = git -C $PSScriptRoot -c core.quotePath=false ls-files --cached
    if ($LASTEXITCODE) { throw 'Cannot inspect tracked publication inputs.' }
    $index = [Collections.Generic.HashSet[string]]::new([string[]]$tracked, [StringComparer]::Ordinal)
    foreach ($path in $paths) {
        if (!$index.Contains($path)) { throw "Release candidates require a clean checkout. Untracked publication input $path." }
    }
}
$lines = foreach ($path in $paths) {
    "$((Get-FileHash -LiteralPath "$PSScriptRoot/$path").Hash) $path"
}
[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($lines -join "`n")))
