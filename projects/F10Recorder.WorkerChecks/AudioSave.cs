#nullable enable
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace F10Recorder;

internal static class AudioSave
{
    internal sealed class InconclusiveException(string reason) : Exception(reason);
    // Both independent clocks are expressed relative to the first saved sample.
    internal sealed record Position(double Device, double Time);
    internal sealed record Paint(int Frame, double Start, double End, double Delay = 0)
    {
        internal double Midpoint => (Start + End) / 2;
    }
    internal sealed record Marker(int Id, int Frame, double Correlation, double OffsetSeconds, double BoundSeconds);

    internal static Marker[] Measure(float[] stereo, double seconds, Position[] clock, Paint[] paints, double bridge)
    {
        if (stereo.Length % 2 != 0 || !double.IsFinite(seconds) || seconds is < 9 or >= 30
            || stereo.Length / 2 - seconds * 8000 is < -1 or > 172 || stereo.Any(v => !float.IsFinite(v))
            || !stereo.Any(v => Math.Abs(v) > .00001))
        {
            throw new IOException("Missing, silent, invalid or truncated decoded stereo.");
        }
        if (clock.Length < 2 || clock[0].Device is < 0 or >= 2 || clock[^1].Device > 17
            || clock[0].Time > 0 || clock[^1].Time < seconds
            || !double.IsFinite(bridge) || bridge is < 0 or > .002 || paints.Length == 0
            || paints.Any(p => !(p.Start <= p.End) || !double.IsFinite(p.Midpoint) || !double.IsFinite(p.Delay))
            || clock.Any(p => !double.IsFinite(p.Device) || !double.IsFinite(p.Time)))
        {
            throw new InconclusiveException("Unverified acquisition, paint or playback clock.");
        }
        foreach (var (a, b) in clock.Zip(clock.Skip(1)))
        {
            if (b.Device < a.Device || b.Time - a.Time is <= 0 or > .025
                || Math.Abs(b.Device - a.Device - b.Time + a.Time) > .002)
            {
                throw new InconclusiveException("Render clock gap or reset.");
            }
        }
        List<Marker> markers = [];
        for (int id = 1; id * 2 <= clock[^1].Device; id++)
        {
            int index = Array.FindIndex(clock, point => point.Device >= id * 2);
            var a = clock[index - 1];
            var b = clock[index];
            double time = a.Time + (id * 2 - a.Device) * (b.Time - a.Time) / (b.Device - a.Device);
            if (time < .25 || seconds - time < 1.9)
            {
                continue;
            }
            (int Sample, int Id, double Correlation) marker;
            try
            {
                marker = ReplayCalibrationRun.LocateSameMarker(stereo, (int)Math.Round(time * 8000));
            }
            catch (IOException error)
            {
                throw new InconclusiveException($"Cannot isolate marker {id} from other system audio. {error.Message}");
            }
            if (marker.Id != id)
            {
                throw new IOException($"Expected marker {id}, found {marker.Id}.");
            }
            var paint = paints.MinBy(p => Math.Abs(p.Midpoint - time))!;
            if (Math.Abs(paint.Midpoint - time) > .1)
            {
                throw new InconclusiveException("Missing nearby paint for marker " + id);
            }
            double offset = marker.Sample / 8000d - time - (paint.Delay + paint.Frame / 60d - paint.Midpoint);
            double uncertainty = (paint.End - paint.Start + b.Time - a.Time) / 2 + 1d / 60
                + ReplayCalibrationRun.SameReferenceSamplingSeconds + bridge;
            if (uncertainty >= .05)
            {
                throw new InconclusiveException("Uncertain presentation bracket for marker " + id);
            }
            if (Math.Abs(offset) + uncertainty >= .05)
            {
                throw new IOException($"Marker {id} A/V offset {offset:F6} s plus {uncertainty:F6} s exceeds 50 ms.");
            }
            if (markers.Count == 0)
            {
                CheckContinuity(stereo, marker.Sample);
            }
            markers.Add(new(id, paint.Frame, marker.Correlation, offset, Math.Abs(offset) + uncertainty));
        }
        return markers.Count >= 2 ? markers.ToArray()
            : throw new InconclusiveException("Insufficient complete coded markers.");
    }

    internal static ReplayInterval Interior(long firstPts)
    {
        if (firstPts is < 0 or > 900000 || firstPts % 1500 != 0)
        {
            throw new IOException("Unexpected video clock phase.");
        }
        return new((firstPts + 90000) / 90000d, (firstPts + 900000) / 90000d, 9);
    }

    internal static void Observe(ReplayExportLifetime lifetime, ReplayExportRequest request, Action<Action<bool>> run)
    {
        using var scope = lifetime.Begin();
        try
        {
            run(running => lifetime.ChildStopped(!running));
        }
        finally
        {
            lifetime.ObserveRequest(request);
        }
    }

    internal static string ExportSource(string root, int index) => Path.Combine(root, $"available-{index:D2}.ts");

    internal static void Export(string root, MediaClock? clock, long cutoff, Action check, ReplayExportLifetime lifetime)
    {
        string Source(int n) => ExportSource(root, n);
        using var first = File.OpenRead(Source(1));
        long pts = ReplayTransportReader.Read(first, first.Length, 60, true, check).Pictures[0].Pts;
        var interval = Interior(pts);
        var inputs = Enumerable.Range(1, 11).Select(n => new ReplayOutputInput(Source(n),
            (pts + (n - 1) * 90000) / 90000d, (pts + n * 90000) / 90000d, ReplayStorage.Observe(Source(n)))).ToArray();
        double begin = interval.Start, end = interval.End;
        if (clock == null || clock.QpcFrequency != Stopwatch.Frequency || clock.QpcEpoch <= 0
            || clock.BridgeUncertaintyTicks < 0 || inputs.Any(i => i.Extent.Length is <= 0 or > 8 << 20)
            || !double.IsFinite(begin) || !double.IsFinite(end) || begin < 0
            || Stopwatch.GetElapsedTime(clock.QpcEpoch, cutoff).TotalSeconds < end)
        {
            throw new InconclusiveException("No verified bridge from acquisition to saved interval.");
        }
        var request = new ReplayExportRequest(new(root, "", 60, 20, 60, "h264_nvenc", ".ts", true, true),
            interval, inputs, Path.Combine(root, "unused"), Path.Combine(root, "audio.partial.mp4"),
            new()
            {
                Frequency = Stopwatch.Frequency,
                Requested = Stopwatch.GetTimestamp()
            })
        {
            MaximumPacketBytes = 128L << 20
        };
        Observe(lifetime, request, running => ExportAndVerify(root, clock, cutoff, request, check, running));
    }

    static void ExportAndVerify(string root, MediaClock clock, long cutoff, ReplayExportRequest request,
        Action check, Action<bool> running)
    {
        var interval = request.Interval;
        double begin = interval.Start, end = interval.End;
        var inputs = request.Inputs;
        ReplaySaveExport.Run(request, (_, _) => throw new IOException("External export is outside the private limit."),
            check, ReplaySaveExport.DefaultConstruction);
        if (request.ManagedMux is not { Closed: true, InputHashesComplete: true, State: "Completed" }
            || !request.IndexReaders.Joined || request.IndexBatch?.FinishedSources != inputs.Count)
        {
            throw new IOException("Unconfirmed managed export closure.");
        }
        string video = Path.Combine(root, "audio.mp4");
        var proof = ReplayOutputIntegrity.Read(request, check, true);
        using (var lease = request.ValidatedOutput)
        {
            if (proof.CodedPictures != 540 || proof.AudioPackets == 0)
            {
                throw new IOException("Incomplete interior transport proof.");
            }
            lease.Publish(video, check);
        }
        double Relative(double qpc) => (qpc - clock.QpcEpoch) / clock.QpcFrequency - begin;
        using var file = File.OpenRead(video);
        var frames = CounterDecoder.Decode(video, false, check, running);
        var history = inputs.Skip(1).Take(9).SelectMany(i => CounterDecoder.Decode(i.Path, false, check, running)).ToArray();
        File.WriteAllText(Path.Combine(root, "frames.json"), JsonSerializer.Serialize(frames));
        File.WriteAllText(Path.Combine(root, "history.json"), JsonSerializer.Serialize(history));
        var index = ReplayMp4Reader.Read(file, file.Length, interval, 60, true, check);
        var sound = index.Tracks.Single(t => t.Kind == "soun");
        var picture = index.Tracks.Single(t => t.Kind == "vide");
        if (sound.DelaySeconds != 0 || sound.Timescale != 48000 || picture.MediaStart != 0
            || picture.Width != 1920 || picture.Height != 1080
            || sound.Samples.SkipLast(1).Any(packet => packet.Duration != 1024)
            || sound.Samples[^1].Duration is < 1 or > 1024
            || picture.Samples.Where((p, i) => Math.Abs(p.Dts / (double)picture.Timescale - i / 60d) > .000022
                || Math.Abs(p.Duration / (double)picture.Timescale - 1d / 60) > .000022).Any())
        {
            throw new IOException("Unexpected AAC or video presentation clock.");
        }
        var decode = new ProcessStartInfo(MediaDependency.ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "-nostdin", "-v", "error", "-xerror", "-err_detect", "explode",
                "-protocol_whitelist", "file", "-i", video, "-map", "0:a:0", "-ar", "8000",
                "-t", "31", "-f", "f32le", "pipe:1" }
        };
        var bytes = CounterDecoder.DecodeBytes(decode, false, check, running);
        if (bytes.Length % 8 != 0)
        {
            throw new IOException("Incomplete stereo frame.");
        }
        var stereo = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, stereo, 0, bytes.Length);
        var positions = new List<Position>();
        double bracket = 0;
        long? frequency = null;
        long submitted = 0;
        foreach (var line in File.ReadLines(Path.Combine(root, "source-render-clock.csv")).Skip(1))
        {
            var row = line.Split(',').Select(v => long.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            if (row.Length != 7)
            {
                throw new InconclusiveException("Incomplete render clock row.");
            }
            double qpc = row[3] * (clock.QpcFrequency / 1e7);
            frequency ??= row[2];
            if (row[6] != 0 || row[2] <= 0 || frequency != row[2] || row[0] < submitted || row[0] > 16 * 48000
                || qpc < row[4] - 1 || qpc > row[5] + 1 || row[5] < row[4])
            {
                throw new InconclusiveException("Invalid independent render timestamp.");
            }
            submitted = row[0];
            if (row[1] == 0 && positions.Count == 0 && row[5] < clock.QpcEpoch)
            {
                continue;
            }
            if (row[1] <= 0)
            {
                throw new InconclusiveException("Render clock stopped or restarted.");
            }
            bracket = Math.Max(bracket, (row[5] - row[4]) / (double)clock.QpcFrequency);
            positions.Add(new(row[1] / (double)row[2], Relative(qpc)));
        }
        var paints = File.ReadLines(Path.Combine(root, "paint.csv")).Select(line => line.Split(','))
            .ToDictionary(p => int.Parse(p[0]), p => (Relative(long.Parse(p[1])), Relative(long.Parse(p[2]))));
        if (frames.Length != picture.Samples.Count || frames.Length != history.Length
            || !CounterDecoder.Matches(frames, history, paints.ToDictionary(p => p.Key,
                p => (long)(p.Value.Item1 * Stopwatch.Frequency))))
        {
            throw new IOException("Decoded pictures differ from source history, paint sequence or MP4 clock.");
        }
        var events = frames.Select((n, i) => (n, i)).DistinctBy(p => p.n)
            .Select(p => new Paint(p.i, paints[p.n].Item1, paints[p.n].Item2, picture.DelaySeconds)).ToArray();
        double uncertainty = bracket + clock.BridgeUncertaintyTicks / (double)clock.QpcFrequency;
        var markers = Measure(stereo, interval.RequestedSeconds, positions.ToArray(), events, uncertainty);
        check();
        File.WriteAllText(Path.Combine(root, "audio.json"), JsonSerializer.Serialize(new
        {
            clock.QpcEpoch,
            clock.QpcFrequency,
            clock.BridgeUncertaintyTicks,
            bracket,
            begin,
            end,
            cutoff,
            proof.CodedPictures,
            request.Integrity.Fingerprint,
            request.Recipe,
            packets = sound.Samples.Count,
            stereoFramesAt8000Hz = stereo.Length / 2,
            markers
        }));
    }

    // Test both channels even in partial first/last blocks. Leave 50 ms
    // around the intentional 250 ms quiet tail for clock drift and AAC edges.
    static void CheckContinuity(float[] stereo, int anchor)
    {
        const int block = 16000;
        for (int i = 0; i + 160 <= stereo.Length / 2; i += 160)
        {
            int phase = (i - anchor + 32 * block) % block;
            if (phase < 400 || phase + 160 > 13600)
            {
                continue;
            }
            for (int channel = 0; channel < 2; channel++)
            {
                double power = 0;
                for (int n = i; n < i + 160; n++)
                {
                    double value = stereo[2 * n + channel];
                    power += value * value;
                }
                if (power < 160 * 1e-10)
                {
                    throw new IOException($"Silent channel {channel} at {i / 8000d:F3} s in a coded interval.");
                }
            }
        }
    }
}
