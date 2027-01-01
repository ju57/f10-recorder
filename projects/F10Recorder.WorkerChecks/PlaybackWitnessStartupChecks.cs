using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    sealed record PacketTrace(ProbeSink.Row[] Rows);
    sealed record ProbeTrace(bool live, string failure, long origin, string a, string b, PacketTrace selected, PacketTrace competitor);

    // Reuse packet metadata only. Samples, virtual delivery, presentation and
    // all packets after the retained prefix are generated, never device data.
    sealed class StartupPort(string id, bool other, ProbeSink.Row[] prefix, int stopAfter = 6000) : IPlaybackSignalPort
    {
        readonly float[] _pcm = new float[960];
        int _index;
        public void Observe() { }
        public void Play() { }
        public void Dispose() => Array.Clear(_pcm);
        public void Pump(IPlaybackPacketSink sink)
        {
            if (_index >= stopAfter)
            {
                return;
            }
            var last = prefix[^1];
            int extra = _index - prefix.Length + 1;
            var row = extra <= 0 ? prefix[_index] :
                new ProbeSink.Row(480, checked(last.Position + (ulong)extra * 480), checked(last.Qpc100ns + extra * 100000L), 0);
            PlaybackSignal.Fill(other, _index++ * 480, _pcm);
            sink.Packet(id, row.Position, row.Qpc100ns, row.Flags, _pcm);
        }
    }

    static int CheckWitnessStartup(string[] args)
    {
        string root = Path.GetFullPath(args[1]);
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        CheckPlaybackSchedule(root);
        const long origin = 10000000;
        ProbeSink.Row[] Prefix(long delta = 0, uint flag = 1) =>
            [new(480, 480, origin + 100000, flag), new(480, 960, origin + 200000 + delta, 0)];
        int cutoffs = 0, markers = 0;
        SignalTake Run(long start, ProbeSink.Row[] a, ProbeSink.Row[] b, int stopB = 6000)
        {
            long now = start;
            cutoffs = markers = 0;
            var result = RunSignalTake("A", "B", (id, other) =>
                new StartupPort(id, other, other ? b : a, other ? stopB : 6000),
                () => now, (marker, _) =>
                {
                    if (marker != 0)
                    {
                        markers++;
                    }
                    return () => now;
                },
                _ => now += 100000, () => { }, CancellationToken.None, () => cutoffs++);
            Require(result.Origin == start && now == start + 600000000 && cutoffs == 1 && markers == 12 &&
                result.A.Length == 24 && result.B.Length == 24, "Startup altered the cue schedule.");
            return result;
        }
        var rejected = new Dictionary<string, string>();
        void Reject(string name, string reason, Action test, bool afterCue = false)
        {
            try { test(); }
            catch (IOException e) when (e.Message.Contains(reason, StringComparison.Ordinal))
            {
                Require(cutoffs == 0 && (afterCue ? markers > 0 : markers == 0), "Unexpected cue or cutoff.");
                rejected.Add(name, e.Message);
                return;
            }
            throw new IOException("Unexpected startup acceptance " + name);
        }
        var clean = Run(origin, Prefix(20000, 0), Prefix(-20000, 0));
        Require(clean.StartupA.DiscardedQpc == null && clean.StartupB.DiscardedQpc == null, "Discarded unflagged data.");
        var startup = Run(origin, Prefix(34299), Prefix(-22));
        Require(startup.StartupA.InitialDelta == 34299 && startup.StartupB.InitialDelta == -22 &&
            startup.StartupA.Intervals == 10 && startup.StartupB.Intervals == 10, "Wrong stabilization span.");
        Reject("unflagged", "Witness discontinuity", () => Run(origin, Prefix(20001, 0), Prefix()));
        Reject("negative", "Witness discontinuity", () => Run(origin, Prefix(), Prefix(-20001, 0)));
        Reject("position", "first packet transition", () => Run(origin, [Prefix()[0], Prefix()[1] with { Position = 961 }], Prefix()));
        Reject("repeat-flag", "first packet transition", () => Run(origin, Prefix(), [Prefix()[0], Prefix()[1] with { Flags = 1 }]));
        Reject("invalid-time", "Invalid selected startup packet", () => Run(origin, Prefix(0, 5), Prefix()));
        Reject("backwards", "startup time", () => Run(origin, Prefix(-100000), Prefix()));
        Reject("late-baseline", "first packet transition", () => Run(origin, Prefix(300001), Prefix()));
        Reject("missing", "Missing or late competitor", () => Run(origin, Prefix(), Prefix(), 0));
        Reject("too-short", "Missing or late competitor", () => Run(origin, Prefix(), Prefix(), 11));
        Reject("stalled", "Stalled competitor", () => Run(origin, Prefix(), Prefix(), 15));
        ProbeSink.Row[] Jump(int index, long delta = 20001, int gap = 0) =>
            Enumerable.Range(0, index + 1).Select(i => new ProbeSink.Row(480, (ulong)((i + 1) * 480 + (i == index ? gap : 0)),
                origin + (i + 1) * 100000L + (i == index ? delta : 0), i == 0 ? 1u : 0u)).ToArray();
        Reject("warmup", "Witness discontinuity", () => Run(origin, Jump(2), Prefix()));
        Reject("after-ready", "Witness discontinuity", () => Run(origin, Prefix(), Jump(20)));
        Reject("lost-frame", "Witness discontinuity", () => Run(origin, Jump(3, 0, 1), Prefix()));
        Reject("during-cue", "Witness discontinuity", () => Run(origin, Prefix(), Jump(105, -20001)), true);

        // A 479-frame packet spans 99,791 and 2/3 ticks. Exercise the
        // nearest tick on both sides of both limits after normal startup.
        void Boundary(int frames, long interval, long admission = origin + 1000000)
        {
            markers = cutoffs = 0;
            using var sink = new PlaybackWitnessStartup("A", false, origin);
            float[] zeros = new float[960];
            for (int i = 0; i < 10; i++)
            {
                sink.Packet("A", (ulong)i * 480, origin + i * 100000L, 0, zeros);
            }
            sink.Packet("A", 4800, origin + 1000000, 0, zeros.AsSpan(0, frames * 2));
            Require(sink.Ready != null, "Missing stable packet sequence.");
            sink.Check(admission);
            sink.Packet("A", 4800 + (ulong)frames, origin + 1000000 + interval, 0, zeros);
        }
        Boundary(479, 79792);
        Boundary(479, 119791);
        Reject("fraction-early", "Witness discontinuity", () => Boundary(479, 79791));
        Reject("fraction-late", "Witness discontinuity", () => Boundary(479, 119792));
        Reject("duplicate-time", "Witness discontinuity", () => Boundary(48, 0));
        Reject("reverse-time", "Witness discontinuity", () => Boundary(48, -1));
        Reject("late-delivery", "Missing or late selected", () => Boundary(480, 100000, origin + 5000001));
        object replay = null;
        if (args.Length == 4)
        {
            string path = Path.GetFullPath(args[2]);
            Require(path.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) && Path.GetFileName(path) == "probe.json", "Expected private probe.");
            TrustedStorage.ValidateFile(path);
            var input = JsonSerializer.Deserialize<ProbeTrace>(AdmissionInput(path, args[3], 3000000));
            Require(input is { live: true, failure: null, origin: > 0 } && input.a != input.b &&
                new[] { input.selected, input.competitor }.All(t => t.Rows.Length is >= 300 and <= 400 &&
                    t.Rows.All(r => r.Frames == 480)), "Expected completed 10 ms probe traces.");
            var take = Run(input.origin, input.selected.Rows, input.competitor.Rows);
            replay = new { hash = args[3], input.a, input.b, packetsA = input.selected.Rows.Length,
                packetsB = input.competitor.Rows.Length, take };
        }
        Write(Path.Combine(root, "startup.json"), new { simulated = true, capture = false, playback = false,
            helper = HashFile(typeof(ReplayCalibrationRun).Assembly.Location), clean = new { clean.StartupA, clean.StartupB },
            startup.StartupA, startup.StartupB, rejected, replay });
        Console.WriteLine($"Passed virtual startup, strict clock boundaries and {rejected.Count} rejection checks. No devices opened.");
        return 0;
    }
}
