using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // One instance per foreground handoff. No samples are retained. The
    // independent decode still has to pass on both actual exported files.
    sealed class DualInput : IDisposable
    {
        const int Rate = 48000, Window = 38400;
        static readonly double[] Sin = Wave(Math.Sin), Cos = Wave(Math.Cos);
        static double[] Wave(Func<double, double> f) =>
            Enumerable.Range(0, Window).Select(i => f(2 * Math.PI * 997 * i / Rate)).ToArray();

        readonly string root, inputHash;
        readonly bool simulated;
        readonly object gate = new();
        internal readonly WorkerMicrophone Control;
        long cursor, lastPacket, started, lastGoodFrame, observedFrames;
        int offset, windows, stable, bad, gaps;
        double power, sin, cos, best;
        bool closed, failed;

        internal DualInput(string root, string inputHash, Func<MicrophoneDevice[]> inventory, bool simulated)
        {
            this.root = root;
            this.inputHash = inputHash;
            this.simulated = simulated;
            _ = Sin.Length; // Initialize projections before entering the audio writer.
            var mic = SelectMic(inventory(), inputHash);
            // Never enable a persisted preference, including the test profile.
            var settings = new Settings();
            new MicrophoneChoice(mic.Id, mic.Name, "disabled").Store(settings);
            string profile = Path.Combine(root, "input-profile");
            TrustedStorage.CreatePrivateDirectory(profile);
            RecordingProfile.Load(profile).Commit(settings, false, false, false);
            Control = new WorkerMicrophone(inventory) { CalibrationSamples = Observe };
            try
            {
                Control.Start(RecordingProfile.Load(profile), _ => { });
                var state = Control.State;
                Require(state.Choice.Id == mic.Id && state.Choice.Mode == "disabled", "Unexpected microphone preference.");
                Control.Change(new(state.Revision, MicrophoneAction.Enable), Stopwatch.GetTimestamp(), CancellationToken.None);
                Require(Control.TryAcquire(out _, out var selected) && selected == mic.Id, "Microphone was not enabled.");
            }
            catch { Control.Stop(); throw; }
        }

        // Called synchronously by the packet writer. Only accumulated
        // projections and counters survive. No disk or device work in Mix.
        void Observe(ReadOnlySpan<float> samples, long start)
        {
            lock (gate)
            {
                if (closed || failed) return;
                if (start < cursor) { failed = true; return; }
                if (start != cursor)
                {
                    gaps++;
                    // Preserve the phase across tiny PTS gaps. Missing frames
                    // contribute zero energy and never count as observations.
                    if (start - cursor >= Window - offset) Reset();
                    else offset += (int)(start - cursor);
                }
                lastPacket = Stopwatch.GetTimestamp();
                cursor = start + samples.Length / 2;
                observedFrames += samples.Length / 2;
                for (int i = 0; i < samples.Length; i += 2)
                {
                    long frame = start + i / 2 + 1;
                    if (stable > 0 && frame - lastGoodFrame > 4 * Window) { failed = true; return; }
                    double v = samples[i];
                    if (!double.IsFinite(v) || v != samples[i + 1]) { failed = true; return; }
                    power += v * v;
                    sin += v * Sin[offset];
                    cos += v * Cos[offset];
                    if (++offset != Window) continue;
                    windows++;
                    double fraction = power == 0 ? 0 : 2 * (sin * sin + cos * cos) / (power * Window);
                    best = Math.Max(best, fraction);
                    if (power / Window >= 1e-6 && fraction is >= .98 and <= 1.02)
                    {
                        stable++;
                        lastGoodFrame = frame;
                        bad = 0;
                    }
                    else if (++bad >= 4 && stable > 0) failed = true;
                    Reset();
                }
            }
        }

        void Reset() { offset = 0; power = sin = cos = 0; }

        internal void Check(long? controlledTick = null)
        {
            Require(simulated || !controlledTick.HasValue, "A real input requires the monotonic clock.");
            Require(Control.TryAcquire(out _, out string id) && ReplayReferenceModel.Hash(id) == inputHash,
                "The selected microphone is no longer available.");
            lock (gate)
            {
                long now = controlledTick ?? Stopwatch.GetTimestamp();
                if (started == 0) started = now;
                Require(!closed && !failed && (stable > 0 || Stopwatch.GetElapsedTime(started, now).TotalSeconds < 6)
                    && (lastPacket == 0 || Stopwatch.GetElapsedTime(lastPacket, now).TotalSeconds < 3),
                    "Microphone reference lost or unstable. Stop and inspect the 997 Hz signal.");
            }
        }

        internal void Finish()
        {
            Check();
            Require(!Control.Attached && stable > 0 && observedFrames >= 60 * Rate,
                "Microphone closure or one minute of reference input unconfirmed.");
            Close(true);
        }

        public void Dispose() => Close(false);

        void Close(bool complete)
        {
            if (closed) return;
            Control.Stop();
            bool detached = !Control.Attached;
            lock (gate)
            {
                closed = true;
                Write(Path.Combine(root, "dual-input.json"), new { inputHash, simulated, complete, detached,
                    cursor, observedFrames, windows, stable, lastGoodFrame, gaps, best, failed, finalBadWindows = bad });
            }
            Require(detached && !Control.TryAcquire(out _, out _), "Microphone shutdown unconfirmed.");
        }
    }
}
