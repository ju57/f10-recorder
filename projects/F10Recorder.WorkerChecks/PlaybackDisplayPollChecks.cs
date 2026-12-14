using System.Diagnostics;
using static F10Recorder.GpuPacingSource;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void CheckDisplayPolls(string root)
    {
        long start = Stopwatch.Frequency;
        long At(int ms) => start + ms * Stopwatch.Frequency / 1000;
        var rows = new List<(byte, PlaybackPresentation)>();
        PlaybackPresentation Enter(byte marker)
        {
            var row = new PlaybackPresentation { Submit = start, Expected = 2 };
            rows.Add((marker, row));
            return row;
        }

        // Two histories with identical first two samples and identical terminal error.
        // The extra 102 ms may be inside one flush or spread across repeated polls.
        string Timeout(bool blocked)
        {
            var row = Enter(17);
            var polls = row.Polls;
            long clock = At(4);
            polls.Now = () => clock;
            int[] times = blocked ? [5, 8, 110] : [5, 8, 15, 30, 45, 60, 75, 90, 95, 110];
            int i = 0;
            DisplaySample Read(int _) => new(0, 1, 42, 42, start - 1, clock = At(times[i++]));
            int Flush()
            {
                clock = At(i == 1 ? 7 : blocked ? 109 : 14);
                return 0;
            }
            try
            {
                AwaitDisplay(17, 2, start, Read, Flush, null, () => clock = At(times[i] - 1), row);
            }
            catch (IOException e) when (e.Message.StartsWith("Marker 17 expected present 2,"))
            {
                Require(polls.Queries == times.Length && polls.Flushes == 2 && polls.Pauses == i - 3 &&
                    polls.Omitted == 0 && polls.LastQuery?.Sample is { Count: 1 } sample && sample.Observed == At(110) &&
                    polls.LargestQueryGapTicks == At(110) - At(blocked ? 8 : 95) &&
                    polls.Longest?.Kind == (blocked ? "flush" : "pause") &&
                    row.FirstQuery == At(5) && row.Displayed == null && row.Matched == null,
                    "Timed out without distinguishing blocked flush from stale polling.");
                return e.Message;
            }
            throw new IOException("Stale statistics were accepted.");
        }
        Require(Timeout(true) == Timeout(false), "Terminal errors diverged for identical last samples.");

        var failed = Enter(17);
        failed.Polls.Now = () => At(5);
        const int error = unchecked((int)0x80004005);
        try
        {
            AwaitDisplay(17, 2, start, _ => new(error, 0, 0, 0, 0, At(5)), () => error, null, () => { }, failed);
            throw new IOException("Failed flush was accepted.");
        }
        catch (Exception e) when (e.HResult == error)
        {
            Require(failed.Polls.Last is { Kind: "flush", Result: error } &&
                failed.Polls.LastQuery?.Sample?.Hr == error && failed.Matched == null,
                "Lost the query or flush failure.");
        }

        foreach (bool duringPause in new[] { false, true })
        {
            var row = Enter(17);
            row.Polls.Now = () => At(5);
            var stop = new OperationCanceledException();
            DisplaySample Read(int flushes) => !duringPause && flushes == 2 ? throw stop :
                new(0, 1, 42, 42, start - 1, At(5));
            try
            {
                AwaitDisplay(17, 2, start, Read, () => 0, null, () => throw stop, row);
                throw new IOException("Interrupted observation was accepted.");
            }
            catch (OperationCanceledException e) when (e == stop)
            {
                Require(row.Polls.Last?.Kind == (duringPause ? "pause" : "query") &&
                    row.Polls.Last?.Result == stop.HResult && row.Polls.LastQuery?.Sample?.Count == 1 &&
                    row.Matched == null, "Interrupted operation lost its last returned sample.");
            }
        }

        // Fill the rest of a full take with long polling histories. Keep both
        // the late operation and the final valid sample outside the prefix.
        while (rows.Count < 24)
        {
            var row = Enter(0);
            long clock = start;
            row.Polls.Now = () => clock;
            int reads = 0;
            DisplaySample Read(int _)
            {
                if (++reads == 40) return new(0, 2, 43, 43, At(10), clock = At(99));
                return new(0, 1, 42, 42, start - 1, clock = At(reads));
            }
            long displayed = AwaitDisplay(0, 2, start, Read, () => 0, null, () => { }, row);
            Require(displayed == At(10) && row.Matched == At(99) && row.Polls.Queries == 40 &&
                row.Polls.Omitted == 79 - DisplayPollTrace.Capacity && row.Polls.Longest == row.Polls.LastQuery &&
                row.Polls.LastQuery?.Sample?.Count == 2, "Overflow lost a matching return to black.");
        }
        WriteDisplayPolls(root, rows);
    }
}
