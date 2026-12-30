[CmdletBinding()]
param(
    [Parameter(Mandatory, ParameterSetName='Prepare')][switch]$Prepare,
    [Parameter(ParameterSetName='Prepare')][string]$ArchivePath,
    [Parameter(ParameterSetName='Prepare')][string]$QueueEnginePath,
    [Parameter(ParameterSetName='Inspect')]
    [ValidateSet('Stock','Queue','WindowStop','WindowClock')][string]$Variant = 'Stock'
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'The approved development recording engine requires Windows x64.'
}
$policy = Get-Content -LiteralPath "$PSScriptRoot/engine-checksums.json" -Raw | ConvertFrom-Json
$parent = Join-Path $PSScriptRoot 'artifacts/development/engines'
$remedy = 'setup-development.ps1 -RecordingEngine'
if ($QueueEnginePath) {
    $replacement = (Get-Item -LiteralPath $QueueEnginePath).FullName
    $digest = (Get-FileHash -LiteralPath $replacement).Hash
    $matchesByHash = @($policy.Variants.PSObject.Properties | Where-Object { $_.Name -ne 'Stock' -and $_.Value -eq $digest })
    if ($matchesByHash.Count -ne 1) { throw 'Unapproved -QueueEnginePath. Supply an approved patched executable.' }
    $Variant = $matchesByHash[0].Name
}
if ($Variant -ne 'Stock') { $remedy += " -QueueEnginePath <approved $Variant executable>" }
$root = Join-Path $parent $Variant
$name = "ffmpeg-$($policy.Version)"
function Get-VerifiedEngine([string]$Directory) {
    $package = Join-Path $Directory $name
    foreach ($path in $Directory,$package,"$package/bin") { Assert-PrivateStorage $path }
    $tools = @{ 'ffmpeg.exe' = $policy.Variants.$Variant; 'ffprobe.exe' = $policy.Probe }
    foreach ($tool in $tools.Keys) {
        $path = Join-Path $package "bin/$tool"
        if ([IO.File]::Exists($path)) { Assert-PrivateStorage $path }
        if (-not [IO.File]::Exists($path) -or (Get-FileHash -LiteralPath $path).Hash -ne $tools[$tool]) {
            throw "$tool failed verification. Repair by preserving $Directory and rerunning $remedy in a fresh checkout."
        }
    }
    foreach ($notice in 'LICENSE','README.txt') {
        $path = Join-Path $package $notice
        if (-not [IO.File]::Exists($path) -or [IO.FileInfo]::new($path).Length -eq 0) {
            throw "Missing or empty $notice. Repair with $remedy in a fresh checkout."
        }
        Assert-PrivateStorage $path
    }
    [pscustomobject]@{
        Root = $Directory
        Variant = $Variant
        Executable = Join-Path $package 'bin/ffmpeg.exe'
        Probe = Join-Path $package 'bin/ffprobe.exe'
    }
}

function Assert-LocalPath([string]$Path) {
    for ($item = [IO.DirectoryInfo]::new($Path); $item; $item = $item.Parent) {
        if ($item.Attributes -ne -1 -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Recording engine paths cannot contain reparse points. Inspect $item."
        }
    }
}

# Mirror the Windows worker's TrustedStorage policy before staging or reporting readiness.
$user = [Security.Principal.WindowsIdentity]::GetCurrent()
try { $sid = $user.User.Value } finally { $user.Dispose() }
function Assert-PrivateStorage([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { throw "Missing $Path. Repair with $remedy in a fresh checkout." }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Rejected reparse point $Path." }
    $acl = [IO.FileSystemAclExtensions]::GetAccessControl($item)
    $identity = [Security.Principal.SecurityIdentifier]
    $allowed = @($sid,'S-1-5-18','S-1-5-32-544')
    $writes = [Security.AccessControl.FileSystemRights]'Write,Delete,DeleteSubdirectoriesAndFiles,ChangePermissions,TakeOwnership'
    if ($acl.GetOwner($identity).Value -notin $allowed -or
        -not [Security.AccessControl.RawSecurityDescriptor]::new($acl.GetSecurityDescriptorBinaryForm(), 0).DiscretionaryAcl) {
        throw "Unexpected private storage ownership at $Path."
    }
    foreach ($rule in $acl.GetAccessRules($true, $true, $identity)) {
        if ($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -notin $allowed -and
            ([int]$rule.FileSystemRights -band ([int]$writes -bor 0x50000000))) {
            throw "Another account can modify private storage at $Path."
        }
    }
}

function Move-EngineDirectory([string]$Source, [string]$Target) {
    # A scanner may still have the just-extracted files open. Never replace a destination.
    for ($attempt = 0; ; $attempt++) {
        try { [IO.Directory]::Move($Source, $Target); return } catch [UnauthorizedAccessException] {
            if ($attempt -ge 5 -or (Test-Path -LiteralPath $Target)) { throw }
            Start-Sleep -Milliseconds 100
        }
    }
}

$volume = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($parent))
if ($volume.DriveType -ne 'Fixed') { throw 'Development engines require a local fixed drive.' }
Assert-LocalPath $root
if (Test-Path -LiteralPath $parent) { Assert-PrivateStorage $parent }
if (Test-Path -LiteralPath $root) { return Get-VerifiedEngine $root }
if (-not $Prepare) { throw "Run $remedy." }
if ($volume.AvailableFreeSpace -lt 2GB) { throw "Need 2 GiB free under $parent for recording engine setup." }
$security = [Security.AccessControl.DirectorySecurity]::new()
$security.SetSecurityDescriptorSddlForm("O:${sid}D:P(A;OICI;FA;;;$sid)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)")
# Open each ancestor without FILE_SHARE_DELETE before creating the next directory.
# A junction swap during a long download must not redirect extraction or promotion.
if (-not ('F10Development.DirectoryHandle' -as [type])) {
    Add-Type -Namespace F10Development -Name DirectoryHandle -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
    string path, uint access, uint share, System.IntPtr security, uint disposition, uint flags, System.IntPtr template);
"@
}
$pins = [Collections.Generic.Stack[IDisposable]]::new()
$ancestors = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
for ($item = [IO.DirectoryInfo]::new($parent); $item; $item = $item.Parent) { $ancestors.Push($item) }
try {
    while ($ancestors.Count) {
        $directory = $ancestors.Pop()
        if (-not $directory.Exists) {
            if ($directory.FullName -eq $parent) {
                [IO.FileSystemAclExtensions]::Create($directory, $security)
            } else {
                $directory.Create()
            }
        }
        $pin = [F10Development.DirectoryHandle]::CreateFile($directory.FullName, 0x81, 3, 0, 3, 0x02200000, 0)
        if ($pin.IsInvalid) { throw "Cannot pin recording engine path $directory." }
        $pins.Push($pin)
        $directory.Refresh()
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Rejected reparse point $directory." }
    }
    Assert-PrivateStorage $parent
    try {
        $lock = [IO.File]::Open("$root.lock", 'OpenOrCreate', 'ReadWrite', 'None')
    } catch [IO.IOException] {
        if (($_.Exception.HResult -band 65535) -ne 32) { throw }
        throw "Recording engine setup is busy for $Variant. Retry after the other setup finishes."
    }
    try {
        if (Test-Path -LiteralPath $root) { return Get-VerifiedEngine $root }
        $stage = Join-Path $parent ".preparing-$([guid]::NewGuid())"
        [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($stage), $security)
        Assert-PrivateStorage $stage
        if (-not $ArchivePath) {
            $ArchivePath = "$stage.zip"
            try { Invoke-WebRequest -Uri $policy.Url -OutFile $ArchivePath } catch {
                throw "Download failed. Preserve $ArchivePath and retry $remedy or supply -ArchivePath. $($_.Exception.Message)"
            }
        }
        $archive = [IO.File]::OpenRead((Get-Item -LiteralPath $ArchivePath).FullName)
        try {
            if ((Get-FileHash -InputStream $archive).Hash -ne $policy.Archive) {
                throw 'Recording engine archive SHA-256 mismatch. Retry setup with the approved archive.'
            }
            $archive.Position = 0
            [IO.Compression.ZipFile]::ExtractToDirectory($archive, $stage)
        } finally { $archive.Dispose() }
        Move-EngineDirectory "$stage/$name-essentials_build" "$stage/$name"
        if ($QueueEnginePath) { [IO.File]::Copy($replacement, "$stage/$name/bin/ffmpeg.exe", $true) }
        $null = Get-VerifiedEngine $stage
        Move-EngineDirectory $stage $root
        Get-VerifiedEngine $root
    } finally { $lock.Dispose() }
} finally {
    while ($pins.Count) { $pins.Pop().Dispose() }
}
