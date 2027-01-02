using System.Diagnostics;
using static F10Recorder.GpuPacingSource;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void CheckPlaybackWarmup(string root)
    {
        long At(int ms) => Stopwatch.Frequency + ms * Stopwatch.Frequency / 1000;
        DisplaySample Exact(uint id, int sync, int observed) => new(0, id, 40 + id, 40 + id, At(sync), At(observed));
        DisplaySample Zero(int ms) => new(0, 0, 0, 0, 0, At(ms));
        // Two delayed identities. Repeated reads of frame one count only once.
        DisplaySample[] samples = [
            Zero(-1) with { Hr = unchecked((int)0x887A000B) },
            Zero(1), Zero(9), Zero(11), Exact(1, 15, 19),
            Exact(1, 15, 21), Exact(1, 15, 29), Exact(1, 15, 31), Exact(3, 35, 39)
        ];
        PlaybackWarmup Setup(DisplaySample[] readings, Action<int> check = null, int skip = 0, int fail = 0)
        {
            int waits = 0, presented = 0, reads = 0;
            long time = At(-2);
            var setup = new PlaybackWarmup();
            var shades = new HashSet<float>();
            setup.Run(() => check?.Invoke(presented), () => waits++, shade =>
            {
                if (waits != presented + 1 || shade <= 0 || !shades.Add(shade))
                {
                    throw new InvalidOperationException("Setup frame repeated or missed its slot.");
                }
                time = At(presented * 10);
            }, () => ++presented == fail ? 1 : 0, () => (uint)(presented == skip ? presented + 1 : presented),
            () =>
            {
                var reading = readings[reads++];
                time = reading.Observed;
                return reading;
            }, () => time);
            if (waits != 5 || presented != 4 || reads != readings.Length || setup.Advances != 2 || setup.Origin != At(0))
            {
                throw new InvalidOperationException("Incorrect warm-up sequence or progress count.");
            }
            return setup;
        }

        var valid = Setup(samples);
        // The last slot can open while DXGI still reports only the third frame.
        // A later read can confirm the fourth without another wait or submission.
        DisplaySample[] delayed = [samples[0], Zero(1), Zero(9), Zero(11), Zero(19),
            Zero(21), Zero(29), Zero(31), Exact(3, 35, 39)];
        var recovered = Setup([.. delayed, Exact(3, 35, 41), Exact(4, 43, 46)]);
        recovered.RequireCover(5, At(47));
        long Confirm(uint expected, DisplaySample final)
        {
            var timing = new CoverTransition { Warmup = valid };
            int reads = 0;
            return AwaitDisplay(0, expected, At(40), _ => ++reads switch
            {
                1 => Exact(3, 35, 41),
                2 => final,
                _ => Zero(1000)
            }, () => 0, () => { }, () => { }, timing);
        }
        Require(Confirm(5, Exact(5, 45, 999)) == At(45), "Expected the black cover's own display timestamp.");

        var rejected = new Dictionary<string, string>();
        void Reject(string name, Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                rejected.Add(name, ex.Message);
                return;
            }
            throw new IOException("Unexpected warm-up acceptance " + name);
        }
        void Replace(string name, int index, DisplaySample value)
        {
            var changed = samples.ToArray();
            changed[index] = value;
            Reject(name, () => Setup(changed));
        }
        Reject("empty", () => Setup([.. samples.Select(s => s with { Count = 0 }), Zero(1000)]));
        Reject("duplicates-only", () => Setup([.. samples[..8], Exact(1, 15, 39), Exact(1, 15, 1000)]));
        Reject("only-final-frame", () => Setup([.. delayed[..8], Exact(4, 35, 39)]));
        Reject("late-fourth", () => Setup([.. delayed, Exact(4, 45, 1000)]));
        Reject("delayed-regression", () => Setup([.. delayed, Exact(2, 32, 45)]));
        Reject("delayed-conflict", () => Setup([.. delayed, Exact(3, 36, 45)]));
        int checksAfterFourth = 0;
        Reject("stop-during-poll", () => Setup(delayed, n =>
        {
            if (n == 4 && ++checksAfterFourth == 3)
            {
                throw new OperationCanceledException("Stopped during delayed observation.");
            }
        }));
        Reject("delayed-stale-refresh", () => Setup([.. delayed, Exact(4, 43, 46) with { Displayed = 43, Sampled = 43 }]));
        Replace("conflicting-duplicate", 5, Exact(1, 16, 21));
        Replace("regression", 4, Exact(2, 15, 19));
        Replace("unsubmitted", 2, Exact(2, 5, 9));
        Replace("wrong-refresh", 8, Exact(3, 35, 39) with { Sampled = 42 });
        Replace("before-own-submit", 8, Exact(3, 19, 39));
        Replace("late-setup", 8, Exact(3, 35, 1000));
        Reject("skipped-count", () => Setup(samples, skip: 3));
        Reject("present-failed", () => Setup(samples, fail: 4));
        Reject("focus-loss", () => Setup(samples, n =>
        {
            if (n == 2)
            {
                throw new OperationCanceledException("Lost focus.");
            }
        }));
        Reject("stop", () => Setup(samples, n =>
        {
            if (n == 4)
            {
                throw new OperationCanceledException("Stopped.");
            }
        }));
        Reject("wrong-black-count", () => Confirm(4, Exact(4, 45, 50)));
        Reject("old-frame-only", () => Confirm(5, Exact(4, 42, 50)));
        Reject("black-before-submit", () => Confirm(5, Exact(5, 39, 50)));
        Reject("black-refresh-reused", () => Confirm(5, Exact(5, 45, 50) with { Displayed = 43, Sampled = 43 }));
        Reject("shared-deadline", () => Confirm(5, Exact(5, 45, 1000)));
        Reject("late-acceptance", () => valid.CheckTime(At(1000)));
        Reject("delayed-shared-deadline", () => recovered.CheckTime(At(1000)));
        Write(Path.Combine(root, "warmup.json"), new { valid, recovered, rejected });
    }
}
