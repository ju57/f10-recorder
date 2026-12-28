#nullable enable
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace F10Recorder;

internal sealed record ReplayExporterIdentity(string Value, string Windows, string Core, string Policy)
{
    internal static ReplayExporterIdentity? ForCurrentEngine(string? value)
    {
        return value?.Split('/') is [var engine, var windows, var core, var policy]
            && engine == MediaDependency.ExecutableSha256 && IsHash(windows) && IsHash(core)
            ? new(value, windows, core, policy) : null;
    }

    internal static bool IsHash(string? value) => value?.Length == 64 && value.All(char.IsAsciiHexDigitUpper);
    internal string WindowsArchive => $"storage-image-{Windows}.bin";
    internal string CoreArchive => $"storage-image-{Core}.bin";
}

// Retain the exact exporter in the receipt. Each witness binds that exporter
// to the compiler projection of one layer, never to a replacement measurement.
internal sealed record ReplayBuildEvidence(string Contract, string Windows, string Core)
{
    const string Version = "F10.ReplayStorage.v1";
    sealed record Components(string Windows, string Core);
    static readonly Lazy<(Components? Images, bool MissingFiles)> s_local = new(Local);

    internal static ReplayBuildEvidence? Current => Bind(s_local.Value.Images, ReplayReferenceModel.ExporterIdentity);
    internal static bool MissingLocalFiles => s_local.Value.MissingFiles;
    // Null belongs to historical receipts. Never turn a failed build-time
    // binding on a new measurement into an invitation to migrate it later.
    internal static readonly ReplayBuildEvidence ExactOnly = new("exact-only", "", "");

    internal static ReplayBuildEvidence? Read(string windows, string core, ReplayExporterIdentity exporter,
        bool catalog = false)
    {
        try
        {
            return Bind(ReadImages(windows, core, exporter, catalog), exporter.Value);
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

    internal bool Matches(ReplayExporterIdentity? exporter) =>
        exporter?.Policy == ReplaySaveExport.PolicyIdentity && this == Bind(s_local.Value.Images, exporter.Value);

    static Components? ReadImages(string windows, string core, ReplayExporterIdentity exporter, bool catalog)
    {
        string? windowsIdentity = BuiltImage(windows, exporter.Windows, catalog);
        string? coreIdentity = BuiltImage(core, exporter.Core, catalog);
        return windowsIdentity == null || coreIdentity == null ? null : new(windowsIdentity, coreIdentity);
    }

    static (Components? Images, bool MissingFiles) Local()
    {
        try
        {
            var exporter = ReplayExporterIdentity.ForCurrentEngine(ReplayReferenceModel.ExporterIdentity);
            return (exporter == null ? null : ReadImages(typeof(CaptureSession).Assembly.Location,
                typeof(Settings).Assembly.Location, exporter, catalog: false), false);
        }
        catch (FileNotFoundException)
        {
            return (null, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            // Missing or damaged optional build outputs leave only exact-build admission.
            return (null, false);
        }
    }

    static string? BuiltImage(string path, string expected, bool catalog = false)
    {
        string manifest = Path.ChangeExtension(path, "storage.sha256");
        using var digest = File.OpenRead(manifest);
        if (catalog)
        {
            TrustedStorage.ValidateFile(manifest);
        }
        using var text = new StreamReader(digest);
        return digest.Length is >= 64 and <= 70 && text.ReadToEnd().TrimEnd() == expected
            ? Identity(path, expected, catalog) : null;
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
            if (!ReplayExporterIdentity.IsHash(identity) || reader.ReadUInt16() != 0 || reader.RemainingBytes != 0)
            {
                return null;
            }
        }
        return identity;
    }
}
