using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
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
            if (minutes != key.Minutes) return new(null, "Wrong private duration.");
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
            if (namedOnly) controls.Check("recovery-rejects-off", receipts.Read(VideoCell).Model == null);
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
                    if (recovery) inputs = new(source, endpoint.Id, digest, revision);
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
