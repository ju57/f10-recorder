using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace F10Recorder;

// Only the creating process can issue retirement. A journal read from disk
// is evidence for review and never a source of deletion authority.
internal sealed class TrialCopies(string root)
{
    internal sealed record Copy(string Path, string Identity, string Source, long Offset, long Bytes, string Sha256);
    readonly List<Copy> _copies = [];
    readonly string _directory = Path.GetFullPath(root);
    bool _sealedRun;

    [StructLayout(LayoutKind.Sequential)]
    struct Information
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Access, Write;
        public uint Volume, High, Low, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out Information info);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, [Out] byte[] info, uint length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref byte disposition, uint length);

    internal static string SingleLinkIdentity(FileStream file)
    {
        if (!GetFileInformationByHandle(file.SafeFileHandle, out var i) || i.Links != 1 ||
            (i.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
        {
            throw new IOException("Unverified or shared task file.");
        }
        return $"{i.Volume:X8}:{i.IndexHigh:X8}{i.IndexLow:X8}";
    }

    static void CheckParents(string path)
    {
        for (var dir = Directory.GetParent(path); dir != null; dir = dir.Parent)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Linked task path.");
            }
        }
    }

    // One immutable fixture can be read by several simultaneous trials.
    internal static FileStream OpenFixture(string path, string expected, long maximumBytes = long.MaxValue)
    {
        CheckParents(path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Linked fixture.");
        }
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length > maximumBytes)
            {
                throw new IOException("Fixture exceeds byte limit.");
            }
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Fixture digest changed.");
            }
            stream.Position = 0;
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    static string Transfer(Stream input, Stream output, long bytes, Action poll)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[131072];
        while (bytes > 0)
        {
            poll();
            int n = input.Read(buffer, 0, (int)Math.Min(bytes, buffer.Length));
            if (n == 0)
            {
                throw new EndOfStreamException("Truncated fixture.");
            }
            hash.AppendData(buffer, 0, n);
            output?.Write(buffer, 0, n);
            bytes -= n;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal void Create(string source, string destination, long offset, long bytes, Action poll)
    {
        var path = Path.GetFullPath(destination);
        if (_sealedRun || offset < 0 || bytes <= 0 || _copies.Count >= 14 ||
            path.AsSpan(Path.GetPathRoot(path).Length).Contains(':') ||
            !path.StartsWith(_directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Invalid trial copy.");
        }
        CheckParents(path);
        CheckParents(source);
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Linked trial source.");
        }
        using var input = File.OpenRead(source);
        if (input.Length - offset < bytes)
        {
            throw new IOException("Truncated trial source.");
        }
        input.Position = offset;
        using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        string digest = Transfer(input, output, bytes, poll);
        output.Flush();
        _copies.Add(new(path, SingleLinkIdentity(output), Path.GetFullPath(source), offset, bytes, digest));
    }

    void Record(string name, object value)
    {
        string path = Path.Combine(_directory, name);
        CheckParents(path);
        using var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value);
        stream.Flush(true);
    }

    // Seal the exact regeneration recipe before touching any bytes. Failures
    // and interrupted creation leave all unregistered files protected.
    internal void Finish(bool passedAndClosed, Action poll)
    {
        if (_sealedRun)
        {
            return;
        }
        _sealedRun = true;
        Record("trial-copies.json", new {
            passedAndClosed, copies = _copies,
            build = typeof(TrialCopies).Assembly.ManifestModule.ModuleVersionId,
            reason = passedAndClosed ? "Retire only after comparison with retained source range" : "Failure or unconfirmed shutdown"
        });
        if (!passedAndClosed)
        {
            return;
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var removed = new List<string>();
        long bytesRemoved = 0;
        for (int i = 0; i < _copies.Count; i++)
        {
            var item = _copies[i];
            poll();
            string status;
            try { status = RemoveIfIdentical(item, poll); }
            catch (FileNotFoundException) { status = "protected: missing input"; }
            catch (UnauthorizedAccessException) { status = "protected: access denied"; }
            if (status == "removed" && File.Exists(item.Path))
            {
                throw new IOException("Retirement incomplete.");
            }
            if (status == "removed")
            {
                removed.Add(item.Path);
                bytesRemoved += item.Bytes;
            }
            Record($"copy-{i:D2}.json", new { item.Path, status });
        }
        Record("trial-copies-closed.json", new {
            removed, bytesRemoved, retained = _copies.Count - removed.Count,
            verificationAndRemovalMs = timer.Elapsed.TotalMilliseconds
        });
    }

    static string RemoveIfIdentical(Copy item, Action poll)
    {
        CheckParents(item.Source);
        CheckParents(item.Path);
        if ((File.GetAttributes(item.Source) & FileAttributes.ReparsePoint) != 0)
        {
            return "protected: linked source";
        }
        using var source = File.OpenRead(item.Source);
        if (source.Length - item.Offset < item.Bytes)
        {
            return "protected: truncated source";
        }
        source.Position = item.Offset;
        if (Transfer(source, null, item.Bytes, poll) != item.Sha256)
        {
            return "protected: source changed";
        }
        // READ | DELETE, no sharing, OPEN_EXISTING, OPEN_REPARSE_POINT.
        using var handle = CreateFileW(item.Path, 0x80010000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return "protected: unavailable or in use";
        }
        using var file = new FileStream(handle, FileAccess.Read);
        if (!GetFileInformationByHandle(handle, out var info) || info.Links != 1)
        {
            return "protected: shared or unavailable";
        }
        // FileStreamInfo must describe only the unnamed stream. Never discard
        // an additional data stream that wasn't written by this producer.
        byte[] streams = new byte[128];
        if (!GetFileInformationByHandleEx(handle, 7, streams, (uint)streams.Length) ||
            BitConverter.ToUInt32(streams, 0) != 0 || BitConverter.ToUInt32(streams, 4) != 14 ||
            System.Text.Encoding.Unicode.GetString(streams, 24, 14) != "::$DATA")
        {
            return "protected: additional or unknown streams";
        }
        if (SingleLinkIdentity(file) != item.Identity || file.Length != item.Bytes ||
            Transfer(file, null, item.Bytes, poll) != item.Sha256)
        {
            return "protected: identity or content changed";
        }
        // A new hard link can appear while a long comparison is in progress.
        if (!GetFileInformationByHandle(handle, out info) || info.Links != 1)
        {
            return "protected: shared during verification";
        }
        byte delete = 1;
        if (!SetFileInformationByHandle(handle, 4, ref delete, 1))
        {
            return "protected: removal refused";
        }
        return "removed";
    }
}
