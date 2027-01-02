#nullable enable
using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    const string MeterConsent = "--open-selected-microphone-once-for-20s";
    const int MeterWindows = 23, MeterBlock = 480, MeterRate = ReferenceToneWindow.Rate;
    sealed record MeterBinding(string Input, string Helper, string Windows, string Core);
    sealed record MeterPoint(int Window, double? MarkerDb, double Fraction, double Power440, double Power660,
        bool Loud, bool Isolated, int Consecutive);

    static MeterBinding MeterIdentity(string input)
    {
        Require(input.Length == 64 && input.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'),
            "Use the full uppercase SHA-256 of the selected microphone ID.");
        return new(input, HashFile(typeof(ReplayCalibrationRun).Assembly.Location),
            HashFile(typeof(WorkerMicrophone).Assembly.Location), HashFile(typeof(MicrophoneInput).Assembly.Location));
    }

    internal static int ToneMeterCommand(string[] args)
    {
        if (args is ["--playback-dual-meter-plan"])
        {
            Console.WriteLine("Check uses generated samples and offscreen previews only. Live requires a reviewed " +
                "meter-check.json, its SHA-256, " + MeterConsent + " and a Start click within 30 seconds. " +
                "One selected microphone, 20 s maximum including startup. Escape or Stop cancels. " +
                "8 MiB private scratch. Levels and timing only. No desktop capture, playback, export or retry.");
            return 0;
        }
        if (args is ["--playback-dual-meter-check", var input, var scratch])
        {
            string root = Path.GetFullPath(scratch);
            var identity = MeterIdentity(input);
            FreshPlaybackFolder(root);
            CheckToneMeter(root);
            string proof = Path.Combine(root, "meter-check.json");
            Write(proof, identity);
            string hash = HashFile(proof);
            Require(ReadMeterProof(proof, hash) == identity, "Meter binding did not round-trip.");
            Console.WriteLine("Offline meter checks passed. No device access. Check SHA256 " + hash);
            return 0;
        }
        if (args is ["--playback-dual-meter-run", var path, var digest, MeterConsent])
        {
            string file = Path.GetFullPath(path);
            Require(file.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(file) == "meter-check.json", "Expected a private meter check.");
            string folder = Path.GetDirectoryName(file) ?? throw new IOException("Missing plan folder.");
            using var owner = TrustedStorage.Acquire(folder);
            var proof = ReadMeterProof(file, digest);
            CalibrationDesktop.RequireLocalDesktop();
            string root = Path.Combine(folder, "measurement");
            using (new FileStream(Path.Combine(folder, "meter.spent"), FileMode.CreateNew, FileAccess.Write))
            {
            }
            FreshPlaybackFolder(root);
            var mic = SelectMic(LoopbackAudio.MicrophoneDevices(), proof.Input);
            using var window = new MeterWindow(root, proof.Input, mic.Name);
            Application.Run(window);
            return window.ExitCode;
        }
        return 2;
    }

    static MeterBinding ReadMeterProof(string file, string digest)
    {
        TrustedStorage.ValidateFile(file);
        var proof = ReplayCalibrationCatalog.ReadEvidence<MeterBinding>(AdmissionInput(file, digest, 4096));
        Require(proof == MeterIdentity(proof.Input), "Recheck the changed meter build.");
        return proof;
    }

    sealed class MeterSamples
    {
        readonly ReferenceToneWindow _projection = new();
        internal readonly List<MeterPoint> Points = new(MeterWindows);
        internal long Cursor
        {
            get; private set;
        }
        internal bool Ready => Points.Count == MeterWindows && Points[^1].Consecutive >= 5;

        internal void Observe(ReadOnlySpan<float> samples, long start)
        {
            Require(start == Cursor && samples.Length == 2 * MeterBlock, "Meter lost sample continuity.");
            for (int i = 0; i < samples.Length; i += 2)
            {
                double value = samples[i];
                Require(double.IsFinite(value) && value == samples[i + 1], "Invalid microphone lane.");
                if (_projection.Add(value) is not { } reading)
                {
                    continue;
                }
                int streak = reading.Good ? (Points.LastOrDefault()?.Consecutive ?? 0) + 1 : 0;
                Points.Add(new(Points.Count + 1, reading.Marker == 0 ? null : 10 * Math.Log10(reading.Marker),
                    reading.Fraction, reading.Left, reading.Right, reading.Loud, reading.Isolated, streak));
            }
            Cursor += MeterBlock;
        }
    }

    // The limit starts at the user's click. The media clock starts later
    // and paces blocks only. Neither setup nor teardown extends consent.
    sealed class MeterLimit(Func<TimeSpan> elapsed, Func<bool> cancel)
    {
        internal bool Stopping() => cancel() || elapsed().TotalSeconds >= 20;
        internal void Check()
        {
            if (cancel())
            {
                throw new OperationCanceledException();
            }
            Require(elapsed().TotalSeconds < 20, "Microphone measurement timed out.");
        }
    }

    // 23 complete windows and 100 ms of delivery delay leave 1.5 s
    // for setup, scheduling and closure.
    static void DriveMeter(MeterSamples meter, Func<long> elapsedFrames, Action poll,
        Action<float[], long> mix, Action<MeterPoint> show, MeterLimit limit)
    {
        var stereo = new float[2 * MeterBlock];
        while (meter.Points.Count < MeterWindows)
        {
            limit.Check();
            poll();
            limit.Check();
            long start = meter.Cursor;
            if (elapsedFrames() < start + MeterBlock + MeterRate / 10)
            {
                Thread.Sleep(2);
                continue;
            }
            Array.Clear(stereo);
            int before = meter.Points.Count;
            mix(stereo, start);
            Require(meter.Cursor == start + MeterBlock, "Missing meter samples.");
            limit.Check();
            if (before != meter.Points.Count)
            {
                show(meter.Points[^1]);
            }
        }
        limit.Check();
    }

    static int RunMeter(string root, string inputHash, Action<MeterPoint> show, Stopwatch timer, Func<bool> cancel)
    {
        var meter = new MeterSamples();
        var limit = new MeterLimit(() => timer.Elapsed, cancel);
        WorkerMicrophone? control = null;
        bool closed = false;
        string? failure = null;
        try
        {
            limit.Check();
            control = DualInput.StartInput(root, inputHash, LoopbackAudio.MicrophoneDevices, meter.Observe);
            limit.Check();
            Require(control.Attach(true), "Cannot attach selected microphone.");
            try
            {
                var clock = MediaClock.Capture();
                long Frames() => clock.SamplesAtQpc(Stopwatch.GetTimestamp(), MeterRate);
                using var input = new LoopbackAudio.MicrophoneCapture(control, clock, limit.Stopping);
                void Poll()
                {
                    input.Poll();
                    Require(input.Fault == LoopbackAudio.InputFault.None && control.TryAcquire(out _, out _),
                        "Selected input unavailable.");
                }
                DriveMeter(meter, Frames, Poll, (samples, start) => input.Mix(samples, start), show, limit);
            }
            finally { control.Detach(); }
        }
        catch (Exception error) { failure = error.GetType().Name; }
        finally
        {
            control?.Stop();
            closed = control == null || (!control.Attached && !control.TryAcquire(out _, out _));
            if (failure == null && limit.Stopping())
            {
                failure = cancel() ? "Cancelled" : "TimedOut";
            }
            Write(Path.Combine(root, "meter.json"), new
            {
                inputHash,
                elapsedSeconds = timer.Elapsed.TotalSeconds,
                closed,
                failure,
                ready = closed && failure == null && meter.Ready,
                readings = meter.Points
            });
        }
        return !closed || failure != null ? 3 : meter.Ready ? 0 : 2;
    }
}
