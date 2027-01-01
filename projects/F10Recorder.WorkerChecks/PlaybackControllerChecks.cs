using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    sealed record ControllerInputs(string History, string Digest, string Simulation, string SimulationHash);
    sealed record SignalRehearsal(string schema, string sha, string named, bool simulated, bool playback, bool capture, string a, string b,
        long origin, long cutoff, PlaybackSignal.Presentation[] timeline,
        PlaybackSignalWitness.Observation[] observedA, PlaybackSignalWitness.Observation[] observedB);

    static SignalRehearsal ControllerSignals(ControllerInputs input, StereoPlan plan, string sha)
    {
        Require(input.Simulation.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase) && Path.GetFileName(input.Simulation) == "simulation.json", "Expected private simulation.");
        TrustedStorage.ValidateFile(input.Simulation);
        var pair = JsonSerializer.Deserialize<SignalRehearsal>(AdmissionInput(input.Simulation, input.SimulationHash, 131072));
        var devices = ReplayCalibrationCatalog.ReadEvidence<NamedPlan>(AdmissionInput(plan.NamedFile, plan.NamedHash, 131072));
        Require(pair is { schema: "offline-playback-pair-v2", simulated: true, playback: false, capture: false }
            && pair.sha == sha && pair.named == plan.NamedHash && pair.a == plan.Endpoint.IdHash
            && pair.observedA.Length == 24 && pair.observedB.Length == 24, "Wrong simulated pair.");
        var other = devices.Devices.Single(d => d.IdHash == pair.b);
        CheckPair(plan.Endpoint, other);
        CheckEndpoint(other, devices);
        PlaybackSignal.CheckTimeline(pair.origin, pair.timeline, pair.cutoff);
        PlaybackSignalWitness.VerifyOverlap(pair.observedA, pair.observedB);
        return pair;
    }

    static CaptureSession ClosedSignalHistory(ControllerInputs inputs, string cache, string scope, ReplayReferenceModel model)
    {
        string directory = Path.Combine(cache, "closed-signal");
        TrustedStorage.CreatePrivateDirectory(directory);
        Require(inputs.History.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase), "Expected local generated history.");
        long total = 0;
        var hashes = new StringBuilder();
        foreach (var name in Enumerable.Range(0, 62).Select(i => $"chunk-{i:D9}.ts").Append("segments.csv"))
        {
            string from = Path.Combine(inputs.History, name), to = Path.Combine(directory, name);
            TrustedStorage.ValidateFile(from);
            using var input = File.OpenRead(from);
            total += input.Length;
            Require(input.Length > 0 && total <= 32000000, "History size limit.");
            using (var output = File.Open(to, FileMode.CreateNew, FileAccess.Write)) input.CopyTo(output);
            hashes.Append(HashFile(to));
        }
        Require(Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(hashes.ToString()))) == inputs.Digest,
            "Generated segment identity changed.");
        var info = new ReplaySessionInfo(directory, Path.Combine(directory, "segments.csv"), 60, 20, 60,
            "h264_nvenc", ".ts", false, true);
        var source = CaptureSession.OpenRetainedForQualification(info, scope, 61);
        source.OutputCalibration = model;
        return source;
    }

    static SignalTake RehearseTake(SignalRehearsal signals, string selected, string competitor, CancellationToken token,
        Action atCutoff)
    {
        long now = signals.origin;
        var trace = new List<string>();
        IPlaybackSignalPort Open(string id, bool isB)
        {
            var pcm = new float[PlaybackSignal.Frames * 2];
            PlaybackSignal.Fill(isB, 0, pcm);
            return new SimulatedPort(id, pcm, signals.origin + (isB ? 170000 : 100000), trace, isB ? "B" : "A", "");
        }
        var take = RunSignalTake(selected, competitor, Open, () => now,
            (_, _) => () => GpuPacingSource.MarkerTimestamp(1, 1, 2, 2, now, now, now),
            _ => now += 100000, token.ThrowIfCancellationRequested, token, atCutoff);
        Require(now == signals.cutoff && take.Timeline.SequenceEqual(signals.timeline) &&
            take.A.SequenceEqual(signals.observedA) && take.B.SequenceEqual(signals.observedB)
            && trace.SequenceEqual(["A-observe", "B-observe", "A-play", "B-play", "B-dispose", "A-dispose"]),
            "Controlled presentation, audio or shutdown changed.");
        return take;
    }

    static int CheckPlaybackController(ControllerInputs inputs, StereoPlan plan, string sha, string digest,
        string root, string data, Settings settings, string startup,
        Func<ReplayPlaybackKey, ReplayCalibrationAvailability> read, CancellationToken token)
    {
        var trace = new List<object>();
        var signals = ControllerSignals(inputs, plan, sha);
        var inventory = ReplayCalibrationCatalog.ReadEvidence<NamedPlan>(AdmissionInput(plan.NamedFile, plan.NamedHash, 131072));
        var other = inventory.Devices.Single(d => d.IdHash == signals.b);
        string cache = ReplayCacheLocations.Current(settings, data);
        string authority = ProfileOwnership.RootDirectory;
        ReplayPlaybackKey key = plan.Schedule.Key;
        using var guard = new ReplayStorageCoordinator(new ReplayStorageStopLatch(data, authority),
            new ReplayVolumeReservations(authority, ReplayStorageSafety.MinimumBytes), playbackCatalog: read);
        guard.RequireAdmission(cache, settings.OutputDirectory, settings);
        using var source = ClosedSignalHistory(inputs, cache, plan.Endpoint.Scope, read(key).Model);
        int attempts = 0;
        var registered = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new ClosedReplayCheck(guard, () => Interlocked.Increment(ref attempts) == 1 ? source : null,
            (_, id, closing) => {
                registered.TrySetResult(id.Value);
                while (!closing() && !token.IsCancellationRequested)
                {
                    Thread.Sleep(10);
                }
            });
        void Poll()
        {
            token.ThrowIfCancellationRequested();
            long used = 0;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try { used += new FileInfo(file).Length; }
                catch (FileNotFoundException) { }
            }
            Require(used < 550000000 && new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace > PlaybackFloor + 600000000
                && new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace > SystemFloor,
                "Controller storage bound.");
        }

        long launched = Stopwatch.GetTimestamp();
        PlaybackPublication saved = null;
        string failure = null;
        try
        {
            Poll();
            RunSwitchWorker(data, closed, token, trace, call =>
            {
                Guid session = registered.Task.WaitAsync(TimeSpan.FromSeconds(10), token).GetAwaiter().GetResult();
                var status = call(new()).Status;
                CheckSwitchState(status, data, settings, true, false);
                var controller = new PlaybackSaveController(PlaybackTransport(data), settings, status.Instance, launched, Poll, token);
                controller.CheckStatus(status);
                WorkerRequest stamped = null;
                var take = RehearseTake(signals, plan.Endpoint.Id, other.Id, token, () =>
                    stamped = new WorkerRequest { Command = "save", AfterEvent = status.Sequence }.ForDispatch());
                Require(stamped != null, "Missing trigger at the simulated cutoff.");
                Write(Path.Combine(root, "take.json"), take);
                saved = controller.Save(status.Sequence, stamped: stamped);
                Require(saved.Session == session && saved.Start == 1 && saved.End == 61,
                    "Retained Save missed the synthetic interval.");
                Write(Path.Combine(root, "publication.json"), saved);
                CheckControllerFaults(root, settings, saved, controller);
                trace.Add(new { saved.Request, saved.Session, saved.Start, saved.End });
            });
            using var ledger = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(authority, "replay-volume-reservations.json")));
            Require(ledger.RootElement.GetProperty("Owners").GetArrayLength() == 0 && !guard.Hold.Held && !guard.CapturePending
                && source.CaptureProducerAbsent && ((IReplaySessionSource)source).OutputProducerStopped
                && attempts == 1 && read(key).Model?.Playback?.FileHash == digest
                && ProfileCorrectionChecks.StartupFingerprint() == startup, "Incomplete worker cleanup.");
            Require(CheckPublishedFile(settings.OutputDirectory, saved.File) == (saved.Bytes, saved.Sha256),
                "Published replay changed after shutdown.");
            Poll();
        }
        catch (Exception e) { failure = e.ToString(); throw; }
        finally
        {
            Write(Path.Combine(root, "controller.json"), new {
                sha, digest, inputs, signals.a, signals.b, plan.Schedule.Exporter,
                takeHash = File.Exists(Path.Combine(root, "take.json")) ? HashFile(Path.Combine(root, "take.json")) : null,
                helper = HashFile(typeof(ReplayCalibrationRun).Assembly.Location), trace, attempts, saved,
                capture = false, playback = false, simulatedTimeline = true, closed = true, failure
            });
        }
        Console.WriteLine("Passed one offline worker Save, publication and closure. Independent file analysis still required.");
        return 0;
    }
}
