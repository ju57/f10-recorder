#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    const string DualLiveRevision = "issue24-attended-hybrid-1m-v1";
    internal const string DualLiveFixture = "gdi-stereo-440-660-generated-five-physical-H02-v1";
    const string DualConsent = "--record-six-primary-playback-with-stereo-tones-and-microphone-only-H02";
    const int DualWarmupSeconds = 3;
    sealed record DualLivePlan(string InventoryFile, string InventoryHash, NamedEndpoint Endpoint,
        string InputHash, int WarmupSeconds, PlaybackPlan Schedule, GeneratedSignal[] Signals);
    sealed record DualCheck(string PlanHash, string Helper, string InputHash, string EndpointHash,
        string ControlledResult, string ControlledEvidence, bool Activated);

    internal static int DualLiveCommand(string[] args)
    {
        if (args is ["--playback-dual-live-plan"])
        {
            Console.WriteLine("Prepare and check are offline. Read saved endpoint IDs, host, display and storage metadata. " +
                "Five generated inputs, simulated H02, offscreen prompts and six simulated pairs. No device streams, capture, playback or activation. " +
                "25 MB per private check. Only --playback-dual-live-run with reviewed plan, check and " + DualConsent +
                " records six primary 1080p60 cases and all selected playback, plays 440/660 Hz tones. " +
                "Five generated microphone inputs. Only H02 (fourth) records the selected mic and needs external 997 Hz. " +
                "Click once per case. Esc or stop.request aborts. No retry or activation.");
            Console.WriteLine(JsonSerializer.Serialize(PlaybackBounds()));
            return 0;
        }
        if (args is ["--playback-dual-live-prepare", var source, var inventoryHash, var render, var input, var engine, var target])
        {
            string folder = Path.GetFullPath(target);
            FreshPlaybackFolder(folder);
            var plan = BindDualLive(Path.GetFullPath(source), inventoryHash, render, input, Path.GetFullPath(engine), folder);
            string file = Path.Combine(folder, "attended.json");
            Write(file, plan);
            Console.WriteLine("Prepared private attended plan. No capture. SHA256 " + HashFile(file));
            return 0;
        }
        if (args is ["--playback-dual-live-check", var path, var digest, var scratch])
        {
            return DualController(Path.GetFullPath(path), digest, Path.GetFullPath(scratch), null, null, null);
        }
        if (args is ["--playback-dual-live-run", var live, var sha, var proof, var reviewed, DualConsent])
        {
            return DualController(Path.GetFullPath(live), sha, null, Path.GetFullPath(proof), reviewed, args[^1]);
        }
        if (args is ["--playback-dual-live-fixture", var cell, var challenge, var binding])
        {
            return DualFixtureChild(Path.GetFullPath(cell), challenge, binding);
        }
        return 2;
    }

    static DualLivePlan BindDualLive(string source, string inventoryHash, string render, string input, string engine, string folder)
    {
        Require(input?.Length == 64 && input.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')
            && input != render && input != ControlledDualHash, "A distinct physical microphone ID hash is required.");
        var metadata = BindDual(source, inventoryHash, render, engine, folder);
        var p = metadata.Schedule with
        {
            Revision = DualLiveRevision,
            Fixture = DualLiveFixture,
            Root = Path.Combine(folder, "attended-acquisition")
        };
        CheckPlaybackPlan(p, p, ReplayStorage.ObserveCapacity(folder).AvailableBytes,
            ReplayStorage.ObserveCapacity(Environment.SystemDirectory).AvailableBytes);
        Require(!Path.Exists(Path.Combine(folder, "attended.spent")), "The attended plan is spent.");
        return new(source, inventoryHash, metadata.Endpoint, input, DualWarmupSeconds, p, OfflineSignals());
    }

    static DualLivePlan ReadDualLive(string file, string sha)
    {
        Require(file.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(file) == "attended.json", "Expected a private attended plan.");
        TrustedStorage.ValidateFile(file);
        return ReplayCalibrationCatalog.ReadEvidence<DualLivePlan>(AdmissionInput(file, sha, 131072));
    }

    static void CheckDualContract(DualLivePlan plan, PlaybackPlan p, NamedEndpoint endpoint, bool simulated, string? consent)
    {
        foreach (string label in s_order)
        {
            SignalFor(plan, label);
        }
        var expected = simulated ? plan.Schedule with
        {
            Root = p.Root,
            Host = ReplayCalibrationCatalogChecks.ControlledHost
        }
            : plan.Schedule;
        Require((simulated ? consent == null : consent == DualConsent)
            && p.Revision == DualLiveRevision && p.Fixture == DualLiveFixture && !p.CaptureAuthorized
            && p.Key is { Minutes: 1, TrackLayout: AudioTrackLayout.Separate, Audio: true }
            && p.Key.Endpoint == endpoint.Id && endpoint == plan.Endpoint && plan.WarmupSeconds == DualWarmupSeconds
            && p.Labels.SequenceEqual(s_order) && p.Limits.AcquisitionSeconds * GeneratedRate == ReplayCalibrationCatalog.HybridFrameLimit
            && ReplayReferenceModel.Hash(p) == ReplayReferenceModel.Hash(expected),
            "Attended calibration needs matching plan, endpoint and explicit microphone consent.");
    }

    static int DualController(string file, string sha, string? scratch, string? proof, string? reviewed, string? consent)
    {
        var wall = Stopwatch.StartNew();
        string folder = Path.GetDirectoryName(file) ?? throw new IOException("Missing plan folder.");
        using var owner = TrustedStorage.Acquire(folder);
        var plan = ReadDualLive(file, sha);
        var p = plan.Schedule;
        var current = BindDualLive(plan.InventoryFile, plan.InventoryHash, plan.Endpoint.IdHash,
            plan.InputHash, p.EngineRoot, folder);
        Require(ReplayReferenceModel.Hash(current) == ReplayReferenceModel.Hash(plan), "Attended plan or environment changed.");
        if (scratch != null)
        {
            CheckRehearsalPath(p with
            {
                Root = folder
            }, scratch);
            CheckRehearsalPath(p with
            {
                Root = Path.GetDirectoryName(plan.InventoryFile)
            }, scratch);
            FreshPlaybackFolder(scratch);
            return CheckDualController(plan, sha, scratch, wall);
        }

        CheckDualContract(plan, p, plan.Endpoint, false, consent);
        Require(proof != null && reviewed != null && consent != null, "Missing reviewed plan or consent.");
        VerifyDualCheck(plan, sha, proof, reviewed);
        CalibrationDesktop.RequireLocalDesktop();
        RequireNamedMix(plan.Endpoint.Id);
        SelectMic(LoopbackAudio.MicrophoneDevices(), plan.InputHash);
        using (var spent = new FileStream(Path.Combine(folder, "attended.spent"), FileMode.CreateNew, FileAccess.Write))
            JsonSerializer.Serialize(spent, new
            {
                sha,
                reviewed
            });
        return RunPlaybackBatch(p, plan, sha, null, wall, null, plan.Endpoint, consent);
    }

    static void VerifyDualCheck(DualLivePlan plan, string sha, string file, string reviewed)
    {
        Require(file.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(file) == "controller-check.json", "Expected private controller rehearsal.");
        string folder = Path.GetDirectoryName(file) ?? throw new IOException("Missing plan folder.");
        using var owner = TrustedStorage.Acquire(folder);
        TrustedStorage.ValidateFile(file);
        var proof = ReplayCalibrationCatalog.ReadEvidence<DualCheck>(AdmissionInput(file, reviewed, 16384));
        string controlled = Path.Combine(folder, "controlled");
        Require(proof == new DualCheck(sha, plan.Schedule.Helper, plan.InputHash, plan.Endpoint.IdHash,
            HashFile(Path.Combine(controlled, "result.json")), HashFile(Path.Combine(controlled, "controlled.json")), false),
            "The controller rehearsal changed.");
    }

    static int DualFixtureChild(string cell, string challenge, string sha)
    {
        string root = Path.GetDirectoryName(cell) ?? throw new IOException("Missing cell folder."), label = Path.GetFileName(cell);
        if (!Guid.TryParseExact(challenge, "N", out _) || Environment.GetEnvironmentVariable(T01Challenge) != challenge
            || !cell.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !s_order.Contains(label) || Path.GetFileName(root) != "attended-acquisition")
        {
            return 2;
        }
        using var owner = TrustedStorage.Acquire(root);
        string folder = Path.GetDirectoryName(root) ?? throw new IOException("Missing root folder.");
        var plan = ReadDualLive(Path.Combine(folder, "attended.json"), sha);
        using var file = File.OpenRead(Path.Combine(root, "admitted-plan.json"));
        Require(file.Length is > 0 and <= 131072, "Invalid admission.");
        using var document = JsonDocument.Parse(file);
        var admission = document.RootElement;
        Require(!admission.GetProperty("synthetic").GetBoolean() && plan.Schedule.Root == root
            && plan.Schedule.Helper == HashFile(typeof(ReplayCalibrationRun).Assembly.Location)
            && admission.GetProperty("planHash").GetString() == sha && File.Exists(Path.Combine(folder, "attended.spent"))
            && ReplayReferenceModel.Hash(admission.GetProperty("c").Deserialize<DualLivePlan>()) == ReplayReferenceModel.Hash(plan),
            "Unbound dual fixture.");
        CheckT01Stop(root);
        SignalFor(plan, label);
        return CalibrationPattern.Run(cell, label, manualHandoff: true, lifetimeSeconds: PlaybackBounds().FixtureSeconds,
            namedEndpoint: plan.Endpoint.Id, microphone: true);
    }
}
