using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    const int IndexSeconds = 60, FinalizationSeconds = 60;

    // A whole-second H01 press can land on the start of a complete segment,
    // leaving no head pictures for the mandatory staged boundary encoder.
    static double PlaybackTriggerOffset(string label, bool playback) => label switch {
        "H01" when playback => .5,
        "T01" or "H01" => 1,
        "T02" or "H03" => .25,
        _ => .75
    };

    const string ContinuationIntro = "T02, T03, then guarded H02, H01, H03. Five silent primary-monitor recordings " +
        "with a separate topmost pattern ";
    const string ContinuationEffects = ContinuationIntro + "and focused click " + ContinuationDetails;
    const string ContinuationDetails = "for each. Notifications may appear. Keep the pattern in " +
        "foreground until it closes. Escape or continuation/stop.request requests stop. Each case saves one minute " +
        "twice from the same history, then probes and fully decodes both files. Retain all evidence privately. " +
        "No retries, account changes, activation or qualification.";

    const string AutomaticContinuation = AutomaticEffects + ContinuationIntro + ContinuationDetails;

    sealed record ContinuationPlan(string Revision, string Parent, string Manifest, string ManifestHash,
        PlaybackHistory History, PlaybackPlan Schedule, string Effects)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool Automatic => Effects == AutomaticContinuation;
    }

    internal static int ContinuationCommand(string[] args) => args switch {
        ["--playback-continuation-prepare", var parent, var manifest, var sha, var folder, "--start-when-focused"] =>
            PrepareContinuation(Path.GetFullPath(parent), Path.GetFullPath(manifest), sha, Path.GetFullPath(folder), true),
        ["--playback-continuation-run", var file, var sha, "--record-five-primary-video-cases", "--start-when-focused"] =>
            Continuation(Path.GetFullPath(file), sha, null, true),
        ["--playback-continuation-plan"] => ContinuationPreview(),
        ["--playback-continuation-prepare", var parent, var manifest, var sha, var folder] =>
            PrepareContinuation(Path.GetFullPath(parent), Path.GetFullPath(manifest), sha, Path.GetFullPath(folder)),
        ["--playback-continuation-check", var file, var sha, var scratch] =>
            Continuation(Path.GetFullPath(file), sha, Path.GetFullPath(scratch)),
        ["--playback-continuation-run", var file, var sha, "--record-five-primary-video-cases"] =>
            Continuation(Path.GetFullPath(file), sha, null),
        ["--playback-continuation-fixture", var root, var challenge, "--start-when-focused"] =>
            ContinuationFixture(Path.GetFullPath(root), challenge, true),
        ["--playback-continuation-fixture", var root, var challenge] =>
            ContinuationFixture(Path.GetFullPath(root), challenge),
        _ => 2
    };

    static int ContinuationPreview()
    {
        Console.WriteLine("Offline --playback-continuation-prepare <t01.json> <manifest> <reviewed SHA256> <fresh-folder> " +
            "and --playback-continuation-check <continuation.json> <SHA256> <fresh-scratch> verify retained files, " +
            "host, display, binaries, budget and private storage. Synthetic rehearsal only. No children or windows. " +
            "Verify task recording scope before --playback-continuation-run <continuation.json> <SHA256> --record-five-primary-video-cases. " +
            ContinuationEffects);
        Console.WriteLine(AutomaticPreview);
        Console.WriteLine(JsonSerializer.Serialize(PlaybackBounds()));
        return 0;
    }

    static int ContinuationFixture(string root, string challenge, bool automatic = false)
    {
        string label = Path.GetFileName(root);
        if (!Guid.TryParseExact(challenge, "N", out _) || Environment.GetEnvironmentVariable(T01Challenge) != challenge
            || !root.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !s_order.Skip(1).Contains(label) || Path.GetFileName(Path.GetDirectoryName(root)) != "continuation")
        {
            return 2;
        }
        return CalibrationPattern.Run(root, label, manualHandoff: true,
            lifetimeSeconds: PlaybackBounds().FixtureSeconds, videoOnly: true, automatic: automatic);
    }

    static ContinuationPlan BindContinuation(VerifiedT01 prior, string parent, string manifest, string digest, string folder, bool automatic = false)
    {
        var p = prior.Plan with { Root = Path.Combine(folder, "continuation") };
        var capacity = ReplayStorage.ObserveCapacity(folder);
        Require(capacity.Volume == p.Volume && capacity.AllocationUnit == p.AllocationUnit
            && prior.History.Charge <= p.Limits.ExistingBytes && p.Labels.SequenceEqual(s_order),
            "Continuation volume, history or order changed.");
        CheckPlaybackPlan(p, p, capacity.AvailableBytes, ReplayStorage.ObserveCapacity(Environment.SystemDirectory).AvailableBytes);
        return new("issue22-video-continuation-v1", parent, manifest, digest, prior.History, p, automatic ? AutomaticContinuation : ContinuationEffects);
    }

    static int PrepareContinuation(string parent, string manifest, string digest, string folder, bool automatic = false)
    {
        using var files = new RetainedFiles(manifest, digest);
        var prior = ReadRetainedT01(parent, manifest, folder, files);
        CheckRehearsalPath(prior.Plan, folder);
        FreshPlaybackFolder(folder);
        using var owner = TrustedStorage.Acquire(folder);
        string file = Path.Combine(folder, "continuation.json");
        Write(file, BindContinuation(prior, parent, manifest, digest, folder, automatic));
        TrustedStorage.ValidateFile(file);
        Console.WriteLine("Prepared five cases after verified T01. Disarmed. SHA256 " + HashFile(file));
        return 0;
    }

    static ContinuationPlan ReadContinuation(string file, string sha, FileStream input)
    {
        Require(Path.GetFileName(file) == "continuation.json" && input.Length is > 0 and <= 131072, "Invalid continuation plan.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        Require(Convert.ToHexString(SHA256.HashData(bytes)) == sha, "Continuation digest changed.");
        return ReplayCalibrationCatalog.ReadEvidence<ContinuationPlan>(bytes);
    }

    static void CheckContinuationBinding(ContinuationPlan c, ContinuationPlan expected) =>
        Require(ReplayReferenceModel.Hash(c) == ReplayReferenceModel.Hash(expected), "Continuation inputs or helper changed.");

    static int Continuation(string file, string sha, string scratch, bool automatic = false)
    {
        var wall = Stopwatch.StartNew();
        string folder = Path.GetDirectoryName(file);
        Require(folder.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Expected a private plan under artifacts.");
        using var owner = TrustedStorage.Acquire(folder);
        TrustedStorage.ValidateFile(file);
        using var input = File.OpenRead(file);
        var c = ReadContinuation(file, sha, input);
        using var files = new RetainedFiles(c.Manifest, c.ManifestHash);
        var prior = ReadRetainedT01(c.Parent, c.Manifest, folder, files);
        var expected = BindContinuation(prior, c.Parent, c.Manifest, c.ManifestHash, folder, c.Automatic);
        CheckContinuationBinding(c, expected);
        if (scratch != null)
        {
            CheckRehearsalPath(c.Schedule with { Root = folder }, scratch);
            CheckRehearsalPath(c.Schedule with { Root = Path.GetDirectoryName(c.Parent) }, scratch);
            FreshPlaybackFolder(scratch);
            return CheckContinuation(expected, sha, prior, scratch, wall);
        }
        RequireVideoMode(automatic, c.Automatic);
        CalibrationDesktop.RequireLocalDesktop();
        return RunContinuation(expected, sha, prior, wall, null);
    }

    static CalibrationPlan ContinuationController(PlaybackPlan p, PlaybackHistory h, Stopwatch wall)
    {
        var l = p.Limits;
        var retained = ReplayStorage.Inventory([h.Root], new ReplayFiles(), l.Files, l.Directories);
        long bytes = ReplayStorage.Bytes(retained);
        Require(bytes <= l.ExistingBytes && retained.Count + 2 == h.Files, "Retained allocation or namespace changed.");
        double preflight = wall.Elapsed.TotalSeconds;
        return T01Controller(p) with {
            Environment = "issue22-video-only-continuation", Order = s_order.Skip(1).ToArray(),
            RetainedRoots = [h.Root], MetadataHandleRoots = [h.Root], RetainedChildren = h.Children,
            RetainedElapsedSeconds = h.Elapsed + preflight, RetainedOfflineSeconds = h.Offline + preflight,
            RetainedBudgetBytes = l.ExistingBytes, OutsideBuildAllowanceBytes = l.BuildBytes,
            AdditionalHistoricalReserveBytes = Math.Max(0, h.Charge - bytes), FileLimit = l.Files - 2
        };
    }

    static PlaybackContext BeginContinuationCase(PlaybackPlan p, PlaybackSequence sequence, string label,
        Sampler sampler, int children, double elapsed)
    {
        sampler.Check();
        var capacity = ReplayStorage.ObserveCapacity(p.Root);
        var system = ReplayStorage.ObserveCapacity(Environment.SystemDirectory);
        Require(capacity.Volume == p.Volume && capacity.AllocationUnit == p.AllocationUnit && system.Volume == p.SystemVolume
            && (sequence.HeldOut != null) == label.StartsWith('H'), "Continuation volume or training phase changed.");
        var settings = sequence.Begin(label, sampler.Used, capacity.AvailableBytes, system.AvailableBytes, children,
            sampler.MaximumFiles + 2, sampler.MaximumDirectories, elapsed, sampler.OfflineSeconds);
        Require(sequence.PendingLabel == label, "Case did not enter the expected acquisition phase.");
        CheckT01Settings(settings, Path.Combine(p.Root, label), p.Key);
        return new(p, sequence, settings);
    }

    static ReplayStorageCoordinator PlaybackGuard(ReplayStorageStopLatch latch, ReplayVolumeReservations claims,
        PlaybackContext context, string controlledHost = null) =>
        new(latch, claims, applicable: (m, path) => context.Sequence.Applies(m, path, controlledHost ?? ReplayCalibrationCatalog.HostIdentity),
            playbackCatalog: key => key == context.Schedule.Key ? new(context.Sequence.HeldOut, null) : new(null, "Wrong playback profile."));

    static void BeginGuardedPlayback(ReplayStorageCoordinator guard, PlaybackContext context, string scope,
        string buffer, string output, Action stop, ReplayProducerProof producer = null) =>
        guard.BeginCapture(scope, buffer, output, stop, producerProof: producer, replayMinutes: 1,
            playback: context.Schedule.Key, expectedRevision: context.Sequence.HeldOut.Revision);

    // Every actual admission passes through the native launch gate, including
    // both independent inspections. Never spend the next case's slots.
    static PlaybackAdmissions s_playbackAdmissions;
    sealed class PlaybackAdmissions(PlaybackLimits limits, PlaybackHistory history)
    {
        internal int Validations { get; private set; } = history?.Validations ?? 0;
        internal int Probes { get; private set; } = history?.Probes ?? 0;
        int _index = history == null ? 0 : 1, _exports, _stage;
        internal void Admit(string role)
        {
            Require(_index < s_order.Length, "Continuation already closed.");
            string suffix = ":" + s_order[_index];
            if (_stage == 2 && role == "export" + suffix)
            {
                Require(++_exports <= 3, "Too many export launches.");
                return;
            }
            string expected = _stage switch {
                0 => "fixture", 1 => "capture", 2 when _exports > 0 => "runtime-validation",
                3 or 5 => "offline-playback-inventory", 4 or 6 => "offline-inspection", _ => null
            };
            Require(expected != null && role == expected + suffix, "Unexpected playback admission " + role);
            if (_stage >= 2)
            {
                Require(++Validations <= limits.ValidationChildren, "Validation ceiling reached.");
            }
            if (_stage is 3 or 5)
            {
                Require(++Probes <= limits.Probes, "Probe ceiling reached.");
            }
            _stage++;
        }
        internal void Close(string label)
        {
            Require(_index < s_order.Length && label == s_order[_index] && _stage == 7, "Incomplete playback admissions.");
            _index++;
            _stage = _exports = 0;
        }
    }

    static void IndexCase(PlaybackPlan p, string label, string sha, Sampler sampler)
    {
        sampler.BeginOffline("case-index", 4_000_000, IndexSeconds);
        string cell = Path.Combine(p.Root, label);
        var entries = Directory.EnumerateFiles(cell, "*", SearchOption.AllDirectories).Select(path => {
            sampler.Check();
            return new { path = Path.GetRelativePath(cell, path), bytes = new FileInfo(path).Length, sha256 = HashFile(path) };
        }).ToArray();
        Write(Path.Combine(p.Root, label + "-manifest.json"), new { sha, label, p.Helper, p.Exporter, entries,
            nativeChildren = s_nativeChildren, s_playbackAdmissions.Validations, s_playbackAdmissions.Probes, sampler.PeakUsed }, 4_000_000);
        sampler.EndOffline();
    }

    static int RunContinuation(ContinuationPlan c, string sha, VerifiedT01 prior, Stopwatch wall, ReplayPlaybackReceipt controlled)
        => RunPlaybackBatch(c.Schedule, c, sha, prior, wall, controlled, null);

    static int RunPlaybackBatch(PlaybackPlan p, object contract, string sha, VerifiedT01 prior, Stopwatch wall,
        ReplayPlaybackReceipt controlled, NamedEndpoint endpoint, string dualConsent = null)
    {
        var h = prior?.History;
        Require(p.Key.Audio == (h == null) && p.Key.Audio == (endpoint != null)
            && (endpoint == null || endpoint.Id == p.Key.Endpoint), "Playback batch history or endpoint mismatch.");
        bool synthetic = controlled != null;
        var dual = contract as DualLivePlan;
        if (dual != null)
        {
            CheckDualContract(dual, p, endpoint, synthetic, dualConsent);
        }
        else
        {
            Require(p.Key.TrackLayout == AudioTrackLayout.Mixed || (synthetic && contract is DualPlan
            && p.Key.TrackLayout == AudioTrackLayout.Separate && p.Revision == DualPlanRevision
            && !p.CaptureAuthorized && prior == null && controlled.Separate != null),
            "The two-track rehearsal cannot start capture.");
        }
        var host = synthetic ? ReplayCalibrationCatalogChecks.ControlledHostFacts : ReplayCalibrationCatalog.CaptureHostFacts();
        Require(host.Identity == p.Host, "Playback host changed.");
        using var root = PilotStorageObservation.Create(p.Root);
        using var owner = TrustedStorage.Acquire(p.Root);
        var previous = (MediaDependency.RootDirectory, Log.DirectoryPath, nativeChildRoot: s_nativeChildRoot, nativeChildren: s_nativeChildren, nativeChildLimit: s_nativeChildLimit, s_playbackAdmissions);
        var held = new Dictionary<string, ReplayPublicationLease>(StringComparer.OrdinalIgnoreCase);
        var processes = new List<object>();
        try
        {
            MediaDependency.RootDirectory = p.EngineRoot;
            Log.DirectoryPath = p.Root;
            using var engine = MediaDependency.OpenVerifiedExecutable(MediaDependency.ResolveExecutable());
            using var probe = MediaDependency.OpenVerifiedExecutable(Path.Combine(Path.GetDirectoryName(MediaDependency.ExecutablePath), "ffprobe.exe"));
            double preflight = wall.Elapsed.TotalSeconds;
            var controller = h != null ? ContinuationController(p, h, wall) : T01Controller(p) with {
                Environment = p.Key.TrackLayout == AudioTrackLayout.Separate ? p.Revision : "issue22-named-audio",
                Order = s_order.ToArray(), RetainedElapsedSeconds = preflight,
                RetainedOfflineSeconds = preflight, OutsideBuildAllowanceBytes = p.Limits.BuildBytes
            };
            if (contract is ContinuationPlan video && video.Automatic)
            {
                Require(!p.Key.Audio && h != null, "Automatic start requires the silent continuation.");
                controller = controller with { AutomaticVideo = true };
            }
            Write(Path.Combine(p.Root, "admitted-plan.json"), new { planHash = sha, synthetic, c = contract, controller.Order });
            Require(CreatorPlanHash(controller) == sha, "Continuation creator binding changed.");
            (s_nativeChildRoot, s_nativeChildren, s_nativeChildLimit) = (p.Root, h?.Children ?? 0, p.Limits.Children);
            AdmitNativeChild("collector");
            s_playbackAdmissions = new(p.Limits, h);
            using var sampler = new Sampler(controller, active: false);
            var sequence = new PlaybackSequence(p, host);
            if (h != null)
            {
                if (synthetic)
                {
                    sequence.ImportFirst(SimulatedOutput(controlled, 0, false), SimulatedOutput(controlled, 0, true));
                }
                else
                {
                    sequence.ImportFirst(prior.Packet, prior.Exact);
                }
            }
            foreach (string label in controller.Order)
            {
                if (dual != null)
                {
                    CheckT01Stop(p.Root);
                }
                if (!synthetic)
                {
                    Require(ReplayCalibrationCatalog.HostIdentity == p.Host && Native.PrimaryOutputIndex() == p.DisplayOutput
                    && Native.DisplayBounds(IntPtr.Zero) is { Width: 1920, Height: 1080 }, "Primary display or host changed.");
                }
                if (endpoint != null && !synthetic)
                {
                    RequireNamedMix(endpoint.Id);
                }
                var context = BeginContinuationCase(p, sequence, label, sampler, s_nativeChildren, (h?.Elapsed ?? 0) + wall.Elapsed.TotalSeconds);
                if (dual != null)
                {
                    var source = new DualCase(dual, label, sha, synthetic);
                    if (source.Physical && !synthetic)
                    {
                        SelectMic(LoopbackAudio.MicrophoneDevices(), dual.InputHash);
                    }
                    context = context with { DualMicrophone = source };
                }
                if (endpoint != null)
                {
                    context.Settings.PlaybackEndpointName = endpoint.Name;
                }
                if (synthetic)
                {
                    SimulateContinuationPair(context, controlled, sampler);
                }
                else
                {
                    CollectPlaybackPair(controller, label, context, sampler, processes, held);
                }
                if (context.DualMicrophone?.Physical == true && !synthetic)
                {
                    SelectMic(LoopbackAudio.MicrophoneDevices(), dual.InputHash);
                }
                if (endpoint != null && !synthetic)
                {
                    RequireNamedMix(endpoint.Id);
                }
                s_playbackAdmissions.Close(label);
                sampler.SealClosedCase(label);
                IndexCase(p, label, sha, sampler);
            }
            Require(s_playbackAdmissions.Validations == p.Limits.ValidationChildren && s_playbackAdmissions.Probes == p.Limits.Probes,
                "Incomplete playback validation coverage.");
            sampler.RequireTime(FinalizationSeconds);
            Require(sampler.OfflineSeconds + FinalizationSeconds <= p.Limits.OfflineSeconds,
                "No offline allowance for final playback readback.");
            sampler.Check(4_000_000);
            var tail = Stopwatch.StartNew();
            sampler.StopAndCheck();
            sampler.Dispose();
            double active = Math.Max(h?.ActiveGap ?? (synthetic ? 100 : 0), sampler.MaximumActiveGap);
            double capacity = Math.Max(h?.CapacityGap ?? 0, sampler.MaximumCapacityGap);
            Require(Math.Max(active, capacity) <= ReplayCapacityPolicy.CoverageMilliseconds, "Incomplete observation coverage.");
            string Digest(string name) => HashFile(Path.Combine(p.Root, name));
            string observation = ReplayReferenceModel.Hash(new { TraceHash = h?.TraceHash, current = Digest("storage.csv"), capacity });
            string admission = ReplayReferenceModel.Hash(new { AdmissionHash = h?.AdmissionHash, current = Digest("admitted-plan.json"),
                children = Digest("child-admissions.jsonl"), PairHash = h?.PairHash, sha });
            var evidence = sequence.Finish(active, observation, admission);
            string file = Path.Combine(p.Root, synthetic ? "controlled.json" : "evidence.json");
            Write(file, evidence, ReplayCalibrationCatalog.CoverageMaximumBytes);
            WritePlaybackEvidence(file, HashFile(file), Path.Combine(p.Root, "private-readback"), host.Identity, p.Key.TrackLayout);
            CheckT01Stop(p.Root);
            double elapsed = (h?.Elapsed ?? 0) + wall.Elapsed.TotalSeconds, offline = sampler.OfflineSeconds + tail.Elapsed.TotalSeconds;
            Require(elapsed < p.Limits.WholeSeconds && offline < p.Limits.OfflineSeconds && tail.Elapsed.TotalSeconds < FinalizationSeconds
                && ReplayStorage.ObserveCapacity(p.Root).AvailableBytes >= p.Limits.OutputReserve, "Finalization exceeded the run bounds.");
            Write(Path.Combine(p.Root, "result.json"), new { result = synthetic ? "controlled-only" : "private-readback",
                synthetic, activated = false, sha, processes, nativeChildren = s_nativeChildren, s_playbackAdmissions.Validations, s_playbackAdmissions.Probes,
                elapsed, offline, active, capacity, sampler.PeakUsed, observation, admission, evidenceHash = HashFile(file) });
            Console.WriteLine(synthetic ? "Simulated batch passed private readback. No children, windows or capture."
                : "Six pairs passed private readback. No activation.");
            return 0;
        }
        catch (Exception error)
        {
            WriteFailure(p.Root, error, new { result = "failed-no-retry", sha, synthetic, error = error.ToString(), processes, nativeChildren = s_nativeChildren });
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            (MediaDependency.RootDirectory, Log.DirectoryPath, s_nativeChildRoot, s_nativeChildren, s_nativeChildLimit, s_playbackAdmissions) = previous;
            foreach (var lease in held.Values)
            {
                lease.Dispose();
            }
        }
    }
}
