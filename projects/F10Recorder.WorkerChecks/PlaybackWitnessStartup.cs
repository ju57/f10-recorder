namespace F10Recorder;

// Only the take uses this gate. The standalone probe still reports the raw
// first interval. All times are on the original common clock, in 100 ns units.
internal sealed class PlaybackWitnessStartup(string endpoint, bool competitor, long origin) : IPlaybackPacketSink, IDisposable
{
    internal sealed record Evidence(long? DiscardedQpc, long? InitialDelta, long BaselineQpc, long StableQpc, int Intervals);

    const long FirstWindow = 500_000, StableSpan = 1_000_000, Deadline = 5_000_000;
    readonly PlaybackSignalWitness _witness = new(endpoint, competitor, origin);
    readonly string _role = competitor ? "competitor" : "selected";
    long? _discarded, _initialDelta;
    long _predicted, _baseline, _last;
    ulong _nextPosition, _baselinePosition;
    int _trusted;
    internal Evidence Ready { get; private set; }

    public void Packet(string actual, ulong position, long qpc100ns, uint flags, ReadOnlySpan<float> samples)
    {
        if (Ready != null)
        {
            _witness.Packet(actual, position, qpc100ns, flags, samples);
            _last = qpc100ns;
            return;
        }
        if (actual != endpoint || string.IsNullOrEmpty(endpoint) || qpc100ns <= 0 ||
            samples.Length is 0 or > 96000 || samples.Length % 2 != 0 || (flags & ~3u) != 0)
        {
            throw new IOException($"Invalid {_role} startup packet.");
        }
        long elapsed = checked(qpc100ns - origin);
        if (elapsed < -FirstWindow || elapsed > Deadline || qpc100ns <= _last)
        {
            throw new IOException($"Invalid {_role} startup time.");
        }

        // A first DATA_DISCONTINUITY packet cannot establish a clock baseline.
        // Keep its position for the next check and exclude its PCM from scoring.
        if (_trusted == 0 && _discarded == null && (flags & 1) != 0)
        {
            int frames = samples.Length / 2;
            _predicted = checked(qpc100ns + frames * 10000000L / PlaybackSignal.Rate);
            if (_predicted - origin > FirstWindow)
            {
                throw new IOException($"Late {_role} startup flag.");
            }
            _discarded = _last = qpc100ns;
            _nextPosition = checked(position + (uint)frames);
            return;
        }
        if (_trusted == 0)
        {
            if (_discarded.HasValue)
            {
                if ((flags & 1) != 0 || position != _nextPosition || elapsed > FirstWindow ||
                    qpc100ns - _discarded.Value > FirstWindow)
                {
                    throw new IOException($"Invalid {_role} first packet transition.");
                }
                _initialDelta = qpc100ns - _predicted;
            }
            _baseline = qpc100ns;
            _baselinePosition = position;
        }
        // The strict witness checks every trusted interval, including
        // warm-up. Never retry a bad interval or restart the baseline.
        _witness.Packet(actual, position, qpc100ns, flags, samples);
        _last = qpc100ns;
        _trusted++;
        if (_trusted >= 6 && _last - _baseline >= StableSpan && position - _baselinePosition >= PlaybackSignal.Rate / 10)
        {
            Ready = new(_discarded, _initialDelta, _baseline, _last, _trusted - 1);
        }
    }

    bool _admitted;
    internal void Check(long now)
    {
        if (!_admitted)
        {
            bool stable = Ready != null && Ready.StableQpc <= now;
            if (now - origin > Deadline || now - origin == Deadline && !stable)
            {
                throw new IOException($"Missing or late {_role} witness stabilization.");
            }
            _admitted = stable;
        }
        if (_admitted && now - _last >= 1_500_000)
        {
            throw new IOException($"Stalled {_role} witness before first cue.");
        }
    }

    internal PlaybackSignalWitness.Observation[] Verify(IReadOnlyList<PlaybackSignal.Presentation> cues, long cutoff) =>
        _admitted ? _witness.Verify(cues, cutoff) : throw new IOException($"Unstable {_role} witness.");

    public void Dispose() => _witness.Dispose();
}
