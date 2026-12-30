#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal sealed partial class ActiveSave(string root, BoundedVolume volume, Stopwatch elapsed, bool audio)
{
    readonly BoundedWriter _writer = new(volume);
    readonly object _launch = new();
    ScenarioWorker? _worker;
    DesktopSession? _desktop;
    BackgroundCounter? _counter;
    ActiveSaveScope? _scope;
    CalibrationSourceReference? _render;
    readonly RenderLifetime _renderLifetime = new();
    readonly ReplayExportLifetime _audioExport = new();
    WindowPickerItem? _row;
    double _start;
    double _stop;
    long _peak;
    long _freeRequired;
    bool _decoderRunning;
    bool _saveSubmitted;
    long _audioCutoffQpc;
    internal enum StopReason
    {
        None,
        Storage,
        Privacy,
        Focus
    }
    StopReason _stopReason;

    void CheckHold(WorkerStatus status)
    {
        if (status.Metrics.ReplayStorageSafetyHeld)
        {
            _stopReason = StopReason.Storage;
            throw new IOException("Worker reported a storage safety hold.");
        }
    }
    string _stage = "admission";

    internal static (bool? Attempted, bool? RestorationAttempted, int Acquisitions) LaunchState(ActiveSaveScope? scope)
        => scope == null ? (false, false, 0) : (scope.Attempted, scope.RestorationAttempted, scope.Launches);

    internal static (string Expected, string Category) Observation(string stage, string verdict, bool released,
        StopReason reason = StopReason.None)
    {
        string expected = stage switch
        {
            "admission" => "Fresh shared reservation covering every allocation",
            "engine" => "Verified private window capture engine",
            "fixture" => "Independently selectable owned background window",
            "coded playback" => "Bounded playback on the default stereo 48 kHz endpoint",
            "audio and video timing" => "Continuous coded stereo and synchronized saved pictures within 50 ms including uncertainty",
            "worker" => "Private worker with one observed producer",
            "warning" => "Private Desktop warning, status, recovery and dismissal",
            "desktop" => "Private Desktop refusal, recording, closure, progress and reattachment",
            "warm-up" => "Healthy acquisition and at least ten seconds buffered",
            "save" => "One accepted active save and private publication",
            "healthy" => "Healthy acquisition before minimizing the owned window",
            "minimize" => "Stopped producer and available retained footage",
            "ambiguity" => "No capture while both matching windows exist",
            "retained-save" => "Retained footage published while capture remains stopped",
            "restore" => "Automatic fresh producer on the same window",
            "decode-retained" => "Only completed original footage before loss",
            "decode-fresh" => "Fresh original footage after restoration",
            "shutdown" => "Closed producers, released resources and complete witnesses",
            "decode" => "Decoded available history and acquisition during save",
            _ => "Complete the declared scenario stage within the reviewed limits"
        };
        string category = reason != StopReason.None || !released || stage == "shutdown" ? "Safety"
            : stage == "admission" && verdict == "refused" ? "Capacity"
            : verdict == "failed" && stage is "save" or "retained-save" or "decode" or "decode-retained"
                or "decode-fresh" or "audio and video timing" ? "Technical"
            : verdict == "passed" ? "Passed" : "Inconclusive";
        return (expected, category);
    }

    const string Manifest = "manifest";

    string WriteCheckpoint(string checkpoint, string operation, string verdict, string? failure, bool released,
        (bool? Attempted, bool? RestorationAttempted, int Acquisitions) launch, ScenarioTurn? turn,
        long controllerStartedUtcTicks)
    {
        var observation = Observation(_stage, verdict, released, _stopReason);
        var result = new
        {
            scenario = operation,
            stage = _stage,
            expected = observation.Expected,
            actual = failure ?? (checkpoint == Manifest && !released ? "Release unconfirmed" : verdict),
            category = checkpoint != Manifest ? "Pending" : observation.Category,
            safetyStop = _stopReason.ToString(),
            saveSubmitted = _saveSubmitted,
            workerSaveSubmitted = operation != "audio-save" && _saveSubmitted,
            audioCutoffQpc = _audioCutoffQpc,
            owner = turn?.Owner,
            turn,
            verdict,
            failure,
            attempted = launch.Attempted,
            restorationAttempted = launch.RestorationAttempted,
            acquisitions = launch.Acquisitions,
            availableSegments = _scope?.Witness.AvailableBeforeSave,
            recordingUpperSeconds = _stop > 0 ? _stop - _start : (double?)null,
            totalSeconds = elapsed.Elapsed.TotalSeconds,
            peakObservedBytes = _peak,
            retainedBytes = Measure(root),
            volume.CommitmentBytes,
            volume.MinimumFreeBytes,
            released,
            renderClosed = _renderLifetime.Closed,
            controller = Environment.ProcessId,
            controllerStartedUtcTicks,
            pipeFailures = _scope?.Failures,
            productionCalibrations = 0,
            evidence = root
        };
        string json = JsonSerializer.Serialize(result);
        File.WriteAllText(Path.Combine(root, checkpoint + ".json"), json);
        return json;
    }

    internal static int Run(string root, string receipt, BoundedVolume volume, string preview, string operation)
    {
        if (!MediaDependency.SupportsWindowEpoch || Environment.GetEnvironmentVariable("FFREPORT") != null
            || !Guid.TryParse(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"), out Guid owner))
        {
            Console.Error.WriteLine("Require pinned window epoch engine, assigned session and no FFREPORT.");
            return 2;
        }
        var elapsed = Stopwatch.StartNew();
        ScenarioTurn turn;
        try
        {
            if (operation is "desktop-save" or "desktop-warning")
            {
                DesktopSession.RequireBuild();
            }
            turn = ScenarioTurn.Consume(receipt, root, owner, operation, ScenarioTurn.SharedScope());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        using var controller = Process.GetCurrentProcess();
        long controllerStartedUtcTicks = controller.StartTime.ToUniversalTime().Ticks;
        var scenario = new ActiveSave(root, volume, elapsed, operation == "audio-save");
        TrustedStorage.CreatePrivateDirectory(root);
        using var pin = TrustedStorage.PinDirectories(root);
        File.WriteAllText(Path.Combine(root, "plan.json"), preview);
        string scratch = Path.Combine(root, "scratch");
        TrustedStorage.CreatePrivateDirectory(scratch);
        Environment.SetEnvironmentVariable("TEMP", scratch);
        Environment.SetEnvironmentVariable("TMP", scratch);
        string verdict = "inconclusive";
        string? failure = null;
        ScenarioReservation? reservation = null;
        void Record(string checkpoint)
        {
            bool released = reservation?.Released == true || verdict == "refused";
            if (operation == "desktop-warning" && scenario._desktop?.FocusViolation == true)
            {
                scenario._stopReason = StopReason.Focus;
            }
            if (scenario._writer.SafetyStopped && scenario._stopReason == StopReason.None)
            {
                scenario._stopReason = StopReason.Storage;
            }
            string json = scenario.WriteCheckpoint(checkpoint, operation, verdict, failure, released,
                LaunchState(scenario._scope), turn, controllerStartedUtcTicks);
            Console.WriteLine(json);
        }

        try
        {
            Record("started");
            using (reservation = new ScenarioReservation(root, volume, turn.Turn))
            {
                try
                {
                    bool overlap = scenario.Execute(reservation.Competing, turn.ExpiresUtc, operation);
                    if (overlap)
                    {
                        verdict = "passed";
                    }
                    else
                    {
                        failure = scenario._inconclusive ?? "No independently decoded acquisition within the accepted save.";
                    }
                }
                catch (AudioSave.InconclusiveException error)
                {
                    failure = error.Message;
                }
                catch (Exception error)
                {
                    failure = error.ToString();
                    verdict = "failed";
                }
                finally
                {
                    Record("before-release");
                    if ((scenario._counter == null || scenario._stop > 0) && !scenario._decoderRunning
                        && scenario._renderLifetime.Closed && scenario._audioExport.Stopped)
                    {
                        reservation.ConfirmStopped();
                    }
                }
            }
        }
        catch (ScenarioReservation.CapacityException error) when (reservation == null)
        {
            failure = error.Message;
            verdict = "refused";
        }
        catch (Exception error)
        {
            failure = failure + error;
            verdict = "failed";
        }
        Record(Manifest);
        return verdict == "passed" && reservation?.Released == true && scenario._stopReason == StopReason.None ? 0 : 1;
    }

    static long Measure(string path) =>
        RecordingFootprintSession.MeasureOutput(path, directory => directory.EnumerateFileSystemInfos());

    void CheckStorage() => ObserveStorage(false);

    void Poll() => ObserveStorage(true);

    void ObserveStorage(bool heartbeat)
    {
        // Both the footprint scan and the independent writer sample must succeed.
        // Leave the safety stop latched if either observation throws.
        var previous = _stopReason;
        _stopReason = StopReason.Storage;
        _peak = Math.Max(_peak, Measure(root));
        if (_peak >= volume.StopBytes || _scope?.MetadataExceeded == true)
        {
            throw new IOException("Private trial reached the stop threshold.");
        }
        var sample = ReplayStorage.ObserveCapacity(root);
        if (sample.AvailableBytes < _freeRequired || sample.Volume != volume.Capacity.Volume
            || sample.AllocationUnit != volume.Capacity.AllocationUnit)
        {
            throw new IOException("Private storage identity or reserved capacity was lost.");
        }
        if (heartbeat)
        {
            _writer.Observe(ReplayStorage.ObserveCapacity(root));
        }
        _stopReason = previous;
    }

    void PrepareEngine()
    {
        MediaDependency.RootDirectory = Path.Combine(root, "media");
        TrustedStorage.CreatePrivateDirectory(MediaDependency.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(MediaDependency.ExecutablePath)!);
        using var input = TrialCopies.OpenFixture(Path.Combine(AppContext.BaseDirectory, "engine", "ffmpeg-queue.exe"),
            MediaDependency.ExecutableSha256, 16L << 20);
        using var copy = File.Open(MediaDependency.ExecutablePath, FileMode.CreateNew, FileAccess.Write);
        input.CopyTo(copy);
    }

    bool Execute(long competing, DateTimeOffset expires, string operation)
    {
        _stage = "engine";
        _freeRequired = checked(volume.MinimumFreeBytes + volume.CommitmentBytes + competing);
        CheckStorage();
        PrepareEngine();
        using var lease = MediaDependency.OpenVerifiedExecutable(MediaDependency.ExecutablePath);
        WorkerReply? admission = null;
        WorkerStatus? done = null;
        string? video = null;
        using (var watch = FunctionalWatchdog.Start(TimeSpan.FromSeconds(25), Stopwatch.StartNew()))
        {
            _writer.Start(competing, watch, Shutdown);
            // Bind each capture upfront, including all 32 chunks, one snapshot, one
            // managed MP4, observed transport prefixes, pinned engine and private metadata.
            _writer.BeforeWrite(volume.StopBytes);
            Poll();
            _stage = "fixture";
            try
            {
                lock (_launch)
                {
                    _writer.RequireOpen();
                    if (expires <= DateTimeOffset.UtcNow.AddSeconds(30))
                    {
                        throw new IOException("Insufficient time remaining on the reviewed turn.");
                    }
                    _counter = new BackgroundCounter();
                    var choice = _counter.Start(root);
                    if (choice == null || choice.ProcessId != _counter.ProcessId || choice.ProcessId == Environment.ProcessId
                        || !WindowCaptureTarget.List(choice.Executable, choice.ClassName)
                            .Any(item => item.Handle == choice.Handle && item.ProcessId == choice.ProcessId))
                    {
                        throw new IOException("Owned counter is not independently selectable by the worker.");
                    }
                    _row = new WindowPickerItem(choice);
                    string? endpoint = audio
                        ? LoopbackAudio.PlaybackDevices().SingleOrDefault(device => device.IsDefault)?.Id
                            ?? throw new IOException("Missing default playback endpoint.")
                        : null;
                    _scope = new ActiveSaveScope(root, _row.Selection, volume, _writer, endpoint);
                    if (operation is "desktop-save" or "desktop-warning")
                    {
                        _scope.Desktop = _desktop = new DesktopSession(root, _scope, Poll);
                    }
                    var config = _scope.Configuration(choice.Executable, choice.ClassName);
                    _scope.Validate(config, Path.Combine(root, "profile", "buffer"), WindowCanvas.FullHd);
                    ReplayStorageCoordinator.RequireBoundedProfile(_scope, ReplayPlaybackKey.From(config),
                        config.CaptureMode == "window");
                    if (audio)
                    {
                        _stage = "coded playback";
                        _writer.RequireOpen();
                        _render = new CalibrationSourceReference(root,
                            mode: CalibrationSourceReference.PlaybackMode.BoundedShort, lifetimeProof: _renderLifetime,
                            expectedEndpoint: endpoint);
                    }
                    _writer.RequireOpen();
                    _stage = "worker";
                    _start = elapsed.Elapsed.TotalSeconds;
                    _worker = new ScenarioWorker(root, _scope, config, paused: false);
                }
                if (volume.Interruption)
                {
                    InterruptAndRestore(_worker, _scope, _counter);
                }
                _stage = "warm-up";
                WorkerStatus before;
                if (_desktop != null && !volume.Interruption)
                {
                    _stage = "desktop";
                    do
                    {
                        Thread.Sleep(100);
                        before = Status(-1);
                    }
                    while (!before.Ready || !before.CanSave || _scope.ProducerId == null);
                    _desktop.Reconnect(before, () => Status(-1));
                    _stage = "warm-up";
                }
                do
                {
                    Thread.Sleep(100);
                    before = Status(-1);
                }
                while (!before.Ready || !before.CanSave || before.Metrics.BufferedSeconds < 10
                    || audio && _scope.Witness.Completed < 12);
                if (before.Saving || before.Metrics.CaptureProcessId != _scope.ProducerId)
                {
                    throw new IOException("Expected one healthy private capture before save.");
                }
                _scope.Witness.BeforeSave();
                if (audio)
                {
                    _audioCutoffQpc = Stopwatch.GetTimestamp();
                    _scope.CheckPlayback();
                }
                else
                {
                    _stage = "save";
                    _saveSubmitted = true;
                    admission = (volume.Interruption ? null : _desktop?.Save()) ?? _worker.Send(new()
                    {
                        Command = "save"
                    });
                    Write("admission", admission);
                    CheckHold(admission.Status);
                    if (admission.ReplayAccepted != true || admission.ReplayQueued != false
                        || admission.ReplayRequestId == null || admission.ReplaySessionId == null
                        || admission.ReplayAdmissionCoversOpenTail != true)
                    {
                        throw new IOException(admission.Error ?? admission.ReplayRejection ?? "Missing active save admission.");
                    }
                    while (true)
                    {
                        done = Status(before.Sequence);
                        if (!done.Ready || done.Metrics.CaptureProcessId != _scope.ProducerId)
                        {
                            throw new IOException("Lost capture during save: " + done.State);
                        }
                        var saved = done.Events.FirstOrDefault(e => e.Kind == "saved"
                            && e.ReplayRequestId == admission.ReplayRequestId);
                        if (saved != null)
                        {
                            Write("publication", done);
                            if (!saved.Success || !done.Metrics.LastSaveSucceeded
                                || done.Metrics.LastSaveRequestId != admission.ReplayRequestId
                                || !done.Metrics.LastSaveLimitedHistory || done.Metrics.LastSaveAvailableSeconds is < 9 or >= 30
                                || !File.Exists(saved.Message) || !Path.GetFullPath(saved.Message).StartsWith(
                                    Path.Combine(root, "clips") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            {
                                throw new IOException("Warm-up publication failed: " + saved.Message);
                            }
                            video = saved.Message;
                            if (!volume.Interruption)
                            {
                                _desktop?.Published(video);
                            }
                            break;
                        }
                        Thread.Sleep(40);
                    }
                }
            }
            finally
            {
                try
                {
                    if (_worker != null)
                    {
                        var closing = Task.Run(_worker.Dispose);
                        while (!closing.IsCompleted)
                        {
                            Poll();
                            Thread.Sleep(100);
                        }
                        closing.GetAwaiter().GetResult();
                    }
                }
                finally
                {
                    _writer.Stop();
                }
            }
        }
        _stage = "shutdown";
        string cache = ReplayCacheLocations.Default(Path.Combine(root, "profile"));
        if (Directory.Exists(cache) && Directory.EnumerateDirectories(cache, "session-*").Any())
        {
            throw new IOException("Session retirement is incomplete.");
        }
        if (_scope.Failures.Length != 0 || _scope.MetadataExceeded)
        {
            throw new IOException(string.Join(" ", _scope.Failures));
        }
        _stage = "decode";
        using var decoderWatch = FunctionalWatchdog.Start(TimeSpan.FromSeconds(15), Stopwatch.StartNew());
        CheckStorage();
        if (audio)
        {
            _stage = "audio and video timing";
            _scope.CheckPlayback();
            WriteAudioSegments(_scope.Witness, CheckStorage);
            AudioSave.Export(root, _scope.Clock, _audioCutoffQpc, CheckStorage, _audioExport);
            return true;
        }
        if (done == null || admission == null || video == null)
        {
            throw new IOException("Missing active-save evidence.");
        }
        if (volume.Interruption)
        {
            return VerifyRestoration(admission, done, video, _scope);
        }
        var timing = done.Metrics.LastSaveTiming;
        using var published = File.OpenRead(video);
        return CounterDecoder.Verify(root, video, done.Metrics.LastSaveAvailableSeconds,
            admission.ReplayRequestedQpc ?? 0, timing?.Accepted ?? long.MaxValue,
            timing?.PublicationStarted ?? 0, _scope.Witness, CheckStorage, value => _decoderRunning = value);
    }

    WorkerStatus Status(long after)
    {
        Poll();
        _render?.Check();
        var current = _worker ?? throw new IOException("Missing private worker.");
        var reply = current.Send(new()
        {
            AfterEvent = after
        });
        var status = reply.Status;
        CheckHold(status);
        if (reply.Error != null || status.Paused || _scope?.Exited == true
            || status.Phase is CapturePhase.Recovering or CapturePhase.TargetClosed or CapturePhase.TargetMinimized)
        {
            Write("interrupted", status);
            throw new IOException(reply.Error ?? status.State);
        }
        return status;
    }

    void WriteAudioSegments(AcquisitionWitness witness, Action checkStorage)
    {
        for (int i = 1; i <= 11; i++)
        {
            checkStorage();
            witness.WriteAvailable(Path.Combine(root, $"available-{i:D2}.ts"), i);
        }
        _saveSubmitted = true;
    }

    void Write(string name, object value) => File.WriteAllText(Path.Combine(root, name + ".json"),
        JsonSerializer.Serialize(value, WorkerProtocol.Json));

    void Shutdown()
    {
        lock (_launch)
        {
            try
            {
                try
                {
                    _desktop?.Stop();
                }
                finally
                {
                    _worker?.Dispose();
                }
            }
            finally
            {
                try
                {
                    _scope?.Dispose();
                }
                finally
                {
                    try
                    {
                        _render?.Dispose();
                    }
                    finally
                    {
                        _row?.Dispose();
                        _counter?.Close();
                    }
                }
            }
            if (_worker != null)
            {
                string authority = Path.Combine(root, "authority");
                string ledger = Path.Combine(authority, "replay-volume-reservations.json");
                var hold = new ReplayStorageStopLatch(Path.Combine(root, "profile"), authority).Read();
                if (hold.Held || File.Exists(ledger) && JsonSerializer.Deserialize<JsonElement>(
                    File.ReadAllText(ledger)).GetProperty("Owners").GetArrayLength() != 0)
                {
                    throw new IOException("Private worker storage release unconfirmed.");
                }
            }
            _stop = elapsed.Elapsed.TotalSeconds;
        }
    }
}
