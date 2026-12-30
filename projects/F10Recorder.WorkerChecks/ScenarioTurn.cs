#nullable enable
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace F10Recorder;

// The coordinator verifies assignment, authorisation, holds and notice outside
// the recorder. Its single-use checkpoint only binds those checks to this run.
internal sealed record ScenarioTurn(Guid Turn, Guid Owner, string Host, string Output, Guid Build, string Revision,
    DateTimeOffset ExpiresUtc, bool Reviewed, bool NoticeGiven, bool HoldsChecked, string Scenario,
    string Executables, bool Authorized, bool ResourcesChecked)
{
    internal static string CurrentRevision => typeof(ScenarioTurn).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+').Last() ?? "";

    internal static string Fingerprint(string scenario)
    {
        string folder = AppContext.BaseDirectory;
        var files = Directory.EnumerateFiles(folder)
            .Where(file => Path.GetExtension(file) is ".exe" or ".dll" or ".json")
            .Append(BackgroundCounter.Host);
        string engine = Path.Combine(folder, "engine", "ffmpeg-queue.exe");
        if (File.Exists(engine))
        {
            files = files.Append(engine);
        }
        if (scenario is "desktop-save" or "desktop-warning")
        {
            files = files.Concat(Directory.EnumerateFiles(Path.Combine(folder, "desktop"), "*", SearchOption.AllDirectories));
        }
        return ReplayReferenceModel.Hash(string.Join("\n", files.Order(StringComparer.Ordinal)
            .Select(file => file + ":" + ReplayWorkerLatencyPilot.Hash(file))));
    }

    sealed record Checkpoint(Launch? Active);
    sealed record Review(string Outcome, Guid Reviewer);
    sealed record Launch(string Phase, Guid Turn, string Receipt, string ReceiptHash,
        Guid Owner, Guid Coordinator, string Output, string Scenario, Review? Review);

    // Resolve the same authority as artifact_reservations.py, independently of the receipt path.
    internal static string SharedScope()
    {
        var start = new ProcessStartInfo("git")
        {
            ArgumentList = { "rev-parse", "--path-format=absolute", "--git-common-dir" },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        using var git = Process.Start(start) ?? throw new IOException("Cannot locate shared checkpoint.");
        var response = git.StandardOutput.ReadToEndAsync();
        if (!git.WaitForExit(3000))
        {
            git.Kill(true);
            throw new IOException("Timed out locating shared checkpoint.");
        }
        string common = response.GetAwaiter().GetResult().TrimEnd();
        if (git.ExitCode != 0 || !Path.IsPathFullyQualified(common) || Path.GetFileName(common) != ".git"
            || Path.GetDirectoryName(common) is not string primary)
        {
            throw new IOException("Unknown coordination scope.");
        }
        return Path.GetFullPath(Path.Combine(primary, "artifacts"));
    }

    internal static ScenarioTurn Consume(string path, string root, Guid owner, string scenario, string scope)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetExtension(path) != ".json"
            || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "D", out var turn) || turn == Guid.Empty)
        {
            throw new IOException("Expected an absolute coordinator receipt named <turn-guid>.json.");
        }
        string directory = Path.GetDirectoryName(path) ?? throw new IOException("Missing turn directory.");
        if (directory != scope)
        {
            throw new IOException("Receipt outside shared coordination.");
        }
        using var parents = TrustedStorage.PinDirectories(directory);
        using var receipt = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = TrialCopies.SingleLinkIdentity(receipt);
        if (receipt.Length > 8192 || JsonSerializer.Deserialize<ScenarioTurn>(receipt) is not { } approval
            || approval.Turn != turn || approval.Owner != owner || owner == Guid.Empty
            || approval.Host != Environment.MachineName || approval.Output != root || approval.Scenario != scenario
            || approval.Build != typeof(ScenarioTurn).Module.ModuleVersionId || approval.Revision != CurrentRevision
            || CurrentRevision.Length != 40 || !CurrentRevision.All(Uri.IsHexDigit)
            || !approval.Reviewed || !approval.NoticeGiven || !approval.HoldsChecked
            || !approval.Authorized || !approval.ResourcesChecked
            || approval.ExpiresUtc <= DateTimeOffset.UtcNow || approval.ExpiresUtc > DateTimeOffset.UtcNow.AddHours(1))
        {
            throw new IOException("Unverified or expired coordinator receipt. Reconfirm this exact plan.");
        }
        // Hold the checkpoint against replacement until the single-use claim is durable.
        string checkpoint = Path.Combine(directory, $"bounded-{Environment.MachineName}.json");
        // Exclude recovery from the absence-of-claim check through checkpoint publication.
        using var gate = File.OpenRead(checkpoint + ".lock");
        _ = TrialCopies.SingleLinkIdentity(gate);
        using var state = File.OpenRead(checkpoint);
        _ = TrialCopies.SingleLinkIdentity(state);
        receipt.Position = 0;
        if (JsonSerializer.Deserialize<Checkpoint>(state)?.Active is not { Phase: "Launching" } launch
            || launch.Review is not { Outcome: "Approved" } review || review.Reviewer == Guid.Empty
            || review.Reviewer == owner || review.Reviewer == launch.Coordinator || launch.Coordinator == Guid.Empty
            || launch.Owner != owner || launch.Output != root || launch.Scenario != scenario
            || launch.Turn != turn || launch.Receipt != path
            || launch.ReceiptHash != Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(receipt))
            || approval.Executables != Fingerprint(scenario))
        {
            throw new IOException("Missing current executor confirmation or changed reviewed files.");
        }
        // A crash can leave Launching visible after recovery committed its preflight result.
        try
        {
            _ = File.GetAttributes(root + ".result.json");
            throw new IOException("Attempt already has a result.");
        }
        catch (FileNotFoundException)
        {
            // Only confirmed absence permits a new claim.
        }
        using var claim = File.Open(path + ".used", FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(claim, approval);
        claim.Flush(true);
        return approval;
    }
}
