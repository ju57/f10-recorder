using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    sealed record TakeRequest(string Pair, string PairHash, string Preflight, string PreflightHash, bool ProbeBeforeGroups)
    {
        internal static TakeRequest Parse(string[] args) => args switch
        {
            ["--playback-switch-controller-preflight" or "--playback-switch-black-probe-preflight",
                _, _, _, _, _, _, var pair, var hash] =>
                new(Path.GetFullPath(pair), hash, null, null, args[0] == "--playback-switch-black-probe-preflight"),
            ["--playback-switch-take" or "--playback-switch-black-probe-take",
                _, _, _, _, _, _, var pair, var hash, var preflight, var digest,
                "--record-primary-and-monitor-both-named-mixes-once"] =>
                new(Path.GetFullPath(pair), hash, Path.GetFullPath(preflight), digest,
                    args[0] == "--playback-switch-black-probe-take"),
            _ => null
        };
    }

    sealed record TakeBinding(string Plan, string Receipt, string Revision, string Pair, string Helper,
        string Host, string Exporter, string Volume, string Selected, string Competitor,
        [property: System.Text.Json.Serialization.JsonRequired] bool ProbeBeforeGroups)
    {
        internal PlaybackSchedule CreateSchedule(Func<long> now) => new(now) { ProbeBeforeGroups = ProbeBeforeGroups };

        internal void CheckReceipt(byte[] bytes) =>
            Require(JsonSerializer.Deserialize<TakeBinding>(bytes) == this, "Preflight does not match this take.");
    }

    static int RunPlaybackTake(TakeRequest request, StereoPlan plan, string sha, string digest,
        string root, string data, Settings settings, string startup,
        Func<ReplayPlaybackKey, ReplayCalibrationAvailability> read, CancellationToken token)
    {
        bool live = request.Preflight != null;
        var signals = ControllerSignals(new(null, null, request.Pair, request.PairHash), plan, sha);
        var inventory = ReplayCalibrationCatalog.ReadEvidence<NamedPlan>(AdmissionInput(plan.NamedFile, plan.NamedHash, 131072));
        var b = inventory.Devices.Single(d => d.IdHash == signals.b);
        var key = plan.Schedule.Key;
        var model = read(key).Model;
        Require(model?.Playback?.FileHash == digest && model.Scope == plan.Endpoint.Scope
            && ReplayCalibrationCatalog.CandidateForChecks == null && RecorderRuntime.CaptureArgumentProbe == null,
            "Expected the measured private receipt and a clean helper.");
        var binding = new TakeBinding(sha, digest, model.Revision, request.PairHash,
            HashFile(typeof(ReplayCalibrationRun).Assembly.Location), plan.Schedule.Host, plan.Schedule.Exporter,
            plan.Schedule.Volume, signals.a, signals.b, request.ProbeBeforeGroups);
        var trace = new List<object>();
        var schedule = live ? binding.CreateSchedule(() => SignalTime(Stopwatch.GetTimestamp())) : null;
        var launch = new TaskCompletionSource<CaptureSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        long launched = Stopwatch.GetTimestamp();
        PlaybackPublication saved = null;
        string failure = null;
        long nextPoll = 0;
        void Safety()
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(root, "stop.request")))
            {
                throw new OperationCanceledException("Stop requested.");
            }
            Require(Volatile.Read(ref attempts) <= 1, "Worker attempted another capture.");
            long now = Stopwatch.GetTimestamp();
            if (now < nextPoll)
            {
                return;
            }
            nextPoll = now + Stopwatch.Frequency / 2;
            if (live)
            {
                CalibrationDesktop.RequireLocalDesktop();
            }
            long bytes = 0;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(file).Length; }
                catch (FileNotFoundException) { }
            }
            Require(bytes < 7500000000 && new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace >= PlaybackFloor + 8000000000 - bytes
                && new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace >= SystemFloor,
                "Take budget or free-space reserve at risk.");
        }

        Safety();
        if (live)
        {
            Require(request.Preflight.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) && Path.GetFileName(request.Preflight) == "preflight.json", "Private preflight required.");
            using var owner = TrustedStorage.Acquire(Path.GetDirectoryName(request.Preflight));
            TrustedStorage.ValidateFile(request.Preflight);
            binding.CheckReceipt(AdmissionInput(request.Preflight, request.PreflightHash, 16384));
            // Consumed even on failure. No automatic retry.
            using var spent = File.Open(request.Preflight + ".spent", FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(spent, new { root, request.PreflightHash });
        }
        try
        {
            // Validate display timing before launch and retain the cover across
            // both normal and exceptional worker shutdown, including Quit.
            using var cover = live ? new PlaybackCover(root, trace, token, warmup: true) : null;
            void Pump() => cover?.Pump();
            ReplayCalibrationCatalog.CandidateForChecks = minutes =>
            {
                var current = read(key);
                return minutes == 1 && current.Model?.Playback?.FileHash == digest && current.Model.Revision == model.Revision
                    ? current : new(null, "Private named receipt changed.");
            };
            RunSwitchWorker(data, null, token, trace, call =>
            {
                while (!launch.Task.IsCompleted)
                {
                    Pump();
                    Safety();
                    PlaybackSaveController.Deadline(launched, Stopwatch.GetTimestamp(), 15);
                    Thread.Sleep(10);
                }
                var capture = launch.Task.GetAwaiter().GetResult();
                WorkerStatus Status() => call(new()).Status;
                WorkerStatus status = Status();
                CheckSwitchState(status, data, settings, true, false);
                if (!live)
                {
                    return;
                }
                while (!status.Ready || status.Metrics.BufferedSeconds < 1)
                {
                    Pump();
                    Safety();
                    PlaybackSaveController.Deadline(launched, Stopwatch.GetTimestamp(), 25);
                    Thread.Sleep(50);
                    status = Status();
                }
                Require(capture.ProcessId > 0 && status.Metrics.CaptureProcessId == capture.ProcessId, "Unexpected capture PID.");
                var controller = new PlaybackSaveController(PlaybackTransport(data), settings, status.Instance,
                    launched, Safety, token, capturePid: capture.ProcessId);
                var result = MeasurePlaybackTake(cover.Surface, Pump, data, capture.DirectoryPath, plan.Endpoint.Id, b.Id,
                    controller, Status, Safety, token, schedule);
                saved = result.Saved;
                Write(Path.Combine(root, "take.json"), result.Take);
                Write(Path.Combine(root, "publication.json"), saved);
            }, source =>
            {
                try
                {
                    Require(Interlocked.Increment(ref attempts) == 1 && source.ProcessId == 0 && source.CaptureProducerAbsent
                        && source.PlaybackKey == key && source.ReferenceContext?.Endpoint == plan.Endpoint.Id
                        && source.ReferenceScope == model.Scope && source.OutputCalibration?.Playback?.FileHash == digest
                        && source.OutputCalibration.Revision == model.Revision, "Unadmitted capture attempt.");
                    Safety();
                    if (live)
                    {
                        CalibrationDesktop.RequireLocalDesktop();
                        cover.VerifyForeground();
                        source.RetainEvidence = true;
                    }
                    launch.TrySetResult(source);
                }
                catch (Exception e) { launch.TrySetException(e); throw; }
            }, permitSingleTake: live);

            var authority = ProfileOwnership.RootDirectory;
            string ledger = Path.Combine(authority, "replay-volume-reservations.json");
            if (File.Exists(ledger))
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(ledger));
                Require(document.RootElement.GetProperty("Owners").GetArrayLength() == 0, "Outstanding worker reservations.");
            }
            Require(attempts == 1 && launch.Task.Result.CaptureProducerAbsent
                && !new ReplayStorageStopLatch(data, authority).Read().Held
                && ProfileCorrectionChecks.StartupFingerprint() == startup && read(key).Model?.Playback?.FileHash == digest,
                "Worker did not release its acquisition or private storage.");
            CheckEndpoint(plan.Endpoint, inventory);
            CheckEndpoint(b, inventory);
            if (live)
            {
                Require(saved != null && CheckPublishedFile(settings.OutputDirectory, saved.File) == (saved.Bytes, saved.Sha256),
                    "Published output changed during shutdown.");
            }
            else
            {
                Require(!Directory.EnumerateFiles(settings.OutputDirectory, "*", SearchOption.AllDirectories).Any()
                    && !Directory.EnumerateFiles(ReplayCacheLocations.Current(settings, data), "*", SearchOption.AllDirectories).Any(),
                    "Preflight produced unexpected output.");
            }
        }
        catch (Exception e) { failure = e.ToString(); throw; }
        finally
        {
            ReplayCalibrationCatalog.CandidateForChecks = null;
            string takeHash = saved != null && File.Exists(Path.Combine(root, "take.json")) ? HashFile(Path.Combine(root, "take.json")) : null;
            Write(Path.Combine(root, "worker-take.json"), new { binding, live, trace, attempts, saved, takeHash, failure, schedule });
            if (live)
            {
                WriteDisplayPolls(root, schedule.Transitions.Select(t => (t.Id, (PlaybackPresentation)t)));
            }
        }
        if (!live)
        {
            Write(Path.Combine(root, "preflight.json"), binding);
        }
        Console.WriteLine(live ? "One worker Save completed. Decode and evidence checks still required."
            : "Controller preflight passed. Launch vetoed before acquisition. No playback.");
        return 0;
    }
}
