using System.Diagnostics;
using static F10Recorder.GpuPacingSource;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void CheckIdleSchedules(string root)
    {
        const long ms = TimeSpan.TicksPerMillisecond, black = 10000000;
        long Raw(long ticks) => (long)((Int128)ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond);
        var results = new List<object>();
        void Run(bool probes, string mode, int target = -1, string error = null)
        {
            // Confirmation arrives well after the startup refresh. Its receipt
            // must not shift either arm's schedule.
            long clock = black + 37 * ms;
            long Now() => clock;
            var run = new IdleSchedule(probes, Now);
            var startup = new CoverTransition { Expected = 5, Refresh = 100, Displayed = Raw(black), Matched = Raw(clock) };
            uint count = 5;
            bool injected = false;
            void Pump()
            {
                if (mode == "stop" && clock >= black + target * ms)
                {
                    injected = true;
                    throw new OperationCanceledException("Stop during inactivity.");
                }
            }
            Func<long?> Submit(byte id, PlaybackPresentation row)
            {
                long start = Now();
                bool fault = start == black + target * ms;
                injected |= fault;
                uint expected = ++count;
                row.Expected = expected;
                row.Submit = row.PresentReturn = Raw(start);
                row.PresentResult = 0;
                row.Polls.Now = () => Raw(Now());
                var previous = expected == 6 ? (PlaybackPresentation)startup : run.Schedule.Transitions[^2];
                DisplaySample Sample(int _)
                {
                    long delay = !fault ? 5 : mode switch
                    {
                        "missing" => 101,
                        "expired" => 100,
                        "delayed" => 99,
                        "late" => 22,
                        "duration" => 50,
                        _ => 5
                    };
                    if (clock < start + delay * ms)
                    {
                        return new(0, previous.Expected.Value, previous.Refresh.Value, previous.Refresh.Value,
                            previous.Displayed.Value, Raw(clock));
                    }
                    uint refresh = 100 + expected;
                    long shown = start + (fault && mode == "late" ? 21 : fault && mode == "duration" ? 45 : 4) * ms;
                    return new(0, fault && mode == "foreign" ? expected + 1 : expected, refresh,
                        fault && mode == "mixed" ? refresh + 1 : refresh, Raw(shown), Raw(clock));
                }
                return () => PollMarker(id, row, Sample) is long qpc ? SignalTime(qpc) : null;
            }

            string failure = null;
            try
            {
                run.Measure(startup, Submit, Pump, remaining =>
                {
                    Require(remaining > 0, "Invalid virtual timer request.");
                    clock += PlaybackWait.TimerDelay(remaining) ?? 150000;
                    Require(clock < black + 34000 * ms, "Idle schedule never settled.");
                });
            }
            catch (Exception e) when (e is IOException or OperationCanceledException) { failure = e.Message; }
            var frames = run.Schedule.Transitions;
            Require((target < 0 || injected) && (error == null ? failure == null : failure?.Contains(error) == true),
                $"Unexpected idle result ({probes}, {mode}, {target}): {failure}");
            if (error == null)
            {
                int[] due = probes ? [5000, 5500, 5600, 6000, 6100, 6500, 6600, 7000, 7100, 33000, 33500, 33600]
                    : [5500, 5600, 6000, 6100, 6500, 6600, 7000, 7100, 33500, 33600];
                Require(frames.Select(f => f.Submit).SequenceEqual(due.Select(t => (long?)Raw(black + t * ms)))
                    && frames.Where(f => f.Id != 0).Select(f => (int)f.Id).SequenceEqual([17, 18, 19, 20, 21])
                    && frames.All(f => f.Observed100ns == f.Loop100ns + 4 * ms),
                    "The idle comparison moved a flash or inserted an extra presentation.");
                if (mode == "delayed")
                {
                    Require(frames.Single(f => f.Loop100ns == black + target * ms).Matched == Raw(black + (target + 99) * ms),
                        "The delayed observation was not exercised.");
                }
            }
            else if (mode == "stop")
            {
                Require(frames.All(f => f.Loop100ns < black + target * ms), "Stop did not interrupt the gap.");
            }
            else if (mode is "missing" or "expired")
            {
                var hit = frames.Single(f => f.Loop100ns == black + target * ms);
                Require(hit.Matched == null && hit.Polls.LastQuery?.Sample?.Count == hit.Expected - (mode == "missing" ? 1 : 0)
                    && (hit.Id == 0 ? frames[^1] == hit : frames[^2] == hit && frames[^1].Id == 0
                        && frames[^1].Loop100ns == hit.Loop100ns + 100 * ms),
                    "Lost the failed observation or changed the clear.");
            }
            // Exercise the standalone report writer for each schedule and
            // for a stale reading that outlives the bounded poll history.
            if (mode == "normal" || probes && mode == "missing" && target == 33000)
            {
                string folder = Path.Combine(root, failure != null ? "idle-incomplete" :
                    probes ? "idle-probes" : "idle-original");
                FreshPlaybackFolder(folder);
                run.SaveReports(folder, [new { startup }], failure, simulated: true);
            }
            results.Add(new { mode, target, failure, comparison = run.Report() });
        }

        foreach (bool probes in new[] { false, true })
        {
            Run(probes, "normal");
            Run(probes, "missing", 5500, "Marker 17 expected present");
            Run(probes, "missing", 33500, "Marker 21 expected present");
            Run(probes, "missing", 33600, "Marker 0 expected present");
            Run(probes, "late", 33500, "late or reordered visual cue");
            Run(probes, "duration", 33600, "duration outside");
            Run(probes, "stop", 2500, "Stop during inactivity");
            Run(probes, "stop", 20000, "Stop during inactivity");
        }
        Run(true, "missing", 5000, "Marker 0 expected present");
        Run(true, "missing", 33000, "Marker 0 expected present");
        Run(true, "delayed", 33000);
        Run(true, "expired", 33000, "Marker 0 expected present");
        Run(true, "foreign", 5000, "do not identify");
        Run(true, "mixed", 5000, "do not identify");
        Write(Path.Combine(root, "idle-controls.json"), new { simulated = true, Stopwatch.Frequency, results });
        Console.WriteLine("Passed original and probe schedules through marker 21, including both idle periods.");
    }
}
