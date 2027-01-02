namespace F10Recorder;

// One timeline for both 48 kHz stereo writers and the five-cell video strip.
// No dependency on a clock, sink, device enumeration or recording API.
internal static class PlaybackSignal
{
    internal const int Rate = 48000, Frames = Rate * 60;
    internal const long MarkerDuration = 1000000, CueTolerance = 200000;
    internal static readonly int[] CueMs = [1000, 1500, 2000, 2500, 29000, 29500, 30000, 30500, 57000, 57500, 58000, 58500];

    internal static byte Marker(long elapsed100ns)
    {
        for (int i = 0; i < CueMs.Length; i++)
        {
            if (elapsed100ns - CueMs[i] * 10000L is >= 0 and < MarkerDuration)
            {
                return (byte)(17 + i);
            }
        }
        return 0;
    }

    internal static void Fill(bool competitor, int firstFrame, Span<float> stereo)
    {
        if (firstFrame < 0 || stereo.Length % 2 != 0)
        {
            throw new ArgumentOutOfRangeException();
        }
        stereo.Clear();
        for (int i = 0; i < CueMs.Length; i++)
        {
            if (i % 4 != 2 && i % 4 != (competitor ? 1 : 0))
            {
                continue;
            }
            int start = CueMs[i] * 48, end = Math.Min(start + 9600, checked(firstFrame + stereo.Length / 2));
            for (int frame = Math.Max(firstFrame, start); frame < end; frame++)
            {
                int j = frame - start;
                bool high = (j >= 4800) != (i / 4 == 1);
                int frequency = (competitor ? 1600 : 600) + (high ? 400 : 0);
                double ramp = Math.Min(1, Math.Min(j, 9600 - j) / 96.0);
                int k = (frame - firstFrame) * 2;
                stereo[k] = stereo[k + 1] = (float)(.04 * ramp * Math.Sin(Math.Tau * frequency * j / Rate));
            }
        }
    }

    // Presentation times must come from the observer, never the scheduled draw calls.
    internal readonly record struct Presentation(byte Id, long Qpc100ns);
    internal static void CheckCue(long origin, int index, Presentation cue)
    {
        if ((uint)index >= CueMs.Length || cue.Id != index + 17 ||
            Math.Abs(checked(cue.Qpc100ns - origin - CueMs[index] * 10000L)) > CueTolerance)
        {
            throw new IOException("Missing, late or reordered visual cue.");
        }
    }

    internal static void CheckTimeline(long origin, IReadOnlyList<Presentation> presented, long cutoff)
    {
        if (origin <= 0 || presented.Count != 12 || Math.Abs(checked(cutoff - origin - 600000000)) > 500000)
        {
            throw new IOException("Missing presentations or wrong Save cutoff.");
        }
        for (int i = 0; i < presented.Count; ++i)
        {
            CheckCue(origin, i, presented[i]);
        }
    }
}
