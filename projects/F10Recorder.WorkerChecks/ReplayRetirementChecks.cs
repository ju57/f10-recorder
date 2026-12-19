using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace F10Recorder;

// Tiny nonmedia sources exercise the production supervisor retirement boundary.
// No available target, capture/session constructor or engine process is needed.
internal static class ReplayRetirementChecks
{
    enum FailureStage { None, ManifestDrain, DiagnosticsDrain, Disposal }
    static string Diagnostic(FailureStage stage) => stage switch
    {
        FailureStage.None => null,
        FailureStage.ManifestDrain => "Replay manifest publication failed.",
        FailureStage.DiagnosticsDrain => "Capture diagnostics did not drain before the shutdown deadline.",
        FailureStage.Disposal => "Source disposal failed.",
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };
    sealed class Source(string directory, FailureStage stage, bool failExport) : IReplaySessionSource
    {
        public ReplayValidation ValidateOutput(ReplayExportRequest request, Action<ReplayProducerProof> changed, Action check)
        {
            var output = new ReplayPublicationLease(request.Partial);
            try
            {
                Require(output.CheckedIdentity.Length == 2048, "Unexpected controlled retirement output length.");
                request.FreezeValidatedOutput(output);
                return new("ControlledNonmedia", 0, 0, ExportRecipe: request.Recipe,
                    CheckedOutput: output.CheckedIdentity, PublicationIdentityBound: true);
            }
            catch { output.Dispose(); throw; }
        }
        internal readonly ManualResetEventSlim ExportEntered = new(), ReleaseExport = new();
        internal bool Disposed;
        public ReplaySessionInfo ReplayInfo => new(directory, Path.Combine(directory, "segments.csv"), 2, 20, 60, "h264_nvenc", ".ts", false, false);
        public bool Stopped { get; private set; }
        public string Diagnostics => "Controlled retirement failure; not media.";
        public string OutputDemandIdentity => "retirement-check-exporter";
        public bool OutputProducerStopped => true;
        public double SaveCutoffAt(long timestamp) => 2;
        internal long? FrozenQpc { get; private set; }
        public void FreezeAt(long timestamp) => FrozenQpc ??= timestamp;
        public void StopCapture() { Stopped = true; if (stage is FailureStage.ManifestDrain or FailureStage.DiagnosticsDrain) throw new IOException(Diagnostic(stage)); }
        public void CheckCaptureHealth(double end) { }
        public ReplayOutputDemand EstimateOutput(ReplayOutputSelection selection)
        {
            var capacity = ReplayStorage.ObserveCapacity(directory);
            return new(ReplayOutputEvidenceKind.CalibratedEstimate, "retirement-check", selection.Identity, selection.ExporterIdentity,
                capacity.Volume, capacity.AllocationUnit, 8_388_608, false, null);
        }
        public void Export(IReadOnlyList<string> arguments, string snapshot)
        {
            ExportEntered.Set();
            if (!ReleaseExport.Wait(TimeSpan.FromSeconds(8))) throw new IOException("Controlled export deadline.");
            if (Disposed || !Directory.Exists(snapshot)) throw new IOException("Retirement disposed accepted export inputs.");
            if (failExport) throw new IOException("Controlled accepted export failed truthfully.");
            File.WriteAllBytes(arguments[^1], new byte[2048]);
        }
        public void Dispose() { Disposed = true; if (stage == FailureStage.Disposal) throw new IOException(Diagnostic(stage)); }
    }
    static T Field<T>(ReplayEngine engine, string name) => (T)typeof(ReplayEngine)
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);

    static void CheckPausedHistory(string root, ReplaySourceLoss? loss)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "pause-" + (loss?.ToString() ?? "active"))).FullName;
        var settings = new Settings { SystemAudio = false, OutputDirectory = Directory.CreateDirectory(Path.Combine(profile, "output")).FullName };
        using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(profile, ProfileOwnership.RootDirectory),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory));
        var source = new Source(Path.Combine(profile, "buffer", "session-before"), FailureStage.None, false);
        var fresh = new Source(Path.Combine(profile, "buffer", "session-after"), FailureStage.None, false);
        foreach (var item in new[] { source, fresh }) Directory.CreateDirectory(item.ReplayInfo.Directory);
        File.WriteAllText(Path.Combine(source.ReplayInfo.Directory, "chunk-000000000.ts"), "Controlled history");
        File.WriteAllText(source.ReplayInfo.Manifest, "chunk-000000000.ts,0,2\n");
        File.WriteAllText(fresh.ReplayInfo.Manifest, "");
        var first = new TaskCompletionSource<ReplaySessionId>();
        var replacement = new TaskCompletionSource<ReplaySessionId>();
        using var release = new ManualResetEventSlim();
        int starts = 0;
        long lostAt = Stopwatch.GetTimestamp();
        var closed = new ClosedReplayCheck(storage, () => Interlocked.Increment(ref starts) == 1 ? source : fresh,
            (cache, id, stopping) =>
            {
                if (starts == 1 && loss.HasValue)
                {
                    cache.StopSourceAcquisitionAsync(id, lostAt, loss.Value).GetAwaiter().GetResult();
                    cache.ConfirmSourceLoss(id);
                }
                if (!first.TrySetResult(id)) replacement.TrySetResult(id);
                while (!stopping()) Thread.Sleep(10);
                release.Wait(TimeSpan.FromSeconds(5));
            });
        using var engine = new ReplayEngine(settings, profile, false, false, null, storage, closed: closed);
        SaveSubmission Press() => engine.SubmitSave(Stopwatch.GetTimestamp(), null);
        try
        {
            var before = first.Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            Require(engine.CanSave && engine.Metrics.BufferedSeconds == 2, "Fixture has no eligible pre-pause history.");
            // A topology notification can precede the owner's Pause command.
            if (loss == ReplaySourceLoss.Display) engine.Restart(environmentChange: true);
            long earliest = Stopwatch.GetTimestamp();
            engine.Pause(true);
            long latest = Stopwatch.GetTimestamp();
            Require(engine.Paused && !engine.CanSave && !Press().Accepted, "Pause admitted before supervisor confirmation.");
            release.Set();
            Require(SpinWait.SpinUntil(() => engine.CanSave || source.Disposed, 4000) && engine.CanSave &&
                source.Stopped && !source.Disposed && engine.Metrics.BufferedSeconds == 2,
                "Pause discarded completed history or published an unconfirmed source.");
            Require(loss.HasValue ? source.FrozenQpc == lostAt : source.FrozenQpc >= earliest && source.FrozenQpc <= latest,
                "A later drain extended the pause or source-loss cutoff.");
            engine.Restart(environmentChange: true);
            engine.Pause(true);
            Require(starts == 1 && engine.ReadCaptureStatus() is { Phase: CapturePhase.Paused, Ready: false } &&
                engine.CaptureProcessId == 0 && engine.CanSave, "Reset revived acquisition or invalidated paused history.");
            var save = Press();
            Require(save.Accepted && source.ExportEntered.Wait(4000), save.Rejection ?? "Paused export did not start.");
            bool blocked = false;
            try { engine.Pause(false); }
            catch (IOException) { blocked = true; }
            Require(blocked && engine.Paused && !source.Disposed, "Resume discarded an accepted export.");
            source.ReleaseExport.Set();
            var result = save.Completion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Require(result.Succeeded && File.Exists(result.File) && result.Request.SessionId == before.Value &&
                result.Request.AfterSourceLoss == loss && result.Interval is { Start: 0, End: 2 },
                "Paused export changed its session, cutoff, or reason: " + result.Error);
            settings.OnlyNewFootage = true;
            engine.SetSavePreferences(settings);
            Require(!engine.CanSave && !Press().Accepted, "Only new footage repeated a published paused interval.");
            settings.OnlyNewFootage = false;
            engine.SetSavePreferences(settings);
            Require(engine.CanSave, "Full replay policy lost paused footage.");
            if (loss == ReplaySourceLoss.Display)
            {
                storage.StopForStorageFailure("Controlled hold after pause.");
                Require(!engine.CanSave && !Press().Accepted, "A later storage stop still admitted paused footage.");
                return;
            }
            engine.Pause(false);
            Require(!engine.CanSave && !Press().Accepted, "Resume exposed old footage.");
            var after = replacement.Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            Require(after != before && source.Disposed && !engine.Paused && !engine.CanSave && !Press().Accepted,
                "The empty replacement inherited its predecessor.");
            engine.Pause(true);
            Require(SpinWait.SpinUntil(() => fresh.Stopped, 4000) && !engine.CanSave && !Press().Accepted,
                "An empty paused source admitted a save.");
        }
        finally { release.Set(); source.ReleaseExport.Set(); }
    }

    static void CheckPausedWindow(string root)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "paused-window")).FullName;
        var settings = new Settings { CaptureMode = "window", SystemAudio = false, OutputDirectory = profile };
        using var queried = new ManualResetEventSlim();
        WindowTargetSnapshot Unavailable()
        {
            queried.Set();
            throw new IOException("Unexpected discovery while paused.");
        }
        using var engine = new ReplayEngine(settings, profile, true, false, Unavailable);
        var capture = Field<CaptureLifecycle>(engine, "capture");
        engine.Restart(environmentChange: true);
        Require(SpinWait.SpinUntil(() => queried.IsSet || !capture.RestartPending, TimeSpan.FromSeconds(5)),
            "Paused supervisor did not finish the environment reset.");
        Require(!queried.IsSet && capture.ReadCaptureStatus() is { Phase: CapturePhase.Paused, Ready: false },
            "Paused environment reset depended on window discovery.");
    }

    static void CheckResumeDiscovery(string root)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "resume-window")).FullName;
        var settings = new Settings { CaptureMode = "window", SystemAudio = false, OutputDirectory = profile };
        var timer = new System.Diagnostics.Stopwatch();
        using var retried = new ManualResetEventSlim();
        WindowTargetSnapshot Discover()
        {
            if (!timer.IsRunning && !retried.IsSet)
            {
                timer.Start();
                throw new IOException("Window discovery failed during resume.");
            }
            timer.Stop();
            retried.Set();
            return new WindowTargetSnapshot { Phase = CapturePhase.TargetMinimized, Reason = "Minimized" };
        }
        using var engine = new ReplayEngine(settings, profile, true, false, Discover);
        engine.Pause(false);
        Require(retried.Wait(TimeSpan.FromSeconds(6)), "No retry after resume discovery failed.");
        Require(timer.Elapsed >= TimeSpan.FromSeconds(1.8),
            $"Resume skipped the discovery retry delay ({timer.Elapsed.TotalMilliseconds:F0} ms).");
        var capture = Field<CaptureLifecycle>(engine, "capture");
        Require(SpinWait.SpinUntil(() => capture.ReadCaptureStatus() is { Phase: CapturePhase.TargetMinimized, Ready: false },
            TimeSpan.FromSeconds(2)), "Resume did not observe the unavailable target.");
    }

    internal static int Run(string root)
    {
        if (Directory.Exists(root)) throw new IOException("Fresh retirement evidence root required.");
        Directory.CreateDirectory(root);
        string previousAuthority = ProfileOwnership.RootDirectory, previousLog = Log.DirectoryPath;
        var results = new List<object>(); int failed = 0;
        try
        {
            ProfileOwnership.RootDirectory = Path.Combine(root, "authority"); Log.DirectoryPath = root;
            CheckPausedWindow(root);
            results.Add(new { name = "paused-window-reset-without-discovery", passed = true });
            CheckResumeDiscovery(root);
            results.Add(new { name = "resume-window-discovery-backoff", passed = true });
            foreach (var loss in new ReplaySourceLoss?[] { null, ReplaySourceLoss.Display, ReplaySourceLoss.Window })
            {
                string name = "paused-history-" + (loss?.ToString() ?? "active");
                try { CheckPausedHistory(root, loss); results.Add(new { name, passed = true }); }
                catch (Exception error) { failed++; results.Add(new { name, passed = false, error = error.ToString() }); }
            }
            foreach (var (stage, failExport) in new[] { (FailureStage.ManifestDrain, false),
                (FailureStage.DiagnosticsDrain, false), (FailureStage.Disposal, false),
                (FailureStage.ManifestDrain, true), (FailureStage.None, false) })
            {
                string path = Path.Combine(root, "case-" + results.Count), profile = Path.Combine(path, "profile"), output = Path.Combine(path, "output");
                Directory.CreateDirectory(profile); Directory.CreateDirectory(output);
                var latch = new ReplayStorageStopLatch(profile, ProfileOwnership.RootDirectory);
                using var coordinator = new ReplayStorageCoordinator(latch, new ReplayVolumeReservations(ProfileOwnership.RootDirectory));
                var engine = new ReplayEngine(new Settings { OutputDirectory = output }, profile, true, true, null, coordinator);
                var source = new Source(Path.Combine(profile, "buffer", "session-test"), stage, failExport);
                Directory.CreateDirectory(source.ReplayInfo.Directory);
                string original = Path.Combine(source.ReplayInfo.Directory, "chunk-000000000.ts");
                File.WriteAllText(original, "Retained nonmedia original");
                File.WriteAllText(source.ReplayInfo.Manifest, "chunk-000000000.ts,0,2\n");
                var cache = Field<ReplayCache>(engine, "replays");
                var id = cache.RegisterSession(source);
                Exception failure = null;
                try
                {
                    var save = cache.TrySave(id, 0, output);
                    Require(save.Accepted, save.Rejection);
                    Require(source.ExportEntered.Wait(TimeSpan.FromSeconds(3)), "Accepted save did not enter controlled export.");
                    var retiring = Task.Run(() => typeof(ReplayEngine).GetMethod("RetireCapture", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(engine, [id]));
                    Thread.Sleep(150);
                    Require(!retiring.IsCompleted && !source.Disposed, "Retirement escaped before draining the accepted save.");
                    source.ReleaseExport.Set();
                    retiring.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                    var result = save.Completion.GetAwaiter().GetResult();
                    Require(result.Succeeded == !failExport, "Accepted save lost its truthful outcome: " + result.Error);
                    Require(failExport ? result.Error.Contains("Controlled accepted export failed") : File.Exists(result.File),
                        "Accepted save did not publish or report its controlled failure.");
                    Require(source.Disposed && Field<Thread>(engine, "worker").IsAlive, "Supervisor did not retain a live paused worker after draining.");
                    Require(latch.Read().Held == (stage != FailureStage.None), "Only failed retirement should latch a storage hold.");
                    Require(File.Exists(original) == (stage != FailureStage.None), "Failed session originals must survive; healthy retirement must still clean up.");
                }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    source.ReleaseExport.Set();
                    try { engine.Dispose(); } catch (Exception ex) { failure ??= ex; }
                }
                if (failure != null) failed++;
                results.Add(new { name = Diagnostic(stage) ?? "normal-retirement", failExport, passed = failure == null, error = failure?.ToString() });
            }
        }
        finally { ProfileOwnership.RootDirectory = previousAuthority; Log.DirectoryPath = previousLog; }
        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { result = failed == 0 ? "passed" : "failed", failed, results,
            effects = "Tiny nonmedia files, isolated authority, paused production supervisor and controlled export thread only. No capture, engine child, audio, model activation, user settings/startup or installation." }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Retirement checks: {results.Count - failed}/{results.Count} passed."); return failed == 0 ? 0 : 1;
    }
    static void Require(bool yes, string reason) { if (!yes) throw new IOException(reason); }
}
