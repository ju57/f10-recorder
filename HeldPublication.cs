using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Pin the complete package before retiring even one file. Paths are enumerated
// from the live package, never supplied by a saved inventory.
public sealed class HeldPublication : IDisposable
{
    const int FileStandardInfo = 1, FileDispositionInfo = 4, FileStreamInfo = 7, FileAttributeTagInfo = 9, FileIdInfo = 18;
    const int LinkCountOffset = 16, StreamNameLengthOffset = 4, StreamNameOffset = 24;
    const uint Read = 0x80000000, Write = 0x40000000, Delete = 0x10000, OpenExisting = 3;
    const uint OpenReparsePoint = 0x200000, BackupSemantics = 0x2000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, byte[] info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int value, int size);

    readonly List<FileStream> _readers = new();
    readonly List<SafeFileHandle> _handles = new();
    readonly List<(SafeFileHandle Handle, string Path, bool Directory)> _targets = new();
    readonly string _root;
    readonly bool _retiring;
    public SortedDictionary<string, string> Inventory { get; } = new(StringComparer.Ordinal);
    public Action<string> Removed { get; set; }

    // Count logical bytes once across every reported root, including hard links.
    public static long Measure(string path, HashSet<string> seen, List<string> exclusions)
    {
        var root = new DirectoryInfo(path);
        for (var dir = root; dir != null; dir = dir.Parent)
        {
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                exclusions.Add("Redirected " + dir.FullName);
                return 0;
            }
        }
        if (File.Exists(path))
        {
            return VisitEntry(new FileInfo(path));
        }
        if (!root.Exists)
        {
            return 0;
        }
        return VisitEntry(root);

        long VisitEntry(FileSystemInfo item)
        {
            long total = 0;
            try
            {
                using var handle = CreateFile(item.FullName, 0x80, FileShare.ReadWrite | FileShare.Delete,
                    IntPtr.Zero, OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    throw new IOException("Unavailable " + item.FullName);
                }
                var attributes = (FileAttributes)BitConverter.ToUInt32(Query(handle, FileAttributeTagInfo, 8), 0);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new IOException("Redirected " + item.FullName);
                }
                if (!seen.Add(Convert.ToHexString(Query(handle, FileIdInfo, 24))))
                {
                    throw new IOException("Already counted " + item.FullName);
                }
                if (item is FileInfo)
                {
                    return BitConverter.ToInt64(Query(handle, FileStandardInfo, 24), 8);
                }
                foreach (var child in ((DirectoryInfo)item).EnumerateFileSystemInfos())
                {
                    total += VisitEntry(child);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                exclusions.Add(ex.Message);
            }
            return total;
        }
    }

    public HeldPublication(string root, bool retiring)
    {
        _root = Path.GetFullPath(root);
        _retiring = retiring;
        try
        {
            var parents = new Stack<string>();
            for (var dir = Directory.GetParent(_root); dir != null; dir = dir.Parent)
            {
                parents.Push(dir.FullName);
            }
            foreach (string parent in parents)
            {
                Open(parent, true, false);
            }
            Visit(_root, true);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static byte[] Query(SafeFileHandle handle, int kind, int size)
    {
        byte[] bytes = new byte[size];
        if (!GetFileInformationByHandleEx(handle, kind, bytes, size))
        {
            throw new Win32Exception();
        }
        return bytes;
    }

    SafeFileHandle Open(string path, bool directory, bool target)
    {
        bool remove = _retiring && target;
        // A mapped image can deny write access even without an open user handle.
        uint access = directory ? 0x80u : remove ? Read | Write : Read;
        var handle = CreateFile(path, access | (remove ? Delete : 0),
            directory ? FileShare.ReadWrite : remove ? FileShare.None : FileShare.Read,
            IntPtr.Zero, OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw new IOException($"Unavailable or in use: {path}", new Win32Exception());
        }
        _handles.Add(handle);
        var attributes = (FileAttributes)BitConverter.ToUInt32(Query(handle, FileAttributeTagInfo, 8), 0);
        if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != directory)
        {
            throw new IOException($"Redirected or changed path: {path}");
        }
        if (remove && !directory && attributes.HasFlag(FileAttributes.ReadOnly))
        {
            throw new IOException($"Read-only file: {path}");
        }
        return handle;
    }

    void Visit(string path, bool directory)
    {
        var handle = Open(path, directory, true);
        string name = Path.GetRelativePath(_root, path).Replace('\\', '/');
        string id = Convert.ToHexString(Query(handle, FileIdInfo, 24)); // volume serial and 128-bit file ID
        if (directory)
        {
            Inventory.Add(name, id);
            foreach (string child in Directory.EnumerateFileSystemEntries(path))
            {
                Visit(child, File.GetAttributes(child).HasFlag(FileAttributes.Directory));
            }
        }
        else
        {
            CheckFile(handle, path);
            var file = new FileStream(handle, FileAccess.Read);
            string hash = Convert.ToHexString(SHA256.HashData(file));
            Inventory.Add(name, $"{id} {file.Length} {hash}");
            _readers.Add(file);
        }
        _targets.Add((handle, path, directory));
    }

    static void CheckFile(SafeFileHandle handle, string path)
    {
        if (BitConverter.ToUInt32(Query(handle, FileStandardInfo, 24), LinkCountOffset) != 1)
        {
            throw new IOException($"Linked file: {path}");
        }
        var streams = Query(handle, FileStreamInfo, 256);
        if (BitConverter.ToUInt32(streams, 0) != 0 || BitConverter.ToUInt32(streams, StreamNameLengthOffset) != 14 ||
            Encoding.Unicode.GetString(streams, StreamNameOffset, 14) != "::$DATA")
        {
            throw new IOException($"Unexpected streams: {path}");
        }
    }

    // Pinned entries cannot be renamed. New siblings and streams can still arrive.
    public void CheckMembership()
    {
        int count = 1;
        foreach (var target in _targets)
        {
            var attributes = (FileAttributes)BitConverter.ToUInt32(Query(target.Handle, FileAttributeTagInfo, 8), 0);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("Redirected " + target.Path);
            }
            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                CheckFile(target.Handle, target.Path);
                continue;
            }
            foreach (string child in Directory.EnumerateFileSystemEntries(target.Path))
            {
                if (!Inventory.ContainsKey(Path.GetRelativePath(_root, child).Replace('\\', '/')))
                {
                    throw new IOException("New entry " + child);
                }
                count++;
            }
        }
        if (count != Inventory.Count)
        {
            throw new IOException("Changed inventory " + _root);
        }
    }

    public void Retire(string journal)
    {
        var package = new DirectoryInfo(_root);
        if (!_retiring || package.Parent?.Name != "publications" ||
            !Guid.TryParseExact(package.Name, "N", out _) ||
            !Inventory.ContainsKey("publication.json") ||
            !string.Equals(Path.GetFullPath(journal), _root + ".retirement.log", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException();
        }
        RetireHeld(journal, "beyond latest pair");
    }

    public void RetireFixture(string checkout, string generation)
    {
        if (!_retiring || !Guid.TryParseExact(generation, "N", out _) ||
            _root != Path.Combine(checkout, "artifacts", "fixture-" + generation))
        {
            throw new InvalidOperationException();
        }
        RetireHeld(_root + ".retirement.log", "verified test fixture " + generation);
    }

    public void RetireLocal(string checkout, string generation)
    {
        string build = Path.Combine(checkout, "bin", "avalonia");
        string cache = Path.Combine(checkout, ".tools", "nuget-http");
        bool intermediate = _root == Path.Combine(checkout, "projects", "F10Recorder.Desktop", "obj")
            || _root == Path.Combine(checkout, "projects", "F10Recorder.Core", "obj")
            || _root == Path.Combine(checkout, "projects", "F10Recorder.Windows", "obj");
        if (!_retiring || !Guid.TryParseExact(generation, "N", out _) ||
            (_root != build && _root != cache && !intermediate) ||
            (intermediate && !Inventory.ContainsKey("project.assets.json")) ||
            (_root == build && !Inventory.ContainsKey("F10Recorder.Desktop.dll")))
        {
            throw new InvalidOperationException();
        }
        string prefix = intermediate
            ? Path.Combine(checkout, ".tools", "obj-" + Directory.GetParent(_root).Name.Substring("F10Recorder.".Length))
            : _root;
        RetireHeld(prefix + "." + generation + ".retirement.log", "released local output " + generation);
    }

    void RetireHeld(string journal, string reason)
    {
        CheckMembership();
        using var log = new StreamWriter(new FileStream(journal, FileMode.CreateNew, FileAccess.Write)) { AutoFlush = true };
        var drive = new DriveInfo(Path.GetPathRoot(_root));
        log.WriteLine($"Retiring {_root} {reason}. Free {drive.AvailableFreeSpace}");
        try
        {
            foreach (var target in _targets)
            {
                log.WriteLine("Removing " + target.Path);
                int delete = 1;
                // A directory can acquire a named stream while children retire.
                // Unlike an ordinary child, this does not prevent deletion.
                if (target.Directory)
                {
                    const int ErrorHandleEof = 38;
                    byte[] streams = new byte[256];
                    if (GetFileInformationByHandleEx(target.Handle, FileStreamInfo, streams, streams.Length))
                    {
                        throw new IOException("Unexpected directory stream: " + target.Path);
                    }
                    int error = Marshal.GetLastWin32Error();
                    if (error != ErrorHandleEof)
                    {
                        throw new Win32Exception(error);
                    }
                }
                if (!SetFileInformationByHandle(target.Handle, FileDispositionInfo, ref delete, sizeof(int)))
                {
                    throw new Win32Exception();
                }
                target.Handle.Dispose();
                if (Path.Exists(target.Path))
                {
                    throw new IOException($"Retirement incomplete: {target.Path}");
                }
                log.WriteLine("Removed " + target.Path);
                Removed?.Invoke(target.Path);
            }
        }
        catch (Exception error)
        {
            log.WriteLine($"Failed. Retirement may be partial. Free {drive.AvailableFreeSpace}. {error.Message}");
            throw;
        }
        log.WriteLine($"Complete. Free {drive.AvailableFreeSpace}");
    }

    public void Dispose()
    {
        foreach (var reader in _readers)
        {
            reader.Dispose();
        }
        foreach (var handle in _handles)
        {
            handle.Dispose();
        }
    }
}
