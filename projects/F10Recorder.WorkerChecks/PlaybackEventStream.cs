using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace F10Recorder;

// PresentMon 2.6.0 v1. The raw DXGI start tick is an identity, not a
// nearest-time lookup. FrameId is not the swap chain's present count.
internal sealed class PlaybackEventStream(int capacity = 32)
{
    internal const string Header = "Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,Dropped," +
        "TimeInSeconds,msInPresentAPI,msBetweenPresents,AllowsTearing,PresentMode,msUntilRenderComplete," +
        "msUntilDisplayed,msBetweenDisplayChange,msFlipDelay,QPCTime,msDisplayTime,FrameId";
    internal static readonly string[] OutputOptions = ["--output_stdout", "--v1_metrics", "--qpc_time",
        "--no_console_stats", "--no_track_input", "--no_track_gpu", "--write_frame_id", "--write_display_time"];

    internal sealed record Frame(int Pid, ulong Swap, int Interval, long Begin, long End,
        long? Shown, long Received, long? Delivered = null);
    internal sealed record Call(byte Id, uint? Count, long? Submit, long? Returned, int? Result,
        long? Dxgi, long? Target100ns);
    internal sealed record Comparison(Call Call, Frame Frame, string Status, double? ReceivedMs = null,
        double? DeliveredMs = null, double? CueErrorMs = null, double? DxgiDifferenceMs = null,
        double? VisibleMs = null);

    readonly ConcurrentQueue<Frame> _pending = new();
    readonly List<Frame> _delivered = new(capacity);
    internal string Error { get; private set; }

    static long Duration(string field)
    {
        decimal ticks = decimal.Parse(field, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
            * Stopwatch.Frequency / 1000;
        if (Math.Abs(ticks - decimal.Round(ticks)) > 0.001m)
        {
            throw new FormatException("Fractional tick.");
        }
        return checked((long)decimal.Round(ticks));
    }

    static Frame Decode(string line, long received)
    {
        var f = line.Split(',');
        if (f.Length != 19 || !f[2].StartsWith("0x", StringComparison.Ordinal) || f[3] != "DXGI" ||
            f[4] is not ("1" or "2") || f[5] != "0" || f[6] is not ("0" or "1"))
        {
            throw new FormatException("Unexpected display event.");
        }
        int pid = int.Parse(f[1], NumberStyles.None, CultureInfo.InvariantCulture);
        ulong swap = ulong.Parse(f[2].AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        long begin = long.Parse(f[16], NumberStyles.None, CultureInfo.InvariantCulture);
        if (pid == 0 || swap == 0 || begin == 0)
        {
            throw new FormatException("Missing identity.");
        }
        long end = checked(begin + Duration(f[8]));
        long? shown = f[6] == "1" ? null : checked(begin + Duration(f[13]));
        return new(pid, swap, f[4][0] - '0', begin, end, shown, received);
    }

    // Keep draining the pipe on corrupt or excessive input. Never block the
    // producer on the display thread, or accept an unterminated final row.
    internal async Task Read(TextReader input)
    {
        char[] buffer = new char[2048];
        var line = new StringBuilder();
        int rows = 0;
        int length;
        while ((length = await input.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            long received = Stopwatch.GetTimestamp();
            for (int i = 0; i < length && Error == null; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (line.Length == 2048)
                    {
                        Error = "Oversize line";
                    }
                    else
                    {
                        line.Append(buffer[i]);
                    }
                    continue;
                }
                string value = line.ToString().TrimEnd('\r');
                line.Clear();
                if (rows == 0)
                {
                    if (value != Header)
                    {
                        Error = "Wrong header";
                    }
                }
                else if (rows > capacity)
                {
                    Error = "Too many rows";
                }
                else
                {
                    try { _pending.Enqueue(Decode(value, received)); }
                    catch (Exception e) when (e is FormatException or OverflowException)
                    {
                        Error = $"Invalid row {rows}";
                    }
                }
                rows++;
            }
        }
        if (rows < 2 || line.Length != 0)
        {
            Error ??= "Empty or truncated stream";
        }
    }

    // A row still in the queue at shutdown has no controller timestamp.
    internal void Drain()
    {
        while (_pending.TryDequeue(out var frame))
        {
            _delivered.Add(frame with { Delivered = Stopwatch.GetTimestamp() });
        }
    }

    internal Frame[] Snapshot() => [.. _delivered, .. _pending];

    internal static Comparison[] Compare(int pid, ulong swap, Call[] calls, Frame[] frames)
    {
        long previous = 0, lastReturn = 0;
        var target = frames.Where(f => f.Pid == pid && f.Swap == swap).ToArray();
        bool ordered = target.Zip(target.Skip(1)).All(pair => pair.First.Begin < pair.Second.Begin);
        var results = new List<Comparison>();
        for (int i = 0; i < calls.Length; ++i)
        {
            var c = calls[i];
            if (c.Count != i + 6 || c.Id != (i % 2 == 0 ? 17 + i / 2 : 0) || c.Result != 0 ||
                c.Submit is not long start || start <= lastReturn || c.Returned is not long end || end < start)
            {
                results.Add(new(c, null, "Invalid submission"));
                continue;
            }
            lastReturn = end;
            var hits = target.Where(f => f.Begin >= start && f.Begin <= end).ToArray();
            if (hits.Length != 1)
            {
                results.Add(new(c, null, hits.Length == 0 ? "Missing" : "Ambiguous"));
                continue;
            }
            var frame = hits[0];
            if (!ordered || frame.Interval != 1 || frame.End > end || frame.End < frame.Begin)
            {
                results.Add(new(c, frame, "Inconsistent call or order"));
                continue;
            }
            if (frame.Shown is not long shown)
            {
                results.Add(new(c, frame, "Dropped"));
                continue;
            }
            double Ms(long delta) => delta * 1000.0 / Stopwatch.Frequency;
            long time = checked((long)((Int128)shown * TimeSpan.TicksPerSecond / Stopwatch.Frequency));
            long? offset = time - c.Target100ns;
            double? visible = c.Id == 0 && results[^1].Frame?.Shown is long first ? Ms(shown - first) : null;
            string status = shown <= frame.Begin || shown <= previous || frame.Received < shown ? "Invalid clock" :
                (Int128)(frame.Received - start) * 1000 >= (Int128)PlaybackWait.DisplayDeadlineMs * Stopwatch.Frequency ? "Late reader" :
                frame.Delivered is not long seen ? "Undelivered" :
                seen < frame.Received ? "Invalid delivery" :
                (Int128)(seen - start) * 1000 >= (Int128)PlaybackWait.DisplayDeadlineMs * Stopwatch.Frequency ? "Late controller" :
                c.Id != 0 && (offset == null || Math.Abs(offset.Value) > PlaybackSignal.CueTolerance) ? "Off schedule" :
                c.Id == 0 && visible is not (>= (4000.0 / 60) and <= (8000.0 / 60)) ? "Unconfirmed duration" :
                "Comparable";
            previous = Math.Max(previous, shown);
            results.Add(new(c, frame, status, Ms(frame.Received - start),
                frame.Delivered is long tick ? Ms(tick - start) : null, offset / 10000.0,
                c.Dxgi is long dxgi ? Ms(shown - dxgi) : null, visible));
        }
        return results.ToArray();
    }
}
