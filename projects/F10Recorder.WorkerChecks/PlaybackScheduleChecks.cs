using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Deliver complete 10 ms packets, independently of the variable loop cadence.
    sealed class ScheduledPort(string id, bool other, long origin, Func<long> now) : IPlaybackSignalPort
    {
        readonly float[] _pcm = new float[960];
        int _index;
        public void Observe() { }
        public void Play() { }
        public void Dispose() => Array.Clear(_pcm);
        public void Pump(IPlaybackPacketSink sink)
        {
            while (_index < 6000 && origin + (_index + 1) * 100000L <= now())
            {
                PlaybackSignal.Fill(other, _index * 480, _pcm);
                sink.Packet(id, (ulong)_index * 480, origin + (_index + 1) * 100000L, 0, _pcm);
                _index++;
            }
        }
    }

    // Reproduce the first late refresh and a loop that skips a whole marker.
    // Neither failure may reach a second presentation or stamp a Save request.
    static void CheckEarlyRejection(string root, bool skip)
    {
        const long origin = 10000000, due = origin + 10000000;
        long clock = origin;
        long Now() => clock;
        var schedule = new PlaybackSchedule(Now);
        int cutoffs = 0;
        bool injected = false;
        void Advance(long _)
        {
            long before = due - 3949;
            if (clock < before)
            {
                clock = Math.Min(clock + 20000, before);
            }
            else if (!injected)
            {
                injected = true;
                clock += skip ? 1200000 : 150858 + 1368;
            }
            else
            {
                clock += 20000;
            }
        }
        try
        {
            RunSignalTake("A", "B", (id, other) => new ScheduledPort(id, other, origin, Now), Now,
                (_, _) => () => clock += 68101, Advance, () => { }, CancellationToken.None, () => cutoffs++, schedule);
        }
        catch (IOException e) when (e.Message == "Missing, late or reordered visual cue.")
        {
            Write(Path.Combine(root, skip ? "skipped.json" : "first-late.json"),
                new { simulated = true, failure = e.Message, clock, cutoffs, schedule });
            Require(injected && cutoffs == 0 && schedule.Cutoff100ns == null &&
                (skip ? schedule.Transitions.Count == 0 && clock == due - 3949 + 1200000 :
                    schedule.Transitions.Count == 1 && schedule.Transitions[0].Observed100ns == due + 216378 &&
                    clock == due + 216378), "Invalid first marker did not stop the take immediately.");
            return;
        }
        throw new IOException("Invalid first marker accepted.");
    }

    static void CheckPlaybackSchedule(string root)
    {
        CheckDeferredMarkers(root);
        CheckEarlyRejection(root, false);
        CheckEarlyRejection(root, true);
        const long origin = 100000000000, ms = 10000;
        const string late = "Missing, late or reordered visual cue.";
        Require(PlaybackWait.TimerDelay(32 * ms + 1) == null && PlaybackWait.TimerDelay(32 * ms) == 2 * ms &&
            PlaybackWait.TimerDelay(3949) == 3949 && PlaybackWait.TimerDelay(0) == 0 &&
            PlaybackWait.TimerDelay(-1) == 0, "Incorrect pause near transition.");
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
                if (schedule.Origin100ns == null || schedule.Cutoff100ns != null)
                {
                    return;
                }
                if (!injected && clock >= origin + 29850 * ms && mode is not ("display" or "unmatched"))
                {
                    injected = true;
                    clock += delay;
                    if (mode == "lost")
                    {
                        throw new IOException("Capture lost readiness.");
                    }
                }
                clock += cost;
            }
            void Health() => schedule.Health(() => { }, () => { }, Status);
            void Pause(long remaining)
            {
                // Replay coarse wake intervals with up to 1 ms extra timer latency.
                // The original fixed-step controls remain independent of the timer.
                if (mode == "coarse" && PlaybackWait.TimerDelay(remaining) is long request)
                {
                    clock += request == 0 ? 0 : request + ms;
                }
                else
                {
                    clock += step;
                }
            }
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
                if (unmatched)
                {
                    injected = true;
                }
                row.Polls.Now = () => row.FirstQuery == null ? start : end;
                long displayed = GpuPacingSource.AwaitDisplay(id, 1, start, flushes => flushes == 0
                    ? new(0, 0, 0, 0, 0, start)
                    : new(0, 1, 42, unmatched ? 43u : 42u, end, end),
                    () => 0, null, () => { }, row);
                Require(displayed == end && row.FirstQuery == start && row.Matched == end,
                    "First and matching queries were conflated.");
                return clock;
            }
            string failure = null;
            try
            {
                RunSignalTake("A", "B", (id, other) => new ScheduledPort(id, other, origin, Now), Now,
                    (id, row) => () => Present(id, row), deadline => schedule.Wait(() => { }, deadline, Pause), Health,
                    CancellationToken.None, () => cutoffs++, schedule);
                Health();
            }
            catch (IOException e) { failure = e.Message; }
            finally
            {
                // Preserve a regression in a later case without overwriting the baseline.
                string file = failure != expected ? $"unexpected-{mode}-{step}-{cost}" : mode;
                if (failure != null || expected != null || mode == "status" && step == 20000 && cost == 0)
                {
                    Write(Path.Combine(root, file + ".json"), new { simulated = true, failure, schedule });
                }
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
            if (failure == late)
            {
                Require(cutoffs == 0 && schedule.Cutoff100ns == null && schedule.Transitions.Count == 13 &&
                    schedule.Transitions[^1].Id == 23 && schedule.Transitions[^1].Observed100ns == clock &&
                    clock == origin + 30000 * ms + 200001, "Late display was not rejected immediately.");
                cases.Add(new { mode, step, cost, delay, offset = clock - origin - 30000 * ms, failure });
                return;
            }
            Require(cutoffs == 1 && schedule.Origin100ns == origin && schedule.Cutoff100ns >= origin + 60000 * ms &&
                schedule.Transitions.Count == 24 && schedule.Checks.Count == 242,
                "Missing transition, health check or cutoff.");
            if (mode == "coarse")
            {
                long worst = 0;
                for (int i = 0; i < schedule.Transitions.Count; i++)
                {
                    var transition = schedule.Transitions[i];
                    long due = origin + PlaybackSignal.CueMs[i / 2] * ms + (i % 2) * PlaybackSignal.MarkerDuration;
                    Require(transition.PreviousAdvance?.Deadline == due && transition.Observed100ns >= due &&
                        transition.Observed100ns <= due + 11 * ms, "Wrong deadline or delayed transition.");
                    worst = Math.Max(worst, transition.Observed100ns.Value - due);
                }
                Require(schedule.LastAdvance?.Deadline == origin + 60000 * ms &&
                    schedule.Cutoff100ns <= origin + 60001 * ms, "Wait crossed cutoff.");
                cases.Add(new { mode, step, cost, delay, worst });
                return;
            }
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
            if (mode == "display")
            {
                Require(offset == 10 * ms + delay, "Display offset changed.");
            }
            if (mode == "status")
            {
                Require(schedule.Checks.Count(x => x.Validated - x.Safe == delay + cost) == 1,
                    "Injected worker delay missing from trace.");
            }
            cases.Add(new { mode, step, cost, delay, offset, failure });
        }

        foreach (long step in new long[] { 20000, 18000, 21000, 23000, 25000, 27000, 30000, 31000 })
        {
            foreach (long cost in new long[] { 0, 20000, 40000 })
            {
                Run("status", step, cost);
            }
        }
        foreach (long step in new long[] { 148279, 150858, 155000, 158338 })
        {
            foreach (long cost in new long[] { 0, 90000, 150000 })
            {
                Run("coarse", step, cost);
            }
        }
        Run("display", delay: 100000);
        Run("display", delay: 100001, expected: late);
        Run("unmatched", expected: "DXGI statistics do not identify the displayed marker refresh.");
        Run("lost", expected: "Capture lost readiness.");
        Run("stall", delay: 150 * ms, expected: "Signal controller stalled.");
        Write(Path.Combine(root, "schedule.json"), new { simulated = true, cases });
        Console.WriteLine("Passed 24 fixed and 12 coarse schedules, early rejection, display boundaries, unmatched refresh, lost readiness and stall checks.");
    }
}
