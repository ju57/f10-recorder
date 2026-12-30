using System.Diagnostics;

namespace F10Recorder;

// Owns only capture's future growth. Accepted exports retain their independent
// reservations and source lifetime in ReplayCache. No unmeasured allowance is
// substituted for missing empirical capture evidence.
internal sealed class ReplayStorageCoordinator : IDisposable
{
    internal const int MaximumObservationGapMilliseconds = ReplayCapacityPolicy.CoverageMilliseconds;
    readonly ReplayStorageStopLatch latch;
    readonly ReplayVolumeReservations reservations;
    readonly ReplayFiles files;
    internal IBoundedWorker Bounded { get; }
    readonly Func<ReplayPlaybackKey, ReplayCalibrationAvailability> catalog;
    internal ReplayQualificationBinding SourceQualification
    {
        get;
    }
    readonly Func<ReplayReferenceModel, string, bool> applicable;
    readonly object gate = new();
    readonly object _guardPublication = new();
    readonly ManualResetEventSlim finish = new(false);
    volatile ReplayStorageCaptureGuard _guard;
    ReplayReferenceModel armedModel;
    ReplayProducerProof producer;
    string scope, directory, destination;
    Action requestStop;
    Thread watcher;
    ReplayCapacityObservation<ReplayStorageAssessment> observation;
    long lastFresh;
    bool claimHeld, completing, producerAbsenceConfirmed;
    bool sealing;
    internal Action BeforeClosureForChecks;
    internal Action AfterHoldSampleForChecks;
    volatile ReplayStorageAssessment assessment;
    // Publish the stopped flag, cause and guard ID together. Null means idle
    // (consult the durable latch), and a non-held value means we own the guard.
    volatile ReplayStorageHold _localHold;
    internal event Action<string> Warning;
    internal bool Stopped => _localHold?.Held == true;
    internal ReplayVolumeReservations CreateExportReservations() => reservations.CreatePeer();
    internal bool CapturePending
    {
        get
        {
            lock (gate)
            {
                return _guard != null || completing;
            }
        }
    }

    internal ReplayStorageHold Hold
    {
        get
        {
            var current = _localHold;
            AfterHoldSampleForChecks?.Invoke();
            if (current != null)
            {
                return current;
            }

            // An idle poll can span the next launch. Read the durable record
            // only while no capture owns it. Active and stopped polls must
            // never wait behind a stalled storage query.
            lock (_guardPublication)
            {
                return _localHold ?? latch.Read();
            }
        }
    }

    internal ReplayStorageCoordinator(ReplayStorageStopLatch latch, ReplayVolumeReservations reservations,
        ReplayFiles files = null, Func<ReplayCalibrationAvailability> catalog = null,
        Func<ReplayReferenceModel, string, bool> applicable = null,
        Func<ReplayPlaybackKey, ReplayCalibrationAvailability> playbackCatalog = null,
        ReplayQualificationBinding qualification = null, IBoundedWorker bounded = null)
    {
        this.latch = latch;
        this.reservations = reservations;
        this.files = files ?? new ReplayFiles();
        producerAbsenceConfirmed = !latch.Read().Held;
        if (qualification != null && (catalog != null || playbackCatalog != null || applicable != null))
        {
            throw new ArgumentException("Private qualification requires the standard storage checks.");
        }
        SourceQualification = qualification;
        Bounded = bounded;
        this.catalog = playbackCatalog ?? (catalog == null ? null : _ => catalog());
        this.applicable = applicable ??
            ((model, path) => ReplayCalibrationCatalog.IsApplicableToDestination(model, path));
    }
    internal WindowCanvas LaunchCanvas(WindowTargetSnapshot target)
    {
        if (target?.Available == true)
        {
            return WindowReplayProfile.ClientCanvas(target) ?? throw new IOException(WindowReplayProfile.SizeMessage);
        }
        // While waiting for selection this is only a storage preflight.
        // The live producer must always resolve and verify the actual client.
        return SourceQualification is WindowReceiptBinding selected ? selected.Canvas : WindowCanvas.FullHd;
    }

    internal static void RequireBoundedProfile(IBoundedWorker worker, ReplayPlaybackKey key, bool window)
    {
        string endpoint = worker.PlaybackEndpoint;
        if (!window || endpoint != null && string.IsNullOrWhiteSpace(endpoint)
            || key != new ReplayPlaybackKey(1, endpoint != null, endpoint ?? ""))
        {
            throw new IOException("Private capture profile changed.");
        }
    }

    ReplayCalibrationAvailability Qualification(ReplayPlaybackKey key, bool window)
    {
        if (Bounded != null)
        {
            RequireBoundedProfile(Bounded, key, window);
            return new(null, "Private functional run, no calibration.");
        }
        if (!window && key.Canvas != WindowCanvas.FullHd)
        {
            return new(null, "Selected-window evidence cannot qualify a display.");
        }
        if (window && key.TrackLayout == AudioTrackLayout.Separate)
        {
            return new(null, "Window recording has no separate audio storage measurement.");
        }
        var result = catalog?.Invoke(key) ?? ReplayCalibrationCatalog.LoadForSource(key, window, SourceQualification);
        if (result.Model is not { } model)
        {
            return result;
        }
        // Only the isolated calibration controller supplies an in-memory
        // training binding. The ordinary catalog must have a complete receipt.
        if (key.TrackLayout == AudioTrackLayout.Separate && model.Playback?.Key != key
            && !(catalog != null && model.Playback == null && model.Training?.Key == key))
        {
            return new(null, "Separate audio requires a matching two-track storage measurement.");
        }
        if ((model.WindowProfile != null) != window)
        {
            return new(null, "Capture evidence belongs to a different source.");
        }
        if (window && model.WindowProfile.Canvas != key.Canvas)
        {
            return new(null, "Selected-window evidence belongs to another window size.");
        }
        if (model.ReplayMinutes != key.Minutes
            || ((model.Playback?.Key ?? model.Training?.Key) is { } bound ? bound != key : !key.Audio))
        {
            return new(null, "Calibration belongs to another replay duration or playback profile.");
        }
        if (window && (model.Playback != null || model.Training != null || string.IsNullOrEmpty(key.Endpoint)
            || model.WindowProfile.EndpointHash != ReplayReferenceModel.Hash(key.Endpoint)))
        {
            return new(null, "Selected-window evidence belongs to another playback device.");
        }
        return result;
    }
    ReplayCaptureHeadroom Headroom(ReplayReferenceModel model, string actualScope, string cache, string output)
    {
        if (model?.CaptureHeadroom == null || actualScope != model.Scope
            || !applicable(model, cache) || !applicable(model, output))
        {
            return null;
        }
        return model.CaptureHeadroom;
    }
    ReplayStorageAssessment Observe(string cache, ReplayCaptureHeadroom headroom, string excludeOwner = null)
    {
        var capacity = reservations.ObserveUnreserved(cache, files, excludeOwner);
        return ReplayStorageSafety.Assess(new(capacity.Volume, capacity.AllocationUnit, capacity.Bytes), headroom);
    }
    ReplayCalibrationAvailability CheckBuild(ReplayPlaybackKey key, bool window)
    {
        var qualification = Qualification(key, window);
        if (qualification.BuildProblem == ReplayBuildProblem.None)
        {
            return qualification;
        }
        Log.Write(qualification.Reason);
        throw new IOException(qualification.BuildProblem switch
        {
            ReplayBuildProblem.MissingPackage => qualification.Reason,
            ReplayBuildProblem.MissingProof => "Verify the original recorder build before reusing replay storage measurements.",
            _ => "Revalidate replay storage for this recorder version."
        });
    }
    // This nonmedia preflight deliberately precedes Commit, dependency discovery,
    // audio metadata and probing. Actual scope is checked again before acquisition.
    internal void RequireAdmission(string cache, string output, Settings settings = null,
        WindowCanvas canvas = WindowCanvas.FullHd)
    {
        var key = settings == null ? ReplayPlaybackKey.Legacy(5) : ReplayPlaybackKey.From(settings, canvas);
        bool window = settings?.CaptureMode == "window";
        if (Bounded != null)
        {
            Bounded.Validate(settings, cache, canvas);
            RequireBoundedProfile(Bounded, key, window);
            var sample = Observe(cache, Bounded.Headroom(cache, output));
            if (!sample.SafeToResume)
            {
                throw new IOException(sample.Reason);
            }
            return;
        }
        var qualification = CheckBuild(key, window);
        var model = qualification.Model;
        if (model == null && SourceQualification is WindowReceiptBinding)
        {
            throw new IOException("Capture requires matching private window calibration. Verify the selected receipt and playback device.");
        }
        if ((!key.Audio || key.TrackLayout == AudioTrackLayout.Separate) && model == null)
        {
            throw new IOException("Capture requires qualified capture headroom. " + qualification.Reason);
        }
        if (model?.CaptureHeadroom == null || settings != null
            && !(window ? WindowReplayProfile.Matches(settings) :
                ReplayReferenceModel.ReferenceVideoSettings(settings)))
        {
            throw new IOException("Capture requires qualified capture headroom; this recording profile is unmeasured.");
        }
        if (!applicable(model, cache) || !applicable(model, output))
        {
            throw new IOException("Capture requires a qualified model matching the current cache and output volumes.");
        }
        var result = Observe(cache, model.CaptureHeadroom);
        if (!result.SafeToResume)
        {
            throw new IOException(result.Reason);
        }
        if (model.Measurement is { } origin)
        {
            Log.Write($"Replay storage reused receipt {origin.ReceiptHash} from {origin.Exporter}. " +
                $"Storage compatibility verified. Current exporter {ReplayReferenceModel.ExporterIdentity}.");
        }
    }
    // Changing the selected endpoint changes the measured scope. Reject an
    // unqualified switch before tearing down the user's current replay history.
    internal ReplayReferenceModel RequirePlaybackModel(ReplayQualificationContext active, Settings next,
        bool waitingForWindow,
        WindowCanvas canvas = WindowCanvas.FullHd)
    {
        var key = ReplayPlaybackKey.From(next, canvas);
        if ((active == null && !waitingForWindow) || (key.Audio && string.IsNullOrEmpty(key.Endpoint)))
        {
            throw new IOException("Cannot verify the playback change while capture is starting. Current settings are unchanged.");
        }
        bool window = next.CaptureMode == "window";
        var model = CheckBuild(key, window).Model;
        if (model == null || window && !WindowReplayProfile.Matches(next))
        {
            throw new IOException("This audio setting lacks matching recording storage measurements. Current settings are unchanged.");
        }
        return model;
    }
    internal void RequirePlaybackChange(ReplayQualificationContext active, Settings next, bool waitingForWindow = false,
        WindowCanvas canvas = WindowCanvas.FullHd)
    {
        var model = RequirePlaybackModel(active, next, waitingForWindow, canvas);
        var key = ReplayPlaybackKey.From(next, canvas);
        bool window = next.CaptureMode == "window";
        var proposed = window ? CaptureSession.WindowReferenceRecipe(key)
            : CaptureSession.ReferenceRecipe(key, Native.PrimaryOutputIndex());
        string expected = window ? WindowReplayProfile.FromContext(proposed)?.Scope(key.Minutes)
            : proposed.Scope(ReplayReferenceModel.ExporterIdentity, key.Minutes);
        using var audio = key.Audio ? new LoopbackAudio(key.Endpoint) : null;
        if (audio != null && !audio.MatchesStream(proposed.SampleRate, proposed.Channels, 8, proposed.FfmpegFormat)
            || expected == null || expected != model.Scope)
        {
            throw new IOException("This audio setting lacks matching recording storage measurements. Current settings are unchanged.");
        }
    }
    internal void RequireResume(string cache, string output, int replayMinutes = 5) =>
        RequireResume(cache, output, ReplayPlaybackKey.Legacy(replayMinutes));
    internal void RequireResume(string cache, string output, ReplayPlaybackKey key, bool window = false)
    {
        var model = CheckBuild(key, window).Model;
        if (model?.CaptureHeadroom == null)
        {
            throw new IOException("Resume requires qualified capture headroom; this recording profile is unmeasured.");
        }
        if (!producerAbsenceConfirmed && !CapturePending && latch.ProducerAbsenceConfirmed())
        {
            var held = latch.Read();
            if (held.HoldId == null)
            {
                throw new IOException("Recovered capture hold identity is unavailable.");
            }
            reservations.Release(held.HoldId);
            producerAbsenceConfirmed = true;
        }
        if (!producerAbsenceConfirmed)
        {
            throw new IOException("Resume requires confirmed absence of the previous capture producer; restart alone does not establish that proof.");
        }
        if (CapturePending)
        {
            CompleteCapture(true);
        } // Retry only an already confirmed closure.
        if (CapturePending)
        {
            throw new IOException("Capture growth closure remains unconfirmed; its claim and hold are retained.");
        }
        if (!applicable(model, cache) || !applicable(model, output))
        {
            throw new IOException("Resume requires a qualified model matching the current cache and output volumes.");
        }
        var result = Observe(cache, model.CaptureHeadroom);
        if (!result.SafeToResume)
        {
            throw new IOException(result.Reason);
        }
    }
    internal void BeginCapture(string actualScope, string cache, string output, Action stop,
        bool explicitResume = false, ReplayProducerProof producerProof = null,
        int replayMinutes = 5, ReplayPlaybackKey? playback = null, string expectedRevision = null, bool window = false)
    {
        lock (gate)
        {
            if (_guard != null || completing || observation != null)
            {
                throw new IOException("Wait for the previous capture, capacity observer and accepted replay save to stop.");
            }
            scope = actualScope;
            directory = cache;
            destination = output;
            requestStop = stop;
            var key = playback ?? ReplayPlaybackKey.Legacy(replayMinutes);
            if (Bounded != null && key.Minutes != replayMinutes)
            {
                throw new IOException("Private capture profile changed.");
            }
            var qualification = Qualification(key, window);
            if (expectedRevision != null && qualification.Model?.Revision != expectedRevision)
            {
                const string reason = "Storage measurements changed before capture launch.";
                Stop(reason);
                throw new IOException(reason);
            }
            if (qualification.Model != null && qualification.Model.ReplayMinutes != replayMinutes)
            {
                throw new IOException("Capture calibration belongs to another replay duration.");
            }
            var headroom = Bounded == null ? Headroom(qualification.Model, scope, directory, destination)
                : Bounded.Headroom(directory, destination);
            if ((window || key.TrackLayout == AudioTrackLayout.Separate) && headroom == null)
            {
                string reason = window ? "Selected-window capture does not match qualified storage evidence."
                    : "Separate audio capture does not match qualified storage evidence.";
                Stop(reason);
                throw new IOException(reason);
            }
            var held = latch.Read();
            ReplayStorageAssessment resume = null;
            if (held.Held)
            {
                if (!explicitResume)
                {
                    throw new IOException(held.Reason);
                }
                if (!producerAbsenceConfirmed)
                {
                    throw new IOException("Previous capture producer absence remains unconfirmed.");
                }
                resume = Observe(directory, headroom);
                if (!resume.SafeToResume)
                {
                    throw new IOException("Resume rejected: " + resume.Reason);
                }
            }
            lock (_guardPublication)
            {
                var armed = held.Held ? latch.BeginCaptureGuardAfterSafeResume(resume) : latch.BeginCaptureGuard();
                _guard = armed.Guard;
                if (_guard == null)
                {
                    _localHold = armed.Hold;
                    throw new IOException(armed.Hold.Reason);
                }
                _localHold = new(false, null, true);
            }
            producerAbsenceConfirmed = false;
            try
            {
                producer = producerProof;
                if (producer != null)
                {
                    latch.RecordProducer(_guard.HoldId, producer);
                }
                assessment = Observe(directory, headroom);
                if (assessment.ShouldStop)
                {
                    throw new IOException(assessment.Reason);
                }
                armedModel = headroom == null ? null : qualification.Model;
                if (headroom != null)
                {
                    reservations.Update(_guard.HoldId,
                        [new(Path.Combine(directory, "capture-growth-" + _guard.HoldId), directory,
                        headroom.Volume, headroom.AllocationUnit,
                        checked(headroom.PollGrowthBytes + headroom.StopGrowthBytes),
                        ReplayVolumeClaimKind.UnmaterializedGrowth)], files, producer);
                    claimHeld = true;
                    assessment = Observe(directory, headroom, _guard.HoldId);
                    if (assessment.ShouldStop)
                    {
                        throw new IOException(assessment.Reason);
                    }
                }
                lastFresh = Stopwatch.GetTimestamp();
                // Bind every asynchronous result to this exact capture. All
                // metadata I/O, including catalog and durable-guard reads, runs
                // outside the lock used to request a stop.
                var captureModel = armedModel;
                string captureScope = scope, cachePath = directory, outputPath = destination, holdId = _guard.HoldId;
                string excluded = claimHeld ? holdId : null;
                observation = new(() =>
                {
                    var current = Qualification(key, window);
                    if (captureModel != null && (!captureModel.SameMeasurement(current.Model)
                        ||
                            Headroom(current.Model, captureScope, cachePath,
                            outputPath) != captureModel.CaptureHeadroom))
                    {
                        throw new IOException("Qualified capture headroom changed or was withdrawn during capture.");
                    }
                    var currentHold = latch.Read();
                    if (!currentHold.Held || currentHold.HoldId != holdId)
                    {
                        throw new IOException("The durable capture storage guard changed or became unavailable.");
                    }
                    return Observe(cachePath, Bounded == null ? captureModel?.CaptureHeadroom
                        : Bounded.Headroom(cachePath, outputPath), excluded);
                });
            }
            catch (Exception ex)
            {
                Stop(ex.Message);
                throw new IOException("Capture storage admission failed: " + ex.Message, ex);
            }
        }
    }
    internal void SealProducer(ReplayProducerProof proof)
    {
        ReplayStorageCaptureGuard owner;
        bool heldClaim;
        lock (gate)
        {
            if (_guard == null || Stopped || completing || sealing || !ReplayProducerProof.Valid(proof) || !proof.Sealed
                || producer == null || proof != (producer with
                {
                    Sealed = true
                }))
            {
                throw new IOException("Capture producer launch evidence changed or storage stopped during launch.");
            }
            owner = _guard;
            heldClaim = claimHeld;
            sealing = true;
        }
        try
        {
            // A launched producer already has an owned job. Persisting its seal
            // cannot own the lock needed to signal its stop or retain its claim.
            latch.RecordProducer(owner.HoldId, proof);
            if (heldClaim)
            {
                reservations.SetProducer(owner.HoldId, proof);
            }
            lock (gate)
            {
                if (_guard != owner || Stopped || completing)
                {
                    throw new IOException("Capture stopped while producer sealing completed; ownership remains retained.");
                }
                producer = proof;
            }
        }
        finally
        {
            lock (gate)
            {
                sealing = false;
            }
        }
    }
    internal void StartSupervision()
    {
        lock (gate)
        {
            if (_guard == null || Stopped || watcher != null)
            {
                return;
            }
            finish.Reset();
            watcher = new Thread(() =>
            {
                while (!finish.IsSet && !Stopped)
                {
                    long started = Stopwatch.GetTimestamp();
                    bool observed = Poll();
                    // One pending query is shared; retries never queue queries
                    // behind blocked I/O. Poll itself can always request stop.
                    int remaining = observed ?
                        Math.Max(0, 200 - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds) : 5;
                    if (finish.Wait(remaining))
                    {
                        break;
                    }
                }
            })
            {
                IsBackground = true,
                Name = "Capture storage safety"
            };
            watcher.Start();
        }
    }
    internal bool Poll()
    {
        lock (gate)
        {
            if (_guard == null || Stopped || completing)
            {
                return true;
            }
            try
            {
                if (Stopwatch.GetElapsedTime(lastFresh).TotalMilliseconds > MaximumObservationGapMilliseconds)
                {
                    throw new IOException("Capture capacity monitoring exceeded its qualified coverage; stopping with claims retained.");
                }
                if (!observation.TryComplete(out var completed))
                {
                    observation.Start();
                    return false;
                }
                // Charge queueing and query work to the original cover. The
                // completion tick is genuine, but it cannot erase a long query.
                if (completed.Started < lastFresh || completed.Finished < completed.Started
                    ||
                        Stopwatch.GetElapsedTime(lastFresh,
                        completed.Finished).TotalMilliseconds > MaximumObservationGapMilliseconds)
                {
                    throw new IOException("Capture capacity query exhausted its qualified cover.");
                }
                lastFresh = completed.Started;
                var next = completed.Value;
                bool notify = next.ShouldWarn && assessment?.ShouldWarn != true;
                assessment = next;
                if (next.ShouldStop)
                {
                    Stop(next.Reason);
                }
                else if (notify)
                {
                    Warning?.Invoke(next.Reason);
                }
            }
            catch (ReplayVolumeReservationBusyException) when (Stopwatch.GetElapsedTime(lastFresh).TotalMilliseconds < MaximumObservationGapMilliseconds)
            {
                return false; /* Do not refresh lastFresh on contention. */
            }
            catch (Exception ex)
            {
                Stop(ex.Message);
            }
            return true;
        }
    }
    internal void StopForStorageFailure(string reason)
    {
        lock (gate)
        {
            Stop(reason);
        }
    }
    void Stop(string reason)
    {
        if (Stopped)
        {
            return;
        }
        // Fence the current generation immediately, before cause processing or I/O.
        _localHold = new(true, "Storage safety stopped capture.", false, _guard?.HoldId);
        reason = ReplayOutputDemand.Bounded(reason?.Replace('\r', ' ').Replace('\n', ' '), 512)
            ?? "Capture storage observation failed.";
        _localHold = new(true, reason, false, _guard?.HoldId);
        _guard?.RequestStop(); // In-memory fence; the pre-existing guard is durable.
        try
        {
            requestStop?.Invoke();
        }
        finally
        {
            // A blocked durable-guard read can own the latch lock. Do not wait
            // for it to record a more specific cause: the existing durable guard
            // already blocks restart. Persist the cause after observer closure.
            if (observation?.Running != true && !sealing)
            {
                _localHold = _guard == null
                    ? latch.Stop(reason, producerNeverLaunched: producerAbsenceConfirmed)
                    : _guard.Stop(reason);
            }
        }
    }
    internal void CompleteCapture(bool producerAbsent)
    {
        Thread running;
        ReplayCapacityObservation<ReplayStorageAssessment> pending;
        lock (gate)
        {
            // One closer owns this generation through its outside-lock waits.
            // A second caller must not carry old absence into a later capture.
            if (completing)
            {
                return;
            }
            completing = true;
            finish.Set();
            running = watcher;
            pending = observation;
        }
        bool supervisorClosed = running == null || running == Thread.CurrentThread || running.Join(1000);
        pending?.WaitForClosure(1000); // Bounded drain outside the stop lock, never inferred closure.
        BeforeClosureForChecks?.Invoke();
        lock (gate)
        {
            if (supervisorClosed)
            {
                watcher = null;
            }
            try
            {
                if (producerAbsent)
                {
                    producerAbsenceConfirmed = true;
                }
                if (_guard == null)
                {
                    return;
                }
                if (!producerAbsent)
                {
                    Stop("Capture producer absence is unconfirmed; storage hold and growth are retained.");
                    return;
                }
                if (!supervisorClosed || observation?.Running == true || sealing)
                {
                    Stop("Capacity observer closure is unconfirmed; storage hold and growth are retained.");
                    return;
                }
                // A stopped/failed query may complete late. Observe its closure,
                // never its result, before releasing this exact capture's claim.
                try
                {
                    observation?.TryComplete(out _);
                }
                catch
                {
                }
                if (_localHold is { Held: true, Durable: false } pendingStop)
                {
                    _localHold = _guard.Stop(pendingStop.Reason ?? "Capture capacity monitoring stopped.");
                }
                latch.RecordProducer(_guard.HoldId, producer, absent: true);
                if (claimHeld)
                {
                    reservations.Release(_guard.HoldId);
                    claimHeld = false;
                }
                if (!Stopped)
                {
                    var result = _guard.CompleteNormally(true);
                    _localHold = result.Held ? result : null;
                }
                _guard = null;
                armedModel = null;
                observation = null;
            }
            catch (Exception ex)
            {
                Stop("Capture storage closure failed: " + ex.Message);
            }
            finally
            {
                completing = false;
            }
        }
    }
    // Quiesce the only concurrent storage-stop writer before the final retention
    // decision. ReplayCache still owns accepted export waits and final cleanup.
    internal void StopAndPreserve(ReplayCache replays, ReplaySessionId id, Func<bool> producerAbsent,
        Func<bool> preserve)
    {
        try
        {
            replays.StopAcquisitionAsync(id).GetAwaiter().GetResult();
        }
        finally
        {
            bool absent = false;
            try
            {
                absent = producerAbsent();
            }
            finally
            {
                bool completed = false;
                try
                {
                    CompleteCapture(absent);
                    completed = true;
                }
                finally
                {
                    if (!completed || !absent || CapturePending || Stopped || Hold.Held || preserve())
                    {
                        replays.PreserveSession(id);
                    }
                }
            }
        }
    }
    internal void WriteMetrics(RecorderMetrics metrics)
    {
        var held = Hold;
        var value = assessment;
        metrics.ReplayStorageSafetyKind = held.Held ? "Stop" : value?.Kind.ToString() ?? "Unmeasured";
        metrics.ReplayStorageSafetyHeld = held.Held;
        metrics.ReplayStorageSafetyHoldId = held.Held ? held.HoldId : null;
        metrics.ReplayStorageSafetyWarning = value?.ShouldWarn == true;
        metrics.ReplayStorageSafetyReason = ReplayOutputDemand.Bounded(held.Held ? held.Reason :
            value?.Reason ?? "Capture poll and stop growth have not been qualified for this recording profile.", 512);
    }
    public void Dispose()
    {
        finish.Set();
        bool joined = watcher == null || watcher == Thread.CurrentThread || watcher.Join(1000);
        if (!joined || observation?.Running == true || sealing)
        {
            StopForStorageFailure("Capacity observer disposal is incomplete; producer and growth claims remain owned.");
        }
        // Disposal never infers producer absence or releases a claim.
    }
}
