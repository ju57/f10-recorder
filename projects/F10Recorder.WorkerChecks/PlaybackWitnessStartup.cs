namespace F10Recorder;

// Only the take uses this gate. The standalone probe still reports the raw
// first interval. All times are on the original common clock, in 100 ns units.
internal sealed class PlaybackWitnessStartup(string endpoint, bool competitor, long origin) : IPlaybackPacketSink, IDisposable
{
    internal sealed record Evidence(long? DiscardedQpc, long? InitialDelta, long BaselineQpc, long StableQpc, int Intervals);

    const long FirstWindow = 500_000, StableSpan = 1_000_000, Deadline = 5_000_000;
    readonly PlaybackSignalWitness witness = new(endpoint, competitor, origin);
    readonly string role = competitor ? "competitor" : "selected";
    long? discarded, initialDelta;
    long predicted, baseline, last;
    ulong nextPosition, baselinePosition;
    int trusted;
    internal Evidence Ready { get; private set; }

    public void Packet(string actual, ulong position, long qpc100ns, uint flags, ReadOnlySpan<float> samples)
    {
        if (Ready != null)
        {
            witness.Packet(actual, position, qpc100ns, flags, samples);
            last = qpc100ns;
            return;
        }
        if (actual != endpoint || string.IsNullOrEmpty(endpoint) || qpc100ns <= 0 ||
            samples.Length is 0 or > 96000 || samples.Length % 2 != 0 || (flags & ~3u) != 0)
            throw new IOException($"Invalid {role} startup packet.");
        long elapsed = checked(qpc100ns - origin);
        if (elapsed < -FirstWindow || elapsed > Deadline || qpc100ns <= last)
            throw new IOException($"Invalid {role} startup time.");

        // A first DATA_DISCONTINUITY packet cannot establish a clock baseline.
        // Keep its position for the next check and exclude its PCM from scoring.
        if (trusted == 0 && discarded == null && (flags & 1) != 0)
        {
            int frames = samples.Length / 2;
            predicted = checked(qpc100ns + frames * 10000000L / PlaybackSignal.Rate);
            if (predicted - origin > FirstWindow) throw new IOException($"Late {role} startup flag.");
            discarded = last = qpc100ns;
            nextPosition = checked(position + (uint)frames);
            return;
        }
        if (trusted == 0)
        {
            if (discarded.HasValue)
            {
                if ((flags & 1) != 0 || position != nextPosition || elapsed > FirstWindow ||
                    qpc100ns - discarded.Value > FirstWindow)
                    throw new IOException($"Invalid {role} first packet transition.");
                initialDelta = qpc100ns - predicted;
            }
            baseline = qpc100ns;
            baselinePosition = position;
        }
        // The strict witness checks every trusted interval, including
        // warm-up. Never retry a bad interval or restart the baseline.
        witness.Packet(actual, position, qpc100ns, flags, samples);
        last = qpc100ns;
        trusted++;
        if (trusted >= 6 && last - baseline >= StableSpan && position - baselinePosition >= PlaybackSignal.Rate / 10)
            Ready = new(discarded, initialDelta, baseline, last, trusted - 1);
    }

    bool admitted;
    internal void Check(long now)
    {
        if (!admitted)
        {
            bool stable = Ready != null && Ready.StableQpc <= now;
            if (now - origin > Deadline || now - origin == Deadline && !stable)
                throw new IOException($"Missing or late {role} witness stabilization.");
            admitted = stable;
        }
        if (admitted && now - last >= 1_500_000)
            throw new IOException($"Stalled {role} witness before first cue.");
    }

    internal PlaybackSignalWitness.Observation[] Verify(IReadOnlyList<PlaybackSignal.Presentation> cues, long cutoff) =>
        admitted ? witness.Verify(cues, cutoff) : throw new IOException($"Unstable {role} witness.");

    public void Dispose() => witness.Dispose();
}
