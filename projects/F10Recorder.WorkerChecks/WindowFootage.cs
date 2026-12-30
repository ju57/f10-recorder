#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal sealed record WindowFootage(string Name, string Video, double Seconds, long Start, long End,
    AcquisitionWitness Witness, bool Retained)
{
    internal const int Decoy = 0xA55A;

    internal static string? Evaluate(int[] frames, int[] history, Dictionary<int, long> paints,
        long start, long end, double seconds, bool retained)
    {
        if (frames.AsSpan().IndexOf([Decoy, Decoy]) >= 0 || history.AsSpan().IndexOf([Decoy, Decoy]) >= 0)
        {
            return "privacy";
        }
        if (frames.Length == 0 || history.Length == 0 || frames.Concat(history).Any(n => !paints.ContainsKey(n)))
        {
            return "unobserved";
        }
        if (frames.Any(n => paints[n] <= start))
        {
            return "stale";
        }
        // A retained export has no open tail. The live save can include
        // pictures from the segment that was open at the request.
        if (Math.Abs(frames.Length - seconds * 60) > 2 || retained && frames.Length != history.Length
            || paints[frames[^1]] > end + Stopwatch.Frequency / 20
            || Stopwatch.GetElapsedTime(paints[frames[^1]], end).TotalSeconds > (retained ? 1.25 : 0.25)
            || Math.Abs(Stopwatch.GetElapsedTime(paints[frames[0]], paints[frames[^1]]).TotalSeconds - seconds) > 0.35)
        {
            return "boundary";
        }
        return CounterDecoder.Matches(frames, history, paints) ? null : "timeline";
    }

    internal static bool ContainsDecoy(IEnumerable<int[]> segments) =>
        segments.SelectMany(segment => segment).ToArray().AsSpan().IndexOf([Decoy, Decoy]) >= 0;

    internal string? Verify(string root, Action check, Action<bool> running, Action privacyStop)
    {
        var paints = File.ReadLines(Path.Combine(root, "paint.csv")).Select(line => line.Split(','))
            .ToDictionary(fields => int.Parse(fields[0]), fields => long.Parse(fields[1]));
        var frames = CounterDecoder.Decode(Video, false, check, running);
        File.WriteAllText(Path.Combine(root, Name + "-frames.json"), JsonSerializer.Serialize(frames));
        if (ContainsDecoy([frames]))
        {
            privacyStop();
            return "privacy";
        }
        var samples = new List<int[]>();
        for (int i = 0; i < Witness.AvailableBeforeSave; i++)
        {
            string path = Path.Combine(root, $"{Name}-{i:D2}.ts");
            check();
            Witness.WriteAvailable(path, i);
            samples.Add(CounterDecoder.Decode(path, false, check, running));
            // Startup pictures are ineligible for replay but still subject to privacy checks.
            if (ContainsDecoy(samples))
            {
                privacyStop();
                return "privacy";
            }
        }
        var history = CounterDecoder.EligibleHistory(samples);
        var failure = Evaluate(frames, history, paints, Start, End, Seconds, Retained);
        File.WriteAllText(Path.Combine(root, Name + "-history.json"), JsonSerializer.Serialize(new
        {
            Start,
            End,
            Stopwatch.Frequency,
            Seconds,
            history,
            failure
        }));
        return failure;
    }
}
