#nullable enable
namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void CheckToneMeter(string root)
    {
        Require(ToneMeterCommand(["--playback-dual-meter-run", "invalid", "invalid"]) == 2 &&
            ToneMeterCommand(["--playback-dual-meter-run", "invalid", "invalid", DualConsent]) == 2,
            "The meter requires separate microphone-only consent.");
        Require(ReplayCalibrationCatalog.MicrophoneMarker(1e-6, .10) &&
            ReplayCalibrationCatalog.MicrophoneMarker(1e-6, 1.02) &&
            !ReplayCalibrationCatalog.MicrophoneMarker(.999e-6, 1) &&
            !ReplayCalibrationCatalog.MicrophoneMarker(.01, .09999) &&
            !ReplayCalibrationCatalog.MicrophoneMarker(.01, 1.02001) &&
            !new ToneReading(.01, .009, .000011, 0).Good &&
            !new ToneReading(.0001, .00005, 0, .000001).Good,
            "Reference thresholds changed.");

        var results = new List<object>();
        MeterSamples Scenario(string name, bool pass, Type? expected = null)
        {
            string folder = Path.Combine(root, name);
            FreshPlaybackFolder(folder);
            var meter = new MeterSamples();
            var control = DualInput.StartInput(folder, ControlledDualHash, () => [s_controlledDualMic], meter.Observe);
            var mono = new float[MeterBlock];
            long Now() => meter.Cursor + MeterBlock + MeterRate / 10;
            TimeSpan Elapsed() => TimeSpan.FromSeconds(name == "setup-expired" ||
                (name == "timeout" && meter.Points.Count >= 8) ? 20 : 0.3 + Now() / (double)MeterRate);
            void Poll()
            {
                if (name == "revoked" && meter.Points.Count == 7)
                {
                    control.Lost(control.State.Revision, s_controlledDualMic.Id, MicrophoneAccess.Denied, "simulated");
                }
                Require(control.TryAcquire(out _, out _), "Input revoked.");
            }
            void Mix(float[] stereo, long start)
            {
                Require(control.TryAcquire(out var lease, out _), "Missing lease.");
                int window = meter.Points.Count;
                double amount = name == "recover" ? window switch
                {
                    0 => 0,
                    1 => .0005,
                    _ => .04
                } : name == "lost" && window == MeterWindows - 1 ? 0 : .04;
                double interference = name == "recover" && window == 2 ? .5 : 0;
                for (int i = 0; i < mono.Length; i++)
                {
                    double t = Math.Tau * (start + i) / MeterRate;
                    double signal = name == "acoustic" ? Math.Sin(997.5 * t) + .625 * Math.Sin(1995 * t) :
                        Math.Sin(997 * t) + interference * Math.Sin(660 * t);
                    mono[i] = (float)(amount * signal);
                }
                control.Mix(stereo, start, mono, start, lease);
            }
            Type? failure = null;
            var shown = new List<MeterPoint>();
            try
            {
                Require(control.Attach(true), "Virtual microphone could not attach.");
                DriveMeter(meter, Now, Poll, Mix, shown.Add, new MeterLimit(Elapsed, () => name == "cancel" && shown.Count == 9));
            }
            catch (Exception ex) when (ex.GetType() == expected) { failure = ex.GetType(); }
            finally { control.Detach(); control.Stop(); }
            // A timeout between Mix and display must suppress the late reading.
            int visible = meter.Points.Count - (name == "timeout" ? 1 : 0);
            Require(failure == expected && meter.Ready == pass && shown.SequenceEqual(meter.Points.Take(visible))
                && (expected != null || meter.Points.Count == MeterWindows)
                && !control.Attached && !control.TryAcquire(out _, out _)
                && RecordingProfile.Load(Path.Combine(folder, "input-profile")).Settings.MicrophoneMode == "disabled",
                $"Unexpected {name} meter result or lingering microphone consent.");
            results.Add(new
            {
                name,
                ready = meter.Ready,
                failure = failure?.Name,
                readings = shown
            });
            return meter;
        }

        var points = Scenario("recover", true).Points;
        Require(points[0] is { MarkerDb: null, Loud: false } &&
            points[1] is { Loud: false, Isolated: true } &&
            points[2] is { Loud: true, Isolated: false, Fraction: > .79 and < .81 } &&
            points[^1] is { Consecutive: 20, MarkerDb: > -31.1 and < -30.8 }, "Level or isolation feedback failed.");
        var acoustic = Scenario("acoustic", true).Points;
        Require(acoustic.All(p => p.Fraction is > .35 and < .50 && p.Isolated && p.Loud),
            "Detuned microphone marker lost.");
        Require(Scenario("lost", false).Points[^1].Consecutive == 0, "A stale pass survived.");
        Require(Scenario("cancel", false, typeof(OperationCanceledException)).Points.Count == 9 &&
            Scenario("setup-expired", false, typeof(IOException)).Points.Count == 0 &&
            Scenario("revoked", false, typeof(IOException)).Points.Count == 7 &&
            Scenario("timeout", false, typeof(IOException)).Points.Count == 8, "Unexpected interruption timing.");
        MeterWindow.Preview(Path.Combine(root, "waiting.png"), null);
        MeterWindow.Preview(Path.Combine(root, "quiet.png"), points[1]);
        MeterWindow.Preview(Path.Combine(root, "interference.png"), points[2]);
        MeterWindow.Preview(Path.Combine(root, "steady.png"), points[7]);
        MeterWindow.Preview(Path.Combine(root, "acoustic.png"), acoustic[4]);
        Write(Path.Combine(root, "controls.json"), new
        {
            simulated = true,
            results
        });
    }
}
