#nullable enable
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace F10Recorder;

internal sealed record BuildIdentity(
    string Revision,
    bool? Modified,
    string InputFingerprint,
    string Configuration,
    string Target,
    string Sdk,
    string BuildId)
{
    internal static BuildIdentity Current { get; } = Read();
    internal static string CurrentJson { get; } = System.Text.Json.JsonSerializer.Serialize(Current);

    private static BuildIdentity Read()
    {
        var entry = Assembly.GetEntryAssembly() ?? typeof(BuildIdentity).Assembly;
        var metadata = entry.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(item => item.Key.StartsWith("F10", StringComparison.Ordinal))
            .ToDictionary(item => item.Key, item => item.Value);
        string Field(string key) => metadata.GetValueOrDefault("F10" + key) ?? "unknown";

        // The worker is another invocation of Desktop. Use loaded modules even if files are later replaced.
        var modules = new[] { entry, typeof(BuildIdentity).Assembly, typeof(Settings).Assembly };
        string ids = string.Join("/", modules.Select(module => module.ManifestModule.ModuleVersionId));
        return new BuildIdentity(
            Field("Revision"),
            bool.TryParse(Field("Modified"), out bool modified) ? modified : null,
            Field("InputFingerprint"),
            entry.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "unknown",
            Field("Target"),
            Field("Sdk"),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ids))));
    }
}
