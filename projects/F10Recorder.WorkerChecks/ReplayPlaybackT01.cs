using System.Security.Cryptography;
using System.Text.Json;

namespace F10Recorder;

internal sealed partial record CalibrationPlan
{
    // Only the internal video-only controllers can select these limits. Historical
    // serialized plans cannot opt into the new path.
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool PlaybackDiagnostic { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal bool AutomaticVideo { get; init; }
}

internal static partial class ReplayCalibrationRun
{
    const string T01Challenge = "F10_T01_PATTERN";
    const string T01Intro = "One silent topmost pattern on the primary desktop. ";
    const string T01Effects = T01Intro + "Click the F10 replay test screen to start capture. " + T01Details;
    const string T01Details =
        "Keep foreground until it closes. Escape requests stop. One primary monitor recording (notifications may appear), " +
        "no sound or endpoint, one 60s packet save and its exact fallback from the same protected history, " +
        "two probes and two full decodes. Retain private evidence. No retries, training freeze, activation or qualification.";

    const string AutomaticEffects = "Automatic silent video. Allow five seconds without buttons or keyboard before each " +
        "fixture. Pointer motion is allowed. Recording starts after five seconds of verified focus. " +
        "Escape, focus loss, a keystroke or a button interrupts the test. The pattern keeps the display awake. ";

    const string AutomaticT01 = AutomaticEffects + T01Intro + T01Details;

    const string AutomaticPreview = "For silent video only, append --start-when-focused to BOTH prepare and run. " +
        "Keep the recording acknowledgement on run. " + AutomaticEffects +
        "Scrolling is allowed while the pattern stays in front. Pressing the wheel counts as a click.";

    sealed record T01Contract(string ScheduleHash, string Helper, string Root, string Effects, PlaybackLimits Limits)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool Automatic => Effects == AutomaticT01;
    }
    sealed record PlaybackContext(PlaybackPlan Schedule, PlaybackSequence Sequence, Settings Settings)
    {
        internal DualCase DualMicrophone { get; init; }
    }

    internal static int T01Preview()
    {
        Console.WriteLine("Capture disabled for --playback-t01-prepare <plan.json> <SHA256> and " +
            "--playback-t01-check <t01.json> <SHA256> <fresh-folder>. Host, display, binary and disk checks, " +
            "private sampler, offscreen waiting-page PNG and stop controls only. No children. Verify task recording scope before " +
            "--playback-t01-run <t01.json> <SHA256> --record-primary-video-once. " + T01Effects);
        Console.WriteLine(AutomaticPreview);
        Console.WriteLine("--playback-input-check observes five seconds of prelaunch readiness only. No UI or capture.");
        Console.WriteLine(JsonSerializer.Serialize(T01Limits(PlaybackBounds())));
        return 0;
    }

    static PlaybackLimits T01Limits(PlaybackLimits l) => l with {
        WholeSeconds = 900, OfflineSeconds = 200, Children = 12, ValidationChildren = 5, Probes = 2,
        TraceBytes = (900 * 10L + 2) * 8192, ProbeEvidenceBytes = 2_000_000, ExistingBytes = 0, BuildBytes = 0,
        StopBytes = 5_000_000_000, BudgetBytes = 6_000_000_000, RequiredFree = l.OutputReserve + 6_000_000_000
    };

    static T01Contract ContractFor(PlaybackPlan p, string digest, bool automatic = false) =>
        new(digest, p.Helper, Path.Combine(Path.GetDirectoryName(p.Root), "diagnostic-t01"), automatic ? AutomaticT01 : T01Effects, T01Limits(p.Limits));

    internal static int T01Prepare(string file, string sha, bool automatic = false)
    {
        Require(Path.GetFileName(file) == "plan.json", "Expected the reviewed plan.json.");
        var contract = ContractFor(ReadPlaybackPlan(file, sha), sha, automatic);
        string path = Path.Combine(Path.GetDirectoryName(file), "t01.json");
        Write(path, contract);
        Console.WriteLine("Prepared one diagnostic, disarmed. SHA256 " + HashFile(path));
        return 0;
    }

    static PlaybackPlan ReadT01(string file, string sha, out T01Contract contract)
    {
        using var stream = File.OpenRead(file);
        Require(Path.GetFileName(file) == "t01.json" && stream.Length is > 0 and <= 16384, "Unexpected diagnostic contract.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        Require(Convert.ToHexString(SHA256.HashData(bytes)) == sha, "T01 contract bytes changed.");
        var c = contract = ReplayCalibrationCatalog.ReadEvidence<T01Contract>(bytes);
        var plan = ReadPlaybackPlan(Path.Combine(Path.GetDirectoryName(file), "plan.json"), c.ScheduleHash);
        Require(c == ContractFor(plan, c.ScheduleHash, c.Automatic) && !Directory.Exists(c.Root) && !File.Exists(c.Root),
            "T01 contract mismatch or previously attempted diagnostic.");
        return plan with { Root = c.Root, Labels = ["T01"], Limits = c.Limits };
    }

    static CalibrationPlan T01Controller(PlaybackPlan p)
    {
        var l = p.Limits;
        string previous = MediaDependency.RootDirectory;
        string engine;
        try
        {
            MediaDependency.RootDirectory = p.EngineRoot;
            engine = MediaDependency.ResolveExecutable();
        }
        finally { MediaDependency.RootDirectory = previous; }
        return new(p.Root, p.EngineRoot, "issue22-video-only-t01", new() { [engine] = p.EngineHash.ToUpperInvariant() }, ["T01"], [], 0, 0,
            MaximumChildren: l.Children, BudgetBytes: l.BudgetBytes, StopBytes: l.StopBytes, FloorBytes: l.OutputReserve,
            DeadlineSeconds: l.WholeSeconds, RetainedOfflineSeconds: 0, ReuseCurrentMetadataHandles: true,
            DirectoryLimit: l.Directories, OutputComponentBytes: l.PairedOutputBytes, RetainedBudgetBytes: 0,
            FileLimit: l.Files, OfflineDeadlineSeconds: l.OfflineSeconds, OutsideBuildAllowanceBytes: 0,
            ReplayExporterRecipe: ReplaySaveExport.PolicyIdentity, ValidationChildren: l.ValidationChildren,
            SourceComponentBytes: l.SourceBytes, CompositeQualification: true, CompositeManualForegroundHandoff: true,
            CompositeExplicitForegroundRelease: true, CopyFallbackReserveBytes: l.SnapshotBytes)
            { ReplayMinutes = 1, PlaybackDiagnostic = true };
    }

    static void BindT01Creator(CalibrationPlan plan, T01Contract contract, string sha, bool rehearsal)
    {
        var engine = plan.Files.Single();
        Require(engine.Value == HashFile(engine.Key) && (rehearsal || contract.Root == plan.Root),
            "T01 creator engine or output changed.");
        Write(Path.Combine(plan.Root, "admitted-plan.json"), new {
            planHash = sha, contract, rehearsal, diagnosticOnly = true, stagedPreparation = false,
            authorization = "Verify task recording scope under tests/experiment-contract.md#recording-permission."
        });
        Require(CreatorPlanHash(plan) == sha, "T01 creator evidence lost its contract binding.");
    }

    static void CheckT01Stop(string root)
    {
        Require(!File.Exists(Path.Combine(root, "stop.request")), "T01 stop requested.");
        Require(new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace >= SystemFloor,
            "T01 system drive reserve at risk.");
    }

    static void CheckT01Settings(Settings settings, string root, ReplayPlaybackKey? requested = null) =>
        Require(ReplayPlaybackKey.From(settings) == (requested ?? s_videoCell) && settings.PlaybackEndpointId == (requested ?? s_videoCell).Endpoint
            && settings.OutputDirectory == root && ReplayReferenceModel.ReferenceVideoSettings(settings),
            "Expected the scheduled one-minute profile at the private destination.");

    static void CheckT01Arguments(PlaybackPlan plan, string[] normalized) =>
        Require(normalized.Select(s => s.Replace("<clock>", "<common-clock-filter>")).SequenceEqual(plan.Context.Arguments),
            "Capture arguments differ from the T01 reference.");

    static void CheckCaptureClosure(PlaybackPlan plan, bool exited, bool absent, int? exit, bool singleLine, string diagnostics)
    {
        Require(exited && exit == 0, "Capture did not exit normally; source is not eligible.");
        // This pinned filter confirms the required surface at warning level.
        // CheckT01Arguments already bound the actual command to this schedule.
        // Keep the original line in capture-exit.json for both export paths.
        if (plan?.Key == s_videoCell && plan.Revision == "issue22-video-only-offline-v1"
            && plan.EngineHash == "c8b8529bb1bd69ec70fcf8e4b96e90e63c941ad1cb8d64d31fd9c861bfe18b0d"
            && plan.EngineHash == MediaDependency.ExecutableSha256)
        {
            string graph = CaptureSession.DelayedDesktopGraph(plan.DisplayOutput.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "<qpc-epoch>", "<utc-us>", true);
            Require(absent && plan.Context.Arguments.Contains(graph + "[video]"),
                "Unconfirmed producer closure or incorrect delayed display recipe.");
            CheckDelayedConfirmation(singleLine, diagnostics);
            return;
        }
        Require(string.IsNullOrWhiteSpace(diagnostics), "Unexpected capture diagnostics; source is not eligible.");
    }

    static void CheckDelayedConfirmation(bool singleLine, string diagnostics) =>
        Require(singleLine && diagnostics != null && System.Text.RegularExpressions.Regex.IsMatch(diagnostics,
            @"\A\n\[Parsed_ddagrab_0 @ [0-9a-fA-F]{16}\] F10 desktop timing: delayed\z"),
            "Expected exactly one delayed desktop timing confirmation from the video-only capture.");

    static PlaybackContext BeginT01(PlaybackPlan p, Sampler sampler, int children)
    {
        var capacity = ReplayStorage.ObserveCapacity(p.Root);
        var system = ReplayStorage.ObserveCapacity(Environment.SystemDirectory);
        Require(capacity.Volume == p.Volume && capacity.AllocationUnit == p.AllocationUnit &&
            capacity.AvailableBytes >= p.Limits.RequiredFree && system.Volume == p.SystemVolume, "T01 volume or capacity changed.");
        var sequence = new PlaybackSequence(p, ReplayCalibrationCatalog.CaptureHostFacts());
        var settings = sequence.Begin("T01", sampler.Used, capacity.AvailableBytes, system.AvailableBytes, children,
            sampler.MaximumFiles, sampler.MaximumDirectories, sampler.ElapsedSeconds, sampler.OfflineSeconds);
        CheckT01Settings(settings, Path.Combine(p.Root, "T01"));
        return new(p, sequence, settings);
    }

    internal static int T01Fixture(string root, string challenge, bool automatic = false)
    {
        if (Environment.GetEnvironmentVariable(T01Challenge) != challenge || !Guid.TryParseExact(challenge, "N", out _)
            || !root.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(root) != "T01" || Path.GetFileName(Path.GetDirectoryName(root)) != "diagnostic-t01")
        {
            return 2;
        }
        return CalibrationPattern.Run(root, "T01", manualHandoff: true,
            lifetimeSeconds: PlaybackBounds().FixtureSeconds, videoOnly: true, automatic: automatic);
    }

    static void CheckT01Handoff(string root, bool audio = false, bool microphone = false, string hybridCase = null)
    {
        var handoff = new CalibrationPattern.VideoHandoff(audio, microphone, hybridCase);
        using var bitmap = new System.Drawing.Bitmap(1920, 1080);
        using var graphics = System.Drawing.Graphics.FromImage(bitmap);
        var bounds = new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);
        Require(handoff.DrawPrompt(graphics, bounds), "Missing initial instructions.");
        bitmap.Save(Path.Combine(root, "waiting.png"), System.Drawing.Imaging.ImageFormat.Png);
        var release = CalibrationForegroundRelease.Create("T01", 123, 456);
        Write(Path.Combine(root, "foreground-handoff-ready.json"), new { release });
        void Unexpected() => throw new IOException("T01 prompt dismissed without a focused click.");
        handoff.TryRelease(root, "T01", 123, 456, () => true, Unexpected, Unexpected);
        handoff.Clicked = true;
        handoff.TryRelease(root, "T01", 123, 457, () => true, Unexpected);
        bool focus = true;
        handoff.TryRelease(root, "T01", 123, 456, () => focus, () => focus = false, Unexpected);
        Require(handoff.Waiting && !handoff.Clicked && !release.IsReleased(root), "Focus loss left a pending T01 release.");
        handoff.Clicked = true;
        bool cleared = false, started = false;
        handoff.TryRelease(root, "T01", 123, 456, () => true, () => {
            cleared = !handoff.DrawPrompt(graphics, bounds) && !release.IsReleased(root);
        }, audio ? () => started = cleared && !release.IsReleased(root) : null);
        Require(started == audio && cleared && release.IsReleased(root) && !handoff.Waiting, "Release must follow the clean pattern repaint.");
    }

    internal static int T01Check(string file, string sha, string scratch)
    {
        var schedule = ReadT01(file, sha, out var contract);
        CheckRehearsalPath(schedule, scratch);
        CheckRehearsalPath(schedule with { Root = Path.Combine(Path.GetDirectoryName(file), "acquisition") }, scratch);
        var p = schedule with { Root = scratch };
        var controller = T01Controller(p);
        var cases = new List<string>();
        void Reject(string name, Action operation)
        {
            try { operation(); }
            catch (IOException) { cases.Add(name); return; }
            throw new IOException("Unexpected T01 admission: " + name);
        }
        Reject("changed contract digest", () => ReadT01(file, "wrong", out _));
        Require(controller.Order.SequenceEqual(["T01"]) && AcquisitionSeconds(controller) == p.Limits.AcquisitionSeconds
            && FixtureSeconds(controller) == p.Limits.FixtureSeconds && QualificationTraceBytes(controller) == p.Limits.TraceBytes
            && QualificationScratchBytes(controller) == p.Limits.ScratchBytes && ExportControllerLimit(controller) == p.Limits.ExportSeconds
            && !JsonSerializer.Deserialize<CalibrationPlan>(JsonSerializer.Serialize(controller)).PlaybackDiagnostic,
            "T01 limits or serialization boundary changed.");
        using var root = PilotStorageObservation.Create(p.Root);
        BindT01Creator(controller, contract, sha, rehearsal: true);
        CheckT01Handoff(p.Root);
        if (contract.Automatic)
        {
            using var bitmap = new System.Drawing.Bitmap(1920, 1080);
            using var graphics = System.Drawing.Graphics.FromImage(bitmap);
            var prompt = new CalibrationPattern.VideoHandoff(automatic: true);
            Require(prompt.DrawPrompt(graphics, new(0, 0, 1920, 1080)), "Missing automatic notice.");
            bitmap.Save(Path.Combine(p.Root, "automatic-waiting.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        cases.Add("prompt clears before release");
        using var sampler = new Sampler(controller, active: false);
        var context = BeginT01(p, sampler, 1);
        Reject("second case", () => BeginT01(p, sampler, 1));
        string cell = context.Settings.OutputDirectory;
        string[] command = p.Context.Arguments.Select(s => s.Replace("<common-clock-filter>", "setpts='PTS'")
            .Replace("<session>", Path.Combine(cell, "buffer", "controlled"))).ToArray();
        CheckT01Arguments(p, ReplayCalibrationStartup.NormalizeCaptureArguments(command, cell));
        Reject("extra capture input", () => CheckT01Arguments(p, [.. p.Context.Arguments, "-i", "other"]));
        context.Settings.SystemAudio = true;
        Reject("audio enabled", () => CheckT01Settings(context.Settings, cell));
        sampler.BeginActive();
        sampler.Check(p.Limits.SourceBytes + p.Limits.PairedOutputBytes + p.Limits.ScratchBytes);
        sampler.EndActive();
        sampler.BeginOffline("inspection", 32_000_000, p.Limits.InspectionSeconds);
        sampler.EndOffline();
        sampler.StopAndCheck();
        sampler.Dispose();
        File.WriteAllText(Path.Combine(p.Root, "stop.request"), "controlled");
        Reject("operator stop", () => CheckT01Stop(p.Root));
        Write(Path.Combine(p.Root, "checks.json"), new { sha, cases, capture = false, sampler.PeakUsed, sampler.MaximumCapacityGap });
        Console.WriteLine("T01 sampler and one-pair schedule checked, no windows, tool children or capture. Controls: " + string.Join(", ", cases));
        return 0;
    }

    static void CollectPlaybackPair(CalibrationPlan controller, string label, PlaybackContext context, Sampler sampler,
        List<object> processes, Dictionary<string, ReplayPublicationLease> held)
    {
        var p = context.Schedule;
        string cell = context.Settings.OutputDirectory;
        sampler.BeginActive();
        var primary = Collect(controller, label, sampler, context.Sequence.HeldOut, processes, qualificationOutputs: held, diagnostic: context);
        sampler.EndActive();
        var growth = sampler.CaptureMetrics(label);
        Write(Path.Combine(cell, "capture-growth.json"), new { growth.PollGrowth, growth.StopGrowth, growth.Volume,
            sampler.MaximumActiveGap, sampler.MaximumCapacityGap, ObservationMilliseconds = ReplayCapacityPolicy.CoverageMilliseconds });
        context.Sequence.InspectPair((legacy, beforeChild) => {
            var sample = legacy ? primary.LegacyOutput : primary;
            string folder = legacy ? Path.Combine(cell, "legacy") : cell;
            sampler.BeginOffline(legacy ? "legacy-inspection" : "inspection", 32_000_000, p.Limits.InspectionSeconds);
            Require(sample?.NormalValidation is { PublicationIdentityBound: true }, "Missing original publication identity.");
            if (!held.Remove(sample.File, out var owner))
            {
                throw new IOException("Missing original publication lease.");
            }
            var inspection = CollectPlaybackOutput(folder, sample.File, label, sample.ExportSeconds, p.Key.Audio,
                sample.NormalValidation.CheckedOutput, owner, p.Limits.DecodeSeconds, () => { sampler.Check(); beforeChild(); }, p.Key.TrackLayout);
            sampler.EndOffline();
            return PlaybackOutput.Bind(QualificationSource(sample, inspection, folder, sampler), inspection.Playback.Probe,
                inspection.Playback.Separate);
        }, s_nativeChildren, context.DualMicrophone);
        Require(held.Count == 0, "Both original playback owners must have transferred to inspection.");
    }

    static void WaitForSilentFocus(nint window, int pid, Action check)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            check();
            Native.GetWindowThreadProcessId(window, out uint owner);
            RequireSilentFocus(owner == pid, Native.IsWindowVisible(window), GetForegroundWindow() == window);
            if (clock.Elapsed.TotalSeconds >= 5)
            {
                return;
            }
            Thread.Sleep(50);
        }
    }

    static void RequireSilentFocus(bool owned, bool visible, bool focused)
    {
        Require(owned, "Automatic fixture owner changed.");
        Require(visible, "Automatic fixture hidden.");
        Require(focused, "Automatic fixture did not retain natural foreground.");
    }

    static void RequireVideoMode(bool requested, bool prepared) =>
        Require(requested == prepared, "The --start-when-focused choice differs from the reviewed plan.");

    internal static int T01Run(string file, string sha, bool automatic = false)
    {
        var p = ReadT01(file, sha, out var contract);
        RequireVideoMode(automatic, contract.Automatic);
        var controller = T01Controller(p) with { AutomaticVideo = automatic };
        CalibrationDesktop.RequireLocalDesktop();
        using var root = PilotStorageObservation.Create(p.Root);
        var previous = (MediaDependency.RootDirectory, Log.DirectoryPath, nativeChildRoot: s_nativeChildRoot, nativeChildren: s_nativeChildren, nativeChildLimit: s_nativeChildLimit);
        var held = new Dictionary<string, ReplayPublicationLease>(StringComparer.OrdinalIgnoreCase);
        var processes = new List<object>();
        try
        {
            MediaDependency.RootDirectory = p.EngineRoot;
            Log.DirectoryPath = p.Root;
            using var engine = MediaDependency.OpenVerifiedExecutable(MediaDependency.ResolveExecutable());
            using var probe = MediaDependency.OpenVerifiedExecutable(Path.Combine(Path.GetDirectoryName(MediaDependency.ExecutablePath), "ffprobe.exe"));
            BindT01Creator(controller, contract, sha, rehearsal: false);
            (s_nativeChildRoot, s_nativeChildren, s_nativeChildLimit) = (p.Root, 0, p.Limits.Children);
            AdmitNativeChild("collector");
            Write(Path.Combine(p.Root, "attempt.json"), new { sha, p.Helper, p.Key, p.Limits, started = DateTime.UtcNow });
            using var sampler = new Sampler(controller, active: false);
            var context = BeginT01(p, sampler, s_nativeChildren);
            CollectPlaybackPair(controller, "T01", context, sampler, processes, held);
            Require(held.Count == 0 && context.Sequence.Current == null && context.Sequence.HeldOut == null,
                "T01 must end with both publication owners consumed and no training freeze.");
            sampler.SealClosedCase("T01");
            sampler.StopAndCheck();
            sampler.Dispose();
            Write(Path.Combine(p.Root, "result.json"), new { result = "diagnostic-only", sha, processes, nativeChildren = s_nativeChildren,
                sampler.PeakUsed, sampler.MaximumActiveGap, sampler.MaximumCapacityGap, sampler.ElapsedSeconds, sampler.OfflineSeconds });
            Console.WriteLine("One T01 pair independently inspected. Diagnostic only.");
            return 0;
        }
        catch (Exception error)
        {
            WriteFailure(p.Root, error, new { result = "failed-no-retry", sha, error = error.ToString(), processes, nativeChildren = s_nativeChildren });
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            (MediaDependency.RootDirectory, Log.DirectoryPath, s_nativeChildRoot, s_nativeChildren, s_nativeChildLimit) = previous;
            foreach (var lease in held.Values)
            {
                lease.Dispose();
            }
        }
    }
}
