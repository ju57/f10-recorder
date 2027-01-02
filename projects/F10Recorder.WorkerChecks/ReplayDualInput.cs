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
        static readonly (double Sin, double Cos)[] s_mic = Wave(997), s_left = Wave(440), s_right = Wave(660);
        static (double, double)[] Wave(int hz) =>
            Enumerable.Range(0, Window).Select(i => Math.SinCos(2 * Math.PI * hz * i / Rate)).ToArray();

        struct Projection
        {
            double _sin, _cos;
            internal void Add(double v, (double Sin, double Cos) wave)
            {
                _sin += v * wave.Sin;
                _cos += v * wave.Cos;
            }
            internal readonly double Power => 2 * (_sin * _sin + _cos * _cos) / ((double)Window * Window);
        }

        int _offset;
        double _power;
        Projection _mic, _left, _right;
        static ReferenceToneWindow()
        {
        } // Initialize before entering the audio writer.

        internal void Skip(long frames)
        {
            if (frames >= Window - _offset)
            {
                Reset();
            }
            else
            {
                _offset += (int)frames;
            }
        }

        internal ToneReading? Add(double v)
        {
            _power += v * v;
            _mic.Add(v, s_mic[_offset]);
            _left.Add(v, s_left[_offset]);
            _right.Add(v, s_right[_offset]);
            if (++_offset != Window)
            {
                return null;
            }
            var reading = new ToneReading(_power / Window, _mic.Power, _left.Power, _right.Power);
            Reset();
            return reading;
        }

        void Reset()
        {
            _offset = 0;
            _power = 0;
            _mic = _left = _right = default;
        }
    }

    // One instance per foreground handoff. The independent decode still
    // has to pass on both actual exported files.
    sealed class DualInput : IDisposable
    {
        const int Rate = ReferenceToneWindow.Rate, Window = ReferenceToneWindow.Window;
        readonly ReferenceToneWindow _projection = new();
        readonly string _root, _inputHash;
        readonly bool _simulated;
        readonly GeneratedMixer? _generator;
        readonly IncrementalHash? _generatedHash;
        internal long Cursor => _cursor;
        internal string VerifiedInputHash => _inputHash;
        internal long Observed => _observedFrames;
        internal string? GeneratedHash
        {
            get; private set;
        }
        internal string? ClosureHash
        {
            get; private set;
        }
        readonly object _gate = new();
        internal readonly WorkerMicrophone Control;
        long _cursor, _lastPacket, _started, _lastGoodFrame, _observedFrames;
        int _windows, _stable, _bad, _gaps;
        double _best;
        bool _closed, _failed;

        internal DualInput(string root, string inputHash, Func<MicrophoneDevice[]> inventory, bool simulated,
            GeneratedSignal? signal = null)
        {
            this._root = root;
            this._inputHash = inputHash;
            this._simulated = simulated;
            if (signal == null)
            {
                Control = StartInput(root, inputHash, inventory, Observe);
            }
            else
            {
                Require(inputHash == ControlledDualHash && signal.Revision == GeneratedRevision &&
                    signal.Seed == SignalSeed(signal.Case), "Invalid virtual input binding.");
                Control = StartInput(root, inputHash, () => [s_controlledDualMic], Observe, MixGenerated);
                _generatedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                _generator = new GeneratedMixer(Control, signal.Seed, _generatedHash);
            }
        }

        void MixGenerated(byte[] data, int offset, int count, long start) => (_generator ?? throw new IOException("Missing generated mixer.")).Mix(data, offset, count, start);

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
            lock (_gate)
            {
                if (_closed || _failed)
                {
                    return;
                }
                if (start < _cursor)
                {
                    _failed = true;
                    return;
                }
                if (start != _cursor)
                {
                    _gaps++;
                    // Preserve the phase across tiny PTS gaps. Missing frames
                    // contribute zero energy and never count as observations.
                    _projection.Skip(start - _cursor);
                }
                _lastPacket = Stopwatch.GetTimestamp();
                _cursor = start + samples.Length / 2;
                _observedFrames += samples.Length / 2;
                for (int i = 0; i < samples.Length; i += 2)
                {
                    long frame = start + i / 2 + 1;
                    if (_stable > 0 && frame - _lastGoodFrame > 4 * Window)
                    {
                        _failed = true;
                        return;
                    }
                    double v = samples[i];
                    if (!double.IsFinite(v) || v != samples[i + 1])
                    {
                        _failed = true;
                        return;
                    }
                    if (_projection.Add(v) is not { } reading)
                    {
                        continue;
                    }
                    _windows++;
                    _best = Math.Max(_best, reading.Fraction);
                    if (reading.Good)
                    {
                        _stable++;
                        _lastGoodFrame = frame;
                        _bad = 0;
                    }
                    else if (++_bad >= 4 && _stable > 0)
                    {
                        _failed = true;
                    }
                }
            }
        }

        internal void Check(long? controlledTick = null)
        {
            Require(_simulated || !controlledTick.HasValue, "A real input requires the monotonic clock.");
            Require(Control.TryAcquire(out _, out string id) && ReplayReferenceModel.Hash(id) == _inputHash,
                "The selected microphone is no longer available.");
            lock (_gate)
            {
                long now = controlledTick ?? Stopwatch.GetTimestamp();
                if (_started == 0)
                {
                    _started = now;
                }
                Require(!_closed && !_failed && (_stable > 0 || Stopwatch.GetElapsedTime(_started, now).TotalSeconds < 6)
                    && (_lastPacket == 0 || Stopwatch.GetElapsedTime(_lastPacket, now).TotalSeconds < 3),
                    _generator == null ? "Microphone reference lost or unstable. Stop and inspect the 997 Hz signal."
                        : "The generated calibration signal stalled or lost its marker.");
            }
        }

        internal void Finish()
        {
            Check();
            Require(!Control.Attached && _stable > 0 && _observedFrames >= 60 * Rate,
                "Microphone closure or one minute of reference input unconfirmed.");
            if (_generator != null)
            {
                Require(_generator.Frames == _observedFrames && _generator.Cursor == _cursor, "Generated microphone coverage changed.");
                GeneratedHash = Convert.ToHexString((_generatedHash ?? throw new IOException("Missing generated hash.")).GetHashAndReset());
            }
            Close(true);
        }

        public void Dispose() => Close(false);

        void Close(bool complete)
        {
            if (_closed)
            {
                return;
            }
            try
            {
                Control.Stop();
            }
            finally { _generatedHash?.Dispose(); }
            bool detached = !Control.Attached;
            lock (_gate)
            {
                _closed = true;
                var closure = new
                {
                    inputHash = _inputHash,
                    simulated = _simulated,
                    complete,
                    detached,
                    GeneratedHash,
                    cursor = _cursor,
                    observedFrames = _observedFrames,
                    windows = _windows,
                    stable = _stable,
                    lastGoodFrame = _lastGoodFrame,
                    gaps = _gaps,
                    best = _best,
                    failed = _failed,
                    finalBadWindows = _bad
                };
                ClosureHash = ReplayCalibrationCatalog.ByteHash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(closure, s_json));
                Write(Path.Combine(_root, "dual-input.json"), closure);
            }
            Require(detached && !Control.TryAcquire(out _, out _), "Microphone shutdown unconfirmed.");
        }
    }
}
