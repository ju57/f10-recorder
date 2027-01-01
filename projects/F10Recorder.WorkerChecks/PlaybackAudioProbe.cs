using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Diagnostic only. Report the raw startup interval even when the take
    // would quarantine a flagged first packet before measuring continuity.
    sealed class ProbeSink(string id, bool other, long origin) : IPlaybackPacketSink, IDisposable
    {
        readonly PlaybackSignalWitness _strict = new(id, other, origin);
        internal sealed record Row(int Frames, ulong Position, long Qpc100ns, uint Flags);
        internal readonly List<Row> Rows = [];
        internal readonly double[] PeakRms = new double[4];
        internal string Failure;
        internal int? FailedPacket;
        public void Dispose() => _strict.Dispose();

        public void Packet(string actual, ulong position, long qpc100ns, uint flags, ReadOnlySpan<float> samples)
        {
            Require(actual == id && samples.Length > 0 && samples.Length % 2 == 0 && Rows.Count < 1400,
                "Invalid or excessive probe packets.");
            Rows.Add(new(samples.Length / 2, position, qpc100ns, flags));
            if (Failure == null)
            {
                try { _strict.Packet(actual, position, qpc100ns, flags, samples); }
                catch (IOException ex) { Failure = ex.Message; FailedPacket = Rows.Count; }
            }
            // Only four aggregate signal levels, never retain loopback samples.
            if ((flags & 6) != 0)
            {
                return;
            }
            for (int i = 0; i < PeakRms.Length; i++)
            {
                long offset = qpc100ns - origin - PlaybackSignal.CueMs[i] * 10000L;
                if (offset is < 0 or >= 2500000)
                {
                    continue;
                }
                double power = 0;
                foreach (float x in samples)
                {
                    power += (double)x * x;
                }
                Require(double.IsFinite(power), "Invalid probe levels.");
                PeakRms[i] = Math.Max(PeakRms[i], Math.Sqrt(power / samples.Length));
            }
        }

        internal object Report() => new { Failure, FailedPacket, PeakRms, Rows };
    }

    internal static int AudioProbeCommand(string[] args)
    {
        if (args is ["--playback-audio-probe-plan"])
        {
            Console.WriteLine("--playback-audio-probe-check <stereo.json> <plan-SHA256> <competitor-ID-hash> <fresh-folder> " +
                "simulates both ports offline. --playback-audio-probe-replay <fresh-folder> [<probe.json> <SHA256>] " +
                "checks startup, scheduling and 500 ms black probes with virtual time and generated samples only. " +
                "--playback-audio-probe with the same arguments as --playback-audio-probe-check and " +
                "--play-and-monitor-both-once plays and observes both named mixes for 3.2 s, 6 s deadline. " +
                "Other sounds may be present. Keep packet metadata and aggregate levels only. 3 MB. " +
                "No desktop capture, microphone, volume changes, replay or export. stop.request stops the probe.");
            return 0;
        }
        if (args is ["--playback-audio-probe-replay", _] or ["--playback-audio-probe-replay", _, _, _])
        {
            return CheckWitnessStartup(args);
        }
        static bool Acknowledged(string[] input) =>
            input is ["--playback-audio-probe", _, _, _, _, "--play-and-monitor-both-once"];
        bool live = Acknowledged(args);
        if (!live && args is not ["--playback-audio-probe-check", _, _, _, _])
        {
            return 2;
        }
        var (plan, a, b) = ReadSignalPair(args[1], args[2], args[3]);
        string root = Path.GetFullPath(args[4]);
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        Require(new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace >= PlaybackFloor + 3000000, "Probe reserve.");
        if (!live)
        {
            Require(!Acknowledged(["--playback-audio-probe", .. args[1..]]), "Unacknowledged live probe.");
        }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        long clock = 10000000, origin = 0;
        long Now() => live ? SignalTime(Stopwatch.GetTimestamp()) : clock;
        var events = new List<string>();
        ProbeSink first = null, second = null;
        string failure = null;
        string stop = Path.Combine(root, "stop.request");
        void Check()
        {
            limit.Token.ThrowIfCancellationRequested();
            if (File.Exists(stop))
            {
                throw new OperationCanceledException("Audio probe stopped.");
            }
        }
        IPlaybackSignalPort Open(string id, bool other)
        {
            Check();
            if (live)
            {
                return new PlaybackSignalPort(id, other);
            }
            var pcm = new float[4 * PlaybackSignal.Rate * 2];
            PlaybackSignal.Fill(other, 0, pcm);
            return new SimulatedPort(id, pcm, clock, events, other ? "B" : "A", other ? "clock" : "position");
        }
        try
        {
            PlaybackSignalPair.Run(a.Id, b.Id, Open, () =>
            {
                Check();
                origin = Now();
                return (first = new(a.Id, false, origin), second = new(b.Id, true, origin));
            }, () =>
            {
                Check();
                if (Now() - origin >= 32000000)
                {
                    return false;
                }
                if (live)
                {
                    Thread.Sleep(2);
                }
                else
                {
                    clock += 100000;
                }
                return true;
            }, limit.Token);
            Check();
            Require(first.Rows.Count > 1 && second.Rows.Count > 1, "Missing loopback packets.");
            if (!live)
            {
                Require(first.FailedPacket == 201 && second.FailedPacket == 201 &&
                    first.Failure.Contains("Frame delta=1,") && second.Failure.Contains("clock delta (100 ns)=100000.333,") &&
                    first.Rows.Count > 290 && second.Rows.Count > 310 &&
                    first.PeakRms[0] > .01 && first.PeakRms[1] == 0 && second.PeakRms[0] == 0 && second.PeakRms[1] > .01 &&
                    first.PeakRms[2] > .01 && second.PeakRms[2] > .01 && first.PeakRms[3] == 0 && second.PeakRms[3] == 0 &&
                    events.SequenceEqual(["A-observe", "B-observe", "A-play", "B-play", "B-dispose", "A-dispose"]),
                    "Audio probe simulation failed.");
                Console.WriteLine("Simulated both faults, continued diagnostics, signal windows and disposal. No devices opened.");
            }
            else
            {
                Console.WriteLine($"Audio-only diagnostic complete. Selected {first.Rows.Count} packets, " +
                $"competitor {second.Rows.Count} packets. Strict packet rejections: " +
                $"selected={first.Failure ?? "none"}, competitor={second.Failure ?? "none"}.");
            }
            return 0;
        }
        catch (Exception ex) { failure = ex.Message; throw; }
        finally
        {
            first?.Dispose();
            second?.Dispose();
            Write(Path.Combine(root, "probe.json"), new { live, failure, origin, end = Now(),
                strictPacketsAccepted = failure == null && first?.Failure == null && second?.Failure == null,
                planHash = args[2], plan.NamedHash, helper = HashFile(typeof(ReplayCalibrationRun).Assembly.Location),
                a = a.IdHash, b = b.IdHash, selected = first?.Report(), competitor = second?.Report() }, 3000000);
        }
    }
}
