using System.Diagnostics;
using System.Text.Json;
using static F10Recorder.GpuPacingSource;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Parse the actual command shapes, without dispatching a worker or
    // touching a preflight file. Only the schedule differs between receipts.
    static TakeBinding CheckTakeMode(bool probes)
    {
        string preflight = probes ? "--playback-switch-black-probe-preflight" : "--playback-switch-controller-preflight";
        string command = probes ? "--playback-switch-black-probe-take" : "--playback-switch-take";
        string[] inputs = ["plan", "hash", "named", "video", "digest", "root", "pair", "pairHash"];
        string[] unarmed = [command, .. inputs, "preflight.json", "receiptHash"];
        var preview = TakeRequest.Parse([preflight, .. inputs]);
        var take = TakeRequest.Parse([.. unarmed, "--record-primary-and-monitor-both-named-mixes-once"]);
        Require(preview is { Preflight: null, PreflightHash: null } && preview.ProbeBeforeGroups == probes &&
            take is { Preflight: not null, PreflightHash: "receiptHash" } && take.ProbeBeforeGroups == probes &&
            preview.Pair == take.Pair && preview.PairHash == take.PairHash && TakeRequest.Parse(unarmed) == null &&
            TakeRequest.Parse([.. unarmed, "--display-once"]) == null && TakeRequest.Parse([preflight, .. inputs, "extra"]) == null,
            "Unexpected take mode or missing acknowledgment.");
        var binding = new TakeBinding("plan", "receipt", "revision", preview.PairHash, "helper",
            "host", "exporter", "volume", "selected", "other", preview.ProbeBeforeGroups);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(binding);
        var requested = binding with { ProbeBeforeGroups = take.ProbeBeforeGroups };
        requested.CheckReceipt(bytes);
        var other = requested with { ProbeBeforeGroups = !probes };
        try { other.CheckReceipt(bytes); }
        catch (IOException e) when (e.Message == "Preflight does not match this take.") { return requested; }
        throw new IOException("A preflight authorized the wrong schedule.");
    }

    // Exercise the signal loop, including audio pumping, with a reader that
    // returns at most one observation per iteration. No native surface.
    static void CheckDeferredMarkers(string root)
    {
        const long origin = 10000000, ms = TimeSpan.TicksPerMillisecond;
        var results = new List<object>();
        var comparisons = new List<object>();
        var ordinary = CheckTakeMode(false);
        var diagnostic = CheckTakeMode(true);
        SignalTake baseline = null;
        int[] probes = [500, 28500, 56500];
        void CompareSignal(SignalTake take, List<PlaybackSchedule.Transition> frames, bool probing)
        {
            var required = PlaybackSignal.CueMs.SelectMany((due, i) =>
                new[] { (due * ms, 17 + i), ((due + 100) * ms, 0) });
            if (probing)
            {
                required = required.Concat(probes.Select(due => (due * ms, 0))).OrderBy(x => x.Item1);
            }
            Require(frames.Select(f => (f.Loop100ns - origin, (int)f.Id)).SequenceEqual(required)
                && frames.Where(f => f.Probe).Select(f => f.Loop100ns - origin)
                    .SequenceEqual(probing ? probes.Select(t => t * ms) : [])
                && frames.Select((f, i) => f.Expected == i + 6 && f.Matched != null &&
                    f.Observed100ns == f.Loop100ns + 4 * ms).All(x => x),
                "A probe, flash or return to black moved or lost its own confirmation.");
            if (!probing)
            {
                baseline = take;
            }
            Require(baseline != null && take.Timeline.SequenceEqual(baseline.Timeline) &&
                take.A.SequenceEqual(baseline.A) && take.B.SequenceEqual(baseline.B) &&
                take.SpreadMs.SequenceEqual(baseline.SpreadMs), "Black probe changed the scored signal.");
        }

        void Run(string mode, byte target, string error, int? atMs = null)
        {
            bool probing = atMs.HasValue && mode != "baseline";
            long clock = origin;
            long Now() => clock;
            long Raw(long ticks) => (long)((Int128)ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond);
            var schedule = (probing ? diagnostic : ordinary).CreateSchedule(Now);
            int cutoffs = 0, checks = 0;
            uint count = 5;
            Func<long?> Submit(byte id, PlaybackPresentation row)
            {
                uint expected = ++count;
                bool inject = id == target && (atMs is int due ? clock == origin + due * ms : id != 0 || count == 29);
                var previous = inject && mode == "duplicate" ? schedule.Transitions[^2] : null;
                // A late submission leaves a short overlap with the next
                // scheduled frame, without extending either deadline.
                if (inject && mode == "overlap")
                {
                    clock += 5 * ms;
                }
                long start = Now();
                row.Submit = row.PresentReturn = Raw(start);
                row.PresentResult = 0;
                row.Expected = expected;
                row.Polls.Now = () => Raw(Now());
                DisplaySample Read(int _)
                {
                    long elapsed = Now() - start;
                    if (inject && mode == "crossing" && elapsed == 99 * ms)
                    {
                        clock += 2 * ms;
                    }
                    long available = !inject ? 5 * ms : mode switch
                    {
                        "missing" or "crossing" => long.MaxValue,
                        "expired" => 100 * ms,
                        "delayed" or "overlap" => 96 * ms,
                        "late" => 25 * ms,
                        _ => 5 * ms
                    };
                    uint refresh = 100 + expected;
                    if (previous != null)
                    {
                        // The first flash keeps seeing the preceding black probe.
                        return new(0, previous.Expected.Value, previous.Refresh.Value, previous.Refresh.Value,
                            previous.Displayed.Value, Raw(Now()));
                    }
                    if (elapsed < available)
                    {
                        return new(0, expected - 1, refresh - 1, refresh - 1, Raw(start - ms), Raw(Now()));
                    }
                    bool Fault(string kind) => inject && mode == kind;
                    return new(0, Fault("foreign") ? expected + 1 : expected, refresh,
                        Fault("mixed") ? refresh + 1 : refresh, Raw(start + (Fault("late") ? 21 : 4) * ms), Raw(Now()));
                }
                return () => PollMarker(id, row, Read) is long qpc ? SignalTime(qpc) : null;
            }

            void Health()
            {
                checks++;
                if (mode == "busy" && checks > 1)
                {
                    clock += 24 * ms;
                }
            }
            string failure = null;
            SignalTake take = null;
            try
            {
                take = RunSignalTake("A", "B", (id, other) => new ScheduledPort(id, other, origin, Now),
                    Now, Submit, deadline => clock = Math.Min(deadline, clock + 2 * ms), Health,
                    CancellationToken.None, () => cutoffs++, schedule);
                PlaybackSignal.CheckTimeline(origin, take.Timeline, clock);
            }
            catch (IOException e) { failure = e.Message; }
            var frames = schedule.Transitions;
            Require(error == null ? failure == null && cutoffs == 1 && frames.Count == (probing ? 27 : 24) :
                failure?.Contains(error) == true && cutoffs == 0 && schedule.Cutoff100ns == null,
                $"Unexpected deferred {target} {mode} outcome with {frames.Count} submissions: {failure}");
            if (atMs is int whenMs)
            {
                if (error == null)
                {
                    Require(checks == 241 && clock == origin + 60000 * ms, "Changed worker checks or cutoff.");
                    CompareSignal(take, frames, probing);
                }
                var hit = frames.Single(f => f.Id == target && f.Loop100ns == origin + whenMs * ms);
                if (mode == "delayed")
                {
                    Require(hit.Matched == Raw(hit.Loop100ns + 96 * ms), "Wrong delayed confirmation.");
                }
                if (error != null)
                {
                    Require(!frames.Any(f => f.Loop100ns > hit.Loop100ns && f.Id != 0),
                        "A failed observation admitted another flash.");
                }
                if (mode is "missing" or "expired" or "duplicate")
                {
                    Require(hit.Matched == null && hit.Observed100ns == null &&
                        (target == 0 || frames[^1].Id == 0 && frames[^1].Loop100ns == hit.Loop100ns + 100 * ms),
                        "A stale observation was credited or delayed the clear.");
                }
                comparisons.Add(new { mode, probing, whenMs, failure, cutoffs, checks, frames = frames.Select(f => new {
                    loopMs = (f.Loop100ns - origin) / ms, f.Id, f.Probe, f.Expected, f.Submit, f.Displayed, f.Matched, f.Polls.Queries
                }) });
                return;
            }
            var row = target == 0 ? frames[^1] : frames.Single(t => t.Id == target);
            if (mode is "missing" or "crossing" or "expired")
            {
                Require(row.Matched == null && row.Observed100ns == null, "Missing evidence supplied a timestamp.");
                if (target != 0)
                {
                    Require(frames[^2] == row && frames[^1].Id == 0 &&
                        frames[^1].Loop100ns == row.Loop100ns + (mode == "crossing" ? 101 : 100) * ms,
                        "Stale marker prevented the scheduled clear.");
                }
                else
                {
                    Require(frames.Count == 24, "Test did not reach the final return to black.");
                }
            }
            if (mode == "delayed")
            {
                Require(row.Observed100ns == row.Loop100ns + 4 * ms && row.Matched == Raw(row.Loop100ns + 96 * ms)
                    && frames[1].Loop100ns == origin + 1100 * ms, "Poll completion substituted for display.");
            }
            if (mode == "overlap")
            {
                Require(row.Observed100ns == origin + 1009 * ms && row.Matched == Raw(origin + 1101 * ms)
                    && frames[1].Loop100ns == origin + 1100 * ms && frames[1].Observed100ns == origin + 1104 * ms,
                    "Overlapping observations changed the clear time or mixed frame identities.");
            }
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
                if (current < start + 5 * ms)
                {
                    return null;
                }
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

        Run("baseline", 17, null, 1000);
        Run("probes", 0, null, 500);
        Run("busy", 0, null, 56500);
        Run("delayed", 0, null, 28500);
        foreach (int due in probes)
        {
            Run("missing", 0, "Marker 0 expected present", due);
        }
        Run("expired", 0, "Marker 0 expected present", 500);
        Run("foreign", 0, "do not identify", 500);
        Run("mixed", 0, "do not identify", 500);
        Run("duplicate", 17, "Marker 17 expected present", 1000);
        Run("duplicate", 21, "Marker 21 expected present", 29000);
        Run("duplicate", 25, "Marker 25 expected present", 57000);
        Run("missing", 17, "Marker 17 expected present", 1000);
        Run("missing", 0, "Marker 0 expected present", 1100);
        Run("missing", 0, "Marker 0 expected present", 58600);
        Run("late", 21, "late or reordered visual cue", 29000);
        Write(Path.Combine(root, "black-probes.json"), new { simulated = true, Stopwatch.Frequency, probes, comparisons });
        Console.WriteLine("Passed virtual 500 ms black probe comparisons and rejections.");
    }
}
