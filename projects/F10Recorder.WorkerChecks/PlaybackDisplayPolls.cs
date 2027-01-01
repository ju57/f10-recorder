using System.Diagnostics;
using System.Runtime.InteropServices;
using static F10Recorder.GpuPacingSource;

namespace F10Recorder;

// Owned by the signal thread. Never use diagnostic timings to admit a marker.
// Preserve the terminal observations and largest delay even after the buffer fills.
internal sealed class DisplayPollTrace
{
    internal const int Capacity = 32;
    internal Func<long> Now { get; set; } = Stopwatch.GetTimestamp;
    internal readonly record struct Step(string Kind, long Begin, long End, int? Result, DisplaySample? Sample);

    public int Queries { get; private set; }
    public int Flushes { get; private set; }
    public int Pauses { get; private set; }
    public int Omitted => Queries + Flushes + Pauses - Steps.Count;
    public List<Step> Steps { get; } = new(Capacity);
    public Step? Last { get; private set; }
    public Step? LastQuery { get; private set; }
    public Step? Longest { get; private set; }
    public long LargestQueryGapTicks { get; private set; }

    void Record(Step step)
    {
        if (Steps.Count < Capacity)
        {
            Steps.Add(step);
        }
        Last = step;
        if (Longest is not Step longest || step.End - step.Begin > longest.End - longest.Begin)
        {
            Longest = step;
        }
    }

    internal DisplaySample Query(Func<int, DisplaySample> read, int flushes)
    {
        Queries++;
        long begin = Now();
        DisplaySample sample;
        try { sample = read(flushes); }
        catch (Exception e)
        {
            Record(new("query", begin, Now(), e.HResult, null));
            throw;
        }
        // Observed is taken immediately after GetFrameStatistics, before CSV formatting.
        if (LastQuery is Step previous)
        {
            LargestQueryGapTicks = Math.Max(LargestQueryGapTicks, sample.Observed - previous.End);
        }
        var step = new Step("query", begin, sample.Observed, sample.Hr, sample);
        LastQuery = step;
        Record(step);
        return sample;
    }

    internal void Flush(Func<int> flush)
    {
        Flushes++;
        long begin = Now();
        int result;
        try { result = flush(); }
        catch (Exception e)
        {
            Record(new("flush", begin, Now(), e.HResult, null));
            throw;
        }
        Record(new("flush", begin, Now(), result, null));
        Marshal.ThrowExceptionForHR(result);
    }

    internal void Pause(Action pause)
    {
        Pauses++;
        long begin = Now();
        try { pause(); }
        catch (Exception e)
        {
            Record(new("pause", begin, Now(), e.HResult, null));
            throw;
        }
        Record(new("pause", begin, Now(), null, null));
    }
}

internal static partial class ReplayCalibrationRun
{
    // Keep the 128 KiB controller manifest independent of the diagnostic payload.
    static void WriteDisplayPolls(string root, IEnumerable<(byte Id, PlaybackPresentation Timing)> transitions)
    {
        var markers = transitions.Select(t => new
        {
            t.Id, t.Timing.Submit, t.Timing.Expected, t.Timing.Displayed, t.Timing.Matched, t.Timing.Polls
        }).ToArray();
        Write(Path.Combine(root, "display-polls.json"), new { Stopwatch.Frequency, markers }, 1048576);
    }
}
