#nullable enable
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using F10Recorder;

Console.Error.WriteLine($"{Environment.Version} {RuntimeInformation.ProcessArchitecture} server={GCSettings.IsServerGC}");
Console.WriteLine("layout,case,round,copy,packets,frames,bytes,g0,g1,g2,ms");
foreach (var fixture in new Fixture[]
{
    new("short", 240),
    new("normal", 480),
    new("long", 960),
    new("silent", 480, Silent: true),
    new("gap", 480, Gaps: true),
    new("delay", 480, Delay: 24000)
})
{
    fixture.Measure();
    (fixture with { Layout = AudioTrackLayout.Separate }).Measure();
}

internal sealed record Fixture(string Name, int Frames, bool Silent = false, bool Gaps = false, int Delay = 4800)
{
    private const int Rate = 48000;
    internal AudioTrackLayout Layout { get; init; }

    private static void MarkMicrophone(byte[] data, int offset, int count, long start)
    {
        if (start / 240 % 7 < 3)
        {
            MemoryMarshal.Cast<byte, float>(data.AsSpan(offset, count)).Fill(-0.25f);
        }
    }

    internal void Measure()
    {
        var inputs = new byte[128][];
        for (int i = 0; i < inputs.Length; i++)
        {
            inputs[i] = new byte[Frames * 8];
            if (!Silent)
            {
                MemoryMarshal.Cast<byte, float>(inputs[i].AsSpan()).Fill((i + 1) / 128f);
            }
        }

        using var expected = new MemoryStream();
        var reference = new TimestampedAudio(expected, Rate, 2, "f32le", Layout);
        void WriteExpected(byte[] playback, long start)
        {
            if (Layout == AudioTrackLayout.Mixed)
            {
                reference.Write(playback, 0, playback.Length, start);
                return;
            }
            var microphone = new byte[playback.Length];
            MarkMicrophone(microphone, 0, microphone.Length, start);
            reference.WriteAcquired(playback, 0, playback.Length, start, microphone);
        }
        long position = 0;
        for (int i = 0; i < 300; i++)
        {
            if (HasGap(i))
            {
                WriteExpected(new byte[3840], position);
                position += 480;
            }
            byte[] data = inputs[i % inputs.Length];
            WriteExpected(data, position);
            position += Frames;
        }

        foreach (bool copy in new[] { false, true })
        {
            using var actual = new MemoryStream();
            Run(inputs, copy, 300, actual);
            if (!actual.ToArray().AsSpan().SequenceEqual(expected.ToArray()))
            {
                throw new InvalidDataException($"{Layout} {Name} copy={copy}");
            }
            Run(inputs, copy, 5000, Stream.Null);
        }

        for (int round = 0; round < 8; round++)
        {
            Sample(inputs, round, round % 2 == 0);
            Sample(inputs, round, round % 2 != 0);
        }
    }

    private void Sample(byte[][] inputs, int round, bool copy)
    {
        int packets = 300 * Rate / Frames;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        int young = GC.CollectionCount(0);
        int middle = GC.CollectionCount(1);
        int old = GC.CollectionCount(2);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        long frames = Run(inputs, copy, packets, Stream.Null);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        int g0 = GC.CollectionCount(0) - young;
        int g1 = GC.CollectionCount(1) - middle;
        int g2 = GC.CollectionCount(2) - old;
        Console.WriteLine(FormattableString.Invariant(
            $"{Layout},{Name},{round},{copy},{packets},{frames},{bytes},{g0},{g1},{g2},{ms:F4}"));
    }

    private bool HasGap(int index) => Gaps && index > 0 && index % 100 == 0;

    private long Run(byte[][] inputs, bool copy, int packets, Stream output)
    {
        var buffer = new AudioPacketBuffer(output, Rate, 2, "f32le", 0,
            Layout == AudioTrackLayout.Separate ? MarkMicrophone : null, Layout);
        long position = 0;
        for (int i = 0; i < packets; i++)
        {
            bool gap = HasGap(i);
            if (gap)
            {
                position += 480;
            }
            byte[] source = inputs[i % inputs.Length];
            byte[] data = source;
            if (copy)
            {
                data = new byte[source.Length];
                if (!Silent)
                {
                    source.CopyTo(data, 0);
                }
            }
            uint flags = Silent ? 2U : gap ? 1U : 0U;
            buffer.Add(data, (ulong)position, position, flags, true);
            position += Frames;
            buffer.Advance(Math.Max(0, position - Delay));
        }
        buffer.Advance(position);
        return position;
    }
}
