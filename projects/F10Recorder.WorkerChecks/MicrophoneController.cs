using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    internal delegate WorkerStatus PanelChange(WorkerStatus before, MicrophoneAction action,
        Func<WorkerRequest, WorkerReply> send);

    const string MicConsent = "--record-primary-hyperx-and-selected-microphone-once";
    sealed record MicRequest(string Plan, string PlanHash, string Receipt, string Input, string Root,
        string Preflight = null, string PreflightHash = null)
    {
        internal bool Live => Preflight != null;
        internal static MicRequest Parse(string[] args) => args switch
        {
            ["--microphone-controller-preflight", var p, var h, var r, var i, var d] => new(p, h, r, i, d),
            ["--microphone-controller-take", var p, var h, var r, var i, var d, var file, var hash, MicConsent]
                when !string.IsNullOrWhiteSpace(file) => new(p, h, r, i, d, Path.GetFullPath(file), hash),
            _ => null
        };
    }

    sealed record MicBinding(string Plan, string Receipt, string Revision, string Host, string Volume,
        string Exporter, string Render, string Input, string Scope, string Startup,
        string Driver, string Controller, string Desktop, string Windows, string Core)
    {
        internal void Consume(string file, string sha)
        {
            Require(file.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) && Path.GetFileName(file) == "mic-preflight.json",
                "Expected a private microphone preflight.");
            using var owner = TrustedStorage.Acquire(Path.GetDirectoryName(file));
            TrustedStorage.ValidateFile(file);
            Require(ReplayCalibrationCatalog.ReadEvidence<MicBinding>(AdmissionInput(file, sha, 16384)) == this,
                "Preflight binding changed.");
            using var spent = new FileStream(file + ".spent", FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(spent, new { sha, utc = DateTimeOffset.UtcNow });
            spent.Flush(true);
        }
    }

    static MicrophoneDevice SelectMic(MicrophoneDevice[] inventory, string input)
    {
        var selected = inventory.SingleOrDefault(d => ReplayReferenceModel.Hash(d.Id) == input);
        Require(selected?.Access == MicrophoneAccess.Available && !string.IsNullOrWhiteSpace(selected.Id),
            "Selected microphone missing or access denied. Do not select a replacement automatically.");
        return selected;
    }

    internal static int MicrophoneController(string[] args, PanelChange change)
    {
        if (args is ["--microphone-controller-plan"])
        {
            Console.WriteLine("--microphone-controller-check <fresh-root> tests simulated controls. " +
                "--microphone-controller-inputs <fresh-root> reads active capture IDs, names and access metadata only. " +
                "--microphone-controller-preflight <stereo.json> <plan-SHA256> <receipt-SHA256> <input-hash> <fresh-root> " +
                "starts a private worker with a disabled microphone, temporary Ctrl+Alt+Shift+F4-F6 and a launch veto. " +
                "No streams, recording, playback or activation. Allow 25 MB and 90 seconds plus shutdown. " +
                "Separate --microphone-controller-take uses the same arguments with another fresh root, then " +
                "<mic-preflight.json> <SHA256> " + MicConsent + ". Only after separate consent. " +
                "Primary screen, named playback with stereo tones and selected microphone, Alt+F2 while enabled or muted, " +
                "one Save, 8 GB, 180 seconds plus shutdown. Escape or stop.request aborts. No retry.");
            return 0;
        }
        if (args is ["--microphone-controller-check", var controls])
        {
            return CheckMicController(Path.GetFullPath(controls), change);
        }
        if (args is ["--microphone-controller-inputs", var folder])
        {
            string root = Path.GetFullPath(folder);
            FreshPlaybackFolder(root);
            var devices = LoopbackAudio.MicrophoneDevices();
            Write(Path.Combine(root, "inputs.json"), devices.Select(d => new {
                d.Name, access = d.Access.ToString(), d.Default, hash = ReplayReferenceModel.Hash(d.Id) }).ToArray());
            return 0;
        }
        var request = MicRequest.Parse(args);
        if (request == null)
        {
            return 2;
        }
        var mic = SelectMic(LoopbackAudio.MicrophoneDevices(), request.Input);
        return PlaybackSwitchCommand(["--playback-switch-recovery-owner", request.Plan, request.PlanHash,
            request.Receipt, request.Root], (plan, sha, digest, root, data, settings, startup, read, token) =>
            RunMicController(request, mic, plan, root, data, settings, startup, read, change, token), request.Live);
    }

    static int RunMicController(MicRequest request, MicrophoneDevice mic, StereoPlan plan, string root, string data,
        Settings settings, string startup, Func<ReplayPlaybackKey, ReplayCalibrationAvailability> read,
        PanelChange change, CancellationToken token)
    {
        var key = plan.Schedule.Key;
        var model = read(key).Model;
        Require(model?.Playback?.FileHash == request.Receipt && model.Scope == plan.Endpoint.Scope &&
            ReplayCalibrationCatalog.CandidateForChecks == null && RecorderRuntime.CaptureArgumentProbe == null,
            "Expected the private named model and an isolated helper.");
        new MicrophoneChoice(mic.Id, mic.Name, "disabled").Store(settings);
        RecordingProfile.Load(data).Commit(settings, false, false, false);
        Require(MicrophoneChoice.From(RecordingProfile.Load(data).Settings) == MicrophoneChoice.From(settings),
            "Disabled microphone was not committed.");
        var binding = new MicBinding(request.PlanHash, request.Receipt, model.Revision, plan.Schedule.Host,
            plan.Schedule.Volume, plan.Schedule.Exporter, plan.Endpoint.IdHash, request.Input, model.Scope, startup,
            HashFile(change.Method.Module.Assembly.Location), HashFile(typeof(ReplayCalibrationRun).Assembly.Location),
            HashFile(Assembly.Load("F10Recorder.Desktop").Location), HashFile(typeof(RecorderWorker).Assembly.Location),
            HashFile(typeof(MicrophoneChoice).Assembly.Location));
        var trace = new List<object>();
        var launch = new TaskCompletionSource<CaptureSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0, reads = 0;
        long nextPoll = 0;
        bool live = request.Live;
        string failure = null;
        PlaybackPublication saved = null;
        void Safety()
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(root, "stop.request")))
            {
                throw new OperationCanceledException("Stop requested.");
            }
            Require(Volatile.Read(ref attempts) <= 1, "Second capture attempt.");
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
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(file).Length; }
                catch (FileNotFoundException) { }
            }
            Require(bytes < (live ? 7500000000L : 24000000L) &&
                new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace >= 100000000000L + (live ? 8000000000L : 25000000L) - bytes &&
                new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace >= 150100000000L,
                "Microphone test storage limit.");
        }
        ReplayCalibrationAvailability Candidate(int minutes)
        {
            if (minutes != 1)
            {
                return new(null, "Wrong private duration.");
            }
            Interlocked.Increment(ref reads);
            var current = read(key);
            return current.Model?.Playback?.FileHash == request.Receipt && current.Model.Revision == model.Revision
                ? current : new(null, "Private microphone profile changed.");
        }

        try
        {
            Safety();
            var warmup = new List<object>();
            RehearsePanel(Path.Combine(root, "virtual-ui"), change, warmup, null);
            trace.Add(new { virtualPanelWarmup = warmup });
            if (live)
            {
                binding.Consume(request.Preflight, request.PreflightHash);
            }
            using var cover = live ? new PlaybackCover(root, trace, token, warmup: true) : null;
            ReplayCalibrationCatalog.CandidateForChecks = Candidate;
            long launched = Stopwatch.GetTimestamp();
            RunSwitchWorker(data, null, token, trace, call =>
            {
                while (!launch.Task.IsCompleted)
                {
                    Safety();
                    cover?.Pump();
                    PlaybackSaveController.Deadline(launched, Stopwatch.GetTimestamp(), 15);
                    Thread.Sleep(10);
                }
                var capture = launch.Task.GetAwaiter().GetResult();
                WorkerStatus status = call(new()).Status;
                CheckSwitchState(status, data, settings, true, false);
                CheckMicState(status, mic.Id, "disabled");
                Require(status.MicrophoneShortcut == MicrophoneShortcutStatus.Inactive &&
                    status.SaveRegistered && status.OverlayRegistered && status.ScreenshotRegistered &&
                    status.Microphone.Peak == null && reads >= 2, "Unconfirmed worker startup.");
                trace.Add(new { status.Instance, status.Microphone.Choice.Mode, status.Microphone.Peak,
                    status.Metrics.CaptureProcessId, status.SaveRegistered, status.OverlayRegistered,
                    status.ScreenshotRegistered, shortcut = status.MicrophoneShortcut.ToString() });
                if (!live)
                {
                    return;
                }
                while (!status.Ready || status.Metrics.BufferedSeconds < 1)
                {
                    Safety();
                    cover.Pump();
                    PlaybackSaveController.Deadline(launched, Stopwatch.GetTimestamp(), 24);
                    Thread.Sleep(25);
                    status = call(new()).Status;
                    CheckMicState(status, mic.Id, "disabled");
                }
                Require(capture.ProcessId > 0 && status.Metrics.CaptureProcessId == capture.ProcessId,
                    "Unbound capture producer.");
                var controller = new PlaybackSaveController(PlaybackTransport(data), settings, status.Instance,
                    launched, Safety, token, capturePid: capture.ProcessId);
                saved = MeasureMicrophone(root, data, mic.Id, key.Endpoint, controller, cover, call, change,
                    Safety, trace, token);
                CheckPlaybackClock(Path.Combine(data, "worker.log"), capture.DirectoryPath, saved);
                Write(Path.Combine(root, "publication.json"), saved);
            }, source =>
            {
                try
                {
                    Require(Interlocked.Increment(ref attempts) == 1 && source.ProcessId == 0 &&
                        source.CaptureProducerAbsent && source.PlaybackKey == key &&
                        source.ReferenceContext?.Endpoint == key.Endpoint && source.ReferenceScope == model.Scope &&
                        source.OutputCalibration?.Playback?.FileHash == request.Receipt &&
                        source.OutputCalibration.Revision == model.Revision, "Unbound launch.");
                    Safety();
                    if (live)
                    {
                        cover.VerifyForeground();
                        source.RetainEvidence = true;
                    }
                    launch.TrySetResult(source);
                }
                catch (Exception ex) { launch.TrySetException(ex); throw; }
            }, permitSingleTake: live, nativeMicrophone: true);

            if (!live)
            {
                // StartingForChecks vetoes before ReplayEngine can arm storage.
                // Exercise that contract separately, with no producer.
                string path = Path.Combine(root, "guard");
                TrustedStorage.CreatePrivateDirectory(path);
                string buffer = Directory.CreateDirectory(Path.Combine(path, "buffer")).FullName;
                var authority = ProfileOwnership.RootDirectory;
                using var guard = new ReplayStorageCoordinator(new(path, authority),
                    new(authority, ReplayStorageSafety.MinimumBytes));
                int stops = 0;
                guard.RequireAdmission(buffer, settings.OutputDirectory, settings);
                guard.BeginCapture(model.Scope, buffer, settings.OutputDirectory, () => Interlocked.Increment(ref stops),
                    replayMinutes: key.Minutes, playback: key, expectedRevision: model.Revision);
                try { Require(guard.CapturePending && !guard.Stopped, "Storage guard did not arm."); }
                finally { guard.CompleteCapture(true); }
                Require(!guard.CapturePending && !guard.Hold.Held && stops == 0, "Storage guard did not release.");
                trace.Add(new { storageReleased = true, producer = false });
            }
            string ledger = Path.Combine(ProfileOwnership.RootDirectory, "replay-volume-reservations.json");
            if (File.Exists(ledger))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(ledger));
                Require(doc.RootElement.GetProperty("Owners").GetArrayLength() == 0, "Outstanding reservations.");
            }
            Require(attempts == 1 && launch.Task.Result.CaptureProducerAbsent &&
                !new ReplayStorageStopLatch(data, ProfileOwnership.RootDirectory).Read().Held &&
                ProfileCorrectionChecks.StartupFingerprint() == startup &&
                Candidate(1).Model != null && SelectMic(LoopbackAudio.MicrophoneDevices(), request.Input).Id == mic.Id,
                "Shutdown, device or private model mismatch.");
            if (!live)
            {
                Require(MicrophoneChoice.From(RecordingProfile.Load(data).Settings) == MicrophoneChoice.From(settings)
                    && !Directory.EnumerateFiles(settings.OutputDirectory, "*", SearchOption.AllDirectories).Any()
                    && !Directory.EnumerateFiles(ReplayCacheLocations.Current(settings, data), "*", SearchOption.AllDirectories).Any(),
                    "Unexpected media or microphone change.");
            }
            else
            {
                Require(saved != null && CheckPublishedFile(settings.OutputDirectory, saved.File) == (saved.Bytes, saved.Sha256),
                "Publication changed on shutdown.");
            }
            Safety();
        }
        catch (Exception ex) { failure = ex.ToString(); throw; }
        finally
        {
            ReplayCalibrationCatalog.CandidateForChecks = null;
            CaptureSession.StartingForChecks = _ => throw new IOException("Microphone trial closed.");
            Write(Path.Combine(root, "controller.json"), new { binding, live, trace, attempts, reads, saved, failure });
        }
        if (!live)
        {
            Write(Path.Combine(root, "mic-preflight.json"), binding);
        }
        return 0;
    }
}
