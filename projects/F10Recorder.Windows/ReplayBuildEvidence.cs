#nullable enable
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace F10Recorder;

// Only the running recorder determines the positions of build metadata.
// Receipts supply values, never offsets, executable paths or replacement code.
internal sealed record ReplayBuildEvidence(string Contract, string Windows, string Core)
{
    const string Version = "replay-storage-pe-v1";
    static readonly Lazy<ReplayBuildEvidence?> s_local = new(() =>
        Read(typeof(CaptureSession).Assembly.Location, typeof(Settings).Assembly.Location));

    internal static ReplayBuildEvidence? Current => s_local.Value;
    sealed record Verified(ReplayBuildEvidence Evidence, string Exporter);
    static Verified? s_last;

    internal static ReplayBuildEvidence? Read(string windows, string core)
    {
        var first = Stamp(windows, null);
        var second = Stamp(core, null);
        return first == null || second == null ? null : new(Version, first, second);
    }

    internal bool Matches(string exporter)
    {
        if (Contract != Version || Windows?.Length != 184 || Core?.Length != 184)
        {
            return false;
        }
        var cached = Volatile.Read(ref s_last);
        if (cached?.Evidence == this && cached.Exporter == exporter)
        {
            return true;
        }
        var parts = exporter.Split('/');
        bool matches = parts.Length == 4 && parts[0] == MediaDependency.ExecutableSha256
            && parts[3] == ReplaySaveExport.PolicyIdentity
            && parts[1] == Stamp(typeof(CaptureSession).Assembly.Location, Windows, ReplayReferenceModel.AssemblyHash)
            && parts[2] == Stamp(typeof(Settings).Assembly.Location, Core, ReplayReferenceModel.CoreHash);
        if (matches)
        {
            Volatile.Write(ref s_last, new(this, exporter));
        }
        return matches;
    }

    // Reconstruct the measured file digest from the consumer bytes. Every
    // instruction, reference, resource outside ProductVersion, and dependency
    // in the two assemblies must match, even for an old receipt.
    static string? Stamp(string path, string? measured, string? expected = null)
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > 16 * 1024 * 1024)
        {
            return null;
        }
        byte[] image = new byte[(int)file.Length];
        file.ReadExactly(image);
        if (expected != null && Convert.ToHexString(SHA256.HashData(image)) != expected)
        {
            return null;
        }
        using var pe = new PEReader(new MemoryStream(image, writable: false));
        var headers = pe.PEHeaders;
        var metadata = pe.GetMetadataReader();
        var debug = pe.ReadDebugDirectory();
        var header = headers.PEHeader;
        if (header == null || !pe.HasMetadata
            || !headers.TryGetDirectoryOffset(header.DebugTableDirectory, out int table)
            || !headers.TryGetDirectoryOffset(header.ResourceTableDirectory, out int resources)
            || debug.Length != 3 || debug[0].Type != DebugDirectoryEntryType.CodeView
            || debug[1].Type != DebugDirectoryEntryType.PdbChecksum
            || debug[2].Type != DebugDirectoryEntryType.Reproducible
            || pe.ReadPdbChecksumDebugDirectoryData(debug[1]).AlgorithmName != "SHA256"
            || debug[1].DataSize != 39 || metadata.GetModuleDefinition().Mvid != MetadataTokens.GuidHandle(1))
        {
            return null;
        }

        int info = -1;
        string? revision = null;
        foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = metadata.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference)
            {
                continue;
            }
            var parent = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
            if (parent.Kind != HandleKind.TypeReference)
            {
                continue;
            }
            var type = metadata.GetTypeReference((TypeReferenceHandle)parent);
            if (metadata.GetString(type.Namespace) != "System.Reflection"
                || metadata.GetString(type.Name) != "AssemblyInformationalVersionAttribute")
            {
                continue;
            }
            var reader = metadata.GetBlobReader(attribute.Value);
            if (reader.ReadUInt16() != 1 || info != -1)
            {
                return null;
            }
            string? version = reader.ReadSerializedString();
            if (version == null || version.Length < 42 || version[^41] != '+')
            {
                return null;
            }
            revision = version[^40..];
            if (!revision.All(char.IsAsciiHexDigit))
            {
                return null;
            }
            int blob = headers.MetadataStartOffset + metadata.GetHeapMetadataOffset(HeapIndex.Blob)
                + MetadataTokens.GetHeapOffset(attribute.Value);
            if (image[blob] >= 128)
            {
                return null;
            }
            info = blob + 1 + reader.Offset - 40;
        }
        if (revision == null)
        {
            return null;
        }
        var section = image.AsSpan(resources, header.ResourceTableDirectory.Size);
        byte[] wide = Encoding.Unicode.GetBytes("+" + revision + "\0");
        int native = section.IndexOf(wide);
        if (native < 0 || native != section.LastIndexOf(wide))
        {
            return null;
        }

        // COFF timestamp, module ID, portable PDB timestamp, ID and checksum.
        var fields = new (int Offset, int Size)[] {
            (headers.CoffHeaderStartOffset + 4, 4),
            (headers.MetadataStartOffset + metadata.GetHeapMetadataOffset(HeapIndex.Guid), 16),
            (table + 4, 4), (debug[0].DataPointer + 4, 16), (debug[1].DataPointer + 7, 32)
        };
        if (measured == null)
        {
            return revision + string.Concat(fields.Select(f => Convert.ToHexString(image, f.Offset, f.Size)));
        }
        if (!measured.All(char.IsAsciiHexDigit))
        {
            return null;
        }
        Encoding.ASCII.GetBytes(measured[..40]).CopyTo(image, info);
        Encoding.Unicode.GetBytes(measured[..40]).CopyTo(image, resources + native + 2);
        int cursor = 40;
        foreach (var (offset, size) in fields)
        {
            Convert.FromHexString(measured.AsSpan(cursor, size * 2)).CopyTo(image, offset);
            cursor += size * 2;
        }
        return Convert.ToHexString(SHA256.HashData(image));
    }
}
