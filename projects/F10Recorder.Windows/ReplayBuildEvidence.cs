#nullable enable
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace F10Recorder;

// Retain the exact exporter in the receipt. Each witness binds that exporter
// to the compiler projection of one layer, never to a replacement measurement.
internal sealed record ReplayBuildEvidence(string Contract, string Windows, string Core)
{
    const string Version = "F10.ReplayStorage.v1";
    sealed record Components(string Windows, string Core);
    static readonly Lazy<Components?> s_local = new(Local);

    internal static ReplayBuildEvidence? Current => Bind(s_local.Value, ReplayReferenceModel.ExporterIdentity);

    internal static string ArchiveName(string hash)
    {
        if (!IsHash(hash))
        {
            throw new IOException("Invalid measured binary hash.");
        }
        return $"storage-image-{hash}.bin";
    }

    internal static ReplayBuildEvidence? Read(string windows, string core, string exporter, bool catalog = false)
    {
        string[] parts = exporter.Split('/');
        if (parts.Length != 4 || !IsHash(parts[1]) || !IsHash(parts[2]))
        {
            return null;
        }
        try
        {
            string? first = Identity(windows, parts[1], catalog);
            string? second = Identity(core, parts[2], catalog);
            return first == null || second == null ? null : Bind(new(first, second), exporter);
        }
        catch (BadImageFormatException error)
        {
            throw new IOException("The measured build has invalid metadata.", error);
        }
    }

    static ReplayBuildEvidence? Bind(Components? components, string exporter)
    {
        if (components == null)
        {
            return null;
        }
        string Witness(string layer, string identity) => ReplayReferenceModel.Hash(new
        {
            Version,
            exporter,
            layer,
            identity
        });
        return new(Version, Witness("Windows", components.Windows), Witness("Core", components.Core));
    }

    internal bool Matches(string exporter)
    {
        string[] parts = exporter.Split('/');
        return parts.Length == 4 && parts[0] == MediaDependency.ExecutableSha256
            && parts[3] == ReplaySaveExport.PolicyIdentity && IsHash(parts[1]) && IsHash(parts[2])
            && this == Bind(s_local.Value, exporter);
    }

    static Components? Local()
    {
        try
        {
            string? first = BuiltImage(typeof(CaptureSession).Assembly.Location, ReplayReferenceModel.AssemblyHash);
            string? second = BuiltImage(typeof(Settings).Assembly.Location, ReplayReferenceModel.CoreHash);
            return first == null || second == null ? null : new(first, second);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            // Missing or damaged optional build outputs leave only exact-build admission.
            return null;
        }
    }

    static bool IsHash(string? value) => value?.Length == 64 && value.All(char.IsAsciiHexDigitUpper);

    static string? BuiltImage(string path, string expected)
    {
        using var digest = File.OpenRead(Path.ChangeExtension(path, "storage.sha256"));
        using var text = new StreamReader(digest);
        return digest.Length is >= 64 and <= 70 && text.ReadToEnd().TrimEnd() == expected
            ? Identity(path, expected, false) : null;
    }

    // Never load a supplied assembly or resolve its dependencies. The original
    // receipt, not a separately supplied declaration, fixes the expected bytes.
    static string? Identity(string path, string expected, bool catalog)
    {
        using var file = File.OpenRead(path);
        if (catalog)
        {
            TrustedStorage.ValidateFile(path);
        }
        if (file.Length is <= 0 or > 16 * 1024 * 1024
            || Convert.ToHexString(SHA256.HashData(file)) != expected)
        {
            return null;
        }
        file.Position = 0;
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        if (metadata.ManifestResources.Count != 0)
        {
            return null;
        }
        string? identity = null;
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
                || metadata.GetString(type.Name) != "AssemblyMetadataAttribute")
            {
                continue;
            }
            var reader = metadata.GetBlobReader(attribute.Value);
            if (reader.ReadUInt16() != 1 || reader.ReadSerializedString() != Version)
            {
                continue;
            }
            if (identity != null)
            {
                return null;
            }
            identity = reader.ReadSerializedString();
            if (!IsHash(identity) || reader.ReadUInt16() != 0 || reader.RemainingBytes != 0)
            {
                return null;
            }
        }
        return identity;
    }
}
