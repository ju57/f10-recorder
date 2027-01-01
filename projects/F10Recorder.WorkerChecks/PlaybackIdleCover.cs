using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // One arm per explicit invocation. A fresh surface gives each arm its own
    // startup, count sequence and last confirmed black frame.
    static int CheckIdleCover(string root, bool probes)
    {
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var trace = new List<object>();
        long Now() => SignalTime(Stopwatch.GetTimestamp());
        var run = new IdleSchedule(probes, Now);
        string failure = null;
        try
        {
            using var cover = new PlaybackCover(root, trace, limit.Token, warmup: true);
            using var timer = new PlaybackWait();
            run.Measure(cover.Startup, TimedMarkers(cover.Surface), cover.Pump, timer.Pause);
            cover.Pump();
            return 0;
        }
        catch (Exception e) { failure = e.ToString(); throw; }
        finally { run.SaveReports(root, trace, failure, simulated: false); }
    }

    sealed class IdleSchedule(bool probes, Func<long> now)
    {
        internal PlaybackSchedule Schedule { get; } = new(now) { ProbeBeforeGroups = probes };
        const long ms = TimeSpan.TicksPerMillisecond;
        long? _black;
        // Targets relative to the confirmed startup refresh, independent of
        // the actual scheduler. A probe redraws black without ending the hold.
        readonly (int Due, byte Id, string Kind)[] _targets = Targets(probes).ToArray();
        static IEnumerable<(int, byte, string)> Targets(bool modified)
        {
            int[] flashes = [5500, 6000, 6500, 7000, 33500];
            for (int i = 0; i < flashes.Length; ++i)
            {
                if (modified && i is 0 or 4)
                {
                    yield return (flashes[i] - 500, 0, "probe");
                }
                yield return (flashes[i], (byte)(17 + i), "flash");
                yield return (flashes[i] + 100, 0, "clear");
            }
        }

        internal void Measure(CoverTransition startup, SubmitMarker submit, Action pump, Action<long> pause)
        {
            Require(startup.Displayed > 0 && startup.Expected == 5 && startup.Refresh > 0, "Missing initial black refresh.");
            _black = startup.Displayed;
            // Cue 17 is at +1 s on the take clock. Use the actual refresh
            // so a slow initial query cannot move the test.
            long origin = SignalTime(_black.Value) + 4500 * ms;
            Schedule.Origin100ns = origin;
            var markers = new PlaybackMarkers(origin, now, submit, Schedule);
            DriveCoverMarkers(markers, 5, now, pump, pause);

            var rows = Schedule.Transitions;
            Require(rows.Count == _targets.Length, "Incomplete idle schedule.");
            PlaybackPresentation previous = startup;
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                var target = _targets[i];
                Require(row.Id == target.Id && row.Expected == previous.Expected + 1 &&
                    row.Refresh > previous.Refresh && row.Displayed > previous.Displayed &&
                    row.Submit <= row.Displayed && row.Displayed <= row.Matched &&
                    row.Loop100ns >= SignalTime(_black.Value) + target.Due * ms,
                    "Unexpected idle presentation, refresh or timestamp.");
                if (target.Kind == "clear")
                {
                    double visible = Stopwatch.GetElapsedTime(previous.Displayed.Value, row.Displayed.Value).TotalMilliseconds;
                    Require(visible is >= (4000.0 / 60) and <= (8000.0 / 60), "Marker duration outside the scoring window.");
                }
                previous = row;
            }
        }

        internal object Report()
        {
            double? Elapsed(long? start, long? end) => start.HasValue && end.HasValue
                ? Stopwatch.GetElapsedTime(start.Value, end.Value).TotalMilliseconds : null;
            long? previous = _black, lastClear = _black;
            var frames = new List<object>();
            foreach (var row in Schedule.Transitions)
            {
                var (due, id, kind) = _targets.ElementAtOrDefault(frames.Count);
                frames.Add(new {
                    kind, targetMs = due, targetId = id, row.Id, row.Expected, row.Submit, row.PresentReturn,
                    row.PresentResult, row.FirstQuery, row.Displayed, row.Refresh, row.Matched,
                    offsetMs = Elapsed(_black, row.Displayed) - due,
                    idleBeforeSubmitMs = Elapsed(previous, row.Submit),
                    confirmationMs = Elapsed(row.Submit, row.Matched),
                    blackMs = kind == "flash" ? Elapsed(lastClear, row.Displayed) : null,
                    visibleMs = kind == "clear" ? Elapsed(previous, row.Displayed) : null
                });
                previous = row.Displayed;
                if (kind == "clear")
                {
                    lastClear = row.Displayed;
                }
            }
            return new { arm = probes ? "probes" : "original", black = _black, Schedule.Origin100ns, frames };
        }

        internal void SaveReports(string root, List<object> trace, string failure, bool simulated)
        {
            Write(Path.Combine(root, "cover.json"), new
            {
                trace, failure, simulated, capture = false, playback = false, diagnosticOnly = true,
                helper = HashFile(typeof(ReplayCalibrationRun).Assembly.Location), Stopwatch.Frequency,
                comparison = Report()
            });
            WriteDisplayPolls(root, Schedule.Transitions.Select(t => (t.Id, (PlaybackPresentation)t)));
        }
    }
}
