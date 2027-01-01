using System.Diagnostics;
using static F10Recorder.GpuPacingSource;

namespace F10Recorder;

// The isolation take and its display-only check start on a fresh swap chain.
// The four setup frames are never scored as markers or as the black cover.
internal sealed class PlaybackWarmup
{
    internal const uint Interval = 2;
    const int Frames = 4;
    public sealed class Submission
    {
        public long Submit { get; init; }
        public long? Returned { get; set; }
        public int? Result { get; set; }
        public uint? Count { get; set; }
    }

    public List<Submission> Submissions { get; } = new(Frames);
    public List<DisplaySample> Samples { get; } = new(1 + 2 * Frames);
    public int Advances { get; private set; }
    DisplaySample _last;
    internal long Origin => Submissions[0].Submit;

    internal void CheckTime(long now)
    {
        if (now < Origin || now - Origin >= Stopwatch.Frequency)
        {
            throw new IOException("Display warm-up and black cover exceeded their shared startup window.");
        }
    }

    // Sample after each Present and after the next slot becomes available.
    // On success that final slot belongs to black. Never wait twice for it.
    internal void Run(Action pump, Action wait, Action<float> draw, Func<int> present,
        Func<uint> count, Func<DisplaySample> read, Func<long> now)
    {
        pump();
        wait();
        pump();
        Observe(read());
        for (int i = 1; i <= Frames; i++)
        {
            draw(i / 64f);
            var frame = new Submission { Submit = now() };
            if (i > 1)
            {
                CheckTime(frame.Submit);
            }
            Submissions.Add(frame);
            frame.Result = present();
            frame.Returned = now();
            if (frame.Result != 0)
            {
                throw new IOException("Setup presentation unavailable.");
            }
            frame.Count = count();
            if (frame.Count != i)
            {
                throw new IOException("Unexpected setup presentation count.");
            }
            Observe(read());
            pump();
            CheckTime(now());
            wait();
            pump();
            CheckTime(now());
            Observe(read());
        }
        // The last slot is already ours. Display statistics can lag that
        // signal, so poll outstanding submissions without consuming the
        // black frame's slot or resetting the shared startup deadline.
        while (Advances < 2 && _last.Count < Frames)
        {
            CheckTime(now());
            Thread.Sleep(1);
            pump();
            CheckTime(now());
            Observe(read());
        }
        if (Advances < 2)
        {
            throw new IOException("Two advancing setup presentations were not observed.");
        }
    }

    void Observe(DisplaySample sample)
    {
        Samples.Add(sample);
        if (Submissions.Count != 0)
        {
            CheckTime(sample.Observed);
        }
        if (Samples.Count == 1 && sample.Hr == unchecked((int)0x887A000B))
        {
            return; // Initial disjoint statistics.
        }
        if (sample.Hr != 0 || sample.Count > Submissions.Count || sample.Count < _last.Count)
        {
            throw new IOException("Unexpected setup statistics or presentation order.");
        }
        if (sample.Count == 0)
        {
            return;
        }
        var frame = Submissions[(int)sample.Count - 1];
        MarkerTimestamp(frame.Count.Value, sample.Count, sample.Displayed, sample.Sampled,
            frame.Submit, sample.Sync, sample.Observed);
        if (sample.Count == _last.Count)
        {
            if (sample.Displayed != _last.Displayed || sample.Sync != _last.Sync)
            {
                throw new IOException("Conflicting statistics for the same setup presentation.");
            }
            return;
        }
        RequireAdvance(sample);
        _last = sample;
        Advances++;
    }

    internal void RequireCover(uint expected, long submitted)
    {
        CheckTime(submitted);
        if (Submissions.Count != Frames || Advances < 2 || expected != Frames + 1 ||
            submitted < Samples[^1].Observed)
        {
            throw new IOException("Black cover did not follow the four setup presentations.");
        }
    }

    internal void RequireAdvance(DisplaySample sample)
    {
        if (sample.Displayed <= _last.Displayed || sample.Sync <= _last.Sync)
        {
            throw new IOException("Display refresh and timestamp must both advance.");
        }
    }
}
