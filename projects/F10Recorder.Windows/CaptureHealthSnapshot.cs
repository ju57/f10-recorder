namespace F10Recorder;

// A shared mux clock can keep advancing on audio alone. Count encoded
// pictures separately. Equal pixel values in a static scene are legitimate.
internal sealed class CaptureVideoProgress
{
    // Leave time for the UI to poll and present the loss warning.
    internal const double StallSeconds = 1.5;
    long _frames = -1;
    double _advancedAt;
    long _pendingLaunchQpc;
    internal long? LastAdvanceQpc
    {
        get; private set;
    }

    // Arm only once the real producer exists. The status reader can run while audio is still connecting.
    internal void Launched(long startQpc) => Volatile.Write(ref _pendingLaunchQpc, startQpc);

    internal long? PendingStartQpc(long nowQpc)
    {
        long start = Volatile.Read(ref _pendingLaunchQpc);
        // Keep one second for transport and presentation without treating slow startup as source loss.
        return start > 0 && nowQpc - start >= System.Diagnostics.Stopwatch.Frequency ? start : null;
    }

    // Called under the session lock, on FFmpeg's 250 ms progress stream.
    internal void Observe(long count, double elapsed)
    {
        if (count <= _frames)
        {
            return;
        }
        if (_frames <= 0 && count > 0)
        {
            Volatile.Write(ref _pendingLaunchQpc, 0);
        }
        if (count > 0)
        {
            LastAdvanceQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        _frames = count;
        _advancedAt = elapsed;
    }

    // The launch predicate also reads this while the audio pipe is connecting.
    volatile bool _windowInputLost;
    internal bool WindowInputLost => _windowInputLost;

    internal const string WindowTimeoutSuffix = "] F10 window acquisition interrupted";

    internal bool ObserveWindowInput(string message)
    {
        const string Prefix = "[Parsed_gfxcapture_0 @ ";
        const int PointerDigits = 16;
        if (message.Length != Prefix.Length + PointerDigits + WindowTimeoutSuffix.Length ||
            !message.StartsWith(Prefix, StringComparison.Ordinal) ||
                !message.EndsWith(WindowTimeoutSuffix, StringComparison.Ordinal))
        {
            return false;
        }
        foreach (char digit in message.AsSpan(Prefix.Length, PointerDigits))
        {
            if (!Uri.IsHexDigit(digit))
            {
                return false;
            }
        }
        // Keep the worker's loss decision even if buffered output arrives later.
        _windowInputLost = true;
        return true;
    }

    // Before the first progress report the encoder may still be starting.
    // A first report of zero starts the deadline. More zeros cannot extend it.
    internal bool Stalled(double elapsedSeconds) =>
        WindowInputLost || _frames >= 0 && elapsedSeconds - _advancedAt >= StallSeconds;

    // Wake for the deadline even when it falls between regular target polls.
    // The next health read decides whether output actually stopped.
    internal int PollDelayMilliseconds(double elapsedSeconds)
    {
        const int IntervalMilliseconds = 250;
        if (WindowInputLost)
        {
            return 0;
        }
        if (_frames < 0)
        {
            return IntervalMilliseconds;
        }
        double remaining = StallSeconds - (elapsedSeconds - _advancedAt);
        return (int)Math.Clamp(Math.Ceiling(remaining * 1000), 0, IntervalMilliseconds);
    }
}

// An observation, retained before shutdown changes process/audio state.
internal sealed record CaptureHealthSnapshot(bool HasExited, int? ExitCode, string AudioFailure,
    double ElapsedSeconds, double ProgressSeconds, double ProgressAgeSeconds,
    double CompletedSegmentEnd, double SegmentAgeSeconds, long EncodedFrames, string Diagnostics)
{
    internal bool VideoStalled
    {
        get; init;
    }
    internal long? VideoProgressQpc
    {
        get; init;
    }
    // A broken pipe can be the consequence of encoder exit. Both observations
    // must use the same snapshot when choosing between retention and retry.
    internal bool VideoOnlyStall => VideoStalled && AudioFailure == null && !HasExited;
    internal bool WindowInputLost
    {
        get; init;
    }
    internal bool WindowVideoInterrupted => HasExited || WindowInputLost || VideoOnlyStall;
    // AudioFailure contains private diagnostics. The public recovery notice
    // names the failed stream only while the producer is still running.
    internal string AudioInterruption => AudioFailure != null && !HasExited
        ? "Audio capture failed. Retrying recording." : null;
    public bool Healthy => !HasExited && AudioFailure == null && !VideoStalled && SegmentAgeSeconds < 15 &&
        ProgressAgeSeconds < 15;
}
