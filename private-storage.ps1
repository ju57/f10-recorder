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
    if (-not (Test-Path -LiteralPath $Path)) { throw "Missing private storage at $Path." }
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

if (-not ('F10Development.DirectoryHandle' -as [type])) {
    Add-Type -Namespace F10Development -Name DirectoryHandle -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
    string path, uint access, uint share, System.IntPtr security, uint disposition, uint flags, System.IntPtr template);
"@
}
