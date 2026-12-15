using System.Diagnostics;
using static F10Recorder.PlaybackEventStream;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void CheckPlaybackEvents(string root)
    {
        const string row = "test,42,0x2a,DXGI,1,0,0,0,1.000,0,0,Composed: Flip,0,5.000,0,0,100002,0,97";
        const string sample = Header + "\r\n" + row + "\r\n";
        var checks = new List<string>();
        void Test(bool ok, string name)
        {
            Require(ok, "Event observer control failed: " + name);
            checks.Add(name);
        }
        PlaybackEventStream Parse(string csv)
        {
            var stream = new PlaybackEventStream(1);
            using var input = new StringReader(csv);
            stream.Read(input).GetAwaiter().GetResult();
            return stream;
        }
        Test(Parse("").Error != null, "empty");
        Test(Parse(sample[1..]).Error != null, "header");
        Test(Parse(sample.TrimEnd()).Error != null, "truncated");
        Test(Parse(sample + row + "\n").Error != null, "capacity");
        Test(Parse(sample + new string('x', 2049)).Error != null, "line limit");
        Test(Parse(sample.Replace("5.000", "NaN")).Error != null, "invalid duration");
        Test(Parse(sample.Replace("100002", "9223372036854775807")).Error != null, "overflow");
        Test(Parse(sample.Replace("test,", new string('x', 1800) + ",")).Error == null, "split pipe row");
        Test(Parse(sample.Replace("1,0,0,0,1.000", "1,0,1,0,1.000")).Snapshot().Single().Shown == null,
            "dropped row has no timestamp");
        var stream = Parse(sample);
        Test(stream.Error == null && stream.Snapshot().Single().Delivered == null, "no shutdown credit");
        stream.Drain();
        var parsed = stream.Snapshot().Single();
        Test(parsed is { Pid: 42, Swap: 42, Begin: 100002 } && parsed.End == parsed.Begin + Stopwatch.Frequency / 1000 &&
            parsed.Shown == parsed.Begin + Stopwatch.Frequency / 200 && parsed.Delivered >= parsed.Received, "v1 clock and delivery");

        const long start = 100000;
        long deadline = start + (Stopwatch.Frequency + 9) / 10;
        long shown = parsed.Shown.Value;
        var call = new Call(17, 6, start, parsed.End + 1, 0, shown - 1, SignalTime(shown));
        var frame = parsed with { Received = shown, Delivered = deadline - 1 };
        void Expect(string name, string status, Call source, params Frame[] frames) =>
            Test(Compare(42, 42, [source], frames).Single().Status == status, name);
        Expect("one tick before deadline", "Comparable", call, frame);
        Expect("missing", "Missing", call);
        Expect("foreign process", "Missing", call, frame with { Pid = 43 });
        Expect("foreign swap", "Missing", call, frame with { Swap = 41 });
        Expect("adjacent call", "Missing", call, frame with { Begin = start - 1 });
        Expect("duplicate", "Ambiguous", call, frame, frame);
        Expect("wrong count", "Invalid submission", call with { Count = 5 }, frame);
        Expect("wrong id", "Invalid submission", call with { Id = 0 }, frame);
        Expect("wrong interval", "Inconsistent call or order", call, frame with { Interval = 2 });
        Expect("outside return", "Inconsistent call or order", call, frame with { End = parsed.End + 2 });
        Expect("out of order", "Inconsistent call or order", call, frame, frame with { Begin = 1 });
        Expect("dropped", "Dropped", call, frame with { Shown = null });
        Expect("impossible arrival", "Invalid clock", call, frame with { Received = shown - 1 });
        Expect("shutdown only", "Undelivered", call, frame with { Delivered = null });
        Expect("inverted clocks", "Invalid delivery", call, frame with { Delivered = shown - 1 });
        Expect("controller deadline", "Late controller", call, frame with { Delivered = deadline });
        Expect("reader deadline", "Late reader", call, frame with { Received = deadline, Delivered = deadline });
        foreach (int sign in new[] { -1, 1 })
        {
            Expect($"20 ms ({sign})", "Comparable", call with { Target100ns = call.Target100ns + sign * 200000 }, frame);
            Expect($"beyond 20 ms ({sign})", "Off schedule", call with { Target100ns = call.Target100ns + sign * 200001 }, frame);
        }
        var observer = new PlaybackEventObserver { Swap = 42, Origin100ns = 10000000 };
        var sequence = new List<Frame>();
        for (int i = 0; i < 8; ++i)
        {
            long tick = Stopwatch.Frequency * (2000L + 500 * (i / 2) + 100 * (i % 2)) / 1000;
            long display = tick + Stopwatch.Frequency / 200;
            observer.Transitions.Add(((byte)(i % 2 == 0 ? 17 + i / 2 : 0), new PlaybackPresentation
            {
                Submit = tick, PresentReturn = tick + 10, PresentResult = 0, Expected = (uint)(6 + i), Displayed = display
            }));
            sequence.Add(new(42, 42, 1, tick + 2, tick + 7, display, display + 10, display + 20));
        }
        var calls = observer.Calls();
        var pairs = Compare(42, observer.Swap, calls, sequence.ToArray());
        Test(pairs.Length == 8 && pairs.All(p => p.Status == "Comparable" && p.DxgiDifferenceMs == 0),
            "four markers and four clears");
        long late = sequence[^1].Shown.Value + Stopwatch.Frequency / 20;
        sequence[^1] = sequence[^1] with { Shown = late, Received = late, Delivered = late };
        Test(Compare(42, observer.Swap, calls, sequence.ToArray())[^1].Status == "Unconfirmed duration",
            "late clear within its own deadline");
        Test(Compare(42, observer.Swap, calls, sequence.Take(7).ToArray())[^1].Status == "Missing",
            "missing final clear");
        Write(Path.Combine(root, "event-controls.json"), new { simulated = true, checks, pairs });
    }
}
