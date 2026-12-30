#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal static class CounterDecoder
{
    internal static int? Read(ReadOnlySpan<byte> pixels)
    {
        int value = 0;
        for (int bit = 0; bit < 16; bit++)
        {
            int difference = pixels[bit] - pixels[bit + 16];
            if (Math.Abs(difference) < 128)
            {
                return null;
            }
            if (difference > 0)
            {
                value |= 1 << bit;
            }
        }
        return value;
    }

    internal static int[] Decode(string path, bool prefix, Action check, Action<bool> running)
    {
        var start = new ProcessStartInfo(MediaDependency.ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "-nostdin", "-v", "error" }
        };
        if (!prefix)
        {
            start.ArgumentList.Add("-xerror");
        }
        foreach (var arg in new[] { "-protocol_whitelist", "file", "-i", path, "-map", "0:v:0",
            "-vf", "crop=1024:128:64:64,scale=16:2:flags=area,format=gray", "-fps_mode", "passthrough",
            "-frames:v", "1801", "-f", "rawvideo", "pipe:1" })
        {
            start.ArgumentList.Add(arg);
        }
        var bytes = DecodeBytes(start, prefix, check, running);
        if (!prefix && bytes.Length % 32 != 0)
        {
            throw new IOException("Incomplete published video frame.");
        }
        return Enumerable.Range(0, bytes.Length / 32)
            .Select(i => Read(bytes.AsSpan(i * 32, 32)) ?? -1).ToArray();
    }

    internal static byte[] DecodeBytes(ProcessStartInfo start, bool prefix, Action check, Action<bool> running)
    {
        check();
        running(true);
        using var decoder = Process.Start(start) ?? throw new IOException("Cannot start independent decoder.");
        using var bytes = new MemoryStream();
        string diagnostics;
        Task? drain = null;
        Task<string>? error = null;
        try
        {
            error = decoder.StandardError.ReadToEndAsync();
            drain = decoder.StandardOutput.BaseStream.CopyToAsync(bytes);
            while (!decoder.WaitForExit(100))
            {
                check();
                if (drain.IsFaulted)
                {
                    drain.GetAwaiter().GetResult();
                }
            }
            Task.WhenAll(drain, error).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            diagnostics = error.GetAwaiter().GetResult();
            running(false);
        }
        catch (Exception failure)
        {
            try
            {
                if (!decoder.HasExited)
                {
                    decoder.Kill();
                }
                if (!decoder.WaitForExit(2000))
                {
                    throw new IOException("Independent decoder release unconfirmed.");
                }
                running(false);
            }
            catch (Exception cleanup)
            {
                failure.Data["decoder exit"] = cleanup.ToString();
                Console.Error.WriteLine(cleanup);
            }
            try
            {
                Task.WhenAll(drain ?? Task.CompletedTask, error ?? Task.CompletedTask)
                    .WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            }
            catch (Exception cleanup)
            {
                failure.Data["decoder streams"] = cleanup.ToString();
                Console.Error.WriteLine(cleanup);
            }
            throw;
        }
        if (!prefix && (decoder.ExitCode != 0 || diagnostics.Length != 0 || bytes.Length == 0))
        {
            throw new IOException("Media failed independent decode. " + diagnostics);
        }
        if (prefix && diagnostics.Length != 0)
        {
            Console.Error.WriteLine("Incomplete transport prefix: " + diagnostics);
        }
        return bytes.ToArray();
    }

    // Real capture excludes the startup segment. Decode it for the record,
    // then require every picture from the first eligible segment onward.
    internal static int[] EligibleHistory(IEnumerable<int[]> segments) =>
        segments.Skip(1).SelectMany(segment => segment).ToArray();

    internal static bool Matches(int[] frames, int[] history, Dictionary<int, long> paints)
    {
        if (history.Length == 0 || !frames.AsSpan().StartsWith(history) || frames.Length - history.Length > 120
            || frames.Any(n => !paints.ContainsKey(n)))
        {
            return false;
        }
        int lastChange = 0;
        for (int i = 1; i < frames.Length; i++)
        {
            if (frames[i] < frames[i - 1]
                || Stopwatch.GetElapsedTime(paints[frames[i - 1]], paints[frames[i]]).TotalSeconds > 0.2)
            {
                return false;
            }
            if (frames[i] != frames[i - 1])
            {
                lastChange = i;
            }
            // Initial frame delivery may be delayed while the encoder opens.
            if (i - lastChange >= (lastChange == 0 ? 30 : 12))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool Verify(string root, string video, double seconds, long trigger, long accepted,
        long publicationStarted, AcquisitionWitness witness, Action check, Action<bool> running)
    {
        var prefixes = witness.During(accepted, publicationStarted);
        foreach (var prefix in prefixes)
        {
            check();
            File.WriteAllBytes(Path.Combine(root, $"witness-{prefix.Segment}.ts"), prefix.Payload);
        }
        File.WriteAllText(Path.Combine(root, "received.json"), JsonSerializer.Serialize(new
        {
            accepted,
            publicationStarted,
            Stopwatch.Frequency,
            prefixes = prefixes.Select(p => new { p.Segment, p.Received, p.Payload.Length })
        }));
        var paints = File.ReadLines(Path.Combine(root, "paint.csv")).Select(line => line.Split(','))
            .ToDictionary(fields => int.Parse(fields[0]), fields => long.Parse(fields[1]));
        var frames = Decode(video, false, check, running);
        check();
        File.WriteAllText(Path.Combine(root, "frames.json"), JsonSerializer.Serialize(frames));
        var segments = new List<int[]>();
        for (int i = 0; i < witness.AvailableBeforeSave; i++)
        {
            string source = Path.Combine(root, $"available-{i:D2}.ts");
            check();
            witness.WriteAvailable(source, i);
            segments.Add(Decode(source, false, check, running));
        }
        var history = EligibleHistory(segments);
        File.WriteAllText(Path.Combine(root, "history.json"), JsonSerializer.Serialize(history));
        if (frames.Length < 2 || Math.Abs(frames.Length - seconds * 60) > 2
            || !Matches(frames, history, paints)
            || Math.Abs(Stopwatch.GetElapsedTime(paints[frames[^1]], trigger).TotalSeconds) > 0.25
            || Math.Abs(Stopwatch.GetElapsedTime(paints[frames[0]], trigger).TotalSeconds - seconds) > 0.35)
        {
            throw new IOException("Decoded counters, frame count or source endpoints differ from available history.");
        }

        foreach (var prefix in prefixes)
        {
            if (prefix.Payload.Length < 188 * 3)
            {
                continue;
            }
            string path = Path.Combine(root, $"witness-{prefix.Segment}.ts");
            // A transport prefix can end in a partial picture. Discard its
            // last decoded frame and require two consistent fresh counters.
            var fresh = Decode(path, true, check, running).SkipLast(1).Where(n => paints.TryGetValue(n, out long painted)
                && painted > accepted && painted < prefix.Received).ToArray();
            if (fresh.Zip(fresh.Skip(1)).Any(pair => pair.Second > pair.First))
            {
                File.WriteAllText(Path.Combine(root, "overlap.json"), JsonSerializer.Serialize(new
                {
                    accepted,
                    fresh,
                    prefix.Received,
                    publicationStarted,
                    prefix.Segment,
                    Stopwatch.Frequency
                }));
                return true;
            }
        }
        return false;
    }
}
