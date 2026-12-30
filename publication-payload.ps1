# Check both unpromoted output and existing packages. Never execute package code.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagePath,
    [string]$ExpectedEngine,
    [string]$NoticeHostSha256,
    [switch]$Installed,
    [switch]$DefaultSelection
)
$ErrorActionPreference = 'Stop'
$PackagePath = (Get-Item -LiteralPath $PackagePath).FullName
if ([IO.File]::GetAttributes($PackagePath) -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected payload.' }
$payload = @{}
foreach ($file in Get-ChildItem -LiteralPath $PackagePath -Recurse -Force) {
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Redirected payload $file." }
    if ($file.PSIsContainer) { continue }
    $name = [IO.Path]::GetRelativePath($PackagePath, $file.FullName).Replace('\','/')
    if ($Installed) {
        if ($name -eq 'F10Recorder.Desktop.exe') { throw 'Unexpected installed apphost name.' }
        if ($name -ceq 'F10Recorder.exe') { $name = 'F10Recorder.Desktop.exe' }
    }
    if ($name -cne 'publication.json') { $payload.Add($name, $file) }
}
$manifest = Get-Content -LiteralPath "$PackagePath/publication.json" -Raw | ConvertFrom-Json
if ($manifest -isnot [pscustomobject] -or $manifest.Files -isnot [array] -or
    $manifest.Files.Count -ne $payload.Count) { throw 'Unexpected payload count.' }
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($item in $manifest.Files) {
    if ($item.Path -isnot [string]) { throw 'Expected a relative payload path.' }
    $file = $payload[$item.Path]
    if (-not $file -or -not $seen.Add($item.Path) -or $item.Size -isnot [long] -or $item.Size -ne $file.Length -or
        $item.Sha256 -isnot [string] -or $item.Sha256 -cne (Get-FileHash -LiteralPath $file.FullName).Hash) {
        throw "Invalid payload entry $($item.Path)."
    }
}
if ($ExpectedEngine -and $manifest.Engine -ne $ExpectedEngine) { throw "Expected engine $ExpectedEngine." }
foreach ($required in 'F10Recorder.Desktop.exe','F10Recorder.Desktop.dll','F10Recorder.Core.dll',
    'F10Recorder.Windows.dll','coreclr.dll','hostfxr.dll','hostpolicy.dll','F10Recorder.Desktop.deps.json',
    'F10Recorder.Desktop.runtimeconfig.json','LICENSE','THIRD_PARTY_NOTICES') {
    if (-not $payload[$required] -or !$payload[$required].Length) { throw "Missing payload $required." }
}
if ($manifest.Schema -isnot [long] -or $manifest.Schema -ne 1 -or $manifest.Notices.Count -ne 2 -or
    ($manifest.Notices -join '/') -cne 'LICENSE/THIRD_PARTY_NOTICES') { throw 'Invalid publication manifest.' }
$runtime = Get-Content -Raw -LiteralPath "$PackagePath/F10Recorder.Desktop.runtimeconfig.json" | ConvertFrom-Json
$framework = $runtime.runtimeOptions.includedFrameworks[0]
$deps = Get-Content -Raw -LiteralPath "$PackagePath/F10Recorder.Desktop.deps.json" | ConvertFrom-Json -AsHashtable
$target = $deps.runtimeTarget.name
if ($target -cnotmatch '/win-x64$' -or -not $deps.targets[$target] -or $framework.name -cne 'Microsoft.NETCore.App' -or
    $framework.version -cnotmatch '^\d+\.\d+\.\d+$' -or $manifest.Runtime -isnot [string] -or
    $manifest.Runtime -cne $framework.version) {
    throw 'Invalid self-contained runtime.'
}
$nativeImages = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($name in 'F10Recorder.Desktop.exe','coreclr.dll','hostfxr.dll','hostpolicy.dll') {
    [void]$nativeImages.Add($name)
}
foreach ($dependency in $deps.targets[$target].Values) {
    foreach ($asset in @($dependency.runtime.Keys) + @($dependency.native.Keys)) {
        if ($asset -and -not $payload[[IO.Path]::GetFileName($asset)].Length) {
            throw "Missing or empty runtime payload $asset."
        }
    }
    foreach ($asset in $dependency.native.Keys) {
        if ($asset -match '\.(exe|dll)$') { [void]$nativeImages.Add([IO.Path]::GetFileName($asset)) }
    }
    foreach ($resource in $dependency.resources.Keys) {
        $culture = $dependency.resources[$resource].locale
        $path = "$culture/$([IO.Path]::GetFileName($resource))"
        if (-not $payload[$path].Length) { throw "Missing or empty runtime payload $path." }
    }
}
foreach ($name in $nativeImages) {
    $reader = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($payload[$name].FullName))
    try {
        $headers = $reader.PEHeaders
        if ($headers.CoffHeader.Machine -ne 'Amd64') { throw "Wrong architecture for $name." }
        if (-not $headers.PEHeader -or $headers.IsDll -ne ($name -like '*.dll') -or
            -not ($headers.CoffHeader.Characteristics -band [Reflection.PortableExecutable.Characteristics]::ExecutableImage)) {
            throw "Wrong native image type for $name."
        }
        if ($name -eq 'F10Recorder.Desktop.exe') {
            # The SDK writes the UTF-8 entry assembly name into the native host's data section.
            $section = $reader.GetSectionData('.data')
            $data = $section.GetReader().ReadBytes($section.Length)
            if (-not [Text.Encoding]::ASCII.GetString($data).Contains("`0F10Recorder.Desktop.dll`0")) {
                throw 'Expected an apphost bound to F10Recorder.Desktop.dll.'
            }
        }
    } finally { $reader.Dispose() }
}

# Read metadata without loading any package code. Match Desktop's BuildIdentity module order.
$metadata = @{}
$engineHash = $null
$modules = foreach ($name in 'F10Recorder.Desktop.dll','F10Recorder.Windows.dll','F10Recorder.Core.dll') {
    $reader = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($payload[$name].FullName))
    try {
        $assembly = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
        $assembly.GetGuid($assembly.GetModuleDefinition().Mvid).ToString()
        if ($name -eq 'F10Recorder.Windows.dll') {
            foreach ($handle in $assembly.TypeDefinitions) {
                $type = $assembly.GetTypeDefinition($handle)
                if ($assembly.GetString($type.Name) -cne 'MediaDependency') { continue }
                foreach ($fieldHandle in $type.GetFields()) {
                    $field = $assembly.GetFieldDefinition($fieldHandle)
                    if ($assembly.GetString($field.Name) -cne 'ExecutableSha256') { continue }
                    $constant = $assembly.GetConstant($field.GetDefaultValue())
                    $engineHash = [Text.Encoding]::Unicode.GetString($assembly.GetBlobBytes($constant.Value))
                }
            }
        }
        if ($name -ne 'F10Recorder.Desktop.dll') { continue }
        foreach ($handle in $assembly.GetAssemblyDefinition().GetCustomAttributes()) {
            $attribute = $assembly.GetCustomAttribute($handle)
            if ($attribute.Constructor.Kind -ne 'MemberReference') { continue }
            $member = $assembly.GetMemberReference([Reflection.Metadata.MemberReferenceHandle]$attribute.Constructor)
            $type = $assembly.GetTypeReference([Reflection.Metadata.TypeReferenceHandle]$member.Parent)
            $blob = $assembly.GetBlobReader($attribute.Value)
            $null = $blob.ReadUInt16()
            switch ($assembly.GetString($type.Name)) {
                AssemblyMetadataAttribute { $metadata.Add($blob.ReadSerializedString(), $blob.ReadSerializedString()) }
                AssemblyConfigurationAttribute { $metadata.Add('Configuration', $blob.ReadSerializedString()) }
            }
        }
    } finally { $reader.Dispose() }
}
$pins = (Get-Content -Raw -LiteralPath "$PSScriptRoot/engine-checksums.json" | ConvertFrom-Json).Variants
$variant = $manifest.Engine
$bundled = @($payload.Keys | Where-Object { $_ -match '^engine/|(^|/)(ffmpeg|ffprobe).*\.exe$' })
if ($variant -isnot [string] -or $variant -cnotin $pins.PSObject.Properties.Name -or
    $engineHash -notmatch '^[a-f0-9]{64}$' -or $pins.$variant -ne $engineHash -or
    ($variant -eq 'Stock' -and $bundled.Count) -or
    ($variant -ne 'Stock' -and ($bundled.Count -ne 1 -or $bundled[0] -cne 'engine/ffmpeg-queue.exe' -or
        (Get-FileHash -LiteralPath $payload[$bundled[0]].FullName).Hash -ne $engineHash))) {
    throw 'Publication engine does not match the approved application variant.'
}
if (($NoticeHostSha256 -and $NoticeHostSha256 -notmatch '\A[a-f0-9]{64}\z') -or
    [string]$manifest.NoticeHostSha256 -ne $NoticeHostSha256 -or [string]$metadata.F10NoticeHostSha256 -ne $NoticeHostSha256) {
    throw 'Unexpected notification host binding.'
}
$build = $manifest.Build
foreach ($key in 'BuildId','Revision','InputFingerprint','Target','Sdk','Configuration') {
    if ($build.$key -isnot [string]) { throw "Invalid identity field $key." }
}
if ($manifest.ReleaseCandidate -isnot [bool] -or
    ($manifest.ReleaseCandidate -and ($build.Modified -or $build.Configuration -cne 'Release' -or
        $DefaultSelection))) {
    throw 'Invalid release candidate. Require clean Release and explicit selection.'
}
$moduleBytes = [Text.Encoding]::UTF8.GetBytes(($modules -join '/'))
if ($build.BuildId -cne [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($moduleBytes)) -or
    $build.Target -cne 'win-x64' -or $build.Target -cne $metadata.F10Target -or
    $build.Modified -isnot [bool] -or $build.Modified.ToString() -ine $metadata.F10Modified -or
    $build.InputFingerprint -cnotmatch '^[A-F0-9]{64}$' -or $build.InputFingerprint -cne $metadata.F10InputFingerprint -or
    $build.Revision -cnotmatch '^[a-f0-9]{40}$' -or $build.Revision -cne $metadata.F10Revision -or
    $build.Sdk -cnotmatch '^\d+\.\d+\.\d+$' -or $build.Sdk -cne $metadata.F10Sdk -or
    $build.Configuration -cnotin 'Release','Debug' -or $build.Configuration -cne $metadata.Configuration) {
    throw 'Publication identity does not match the application.'
}
$manifest | Add-Member -NotePropertyName PackagePath -NotePropertyValue $PackagePath -PassThru
