using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Reconstruct the measured recipe from the original inventory. Only the
    // test helper may change between acquisition and this offline check.
    static StereoPlan SeparatePreflightPlan(string file, string sha)
    {
        string folder = Path.GetDirectoryName(file);
        using var owner = TrustedStorage.Acquire(folder);
        var plan = ReadDualLive(file, sha);
        var p = plan.Schedule;
        var current = BindDual(plan.InventoryFile, plan.InventoryHash, plan.Endpoint.IdHash, p.EngineRoot, folder);
        var expected = current.Schedule with { Revision = DualLiveRevision, Fixture = DualLiveFixture,
            Root = Path.Combine(folder, "attended-acquisition"), Helper = p.Helper };
        Require(File.Exists(Path.Combine(folder, "attended.spent")) && plan.Endpoint == current.Endpoint
            && ReplayReferenceModel.Hash(p) == ReplayReferenceModel.Hash(expected),
            "Expected the original attended schedule and matching product.");
        return new(plan.InventoryFile, plan.InventoryHash, p.Helper, plan.Endpoint, p);
    }

    // Separate playback bypasses the mixed-only CandidateForChecks hook.
    // Use the worker's closed source with the real keyed storage coordinator.
    static int CheckSeparateAdmission(StereoPlan plan, string sha, string root, string data,
        PlaybackCatalog receipts, Settings settings, string startup, CancellationToken token, string layouts)
    {
        var key = plan.Schedule.Key;
        var digest = receipts.Request.AudioHash;
        var controls = new AdmissionCases();
        var trace = new List<object>();
        var model = receipts.Read(key).Model;
        var receipt = ReplayCalibrationCatalog.ReadEvidence<ReplayPlaybackReceipt>(AdmissionInput(
            Path.Combine(receipts.DirectoryPath, key.FileName), digest, ReplayCalibrationCatalog.MaximumBytes));
        controls.Check("attended-source-binding", receipt.Revision == ReplayCalibrationCatalog.HybridPlaybackRevision
            && receipt.Separate?.Proofs is { Length: 12 } proofs && proofs.All(proof =>
                proof.Hybrid is { Simulated: false } h && h.PlanHash == sha && h.HelperHash == plan.Schedule.Helper));
        controls.Check("bound-separate", key.TrackLayout == AudioTrackLayout.Separate
            && model?.Playback?.FileHash == digest && model.Scope == plan.Endpoint.Scope
            && ReplayCalibrationCatalog.CandidateForChecks == null);
        if (layouts != null)
        {
            return CheckLayoutSaves(layouts, plan, sha, root, data, receipts, settings, startup, token);
        }
        int reads = 0, starts = 0;
        ReplayCalibrationAvailability Read(ReplayPlaybackKey requested)
        {
            var result = receipts.Read(requested);
            if (requested == key && result.Model?.Revision == model.Revision)
            {
                Interlocked.Increment(ref reads);
            }
            return result;
        }
        string cache = receipts.Cache, output = receipts.Output;
        ReplayStorageCoordinator NewGuard() => new(new ReplayStorageStopLatch(data),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes),
            playbackCatalog: Read);
        using var guard = NewGuard();
        var wrong = RecordingProfile.Load(data).Settings;
        wrong.AudioTracks = "mixed";
        controls.Reject("reject-mixed", () => guard.RequireAdmission(cache, output, wrong));
        wrong.AudioTracks = "separate";
        wrong.PlaybackEndpointId += "-unselected";
        controls.Reject("reject-other-id", () => guard.RequireAdmission(cache, output, wrong));
        controls.Reject("reject-duration", () => guard.RequireResume(cache, output, key with { Minutes = 5 }));
        guard.RequireAdmission(cache, output, settings);
        guard.RequirePlaybackChange(receipts.Recipe(key), settings);
        guard.RequireResume(cache, output, key);
        int before = reads;
        var source = new SwitchSource(Path.Combine(root, "placeholders"), key, receipts.Read(key), model.Scope);
        // RecorderHost disposes its own coordinator on shutdown.
        var closed = new ClosedReplayCheck(NewGuard(), () => Interlocked.Increment(ref starts) == 1 ? source : null,
            (_, _, closing) => {
                source.Registered.Set();
                while (!closing() && !token.IsCancellationRequested)
                {
                    Thread.Sleep(10);
                }
            });
        RunSwitchWorker(data, closed, token, trace, call =>
        {
            WaitSwitch(() => source.Registered.IsSet, token);
            var status = call(new()).Status;
            CheckSwitchState(status, data, settings, true, false);
            controls.Check("worker-admission", reads > before && starts == 1 && source.ReplayInfo.SeparateAudio);
            controls.Check("persisted-and-applied", ReplayPlaybackKey.From(status.Config) == key
                && ReplayPlaybackKey.From(RecordingProfile.Load(data).Settings) == key
                && status.Config.MicrophoneMode == "disabled");
        });
        controls.Check("closed-worker", source.Released && starts == 1 && !source.Entered.IsSet);
        int stops = 0;
        guard.BeginCapture(model.Scope, cache, output, () => stops++, replayMinutes: 1,
            playback: key, expectedRevision: model.Revision);
        try { controls.Check("guard-armed", guard.CapturePending && !guard.Stopped && stops == 0); }
        finally { guard.CompleteCapture(true); }
        controls.Check("guard-released", !guard.CapturePending && !guard.Hold.Held && stops == 0);
        using var ledger = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(ProfileOwnership.RootDirectory, "replay-volume-reservations.json")));
        controls.Check("no-claims", ledger.RootElement.GetProperty("Owners").GetArrayLength() == 0);
        receipts.Validate();
        controls.Check("unchanged-startup-and-empty-output", ProfileCorrectionChecks.StartupFingerprint() == startup
            && !Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Any());
        Write(Path.Combine(root, "admission.json"), new { sha, digest, model.Revision, plan.Schedule.Exporter,
            helper = HashFile(typeof(ReplayCalibrationRun).Assembly.Location), reads, starts, controls.Passed, trace,
            closedSource = true, capture = false, activated = false });
        Console.WriteLine("Separate worker admission passed with a closed source. No capture or activation.");
        return 0;
    }

    // CandidateForChecks is process-local and duration-only. Bind it to one
    // previously validated key and re-read that exact receipt on every lookup.
    // The coordinator independently rejects requests for any other key.
    static int CheckNamedPrelaunch(StereoPlan plan, string sha, string digest, string root, string data,
        PlaybackCatalog receipts, Settings settings, string other, string startup, CancellationToken token, bool recovery)
    {
        var key = plan.Schedule.Key;
        var endpoint = plan.Endpoint;
        var controls = new AdmissionCases();
        var trace = new List<object>();
        var observed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool namedOnly = receipts.Request.NamedOnly;
        string file = Path.Combine(receipts.DirectoryPath, key.FileName);
        var original = receipts.Read(key);
        string revision = original.Model?.Revision;
        controls.Check("bound-private-model", original.Model?.Playback?.FileHash == digest
            && original.Model.Scope == endpoint.Scope && !string.IsNullOrEmpty(revision));
        controls.Check("isolated-process", ReplayCalibrationCatalog.CandidateForChecks == null
            && RecorderRuntime.CaptureArgumentProbe == null);
        var baseline = ReplayCalibrationCatalog.LoadPlayback(key);
        int starts = 0, reads = 0;
        PlaybackRecoveryInputs inputs = null;
        ReplayCalibrationAvailability Candidate(int minutes)
        {
            if (minutes != key.Minutes)
            {
                return new(null, "Wrong private duration.");
            }
            Interlocked.Increment(ref reads);
            var current = receipts.Read(key);
            return current.Model?.Playback?.FileHash == digest && current.Model.Revision == revision
                ? current : new(null, "Private named receipt changed.");
        }

        string failure = null;
        try
        {
            ReplayCalibrationCatalog.CandidateForChecks = Candidate;
            var check = Path.Combine(root, "guard");
            TrustedStorage.CreatePrivateDirectory(check);
            var cache = Path.Combine(check, "buffer");
            Directory.CreateDirectory(cache);
            using var guard = new ReplayStorageCoordinator(new ReplayStorageStopLatch(check),
                new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes));
            var wrong = RecordingProfile.Load(data).Settings;
            wrong.PlaybackEndpointId = other;
            controls.Reject("coordinator-rejects-other-id", () => guard.RequireAdmission(cache, settings.OutputDirectory, wrong));
            wrong.PlaybackEndpointId = endpoint.Id;
            // Off bypasses CandidateForChecks. Query this private test catalog
            // directly so a measured account-level Off profile cannot affect it.
            if (namedOnly)
            {
                controls.Check("recovery-rejects-off", receipts.Read(s_videoCell).Model == null);
            }
            wrong.ReplayMinutes = 5;
            controls.Reject("private-duration-unavailable", () => guard.RequireAdmission(cache, settings.OutputDirectory, wrong));
            guard.RequireAdmission(cache, settings.OutputDirectory, settings);
            int beforeWorker = reads;
            RunSwitchWorker(data, null, token, trace, call =>
            {
                string scope = observed.Task.WaitAsync(TimeSpan.FromSeconds(10), token).GetAwaiter().GetResult();
                var status = call(new()).Status;
                CheckSwitchState(status, data, settings, true, false);
                if (recovery)
                {
                    using var poll = CancellationTokenSource.CreateLinkedTokenSource(token);
                    poll.CancelAfter(400);
                    var fresh = PlaybackRecoveryInputs.Status(data, poll.Token);
                    controls.Check("recovery-status", fresh.Instance == status.Instance && fresh.Revision > status.Revision
                        && fresh.Metrics.WorkerProcessId == Environment.ProcessId);
                    trace.Add(inputs.CheckVeto(fresh));
                    poll.Token.ThrowIfCancellationRequested();
                }
                controls.Check("actual-worker-recipe", scope == endpoint.Scope && reads >= beforeWorker + 2);
            }, source =>
            {
                try
                {
                    Require(Interlocked.Increment(ref starts) == 1, "Repeated launch attempt.");
                    Require(source.ProcessId == 0 && source.CaptureProducerAbsent && source.PlaybackKey == key
                        && source.ReferenceContext?.Endpoint == endpoint.Id && source.ReferenceScope == endpoint.Scope
                        && source.OutputCalibration?.Playback?.FileHash == digest && source.OutputCalibration.Revision == revision,
                        "Worker did not select the measured recipe before acquisition.");
                    if (recovery)
                    {
                        inputs = new(source, endpoint.Id, digest, revision);
                    }
                    observed.TrySetResult(source.ReferenceScope);
                }
                catch (Exception e) { observed.TrySetException(e); }
            });
            controls.Check("single-veto", starts == 1);
            // The veto precedes ReplayEngine.BeforeCaptureLaunch. Check its
            // storage contract separately with no producer and no media.
            int stops = 0;
            guard.BeginCapture(observed.Task.Result, cache, settings.OutputDirectory, () => stops++,
                replayMinutes: key.Minutes, playback: key, expectedRevision: revision);
            try { controls.Check("storage-armed", guard.CapturePending && !guard.Stopped && stops == 0); }
            finally { guard.CompleteCapture(true); }
            controls.Check("storage-released", !guard.CapturePending && !guard.Hold.Held && stops == 0);
            using var ledger = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(ProfileOwnership.RootDirectory, "replay-volume-reservations.json")));
            controls.Check("no-media-or-claims", ledger.RootElement.GetProperty("Owners").GetArrayLength() == 0
                && !Directory.EnumerateFiles(ReplayCacheLocations.Current(settings, data), "*", SearchOption.AllDirectories).Any()
                && !Directory.EnumerateFiles(settings.OutputDirectory, "*", SearchOption.AllDirectories).Any());
            controls.Check("receipt-and-startup-preserved", HashFile(file) == digest
                && ProfileCorrectionChecks.StartupFingerprint() == startup);
            CheckEndpoint(endpoint, ReplayCalibrationCatalog.ReadEvidence<NamedPlan>(AdmissionInput(plan.NamedFile, plan.NamedHash, 131072)));
        }
        catch (Exception e) { failure = e.ToString(); throw; }
        finally
        {
            ReplayCalibrationCatalog.CandidateForChecks = null;
            Write(Path.Combine(root, "prelaunch.json"), new { sha, digest, revision, endpoint.IdHash, endpoint.Scope,
                plan.Schedule.Host, plan.Schedule.Exporter, helper = HashFile(typeof(ReplayCalibrationRun).Assembly.Location),
                accountAvailable = baseline.Model != null, baseline.Reason, reads, starts, controls.Passed, trace,
                failure, recovery, namedOnly, capture = false, activated = false });
        }
        Console.WriteLine("Named worker reached the prelaunch veto. Storage guard closed separately. No capture or activation.");
        return 0;
    }
}
