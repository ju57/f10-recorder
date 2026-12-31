# Create a deliberate alias and unlink only the original pair after the assertion.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][string]$Destination,
    [ValidateSet('Junction','HardLink')][string]$Kind = 'Junction',
    [ValidatePattern('^[0-9A-F]{96}$')][string]$RemoveIdentity
)
$ErrorActionPreference = 'Stop'
if ([IO.Path]::GetDirectoryName($Root) -ne (Join-Path (Split-Path $PSScriptRoot) 'artifacts') -or
    [IO.Path]::GetFileName($Root) -cnotmatch '^fixture-[0-9a-f]{32}$') { throw 'Expected a private test generation.' }
foreach ($name in $Path,$Destination) {
    $full = [IO.Path]::GetFullPath($name)
    if (!$full.StartsWith("$Root\", [StringComparison]::OrdinalIgnoreCase)) { throw "Outside fixture: $name" }
    for ($dir = [IO.Directory]::GetParent($full); $dir; $dir = $dir.Parent) {
        if ($dir.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw "Redirected: $dir" }
    }
}
if (!$RemoveIdentity) { $null = New-Item -ItemType $Kind -Path $Path -Target $Destination }
$item = Get-Item -LiteralPath $Path -Force
if ($item.LinkType -ne $Kind -or
    ($Kind -eq 'Junction' -and $item.Target -ne [IO.Path]::GetFullPath($Destination))) {
    throw "Changed fixture link: $Path"
}
# Bind the disposition to the verified handle, even if a path changes.
if (!('FixtureAlias' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class FixtureAlias
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, byte[] info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int value, int size);

    static SafeFileHandle Open(string path, bool retire)
    {
        // READ_ATTRIBUTES, optionally DELETE. Never follow the final reparse point.
        var h = CreateFile(path, retire ? 0x10080u : 0x80u, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, 3, 0x2200000, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception();
        return h;
    }

    static byte[] Query(SafeFileHandle file, int kind)
    {
        var info = new byte[24];
        if (!GetFileInformationByHandleEx(file, kind, info, info.Length)) throw new Win32Exception();
        return info;
    }

    public static string Check(string path, string destination, bool junction, string expected)
    {
        using var link = Open(path, !String.IsNullOrEmpty(expected));
        using var target = Open(destination, false);
        string a = Convert.ToHexString(Query(link, 18)), b = Convert.ToHexString(Query(target, 18));
        if ((BitConverter.ToUInt32(Query(target, 9)) & 0x400) != 0 ||
            (junction ? BitConverter.ToUInt32(Query(link, 9), 4) != 0xA0000003 :
             a != b || BitConverter.ToUInt32(Query(link, 1), 16) != 2))
            throw new IOException("Unexpected fixture alias");
        if (String.IsNullOrEmpty(expected)) return a + b;
        if (expected != a + b) throw new IOException("Replaced fixture alias");
        int remove = 1;
        if (!SetFileInformationByHandle(link, 4, ref remove, sizeof(int))) throw new Win32Exception();
        return null;
    }
}
"@
}
[FixtureAlias]::Check($item.FullName, [IO.Path]::GetFullPath($Destination), $Kind -eq 'Junction', $RemoveIdentity)
