#nullable enable
using System.Reflection;
using System.Text.Json;

namespace F10Recorder;

// The coordinator verifies assignment, authorisation, holds and notice outside
// the recorder. Its single-use checkpoint only binds those checks to this run.
internal sealed record ScenarioTurn(Guid Turn, Guid Owner, string Host, string Output, Guid Build, string Revision,
    DateTimeOffset ExpiresUtc, bool Reviewed, bool NoticeGiven, bool HoldsChecked, string Scenario)
{
    internal static string CurrentRevision => typeof(ScenarioTurn).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+').Last() ?? "";

    internal static ScenarioTurn Consume(string path, string root, Guid owner, string scenario)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetExtension(path) != ".json"
            || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "D", out var turn) || turn == Guid.Empty)
        {
            throw new IOException("Expected an absolute coordinator receipt named <turn-guid>.json.");
        }
        using var parents = TrustedStorage.PinDirectories(Path.GetDirectoryName(path));
        using var receipt = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = TrialCopies.SingleLinkIdentity(receipt);
        if (receipt.Length > 8192 || JsonSerializer.Deserialize<ScenarioTurn>(receipt) is not { } approval
            || approval.Turn != turn || approval.Owner != owner || owner == Guid.Empty
            || approval.Host != Environment.MachineName || approval.Output != root || approval.Scenario != scenario
            || approval.Build != typeof(ScenarioTurn).Module.ModuleVersionId || approval.Revision != CurrentRevision
            || CurrentRevision.Length != 40 || !CurrentRevision.All(Uri.IsHexDigit)
            || !approval.Reviewed || !approval.NoticeGiven || !approval.HoldsChecked
            || approval.ExpiresUtc <= DateTimeOffset.UtcNow || approval.ExpiresUtc > DateTimeOffset.UtcNow.AddHours(1))
        {
            throw new IOException("Unverified or expired coordinator receipt. Reconfirm this exact plan.");
        }
        using var claim = File.Open(path + ".used", FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(claim, approval);
        claim.Flush(true);
        return approval;
    }
}
