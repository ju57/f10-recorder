using System.Diagnostics;
using static F10Recorder.GpuPacingSource;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Exercise the signal loop, including audio pumping, with a reader that
    // returns at most one observation per iteration. No native surface.
    static void CheckDeferredMarkers(string root)
    {
        const long origin = 10000000, ms = TimeSpan.TicksPerMillisecond;
        var results = new List<object>();
        void Run(string mode, byte target, string error)
        {
            long clock = origin;
            long Now() => clock;
            long Raw(long ticks) => (long)((Int128)ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond);
            var schedule = new PlaybackSchedule(Now);
            int cutoffs = 0;
            uint count = 5;
            Func<long?> Submit(byte id, PlaybackPresentation row)
            {
                uint expected = ++count;
                bool inject = id == target && (id != 0 || count == 29);
                // A late submission leaves a short overlap with the next
                // scheduled frame, without extending either deadline.
                if (inject && mode == "overlap") clock += 5 * ms;
                long start = Now();
                row.Submit = row.PresentReturn = Raw(start);
                row.PresentResult = 0;
                row.Expected = expected;
                row.Polls.Now = () => Raw(Now());
                DisplaySample Read(int _)
                {
                    long elapsed = Now() - start;
                    if (inject && mode == "crossing" && elapsed == 99 * ms) clock += 2 * ms;
                    long available = !inject ? 5 * ms : mode switch
                    {
                        "missing" or "crossing" => long.MaxValue,
                        "expired" => 100 * ms,
                        "delayed" or "overlap" => 96 * ms,
                        "late" => 25 * ms,
                        _ => 5 * ms
                    };
                    uint refresh = 100 + expected;
                    if (elapsed < available)
                        return new(0, expected - 1, refresh - 1, refresh - 1, Raw(start - ms), Raw(Now()));
                    bool Fault(string kind) => inject && mode == kind;
                    return new(0, Fault("foreign") ? expected + 1 : expected, refresh,
                        Fault("mixed") ? refresh + 1 : refresh, Raw(start + (Fault("late") ? 21 : 4) * ms), Raw(Now()));
                }
                return () => PollMarker(id, row, Read) is long qpc ? SignalTime(qpc) : null;
            }

            string failure = null;
            try
            {
                var take = RunSignalTake("A", "B", (id, other) => new ScheduledPort(id, other, origin, Now),
                    Now, Submit, deadline => clock = Math.Min(deadline, clock + 2 * ms), () => { },
                    CancellationToken.None, () => cutoffs++, schedule);
                PlaybackSignal.CheckTimeline(origin, take.Timeline, clock);
            }
            catch (IOException e) { failure = e.Message; }
            var frames = schedule.Transitions;
            Require(error == null ? failure == null && cutoffs == 1 && frames.Count == 24 :
                failure?.Contains(error) == true && cutoffs == 0 && schedule.Cutoff100ns == null,
                $"Unexpected deferred {target} {mode} outcome: {failure}");
            var row = target == 0 ? frames[^1] : frames.Single(t => t.Id == target);
            if (mode is "missing" or "crossing" or "expired")
            {
                Require(row.Matched == null && row.Observed100ns == null, "Missing evidence supplied a timestamp.");
                if (target != 0)
                    Require(frames[^2] == row && frames[^1].Id == 0 &&
                        frames[^1].Loop100ns == row.Loop100ns + (mode == "crossing" ? 101 : 100) * ms,
                        "Stale marker prevented the scheduled clear.");
                else Require(frames.Count == 24, "Test did not reach the final return to black.");
            }
            if (mode == "delayed")
                Require(row.Observed100ns == row.Loop100ns + 4 * ms && row.Matched == Raw(row.Loop100ns + 96 * ms)
                    && frames[1].Loop100ns == origin + 1100 * ms, "Poll completion substituted for display.");
            if (mode == "overlap")
                Require(row.Observed100ns == origin + 1009 * ms && row.Matched == Raw(origin + 1101 * ms)
                    && frames[1].Loop100ns == origin + 1100 * ms && frames[1].Observed100ns == origin + 1104 * ms,
                    "Overlapping observations changed the clear time or mixed frame identities.");
            results.Add(new { mode, target, failure, cutoffs, submissions = frames.Count, row.Polls.Queries });
        }
        // The display-only comparison must use the same polling semantics.
        long current = origin;
        var frames = new List<(byte, PlaybackPresentation)>();
        var trace = new List<object>();
        Func<long?> SubmitCover(byte id, PlaybackPresentation row)
        {
            long start = current;
            return () =>
            {
                if (current < start + 5 * ms) return null;
                row.Displayed = (long)((Int128)(start + 4 * ms) * Stopwatch.Frequency / TimeSpan.TicksPerSecond);
                return SignalTime(row.Displayed.Value);
            };
        }
        RunWarmupMarkers(Stopwatch.Frequency, () => current, SubmitCover, () => { },
            delay => current += delay, frames, trace);
        Require(frames.Select(x => x.Item1).SequenceEqual(new byte[] { 17, 0, 18, 0, 19, 0, 20, 0 }) &&
            trace.Count == 8 && current == origin + 2605 * ms, "Wrong warm-up display schedule.");

        Run("delayed", 17, null);
        Run("overlap", 17, null);
        Run("missing", 17, "Marker 17 expected present");
        Run("missing", 21, "Marker 21 expected present");
        Run("missing", 0, "Marker 0 expected present");
        Run("crossing", 17, "Marker 17 expected present");
        Run("expired", 17, "Marker 17 expected present");
        Run("late", 17, "late or reordered visual cue");
        Run("foreign", 17, "do not identify");
        Run("mixed", 17, "do not identify");
        Write(Path.Combine(root, "deferred.json"), new { simulated = true, results });
    }
}
