namespace F10Recorder;

// Consumes independent loopback packets, never render queue counters. Keep
// spectral levels near the cues, discard the PCM after each 5 ms window.
internal sealed class PlaybackSignalWitness(string endpoint, bool competitor, long origin100ns) : IDisposable, IPlaybackPacketSink
{
    const int Frames = 240;
    static readonly int[] s_frequencies = [600, 1000, 1600, 2000];
    static readonly double[][] s_cos = Basis(Math.Cos), s_sin = Basis(Math.Sin);
    static double[][] Basis(Func<double, double> f) => s_frequencies.Select(hz =>
        Enumerable.Range(0, Frames).Select(n => f(Math.Tau * hz * n / 48000)).ToArray()).ToArray();

    readonly float[] _block = new float[Frames * 2];
    readonly List<Level> _levels = [];
    int _used;
    long _lastTime, _blockTime;
    int _lastFrames;
    ulong _nextPosition;
    int _packets;
    public void Dispose() => Array.Clear(_block);

    public void Packet(string actual, ulong position, long qpc100ns, uint flags, ReadOnlySpan<float> samples)
    {
        if (string.IsNullOrEmpty(endpoint) || actual != endpoint)
        {
            throw new IOException("Wrong witness endpoint.");
        }
        if (samples.Length is 0 or > 96000 || samples.Length % 2 != 0 || qpc100ns <= 0 ||
            (flags & ~(_packets == 0 ? 3u : 2u)) != 0)
        {
            throw new IOException("Invalid witness packet.");
        }
        // Compare in scaled ticks so a fractional packet duration cannot
        // round a timestamp just outside the inclusive 2 ms limit into range.
        const int rate = PlaybackSignal.Rate;
        Int128 error = (Int128)(qpc100ns - _lastTime) * rate - _lastFrames * 10000000L;
        if (_packets != 0 && (position != _nextPosition || qpc100ns <= _lastTime || Int128.Abs(error) > 20000L * rate))
        {
            string role = competitor ? "competitor" : "selected";
            string delta = FormattableString.Invariant($"{(decimal)error / rate:0.###}");
            throw new IOException($"Witness discontinuity on {role} packet {_packets + 1}. " +
                $"Frame delta={(decimal)position - _nextPosition}, clock delta (100 ns)={delta}, " +
                $"frames={samples.Length / 2}, flags=0x{flags:X}.");
        }
        int frames = samples.Length / 2;
        _lastTime = qpc100ns;
        _lastFrames = frames;
        _nextPosition = checked(position + (uint)frames);
        _packets++;
        for (int i = 0; i < frames;)
        {
            if (_used == 0)
            {
                _blockTime = qpc100ns + i * 10000000L / 48000;
            }
            int count = Math.Min(Frames - _used, frames - i);
            var part = _block.AsSpan(_used * 2, count * 2);
            if ((flags & 2) != 0)
            {
                part.Clear();
            }
            else
            {
                samples.Slice(2 * i, count * 2).CopyTo(part);
            }
            i += count;
            _used += count;
            if (_used != Frames)
            {
                continue;
            }
            _used = 0;
            long center = _blockTime + 25000;
            if (PlaybackSignal.CueMs.Any(t => center - origin100ns - t * 10000L is >= -1500000 and <= 3500000))
            {
                if (_levels.Count >= 3000)
                {
                    throw new IOException("Too many witness windows.");
                }
                for (int channel = 0; channel < 2; channel++)
                {
                    _levels.Add(Measure(center, channel));
                }
            }
            Array.Clear(_block);
        }
    }

    sealed record Level(long Center, int Channel, double Rms, double[] Peak);
    Level Measure(long center, int channel)
    {
        double power = 0;
        var peak = new double[4];
        for (int f = 0; f < 4; f++)
        {
            double re = 0, im = 0;
            for (int i = 0; i < Frames; i++)
            {
                double x = _block[i * 2 + channel];
                if (!double.IsFinite(x))
                {
                    throw new IOException("Invalid witness level.");
                }
                if (f == 0)
                {
                    power += x * x;
                }
                re += x * s_cos[f][i];
                im += x * s_sin[f][i];
            }
            peak[f] = 2 * Math.Sqrt(re * re + im * im) / Frames;
        }
        return new(center, channel, Math.Sqrt(power / Frames), peak);
    }

    internal sealed record Observation(byte Marker, int Channel, bool Active, long? Onset100ns,
        double? MinTone, double MaxOther, double QuietRms);

    // Both channels of both endpoints must be active together. Independent
    // ±45 ms checks could otherwise admit two non-overlapping steady windows.
    internal static double[] VerifyOverlap(Observation[] a, Observation[] b)
    {
        return new byte[] { 19, 23, 27 }.Select(marker =>
        {
            long Onset(Observation[] rows, int channel) =>
                rows.Single(x => x.Marker == marker && x.Channel == channel && x.Active).Onset100ns.Value;
            long[] times = [Onset(a, 0), Onset(a, 1), Onset(b, 0), Onset(b, 1)];
            long spread = checked(times.Max() - times.Min());
            if (spread > 200000)
            {
                throw new IOException("Insufficient simultaneous signal overlap.");
            }
            return spread / 10000.0;
        }).ToArray();
    }

    internal Observation[] Verify(IReadOnlyList<PlaybackSignal.Presentation> presented, long cutoff)
    {
        PlaybackSignal.CheckTimeline(origin100ns, presented, cutoff);
        var results = new List<Observation>();
        int low = competitor ? 2 : 0;
        for (int i = 0; i < presented.Count; ++i)
        {
            for (int channel = 0; channel < 2; ++channel)
            {
                var cue = presented[i];
                bool active = (i % 4) switch { 0 => !competitor, 1 => competitor, 2 => true, _ => false };
                Level[] Window(int begin, int end)
                {
                    var rows = _levels.Where(x => x.Channel == channel && x.Center >= cue.Qpc100ns + begin * 10000L
                        && x.Center < cue.Qpc100ns + end * 10000L).ToArray();
                    if (rows.Length < (end - begin) / 5 - 1)
                    {
                        throw new IOException("Missing witness coverage.");
                    }
                    return rows;
                }
                double quiet = Math.Max(Window(-100, -60).Max(x => x.Rms), Window(260, 310).Max(x => x.Rms));
                long? onset = null;
                double minimum = 1, other = 0;
                if (!active)
                {
                    quiet = Math.Max(quiet, Window(-45, 245).Max(x => x.Rms));
                }
                else
                {
                    var first = Window(-55, 60).FirstOrDefault(x => Math.Max(x.Peak[low], x.Peak[low+1]) >= .008);
                    if (first == null || Math.Abs(first.Center - cue.Qpc100ns) > 450000)
                    {
                        throw new IOException("Missing or mistimed witness onset.");
                    }
                    onset = first.Center;
                    for (int half = 0; half < 2; ++half)
                    {
                        int expected = low + (i is >= 4 and < 8 ? 1 - half : half);
                        // Score relative to the measured onset, including both halves.
                        var stable = _levels.Where(x => x.Channel == channel &&
                            x.Center - first.Center >= (half * 100 + 15) * 10000L &&
                            x.Center - first.Center < (half * 100 + 85) * 10000L).ToArray();
                        if (stable.Length < 13)
                        {
                            throw new IOException("Missing witness half.");
                        }
                        foreach (var row in stable)
                        {
                            double tone = row.Peak[expected];
                            if (tone < .008)
                            {
                                throw new IOException("Wrong witness code.");
                            }
                            minimum = Math.Min(minimum, tone);
                            double leak = row.Peak.Where((_, f) => f != expected).Max();
                            if (leak > Math.Min(.0012, .05 * tone))
                            {
                                throw new IOException("Mixed witness code.");
                            }
                            other = Math.Max(other, leak);
                        }
                    }
                }
                results.Add(new(cue.Id, channel, active, onset, active ? minimum : null, other, quiet));
            }
        }
        foreach (var channel in results.GroupBy(r => r.Channel))
        {
            double ceiling = Math.Min(.001, .05 * channel.Where(r => r.Active).Min(r => r.MinTone.Value) / Math.Sqrt(2));
            if (channel.Any(r => r.QuietRms > ceiling))
            {
                throw new IOException("Unexpected witness sound.");
            }
        }
        return results.ToArray();
    }
}
