using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace F10Recorder;

// Tiny nonmedia sources exercise the production supervisor retirement boundary.
// No available target, capture/session constructor or engine process is needed.
internal static class ReplayRetirementChecks
{
    enum FailureStage { None, ManifestDrain, DiagnosticsDrain, Disposal }
    enum ReadFailure
    {
        None,
        First,
        Second,
        Persistent
    }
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
        internal Action DuringStop { get; init; }
        internal ReadFailure Failure { get; set; }
        internal int SegmentReads { get; private set; }
        int _closedReads;
        public List<Segment> ReadSegments()
        {
            SegmentReads++;
            if (Stopped)
            {
                int n = Interlocked.Increment(ref _closedReads);
                if (Failure == ReadFailure.Persistent || (Failure == ReadFailure.First && n == 1) ||
                    (Failure == ReadFailure.Second && n == 2))
                {
                    throw new IOException("Controlled closed manifest read failure.");
                }
            }
            return ReplaySelection.Read(ReplayInfo.Manifest, ReplayInfo.Directory);
        }
        public void StopCapture()
        {
            DuringStop?.Invoke();
            Stopped = true;
            if (stage is FailureStage.ManifestDrain or FailureStage.DiagnosticsDrain)
            {
                throw new IOException(Diagnostic(stage));
            }
        }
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
            if (!ReleaseExport.Wait(TimeSpan.FromSeconds(8)))
            {
                throw new IOException("Controlled export deadline.");
            }
            if (Disposed || !Directory.Exists(snapshot))
            {
                throw new IOException("Retirement disposed accepted export inputs.");
            }
            if (failExport)
            {
                throw new IOException("Controlled accepted export failed truthfully.");
            }
            File.WriteAllBytes(arguments[^1], new byte[2048]);
        }
        internal Action DuringDispose { get; set; }
        public void Dispose()
        {
            DuringDispose?.Invoke();
            Disposed = true;
            if (stage == FailureStage.Disposal)
            {
                throw new IOException(Diagnostic(stage));
            }
        }
    }
    static T Field<T>(ReplayEngine engine, string name) => (T)typeof(ReplayEngine)
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);

    internal static IReplaySessionSource ClosedHistory(string profile)
    {
        var source = CompletedSource(profile);
        source.ReleaseExport.Set();
        return source;
    }

    static Source CompletedSource(string profile, Action duringStop = null, string session = "session-before",
        FailureStage stage = FailureStage.None)
    {
        string folder = Directory.CreateDirectory(Path.Combine(profile, "buffer", session)).FullName;
        var source = new Source(folder, stage, false) { DuringStop = duringStop };
        File.WriteAllText(Path.Combine(folder, "chunk-000000000.ts"), "Controlled history");
        File.WriteAllText(source.ReplayInfo.Manifest, "chunk-000000000.ts,0,2\n");
        return source;
    }

    static void CheckHeldRejection(ReplayEngine engine)
    {
        string rejected = null;
        void Observe(string message, bool success) => rejected = success ? null : message;
        engine.SaveRejected += Observe;
        try
        {
            var denied = engine.SubmitSave(Stopwatch.GetTimestamp(), null);
            var reply = WorkerReply.FromAdmission(denied, new WorkerStatus());
            Require(reply.ReplayAccepted == false && reply.ReplayRejection == ReplayRejections.StorageHold &&
                rejected == reply.ReplayRejection,
                $"Incorrect storage rejection. Reply={reply.ReplayRejection}, event={rejected}.");
        }
        finally
        {
            engine.SaveRejected -= Observe;
        }
    }

    // The closed supervisor is held inside its callback. No device or live
    // process is needed to deliver the status read ahead of its next poll.
    internal static Action AttachTestProcess(ReplayEngine engine, bool publishReady)
    {
        var capture = Field<CaptureLifecycle>(engine, "_capture");
        var generation = typeof(CaptureLifecycle).GetField("_generation", BindingFlags.Instance | BindingFlags.NonPublic);
        var attempt = new CaptureAttempt((long)generation.GetValue(capture));
        bool alive = true;
        Require(capture.AttachProcess(attempt, () => alive), "Missing active attempt.");
        if (publishReady)
        {
            capture.Publish(attempt, CapturePhase.Buffering, "Buffering", true);
            Require(engine.ReadCaptureStatus().Ready, "Process was never ready.");
        }
        return () => alive = false;
    }

    static (long Start, long End) ObserveProducerExit(ReplayEngine engine)
    {
        var exit = AttachTestProcess(engine, publishReady: true);
        exit();
        long start = Stopwatch.GetTimestamp();
        Require(engine.ReadForPresentation() is { Phase: CapturePhase.Recovering, Ready: false } && !engine.CanSave,
            "A dead producer remained available.");
        long end = Stopwatch.GetTimestamp();
        Require(!engine.ReadCaptureStatus().Ready, "A later read revived the process.");
        return (start, end);
    }

    static void CheckPausedHistory(string root, ReplaySourceLoss? loss, ReadFailure failure = ReadFailure.None,
        bool durableHold = false, bool pendingReset = false)
    {
        string reason = loss?.ToString() ?? "active";
        string suffix = durableHold ? "-durable" : pendingReset ? "-reset" : "";
        string profile = Directory.CreateDirectory(Path.Combine(root, $"pause-{reason}-{failure}{suffix}")).FullName;
        var settings = new Settings { SystemAudio = false, OutputDirectory = Directory.CreateDirectory(Path.Combine(profile, "output")).FullName };
        if (pendingReset && loss == ReplaySourceLoss.Window)
        {
            settings.CaptureMode = "window";
        }
        var latch = new ReplayStorageStopLatch(profile, ProfileOwnership.RootDirectory);
        using var storage = new ReplayStorageCoordinator(latch,
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory));
        var source = CompletedSource(profile);
        source.Failure = failure;
        var fresh = new Source(Path.Combine(profile, "buffer", "session-after"), FailureStage.None, false);
        Directory.CreateDirectory(fresh.ReplayInfo.Directory);
        File.WriteAllText(fresh.ReplayInfo.Manifest, "");
        var first = new TaskCompletionSource<ReplaySessionId>();
        var replacement = new TaskCompletionSource<ReplaySessionId>();
        using var release = new ManualResetEventSlim();
        int starts = 0;
        long lostAtQpc = Stopwatch.GetTimestamp();
        var closed = new ClosedReplayCheck(storage, () => Interlocked.Increment(ref starts) == 1 ? source : fresh,
            (cache, id, stopping) =>
            {
                if (starts == 1 && loss.HasValue && !pendingReset && loss != ReplaySourceLoss.Interruption)
                {
                    cache.StopSourceAcquisitionAsync(id, lostAtQpc, loss.Value).GetAwaiter().GetResult();
                    cache.ConfirmStoppedHistory(id);
                }
                if (!first.TrySetResult(id))
                {
                    replacement.TrySetResult(id);
                }
                while (!stopping())
                {
                    Thread.Sleep(10);
                }
                release.Wait(TimeSpan.FromSeconds(5));
            });
        using var engine = new ReplayEngine(settings, profile, false, false, null, storage, closed: closed);
        SaveSubmission Press() => engine.SubmitSave(Stopwatch.GetTimestamp(), null);
        try
        {
            var before = first.Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            Require(engine.CanSave && engine.Metrics.BufferedSeconds == 2, "Fixture has no eligible pre-pause history.");
            var exit = loss == ReplaySourceLoss.Interruption ? ObserveProducerExit(engine) : default;
            // A topology notification can precede the owner's Pause command.
            if (pendingReset || loss == ReplaySourceLoss.Display)
            {
                engine.Restart(environmentChange: true);
                if (pendingReset)
                {
                    lostAtQpc = Field<CaptureLifecycle>(engine, "_capture").EnvironmentChangeQpc.Value;
                    engine.Restart(environmentChange: true);
                }
            }
            long earliestQpc = Stopwatch.GetTimestamp();
            var admission = Field<object>(engine, "_gate");
            bool notifiedUnderLock = false;
            void ObservePause() => notifiedUnderLock |= Monitor.IsEntered(admission);
            engine.CaptureStatusChanged += ObservePause;
            engine.Pause(true);
            engine.CaptureStatusChanged -= ObservePause;
            long latestQpc = Stopwatch.GetTimestamp();
            Require(!notifiedUnderLock, "Pause notified observers inside replay admission.");
            Require(engine.Paused && !engine.CanSave && !Press().Accepted, "Pause admitted before supervisor confirmation.");
            release.Set();
            if (failure == ReadFailure.Persistent)
            {
                Require(SpinWait.SpinUntil(() => source.Disposed, 4000) && storage.Hold.Held &&
                    !engine.CanSave && !Press().Accepted && File.Exists(source.ReplayInfo.Manifest),
                    "Unverified history must remain protected and unavailable.");
                return;
            }
            Require(SpinWait.SpinUntil(() => engine.CanSave || source.Disposed, 4000) && engine.CanSave &&
                source.Stopped && !source.Disposed && engine.Metrics.BufferedSeconds == 2,
                "Pause discarded completed history or published an unconfirmed source.");
            bool timely = loss switch
            {
                ReplaySourceLoss.Interruption => source.FrozenQpc >= exit.Start && source.FrozenQpc <= exit.End,
                null => source.FrozenQpc >= earliestQpc && source.FrozenQpc <= latestQpc,
                _ => source.FrozenQpc == lostAtQpc
            };
            Require(timely, "A later drain extended the pause or source-loss cutoff.");
            // A durable hold can require a slow volume read. It must not
            // monopolize the engine gate or disappear from paused admission.
            int reads = 0;
            bool readUnderLock = false;
            latch.BeforeReadForChecks = () =>
            {
                reads++;
                readUnderLock |= Monitor.IsEntered(admission);
            };
            Require(engine.CanSave && reads > 0, "Paused readiness skipped the durable hold.");
            int afterReady = reads;
            Require(engine.Metrics.BufferedSeconds == 2 && reads > afterReady, "Missing paused safety metrics.");
            engine.Restart(environmentChange: true);
            engine.Pause(true);
            Require(starts == 1 && engine.ReadCaptureStatus() is { Phase: CapturePhase.Paused, Ready: false } &&
                engine.CaptureProcessId == 0 && engine.CanSave, "Reset revived acquisition or invalidated paused history.");
            int beforePress = reads;
            var save = Press();
            Require(reads > beforePress, "Paused submission skipped the durable hold.");
            Require(save.Accepted && source.ExportEntered.Wait(4000), save.Rejection ?? "Paused export did not start.");
            var during = engine.ReadReplayStatus();
            Require(during.Replay.Saving && !during.CanSave && !engine.CanSave && !Press().Accepted &&
                during.Metrics.BufferedSeconds == 2 && during.Replay.Requests.Single().RequestId == save.Request.RequestId &&
                engine.ReplayRequests.Single().RequestId == save.Request.RequestId,
                "A paused export allowed a second request or lost the accepted replay.");
            bool blocked = false;
            try
            {
                engine.Pause(false);
            }
            catch (IOException)
            {
                blocked = true;
            }
            Require(blocked && engine.Paused && !source.Disposed, "Resume discarded an accepted export.");
            source.ReleaseExport.Set();
            var result = save.Completion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            var expectedCause = pendingReset ? ReplaySourceLoss.Interruption : loss;
            Require(result.Succeeded && File.Exists(result.File) && result.Request.SessionId == before.Value &&
                result.Request.AfterSourceLoss == expectedCause && result.Interval is { Start: 0, End: 2 },
                $"Paused export changed session, cutoff or cause. Expected={expectedCause}, " +
                $"got={result.Request.AfterSourceLoss}.");
            settings.OnlyNewFootage = true;
            engine.SetSavePreferences(settings);
            Require(!engine.CanSave && !Press().Accepted, "Only new footage repeated a published paused interval.");
            var published = engine.ReadReplayStatus();
            Require(!published.CanSave && published.Replay is { Saving: false, BufferedSeconds: 2, EligibleSeconds: 0 },
                "The paused snapshot confused buffered history with new footage.");
            settings.OnlyNewFootage = false;
            engine.SetSavePreferences(settings);
            Require(engine.CanSave && engine.ReadReplayStatus().CanSave, "Full replay policy lost paused footage.");
            if (loss == ReplaySourceLoss.Display)
            {
                Require(!readUnderLock, "A paused save or metrics read held the engine gate over storage.");
                storage.StopForStorageFailure("Controlled hold after pause.");
                Require(!engine.CanSave && !engine.ReadReplayStatus().CanSave && !Press().Accepted,
                    "A later storage stop still admitted paused footage.");
                CheckHeldRejection(engine);
                return;
            }
            if (durableHold)
            {
                var durable = latch.Stop("Controlled durable hold after pause.", producerNeverLaunched: true);
                Require(durable is { Held: true, Durable: true } && !storage.Stopped &&
                    !engine.CanSave && !engine.ReadReplayStatus().CanSave && !Press().Accepted,
                    "A durable stop still admitted paused footage.");
                CheckHeldRejection(engine);
                return;
            }
            int beforeResume = reads;
            engine.Pause(false);
            Require(reads > beforeResume && !readUnderLock, "Resume or paused admission read storage under the engine gate.");
            Require(!engine.CanSave && !Press().Accepted, "Resume exposed old footage.");
            var after = replacement.Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            Require(after != before && source.Disposed && !engine.Paused && !engine.CanSave && !Press().Accepted,
                "The empty replacement inherited its predecessor.");
            engine.Pause(true);
            Require(SpinWait.SpinUntil(() => fresh.Stopped, 4000) && !engine.CanSave && !Press().Accepted,
                "An empty paused source admitted a save.");
        }
        finally
        {
            release.Set();
            source.ReleaseExport.Set();
        }
    }

    static void CheckBoundedRetirement(string root)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "saturated-retirement")).FullName;
        var settings = new Settings
        {
            SystemAudio = false,
            OutputDirectory = Directory.CreateDirectory(Path.Combine(profile, "output")).FullName
        };
        var latch = new ReplayStorageStopLatch(profile, ProfileOwnership.RootDirectory);
        using var storage = new ReplayStorageCoordinator(latch,
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory));
        using var release = new ManualResetEventSlim();
        // One active Save, two queued Saves and one extra finalizer may still own old sources.
        const int Capacity = 4;
        int disposing = 0;
        var sources = Enumerable.Range(0, Capacity + 2).Select(index =>
        {
            var source = CompletedSource(profile, session: "session-" + index);
            source.DuringDispose = () =>
            {
                Interlocked.Increment(ref disposing);
                if (!release.Wait(TimeSpan.FromSeconds(15)))
                {
                    throw new IOException("Controlled disposal exceeded its deadline.");
                }
            };
            return source;
        }).ToArray();
        int opened = 0;
        using var last = new ManualResetEventSlim();
        var closed = new ClosedReplayCheck(storage, () => sources[Interlocked.Increment(ref opened) - 1],
            (cache, id, stopping) =>
            {
                if (opened == sources.Length)
                {
                    last.Set();
                    SpinWait.SpinUntil(stopping, 10000);
                    return;
                }
                cache.StopSourceAcquisitionAsync(id, Stopwatch.GetTimestamp(), ReplaySourceLoss.Window)
                    .GetAwaiter().GetResult();
                cache.ConfirmStoppedHistory(id);
            });
        using (var engine = new ReplayEngine(settings, profile, false, false, null, storage, closed: closed))
        {
            try
            {
                Require(SpinWait.SpinUntil(() => last.IsSet ||
                    engine.ReadCaptureStatus().Phase == CapturePhase.Recovering, 7000),
                    "The supervisor neither reported a wait nor advanced.");
                Require(!last.IsSet && Volatile.Read(ref opened) == Capacity + 1 &&
                    engine.ReadCaptureStatus() is { Phase: CapturePhase.Recovering, Ready: false } &&
                    engine.CanSave && !engine.IsSaving && !storage.Hold.Held,
                    $"Started another source during retirement saturation. Opened={opened}, disposing={disposing}.");
                Require(SpinWait.SpinUntil(() => Volatile.Read(ref disposing) == Capacity, 3000),
                    "The controlled finalizers never reached the limit.");
            }
            finally
            {
                release.Set();
            }
            Require(last.Wait(4000) && engine.CanSave && !storage.Hold.Held,
                "Releasing retirement capacity did not allow the same supervisor to continue.");
        }
        Require(sources.All(source => source.Disposed) && disposing == sources.Length,
            "Shutdown missed a source or disposed it twice.");
    }

    enum WindowReturn
    {
        Normal,
        TopologyChange,
        DisposalFailure,
        StorageStop,
        DurableStop,
        ProducerFailure
    }

    static void CheckWindowReturn(string root, WindowReturn condition)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "handover-" + condition)).FullName;
        var settings = new Settings
        {
            SystemAudio = false,
            OutputDirectory = Directory.CreateDirectory(Path.Combine(profile, "output")).FullName
        };
        var latch = new ReplayStorageStopLatch(profile, ProfileOwnership.RootDirectory);
        using var storage = new ReplayStorageCoordinator(latch, new ReplayVolumeReservations(ProfileOwnership.RootDirectory));
        bool fail = condition == WindowReturn.DisposalFailure;
        var cause = condition == WindowReturn.ProducerFailure ? ReplaySourceLoss.Interruption : ReplaySourceLoss.Window;
        var stopped = CompletedSource(profile, stage: fail ? FailureStage.Disposal : FailureStage.None);
        var empty = new Source(Path.Combine(profile, "buffer", "session-empty"), FailureStage.None, false);
        Directory.CreateDirectory(empty.ReplayInfo.Directory);
        File.WriteAllText(empty.ReplayInfo.Manifest, "");
        var returned = CompletedSource(profile, session: "session-returned");
        returned.ReleaseExport.Set();
        Source[] sources = [stopped, empty, returned];
        var opened = sources.Select(_ => new TaskCompletionSource<ReplaySessionId>()).ToArray();
        int next = -1;
        using var restore = new ManualResetEventSlim();
        using var retry = new ManualResetEventSlim();
        var closed = new ClosedReplayCheck(storage, () => sources[++next], (cache, id, closing) =>
        {
            if (next == 0)
            {
                cache.StopSourceAcquisitionAsync(id, Stopwatch.GetTimestamp(), cause).GetAwaiter().GetResult();
                cache.ConfirmStoppedHistory(id);
            }
            opened[next].SetResult(id);
            while (!closing() && !(next == 0 && restore.IsSet) && !(next == 1 && retry.IsSet))
            {
                Thread.Sleep(10);
            }
        });
        using var handling = new ManualResetEventSlim();
        using var releaseHandler = new ManualResetEventSlim();
        var engine = new ReplayEngine(settings, profile, false, false, null, storage, closed: closed);
        Task shutdown = null;
        var capture = Field<CaptureLifecycle>(engine, "_capture");
        if (fail)
        {
            engine.CaptureStatusChanged += () =>
            {
                if (capture.Paused && !capture.Closing)
                {
                    handling.Set();
                    releaseHandler.Wait(TimeSpan.FromSeconds(8));
                }
            };
        }
        try
        {
            var before = opened[0].Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            var accepted = engine.SubmitSave(Stopwatch.GetTimestamp(), null);
            Require(accepted.Accepted && stopped.ExportEntered.Wait(4000), "No accepted pre-return export.");
            if (condition == WindowReturn.TopologyChange)
            {
                engine.Restart(environmentChange: true);
            }
            restore.Set();
            Require(opened[1].Task.Wait(2000), "The old export blocked the next source.");
            Require(!stopped.Disposed && engine.Metrics.BufferedSeconds == 2,
                "An empty replacement displaced retained history.");
            if (condition is WindowReturn.StorageStop or WindowReturn.DurableStop)
            {
                // Exercise both the coordinator's immediate fence and an
                // independent durable hold before any new usable footage.
                var admission = Field<object>(engine, "_gate");
                bool readUnderLock = false;
                int reads = 0;
                latch.BeforeReadForChecks = () =>
                {
                    reads++;
                    readUnderLock |= Monitor.IsEntered(admission);
                };
                const string Reason = "Controlled storage stop during handover.";
                if (condition == WindowReturn.StorageStop)
                {
                    storage.StopForStorageFailure(Reason);
                }
                else
                {
                    Require(engine.CanSave, "The retained timeline was already blocked before the durable stop.");
                    Require(latch.Stop(Reason, producerNeverLaunched: true).Durable && !storage.Stopped,
                        "Could not isolate the durable stop.");
                    int beforeCheck = reads;
                    bool available = engine.CanSave;
                    int beforePress = reads;
                    var denied = engine.SubmitSave(Stopwatch.GetTimestamp(), null);
                    Require(!capture.Paused && !available && !denied.Accepted && beforePress > beforeCheck &&
                        reads > beforePress && !readUnderLock && engine.Metrics.ReplayStorageSafetyHeld,
                        $"Independent hold before Pause. CanSave={available}, accepted={denied.Accepted}, " +
                        $"reads={reads - beforeCheck}, under engine lock={readUnderLock}.");
                    CheckHeldRejection(engine);
                }
                capture.Pause(true);
                var hold = storage.Hold;
                Require(hold.Held && capture.Paused && !engine.CanSave &&
                    !engine.SubmitSave(Stopwatch.GetTimestamp(), null).Accepted,
                    "Storage stop admitted retained footage.");
                CheckHeldRejection(engine);
                stopped.ReleaseExport.Set();
                var result = accepted.Completion.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                shutdown = Task.Run(engine.Dispose);
                shutdown.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Require(result.Succeeded && result.Request.SessionId == before.Value && File.Exists(result.File),
                    "A storage stop discarded an already accepted result.");
                Require(storage.Hold.Held && storage.Hold.HoldId == hold.HoldId &&
                    File.Exists(empty.ReplayInfo.Manifest), "Lost the replacement's storage protection.");
                Require(File.Exists(stopped.ReplayInfo.Manifest) &&
                    File.Exists(Path.Combine(stopped.ReplayInfo.Directory, "chunk-000000000.ts")),
                    "A storage stop during handover discarded the last confirmed recording.");
                return;
            }
            retry.Set();
            Require(opened[2].Task.Wait(2000) && !accepted.Completion.IsCompleted && !stopped.Disposed,
                "The old export blocked a usable replacement or lost ownership.");
            stopped.ReleaseExport.Set();
            var saved = accepted.Completion.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            Require(saved.Succeeded && saved.Request.SessionId == before.Value &&
                saved.Request.AfterSourceLoss == cause && File.Exists(saved.File),
                "The pre-return export lost its original session or disclosure.");
            Require(SpinWait.SpinUntil(() => stopped.Disposed, 4000), "Closed history did not retire after export.");
            if (fail)
            {
                Require(handling.Wait(4000), "The old source failure never reached the engine.");
                shutdown = Task.Run(engine.Dispose);
                Require(Field<Thread>(engine, "_worker").Join(4000) && capture.Closing,
                    "The replacement supervisor failed to stop.");
                Require(!shutdown.Wait(300), "Shutdown escaped the old session's failure handler.");
                releaseHandler.Set();
                shutdown.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                Require(storage.Hold.Held && File.Exists(stopped.ReplayInfo.Manifest) && File.Exists(saved.File),
                    "Disposal failure lost the storage hold, source evidence or accepted file.");
                return;
            }
            var fresh = engine.SubmitSave(Stopwatch.GetTimestamp(), null);
            Require(fresh.Accepted, fresh.Rejection);
            var published = fresh.Completion.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            Require(published.Succeeded && published.Request.SessionId == opened[2].Task.GetAwaiter().GetResult().Value &&
                published.Request.SessionId != before.Value && published.Request.AfterSourceLoss == null,
                "A save after return inherited the previous timeline.");
        }
        finally
        {
            stopped.ReleaseExport.Set();
            releaseHandler.Set();
            if (shutdown == null)
            {
                engine.Dispose();
            }
            else
            {
                shutdown.GetAwaiter().GetResult();
            }
        }
    }

    static void CheckTrackCoverage(string root)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "tracks")).FullName;
        var info = new ReplaySessionInfo(folder, "", 60, 20, 60, "h264_nvenc", ".ts", false, true)
        {
            TrackLayout = AudioTrackLayout.Separate
        };
        using var history = new ReplayCompletedHistory(info);
        double End(string name, byte[] bytes)
        {
            string path = Path.Combine(folder, name + ".ts");
            File.WriteAllBytes(path, bytes);
            return history.RetainedEnd(new Segment { Path = path, Start = 169d / 60, End = 171d / 60 });
        }
        // The TS uses two pictures. One AAC block per PES ends between
        // pictures, while two per PES cover the complete video interval.
        Require(End("full", ReplayTransportChecks.Fixture(separate: true, audioBlocks: 2)) == 171d / 60,
            "The complete separate-track tail was lost.");
        Require(End("short", ReplayTransportChecks.Fixture(separate: true)) == 170d / 60,
            "A separate-track tail exceeded the available samples.");
        foreach (var (name, bytes) in new[]
        {
            ("missing", ReplayTransportChecks.Fixture()),
            ("offset", ReplayTransportChecks.Fixture(separate: true, microphoneOffset: 1))
        })
        {
            try
            {
                End(name, bytes);
            }
            catch (IOException)
            {
                continue;
            }
            throw new IOException("Invalid second audio track accepted: " + name);
        }
    }

    static void CheckSilentWindowTail(string root, bool damaged)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, damaged ? "invalid-window" : "silent-window")).FullName;
        var info = new ReplaySessionInfo(folder, Path.Combine(folder, "segments.csv"), 60, 20, 60,
            "h264_nvenc", ".ts", false, false);
        byte[] tail = ReplayTransportChecks.Fixture(silentWindow: true);
        File.WriteAllBytes(Path.Combine(folder, "chunk-000000000.ts"), [1, 2]);
        File.WriteAllBytes(Path.Combine(folder, "chunk-000000001.ts"), damaged ? tail[..188] : tail);
        File.WriteAllText(info.Manifest, "chunk-000000000.ts,0,2.783333\nchunk-000000001.ts,2.783333,2.816667\n");
        using var cache = new ReplayCache();
        var id = cache.RegisterSession(new ReplayAudioTrackChecks.GeneratedSource(info, folder, null, true));
        cache.StopWindowAcquisitionAsync(id, Stopwatch.GetTimestamp()).GetAwaiter().GetResult();
        var expected = damaged ? ReplayHistoryConfirmation.Unverified : ReplayHistoryConfirmation.Available;
        Require(cache.ConfirmStoppedHistory(id) == expected &&
            cache.GetStatus(id).BufferedSeconds == (damaged ? 0 : 169d / 60),
            "Silent window loss did not use the verified picture boundary.");
    }

    static void CheckStoppedTail(string root, bool twoFailures)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, twoFailures ? "both-tails" : "last-tail")).FullName;
        var info = new ReplaySessionInfo(folder, Path.Combine(folder, "segments.csv"), 60, 20, 60, "h264_nvenc", ".ts", false, true)
        {
            TrackLayout = AudioTrackLayout.Separate
        };
        // Only the two most recent rows may establish a boundary. This
        // fixture checks metadata admission, never an actual media export.
        byte[] complete = ReplayTransportChecks.Fixture(separate: true, audioBlocks: 2);
        byte[] incomplete = ReplayTransportChecks.Fixture();
        File.WriteAllBytes(Path.Combine(folder, "chunk-000000000.ts"), complete);
        File.WriteAllBytes(Path.Combine(folder, "chunk-000000001.ts"), twoFailures ? incomplete : complete);
        File.WriteAllBytes(Path.Combine(folder, "chunk-000000002.ts"), incomplete);
        File.WriteAllText(info.Manifest, "chunk-000000000.ts,0,2.816667\n" +
            "chunk-000000001.ts,2.816667,2.85\nchunk-000000002.ts,2.85,3\n");
        using var cache = new ReplayCache();
        var id = cache.RegisterSession(new ReplayAudioTrackChecks.GeneratedSource(info, folder, null, true));
        cache.StopSourceAcquisitionAsync(id, Stopwatch.GetTimestamp(), null).GetAwaiter().GetResult();
        var expected = twoFailures ? ReplayHistoryConfirmation.Unverified : ReplayHistoryConfirmation.Available;
        Require(cache.ConfirmStoppedHistory(id) == expected &&
            cache.GetStatus(id).BufferedSeconds == (twoFailures ? 0 : 2.85),
            "The closed timeline crossed an unverified audio boundary.");
        Require(cache.ConfirmStoppedHistory(id) == expected, "Another confirmation changed the sealed timeline.");
    }

    static ReplayEngine OpenClosedDisplay(string profile, ReplayStorageCoordinator storage, out ReplayCache cache)
    {
        var settings = new Settings { SystemAudio = false, OutputDirectory = Path.Combine(profile, "output") };
        Directory.CreateDirectory(settings.OutputDirectory);
        // No next source. Join the supervisor so it cannot launch or consume a reset.
        var closed = new ClosedReplayCheck(storage, () => null, (_, _, _) => { });
        var engine = new ReplayEngine(settings, profile, false, false, null, storage, closed: closed);
        try
        {
            Require(Field<Thread>(engine, "_worker").Join(4000), "Controlled supervisor did not finish.");
            cache = Field<ReplayCache>(engine, "_replays");
            return engine;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    enum DisplayEvent
    {
        Topology,
        VideoStall,
        AudioFailure,
        ObservedExit,
        ExitDuringPoll
    }

    static void CheckDisplayNotice(string root, DisplayEvent change)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "notice-" + change)).FullName;
        using var storage = new ReplayStorageCoordinator(
            new ReplayStorageStopLatch(profile, ProfileOwnership.RootDirectory),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory));
        using var engine = OpenClosedDisplay(profile, storage, out var cache);
        var source = CompletedSource(profile);
        source.ReleaseExport.Set();
        var id = cache.RegisterSession(source);
        var capture = Field<CaptureLifecycle>(engine, "_capture");
        const BindingFlags Methods = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(ReplayEngine).GetMethod("AttachReplay", Methods).Invoke(engine, [id, null]);
        Require(capture.TryBeginAttempt("Starting", out _) && engine.CanSave, "Missing initial display history.");
        var begin = typeof(ReplayEngine).GetMethod("BeginDisplayLossAsync", Methods);
        var retain = typeof(ReplayEngine).GetMethod("RetainDisplay", Methods);
        if (change == DisplayEvent.ExitDuringPoll)
        {
            var exit = AttachTestProcess(engine, publishReady: true);
            Task drain = null;
            void BeginDrain()
            {
                // Cross the real cutoff during the worker's exit notification.
                // The supervisor cannot confirm history until this read returns.
                engine.CaptureStatusChanged -= BeginDrain;
                drain = (Task)begin.Invoke(engine, [id, null, false]);
            }
            engine.CaptureStatusChanged += BeginDrain;
            exit();
            int before = source.SegmentReads;
            var reply = engine.ReadReplayStatus();
            Require(drain != null && source.FrozenQpc.HasValue && reply.Interruption?.RecoveryWarningId != null &&
                source.SegmentReads == before + 1 && !reply.CanSave && reply.Replay.EligibleSeconds == 0 &&
                reply.Metrics.BufferedSeconds == 0 && !engine.CanSave,
                $"Cutoff during worker poll. Save={reply.CanSave}, eligible={reply.Replay.EligibleSeconds}, frozen={source.FrozenQpc.HasValue}.");
            Require((bool)retain.Invoke(engine, [id, drain]), "The supervisor could not confirm the stopped display.");
            var confirmed = engine.ReadReplayStatus();
            Require(confirmed.CanSave && confirmed.Replay.EligibleSeconds == 2 && confirmed.Metrics.BufferedSeconds == 2,
                "The next worker reply failed to expose the confirmed history.");
            return;
        }
        long earliestQpc = Stopwatch.GetTimestamp();
        long latestQpc = long.MaxValue;
        long reset = 0;
        if (change == DisplayEvent.Topology)
        {
            engine.Restart(environmentChange: true);
            latestQpc = Stopwatch.GetTimestamp();
            reset = capture.ResetRequest;
            engine.Restart(environmentChange: true);
            Require(reset != capture.ResetRequest, "The second display change was not delivered.");
        }
        if (change == DisplayEvent.ObservedExit)
        {
            (earliestQpc, latestQpc) = ObserveProducerExit(engine);
            bool blocked = false;
            try
            {
                engine.HoldInterruptedReplayForRepair();
            }
            catch (InvalidOperationException)
            {
                blocked = true;
            }
            Require(blocked, "Repair could retire history before the supervisor confirmed the exit.");
        }
        bool observed = false, offered = false, accepted = false, cutoff = false;
        engine.CaptureStatusChanged += () =>
        {
            if (observed || capture.ReadCaptureStatus().Phase != CapturePhase.Recovering)
            {
                return;
            }
            observed = true;
            cutoff = source.FrozenQpc >= earliestQpc && source.FrozenQpc <= latestQpc;
            offered = engine.CanSave;
            accepted = engine.SubmitSave(Stopwatch.GetTimestamp(), null).Accepted;
        };
        string reason = change switch
        {
            DisplayEvent.Topology or DisplayEvent.ObservedExit => null,
            DisplayEvent.VideoStall => "Display unavailable.",
            _ => "Audio pipe failed."
        };
        var stopping = (Task)begin.Invoke(engine, [id, reason, change == DisplayEvent.VideoStall]);
        Require(stopping != null && observed && cutoff && !offered && !accepted,
            $"Display loss during notification. Observed={observed}, frozen={cutoff}, offered={offered}, accepted={accepted}.");
        Require((bool)retain.Invoke(engine, [id, stopping]), "No confirmed display history.");
        if (change == DisplayEvent.Topology)
        {
            Require(capture.AcknowledgeUnavailableEnvironmentChange(capture.ResetRequest),
                "Loss consumed a pending display change.");
        }
        var save = engine.SubmitSave(Stopwatch.GetTimestamp(), null);
        var expected = change == DisplayEvent.VideoStall ? ReplaySourceLoss.Display : ReplaySourceLoss.Interruption;
        Require(save.Accepted && save.Completion.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult() is
            { Succeeded: true, Request.AfterSourceLoss: { } cause } && cause == expected,
            "The confirmed save omitted the interruption or named the wrong cause.");
    }

    static void CheckDisplayDrain(string root, bool environment)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "drain-" + environment)).FullName;
        using var storage = new ReplayStorageCoordinator(
            new ReplayStorageStopLatch(profile, ProfileOwnership.RootDirectory),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory));
        using var engine = OpenClosedDisplay(profile, storage, out var cache);
        var source = CompletedSource(profile, () => engine.Restart(environment));
        var id = cache.RegisterSession(source);
        var retain = typeof(ReplayEngine).GetMethod("RetainDisplay", BindingFlags.Instance | BindingFlags.NonPublic);
        var stopping = cache.StopSourceAcquisitionAsync(id, Stopwatch.GetTimestamp(), ReplaySourceLoss.Display);
        bool kept = (bool)retain.Invoke(engine, [id, stopping]);
        Require(kept == environment && source.Stopped, "Incorrect retention across a reset during display loss.");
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
        var capture = Field<CaptureLifecycle>(engine, "_capture");
        engine.Restart(environmentChange: true);
        Require(SpinWait.SpinUntil(() => queried.IsSet || !capture.RestartPending, TimeSpan.FromSeconds(5)),
            "Paused supervisor did not finish the environment reset.");
        Require(!queried.IsSet && capture.ReadCaptureStatus() is { Phase: CapturePhase.Paused, Ready: false },
            "Paused environment reset depended on window discovery.");
    }

    static void CheckResumeBeforeDiscovery()
    {
        var capture = new CaptureLifecycle(true, _ => { });
        var before = capture.ReadSupervisorRequest();
        capture.Pause(false);
        Require(before.Paused && before.Reset == 0, "Resume changed the earlier paused poll.");
        capture.CompleteReset(before.Reset);
        var resumed = capture.ReadSupervisorRequest();
        Require(!resumed.Paused && resumed.Reset != 0, "The next poll did not observe Resume.");
        capture.DiscoveryFailed(resumed.Reset, "Resume failed");
        Require(capture.ReadCaptureStatus() is
            { Phase: CapturePhase.Recovering, Ready: false, Message: "Resume failed" } &&
            capture.ResetRequest == resumed.Reset, "A discovery failure lost the pending Resume.");
    }

    static void CheckDiscoveryCommands()
    {
        var capture = new CaptureLifecycle(false, _ => { });
        long start = capture.ResetRequest;
        capture.Restart();
        long restart = capture.ResetRequest;
        capture.DiscoveryFailed(start, "Obsolete start");
        Require(capture.ReadCaptureStatus().Phase == CapturePhase.Starting && capture.ResetRequest == restart,
            "An old discovery failure consumed a newer restart.");
        capture.DiscoveryFailed(restart, "Retry pending");
        Require(capture.ReadCaptureStatus() is { Phase: CapturePhase.Recovering, Ready: false } &&
            capture.ResetRequest == restart, "A discovery failure consumed its pending restart.");
        capture.Pause(true);
        capture.DiscoveryFailed(restart, "Obsolete restart");
        Require(capture.ReadCaptureStatus().Phase == CapturePhase.Paused, "A discovery failure overrode Pause.");
        capture.Pause(false);
        long resume = capture.ResetRequest;
        Require(capture.TryBeginAttempt("Starting", out var attempt), "Could not start a later attempt.");
        capture.DiscoveryFailed(resume, "Obsolete resume");
        capture.DiscoveryFailed(start, "During active attempt");
        Require(capture.IsCurrent(attempt) && capture.ReadCaptureStatus().Phase == CapturePhase.Starting,
            "An obsolete discovery failure interrupted a current attempt.");
        capture.Close();
        capture.DiscoveryFailed(capture.ResetRequest, "During shutdown");
        Require(capture.ReadCaptureStatus().Phase == CapturePhase.Stopped, "A discovery failure overrode shutdown.");
    }

    static void CheckDiscovery(string root, bool resume)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, resume ? "resume-window" : "start-window")).FullName;
        const string Failure = "Window discovery failed.";
        using var attempted = new ManualResetEventSlim();
        var settings = new Settings { CaptureMode = "window", SystemAudio = false, OutputDirectory = profile };
        var timer = new System.Diagnostics.Stopwatch();
        using var retried = new ManualResetEventSlim();
        WindowTargetSnapshot Discover()
        {
            if (!timer.IsRunning && !retried.IsSet)
            {
                timer.Start();
                attempted.Set();
                throw new IOException(Failure);
            }
            timer.Stop();
            retried.Set();
            return new WindowTargetSnapshot { Phase = CapturePhase.TargetMinimized, Reason = "Minimized" };
        }
        using var engine = new ReplayEngine(settings, profile, resume, false, Discover);
        if (resume)
        {
            engine.Pause(false);
        }
        var capture = Field<CaptureLifecycle>(engine, "_capture");
        Require(attempted.Wait(TimeSpan.FromSeconds(5)), "No initial window query.");
        bool reported = SpinWait.SpinUntil(() => capture.ReadCaptureStatus() is
            { Phase: CapturePhase.Recovering, Ready: false, Message: Failure } && !retried.IsSet, TimeSpan.FromSeconds(1));
        Require(retried.Wait(TimeSpan.FromSeconds(6)), "No retry after window discovery failed.");
        Require(timer.Elapsed >= TimeSpan.FromSeconds(1.8),
            $"Skipped the discovery retry delay ({timer.Elapsed.TotalMilliseconds:F0} ms).");
        Require(reported, "The first discovery error was not visible during the retry wait.");
        Require(SpinWait.SpinUntil(() => capture.ReadCaptureStatus() is { Phase: CapturePhase.TargetMinimized, Ready: false },
            TimeSpan.FromSeconds(2)), "Resume did not observe the unavailable target.");
    }

    static void CheckDiscoveryRestart(string root)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "restart-window")).FullName;
        var settings = new Settings { CaptureMode = "window", SystemAudio = false, OutputDirectory = profile };
        int queries = 0;
        WindowTargetSnapshot Discover()
        {
            if (++queries == 1)
            {
                throw new IOException("Controlled discovery failure.");
            }
            return new WindowTargetSnapshot { Phase = CapturePhase.TargetMinimized, Reason = "Minimized" };
        }

        using var engine = new ReplayEngine(settings, profile, true, false, Discover);
        var capture = Field<CaptureLifecycle>(engine, "_capture");
        engine.Pause(false);
        Require(SpinWait.SpinUntil(() => capture.ReadCaptureStatus().Phase == CapturePhase.Recovering,
            TimeSpan.FromSeconds(5)), "No discovery failure during Resume.");
        engine.Restart();
        Require(SpinWait.SpinUntil(() => capture.ReadCaptureStatus() is
            { Phase: CapturePhase.TargetMinimized, Ready: false } && !capture.RestartPending,
            TimeSpan.FromMilliseconds(1500)), "A newer restart waited for the failed Resume.");
    }

    internal static int Run(string root)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Fresh retirement evidence root required.");
        }
        Directory.CreateDirectory(root);
        string previousAuthority = ProfileOwnership.RootDirectory, previousLog = Log.DirectoryPath;
        var results = new List<object>(); int failed = 0;
        try
        {
            ProfileOwnership.RootDirectory = Path.Combine(root, "authority"); Log.DirectoryPath = root;
            void Check(string name, Action run)
            {
                try
                {
                    run();
                    results.Add(new { name, passed = true });
                }
                catch (Exception error)
                {
                    failed++;
                    Console.Error.WriteLine($"Retirement check failed: {name}");
                    results.Add(new { name, passed = false, error = error.ToString() });
                }
            }
            Check("retained-separate-audio", () => CheckTrackCoverage(root));
            Check("silent-window-tail", () => CheckSilentWindowTail(root, false));
            Check("invalid-window-tail", () => CheckSilentWindowTail(root, true));
            Check("previous-verified-tail", () => CheckStoppedTail(root, false));
            Check("no-verified-tail", () => CheckStoppedTail(root, true));
            Check("exit-before-repair", () => CheckDisplayNotice(root, DisplayEvent.ObservedExit));
            Check("cutoff-during-worker-poll", () => CheckDisplayNotice(root, DisplayEvent.ExitDuringPoll));
            Check("exit-before-pause", () => CheckPausedHistory(root, ReplaySourceLoss.Interruption));
            Check("display-loss-callback", () => CheckDisplayNotice(root, DisplayEvent.VideoStall));
            Check("audio-failure-without-display-loss", () => CheckDisplayNotice(root, DisplayEvent.AudioFailure));
            Check("two-changes-before-display-drain", () => CheckDisplayNotice(root, DisplayEvent.Topology));
            Check("display-drain-environment", () => CheckDisplayDrain(root, true));
            Check("display-drain-explicit", () => CheckDisplayDrain(root, false));
            Check("bounded-retirement-without-exports", () => CheckBoundedRetirement(root));
            Check("window-return-with-accepted-export", () => CheckWindowReturn(root, WindowReturn.Normal));
            Check("window-return-after-producer-failure", () => CheckWindowReturn(root, WindowReturn.ProducerFailure));
            Check("window-return-with-display-change", () => CheckWindowReturn(root, WindowReturn.TopologyChange));
            Check("window-return-with-disposal-failure", () => CheckWindowReturn(root, WindowReturn.DisposalFailure));
            Check("empty-return-with-storage-stop", () => CheckWindowReturn(root, WindowReturn.StorageStop));
            Check("empty-return-with-durable-stop", () => CheckWindowReturn(root, WindowReturn.DurableStop));
            Check("paused-window-reset-without-discovery", () => CheckPausedWindow(root));
            Check("window-discovery-command-precedence", CheckDiscoveryCommands);
            Check("resume-before-window-discovery", CheckResumeBeforeDiscovery);
            Check("resume-window-discovery-backoff", () => CheckDiscovery(root, resume: true));
            Check("startup-window-discovery-backoff", () => CheckDiscovery(root, resume: false));
            Check("restart-interrupts-discovery-backoff", () => CheckDiscoveryRestart(root));
            Check("pause-transient-manifest", () => CheckPausedHistory(root, null, ReadFailure.First));
            Check("pause-transient-status", () => CheckPausedHistory(root, null, ReadFailure.Second));
            Check("pause-persistent-manifest", () => CheckPausedHistory(root, null, ReadFailure.Persistent));
            Check("pause-durable-stop", () => CheckPausedHistory(root, ReplaySourceLoss.Window, durableHold: true));
            Check("pause-during-window-reset", () => CheckPausedHistory(root, ReplaySourceLoss.Window, pendingReset: true));
            Check("pause-during-display-reset", () => CheckPausedHistory(root, ReplaySourceLoss.Display, pendingReset: true));
            foreach (var loss in new ReplaySourceLoss?[] { null, ReplaySourceLoss.Display, ReplaySourceLoss.Window })
            {
                string name = "paused-history-" + (loss?.ToString() ?? "active");
                Check(name, () => CheckPausedHistory(root, loss));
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
                var cache = Field<ReplayCache>(engine, "_replays");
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
                    Require(source.Disposed && Field<Thread>(engine, "_worker").IsAlive, "Supervisor did not retain a live paused worker after draining.");
                    Require(latch.Read().Held == (stage != FailureStage.None), "Only failed retirement should latch a storage hold.");
                    Require(File.Exists(original) == (stage != FailureStage.None), "Failed session originals must survive; healthy retirement must still clean up.");
                }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    source.ReleaseExport.Set();
                    try { engine.Dispose(); } catch (Exception ex) { failure ??= ex; }
                }
                if (failure != null)
                {
                    failed++;
                }
                results.Add(new { name = Diagnostic(stage) ?? "normal-retirement", failExport, passed = failure == null, error = failure?.ToString() });
            }
        }
        finally { ProfileOwnership.RootDirectory = previousAuthority; Log.DirectoryPath = previousLog; }
        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { result = failed == 0 ? "passed" : "failed", failed, results,
            effects = "Isolated authority, synthetic transport metadata, paused and resumed supervisors with controlled providers, exports and retirement failures. No live capture, engine child, audio devices, model activation, user settings/startup or installation." }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Retirement checks: {results.Count - failed}/{results.Count} passed."); return failed == 0 ? 0 : 1;
    }
    static void Require(bool yes, string reason)
    {
        if (!yes)
        {
            throw new IOException(reason);
        }
    }
}
