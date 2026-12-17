#nullable enable
using System.Diagnostics;
using System.Security.Cryptography;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    readonly record struct ToneReading(double MeanSquare, double Marker, double Left, double Right)
    {
        internal double Fraction => MeanSquare == 0 ? 0 : Marker / MeanSquare;
        internal bool Loud => MeanSquare >= 1e-6 && Marker >= 1e-6;
        internal bool Isolated => ReplayCalibrationCatalog.MarkerIsolated(Math.Max(Left, Right), Marker);
        internal bool Good => Loud && Isolated && ReplayCalibrationCatalog.MicrophoneMarker(Marker, Fraction);
    }

    // Both the standalone meter and the capture guard measure the same
    // 0.8-second window. No samples survive the projection.
    sealed class ReferenceToneWindow
    {
        internal const int Rate = 48000, Window = 38400;
        static readonly (double Sin, double Cos)[] Mic = Wave(997), Left = Wave(440), Right = Wave(660);
        static (double, double)[] Wave(int hz) =>
            Enumerable.Range(0, Window).Select(i => Math.SinCos(2 * Math.PI * hz * i / Rate)).ToArray();

        struct Projection
        {
            double sin, cos;
            internal void Add(double v, (double Sin, double Cos) wave)
            {
                sin += v * wave.Sin;
                cos += v * wave.Cos;
            }
            internal readonly double Power => 2 * (sin * sin + cos * cos) / ((double)Window * Window);
        }

        int offset;
        double power;
        Projection mic, left, right;
        static ReferenceToneWindow()
        {
        } // Initialize before entering the audio writer.

        internal void Skip(long frames)
        {
            if (frames >= Window - offset)
                Reset();
            else
                offset += (int)frames;
        }

        internal ToneReading? Add(double v)
        {
            power += v * v;
            mic.Add(v, Mic[offset]);
            left.Add(v, Left[offset]);
            right.Add(v, Right[offset]);
            if (++offset != Window)
                return null;
            var reading = new ToneReading(power / Window, mic.Power, left.Power, right.Power);
            Reset();
            return reading;
        }

        void Reset()
        {
            offset = 0;
            power = 0;
            mic = left = right = default;
        }
    }

    // One instance per foreground handoff. The independent decode still
    // has to pass on both actual exported files.
    sealed class DualInput : IDisposable
    {
        const int Rate = ReferenceToneWindow.Rate, Window = ReferenceToneWindow.Window;
        readonly ReferenceToneWindow projection = new();
        readonly string root, inputHash;
        readonly bool simulated;
        readonly GeneratedMixer? generator;
        readonly IncrementalHash? generatedHash;
        internal long Cursor => cursor;
        internal string VerifiedInputHash => inputHash;
        internal long Observed => observedFrames;
        internal string? GeneratedHash
        {
            get; private set;
        }
        internal string? ClosureHash
        {
            get; private set;
        }
        readonly object gate = new();
        internal readonly WorkerMicrophone Control;
        long cursor, lastPacket, started, lastGoodFrame, observedFrames;
        int windows, stable, bad, gaps;
        double best;
        bool closed, failed;

        internal DualInput(string root, string inputHash, Func<MicrophoneDevice[]> inventory, bool simulated,
            GeneratedSignal? signal = null)
        {
            this.root = root;
            this.inputHash = inputHash;
            this.simulated = simulated;
            if (signal == null)
                Control = StartInput(root, inputHash, inventory, Observe);
            else
            {
                Require(inputHash == ControlledDualHash && signal.Revision == GeneratedRevision &&
                    signal.Seed == SignalSeed(signal.Case), "Invalid virtual input binding.");
                Control = StartInput(root, inputHash, () => [ControlledDualMic], Observe, MixGenerated);
                generatedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                generator = new GeneratedMixer(Control, signal.Seed, generatedHash);
            }
        }

        void MixGenerated(byte[] data, int offset, int count, long start) => (generator ?? throw new IOException("Missing generated mixer.")).Mix(data, offset, count, start);

        internal static WorkerMicrophone StartInput(string root, string inputHash, Func<MicrophoneDevice[]> inventory,
            Action<ReadOnlySpan<float>, long> observe, Action<byte[], int, int, long>? mixer = null)
        {
            var mic = SelectMic(inventory(), inputHash);
            // Never enable a persisted preference, including the test profile.
            var settings = new Settings();
            new MicrophoneChoice(mic.Id, mic.Name, "disabled").Store(settings);
            string profile = Path.Combine(root, "input-profile");
            TrustedStorage.CreatePrivateDirectory(profile);
            RecordingProfile.Load(profile).Commit(settings, false, false, false);
            var control = new WorkerMicrophone(inventory) { CalibrationSamples = observe, CalibrationMixer = mixer };
            try
            {
                control.Start(RecordingProfile.Load(profile), _ => { });
                var state = control.State;
                Require(state.Choice.Id == mic.Id && state.Choice.Mode == "disabled", "Unexpected microphone preference.");
                control.Change(new(state.Revision, MicrophoneAction.Enable), Stopwatch.GetTimestamp(), CancellationToken.None);
                Require(control.TryAcquire(out _, out var selected) && selected == mic.Id, "Microphone was not enabled.");
                return control;
            }
            catch { control.Stop(); throw; }
        }

        // Called synchronously by the packet writer. Only accumulated
        // projections and counters survive. No disk or device work in Mix.
        void Observe(ReadOnlySpan<float> samples, long start)
        {
            lock (gate)
            {
                if (closed || failed)
                    return;
                if (start < cursor)
                {
                    failed = true;
                    return;
                }
                if (start != cursor)
                {
                    gaps++;
                    // Preserve the phase across tiny PTS gaps. Missing frames
                    // contribute zero energy and never count as observations.
                    projection.Skip(start - cursor);
                }
                lastPacket = Stopwatch.GetTimestamp();
                cursor = start + samples.Length / 2;
                observedFrames += samples.Length / 2;
                for (int i = 0; i < samples.Length; i += 2)
                {
                    long frame = start + i / 2 + 1;
                    if (stable > 0 && frame - lastGoodFrame > 4 * Window)
                    {
                        failed = true;
                        return;
                    }
                    double v = samples[i];
                    if (!double.IsFinite(v) || v != samples[i + 1])
                    {
                        failed = true;
                        return;
                    }
                    if (projection.Add(v) is not { } reading)
                        continue;
                    windows++;
                    best = Math.Max(best, reading.Fraction);
                    if (reading.Good)
                    {
                        stable++;
                        lastGoodFrame = frame;
                        bad = 0;
                    }
                    else if (++bad >= 4 && stable > 0)
                        failed = true;
                }
            }
        }

        internal void Check(long? controlledTick = null)
        {
            Require(simulated || !controlledTick.HasValue, "A real input requires the monotonic clock.");
            Require(Control.TryAcquire(out _, out string id) && ReplayReferenceModel.Hash(id) == inputHash,
                "The selected microphone is no longer available.");
            lock (gate)
            {
                long now = controlledTick ?? Stopwatch.GetTimestamp();
                if (started == 0)
                    started = now;
                Require(!closed && !failed && (stable > 0 || Stopwatch.GetElapsedTime(started, now).TotalSeconds < 6)
                    && (lastPacket == 0 || Stopwatch.GetElapsedTime(lastPacket, now).TotalSeconds < 3),
                    generator == null ? "Microphone reference lost or unstable. Stop and inspect the 997 Hz signal."
                        : "The generated calibration signal stalled or lost its marker.");
            }
        }

        internal void Finish()
        {
            Check();
            Require(!Control.Attached && stable > 0 && observedFrames >= 60 * Rate,
                "Microphone closure or one minute of reference input unconfirmed.");
            if (generator != null)
            {
                Require(generator.Frames == observedFrames && generator.Cursor == cursor, "Generated microphone coverage changed.");
                GeneratedHash = Convert.ToHexString((generatedHash ?? throw new IOException("Missing generated hash.")).GetHashAndReset());
            }
            Close(true);
        }

        public void Dispose() => Close(false);

        void Close(bool complete)
        {
            if (closed)
                return;
            try
            {
                Control.Stop();
            }
            finally { generatedHash?.Dispose(); }
            bool detached = !Control.Attached;
            lock (gate)
            {
                closed = true;
                var closure = new
                {
                    inputHash,
                    simulated,
                    complete,
                    detached,
                    GeneratedHash,
                    cursor,
                    observedFrames,
                    windows,
                    stable,
                    lastGoodFrame,
                    gaps,
                    best,
                    failed,
                    finalBadWindows = bad
                };
                ClosureHash = ReplayCalibrationCatalog.ByteHash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(closure, Json));
                Write(Path.Combine(root, "dual-input.json"), closure);
            }
            Require(detached && !Control.TryAcquire(out _, out _), "Microphone shutdown unconfirmed.");
        }
    }
}
