#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal sealed class ActiveSave(string root, BoundedVolume volume, Stopwatch elapsed)
{
    readonly BoundedWriter _writer = new(volume);
    readonly object _launch = new();
    ScenarioWorker? _worker;
    DesktopSession? _desktop;
    BackgroundCounter? _counter;
    ActiveSaveScope? _scope;
    WindowPickerItem? _row;
    double _start;
    double _stop;
    long _peak;
    long _freeRequired;
    bool _decoderRunning;
    bool _saveSubmitted;
    bool _storageStop;
    string _stage = "admission";

    internal static (string Expected, string Category) Observation(string stage, string verdict, bool released)
    {
        string expected = stage switch
        {
            "admission" => "Fresh shared reservation covering every allocation",
            "engine" => "Verified private window capture engine",
            "fixture" => "Independently selectable owned background window",
            "worker" => "Private worker with one observed producer",
            "desktop" => "Private Desktop refusal, recording, closure, progress and reattachment",
            "warm-up" => "Healthy acquisition and at least ten seconds buffered",
            "save" => "One accepted active save and private publication",
            "shutdown" => "Closed producers, released resources and complete witnesses",
            "decode" => "Decoded available history and acquisition during save",
            _ => "Complete the declared scenario stage within the reviewed limits"
        };
        string category = !released || stage == "shutdown" ? "Safety"
            : verdict == "passed" ? "Passed" : "Inconclusive";
        return (expected, category);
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
            if (operation == "desktop-save")
            {
                DesktopSession.RequireBuild();
            }
            turn = ScenarioTurn.Consume(receipt, root, owner, operation);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        var scenario = new ActiveSave(root, volume, elapsed);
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
            bool released = reservation?.Released == true;
            var observation = Observation(scenario._stage, verdict, released);
            var result = new
            {
                scenario = operation,
                stage = scenario._stage,
                expected = observation.Expected,
                actual = failure ?? (checkpoint == "manifest" && !released ? "Release unconfirmed" : verdict),
                category = checkpoint != "manifest" ? "Pending" : scenario._storageStop ? "Safety" : observation.Category,
                saveSubmitted = scenario._saveSubmitted,
                owner,
                turn,
                verdict,
                failure,
                attempted = scenario._scope == null ? false : scenario._scope.Attempted,
                availableSegments = scenario._scope?.Witness.AvailableBeforeSave,
                recordingUpperSeconds = scenario._stop > 0 ? scenario._stop - scenario._start : (double?)null,
                totalSeconds = elapsed.Elapsed.TotalSeconds,
                peakObservedBytes = scenario._peak,
                retainedBytes = Measure(root),
                volume.CommitmentBytes,
                volume.MinimumFreeBytes,
                released,
                pipeFailures = scenario._scope?.Failures,
                productionCalibrations = 0,
                evidence = root
            };
            string json = JsonSerializer.Serialize(result);
            File.WriteAllText(Path.Combine(root, checkpoint + ".json"), json);
            Console.WriteLine(json);
        }

        try
        {
            Record("started");
            using (reservation = new ScenarioReservation(root, volume))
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
                        failure = "No independently decoded acquisition within the accepted save.";
                    }
                }
                catch (Exception error)
                {
                    failure = error.ToString();
                    verdict = "failed";
                }
                finally
                {
                    Record("before-release");
                    if ((scenario._counter == null || scenario._stop > 0) && !scenario._decoderRunning)
                    {
                        reservation.ConfirmStopped();
                    }
                }
            }
        }
        catch (Exception error)
        {
            failure = failure + error;
            verdict = "failed";
        }
        Record("manifest");
        return verdict == "passed" && reservation?.Released == true ? 0 : 1;
    }

    static long Measure(string path) =>
        RecordingFootprintSession.MeasureOutput(path, directory => directory.EnumerateFileSystemInfos());

    void CheckStorage()
    {
        _peak = Math.Max(_peak, Measure(root));
        if (_peak >= volume.StopBytes || _scope?.MetadataExceeded == true)
        {
            _storageStop = true;
            throw new IOException("Private trial reached the stop threshold.");
        }
        var sample = ReplayStorage.ObserveCapacity(root);
        if (sample.AvailableBytes < _freeRequired || sample.Volume != volume.Capacity.Volume
            || sample.AllocationUnit != volume.Capacity.AllocationUnit)
        {
            _storageStop = true;
            throw new IOException("Private storage identity or reserved capacity was lost.");
        }
    }

    void Poll()
    {
        CheckStorage();
        _writer.Observe(ReplayStorage.ObserveCapacity(root));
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
        WorkerReply admission;
        WorkerStatus done;
        string video;
        using (var watch = FunctionalWatchdog.Start(TimeSpan.FromSeconds(25), Stopwatch.StartNew()))
        {
            _writer.Start(competing, watch, Shutdown);
            // Bind every allocation upfront, including all 32 chunks, one snapshot, one
            // managed MP4, observed transport prefixes, pinned engine and private metadata.
            _writer.BeforeWrite(volume.StopBytes);
            Poll();
            _stage = "fixture";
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
                _scope = new ActiveSaveScope(root, _row.Selection, volume, _writer);
                if (operation == "desktop-save")
                {
                    _scope.Desktop = _desktop = new DesktopSession(root, _scope, Poll);
                }
                _stage = "worker";
                _start = elapsed.Elapsed.TotalSeconds;
                _worker = new ScenarioWorker(root, _scope, _scope.Configuration(choice.Executable, choice.ClassName),
                    paused: false);
            }
            try
            {
                _stage = "warm-up";
                WorkerStatus before;
                if (_desktop != null)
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
                while (!before.Ready || !before.CanSave || before.Metrics.BufferedSeconds < 10);
                if (before.Saving || before.Metrics.CaptureProcessId != _scope.ProducerId)
                {
                    throw new IOException("Expected one healthy private capture before save.");
                }
                _stage = "save";
                _scope.Witness.BeforeSave();
                _saveSubmitted = true;
                admission = _desktop?.Save() ?? _worker.Send(new()
                {
                    Command = "save"
                });
                Write("admission", admission);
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
                        _desktop?.Published(video);
                        break;
                    }
                    Thread.Sleep(40);
                }
            }
            finally
            {
                var closing = Task.Run(_worker.Dispose);
                while (!closing.IsCompleted)
                {
                    Poll();
                    Thread.Sleep(100);
                }
                closing.GetAwaiter().GetResult();
                _writer.Stop();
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
        var timing = done.Metrics.LastSaveTiming;
        CheckStorage();
        return CounterDecoder.Verify(root, video, done.Metrics.LastSaveAvailableSeconds,
            admission.ReplayRequestedQpc ?? 0, timing?.Accepted ?? long.MaxValue,
            timing?.PublicationStarted ?? 0, _scope.Witness, CheckStorage, value => _decoderRunning = value);
    }

    WorkerStatus Status(long after)
    {
        Poll();
        var current = _worker ?? throw new IOException("Missing private worker.");
        var reply = current.Send(new()
        {
            AfterEvent = after
        });
        var status = reply.Status;
        if (reply.Error != null || status.Paused || status.Metrics.ReplayStorageSafetyHeld || _scope?.Exited == true
            || status.Phase is CapturePhase.Recovering or CapturePhase.TargetClosed or CapturePhase.TargetMinimized)
        {
            Write("interrupted", status);
            throw new IOException(reply.Error ?? status.State);
        }
        return status;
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
                    _row?.Dispose();
                    _counter?.Close();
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
