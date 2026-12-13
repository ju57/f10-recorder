using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Deliver complete 10 ms packets, independently of the variable loop cadence.
    sealed class ScheduledPort(string id, bool other, long origin, Func<long> now) : IPlaybackSignalPort
    {
        readonly float[] pcm = new float[960];
        int index;
        public void Observe() { }
        public void Play() { }
        public void Dispose() => Array.Clear(pcm);
        public void Pump(IPlaybackPacketSink sink)
        {
            while (index < 6000 && origin + (index + 1) * 100000L <= now())
            {
                PlaybackSignal.Fill(other, index * 480, pcm);
                sink.Packet(id, (ulong)index * 480, origin + (index + 1) * 100000L, 0, pcm);
                index++;
            }
        }
    }

    static void CheckPlaybackSchedule(string root)
    {
        const long origin = 100000000000, ms = 10000;
        const string late = "Missing, late or reordered visual cue.";
        long tick = origin;
        var stages = new PlaybackSchedule(() => tick);
        stages.Health(() => tick += ms, () => tick += 2 * ms, () => tick += 3 * ms);
        var sample = stages.Checks.Single();
        Require(sample.Start == origin && sample.Pumped == origin + ms && sample.Safe == origin + 3 * ms &&
            sample.Validated == origin + 6 * ms && sample.Failed == null, "Health timings mixed stages.");
        var cases = new List<object>();
        void Run(string mode, long step = 20000, long cost = 0, long delay = 133251, string expected = null)
        {
            long clock = origin;
            long Now() => clock;
            var schedule = new PlaybackSchedule(Now);
            bool injected = false;
            int cutoffs = 0;
            void Status()
            {
                if (schedule.Origin100ns == null || schedule.Cutoff100ns != null) return;
                if (!injected && clock >= origin + 29850 * ms && mode is not ("display" or "unmatched"))
                {
                    injected = true;
                    clock += delay;
                    if (mode == "lost") throw new IOException("Capture lost readiness.");
                }
                clock += cost;
            }
            void Health() => schedule.Health(() => { }, () => { }, Status);
            long Present(byte id, PlaybackPresentation row)
            {
                long Qpc() => (long)((Int128)clock * Stopwatch.Frequency / 10000000);
                long start = Qpc();
                row.Submit = start;
                row.PresentReturn = start;
                row.PresentResult = 0;
                row.Expected = 1;
                if (id == 23 && mode == "display") { injected = true; clock += delay; }
                clock += 10 * ms;
                long end = Qpc();
                bool unmatched = id == 23 && mode == "unmatched";
                if (unmatched) injected = true;
                long displayed = GpuPacingSource.AwaitDisplay(id, 1, start, flushes => flushes == 0
                    ? new(0, 0, 0, 0, 0, start)
                    : new(0, 1, 42, unmatched ? 43u : 42u, end, end),
                    () => { }, null, () => { }, row);
                Require(displayed == end && row.FirstQuery == start && row.Matched == end,
                    "First and matching queries were conflated.");
                return clock;
            }
            string failure = null;
            try
            {
                RunSignalTake("A", "B", (id, other) => new ScheduledPort(id, other, origin, Now), Now,
                    Present, () => schedule.Wait(() => { }, () => clock += step), Health,
                    CancellationToken.None, () => cutoffs++, schedule);
                Health();
            }
            catch (IOException e) { failure = e.Message; }
            finally
            {
                // Preserve a regression in a later case without overwriting the baseline.
                string file = failure != expected ? $"unexpected-{mode}-{step}-{cost}" : mode;
                if (failure != null || expected != null || mode == "status" && step == 20000 && cost == 0)
                    Write(Path.Combine(root, file + ".json"), new { simulated = true, failure, schedule });
            }
            Require(injected && failure == expected, $"Unexpected {mode} schedule result: {failure ?? "accepted"}");
            if (mode == "unmatched")
            {
                Require(cutoffs == 0 && schedule.Transitions[^1] is { Id: 23, FirstQuery: not null,
                    Matched: null, Displayed: null, Observed100ns: null }, "Invalid refresh was credited.");
                return;
            }
            if (mode is "lost" or "stall")
            {
                var last = schedule.Checks[^1];
                Require(cutoffs == 0 && schedule.Cutoff100ns == null &&
                    (mode != "lost" || last.Validated == null && last.Failed - last.Safe == delay),
                    "Incomplete health check crossed cutoff.");
                return;
            }
            Require(cutoffs == 1 && schedule.Origin100ns == origin && schedule.Cutoff100ns >= origin + 60000 * ms &&
                schedule.Transitions.Count == 24 && schedule.Checks.Count == (failure == null ? 242 : 241),
                "Missing transition, health check or cutoff.");
            for (int i = 0; i < 240; i++)
            {
                long due = origin + (175 + 250 * i) * ms;
                var check = schedule.Checks[i + 1];
                Require(check.Start >= due && check.Start < due + step && check.Validated.HasValue,
                    "Periodic check drifted or missed its slot.");
            }
            var cue = schedule.Transitions.Single(x => x.Id == 23);
            Require(cue.PreviousAdvance?.Awake == cue.Loop100ns && cue.Entry100ns == cue.Loop100ns &&
                cue.Matched == cue.Displayed && cue.Refresh == 42 && cue.Observed100ns.HasValue,
                "Missing marker timing.");
            long offset = cue.Observed100ns.Value - origin - 30000 * ms;
            if (mode == "display") Require(offset == 10 * ms + delay, "Display offset changed.");
            if (mode == "status")
                Require(schedule.Checks.Count(x => x.Validated - x.Safe == delay + cost) == 1,
                    "Injected worker delay missing from trace.");
            cases.Add(new { mode, step, cost, delay, offset, failure });
        }

        foreach (long step in new long[] { 20000, 18000, 21000, 23000, 25000, 27000, 30000, 31000 })
            foreach (long cost in new long[] { 0, 20000, 40000 })
                Run("status", step, cost);
        Run("display", delay: 100000);
        Run("display", delay: 100001, expected: late);
        Run("unmatched", expected: "DXGI statistics do not identify the displayed marker refresh.");
        Run("lost", expected: "Capture lost readiness.");
        Run("stall", delay: 150 * ms, expected: "Signal controller stalled.");
        Write(Path.Combine(root, "schedule.json"), new { simulated = true, cases });
        Console.WriteLine("Passed 24 virtual schedules, display boundaries, unmatched refresh, lost readiness and stall checks.");
    }
}
