namespace F10Recorder;

// A shared mux clock can keep advancing on audio alone. Count encoded
// pictures separately. Equal pixel values in a static scene are legitimate.
internal sealed class WindowVideoProgress
{
    // Leave time for the UI to poll and present the loss warning.
    internal const double StallSeconds = 1.5;
    long frames = -1;
    double advancedAt;

    // Called under the session lock, on FFmpeg's 250 ms progress stream.
    internal void Observe(long count, double elapsed)
    {
        if (count <= frames) return;
        frames = count;
        advancedAt = elapsed;
    }

    // Before the first progress report the encoder may still be starting.
    // A first report of zero starts the deadline. More zeros cannot extend it.
    internal bool Stalled(double elapsed) => frames >= 0 && elapsed - advancedAt >= StallSeconds;

    // Wake for the deadline even when it falls between regular target polls.
    // The next health read decides whether output actually stopped.
    internal int PollDelayMilliseconds(double elapsed)
    {
        const int interval = 250;
        if (frames < 0)
        {
            return interval;
        }
        double remaining = StallSeconds - (elapsed - advancedAt);
        return (int)Math.Clamp(Math.Ceiling(remaining * 1000), 0, interval);
    }
}

// An observation, retained before shutdown changes process/audio state.
internal sealed record CaptureHealthSnapshot(bool HasExited, int? ExitCode, string AudioFailure,
    double ElapsedSeconds, double ProgressSeconds, double ProgressAgeSeconds,
    double CompletedSegmentEnd, double SegmentAgeSeconds, long EncodedFrames, string Diagnostics)
{
    internal bool VideoStalled { get; init; }
    // A broken pipe can be the consequence of encoder exit. Both observations
    // must use the same snapshot when choosing between retention and retry.
    internal bool WindowVideoInterrupted => HasExited || (AudioFailure == null && VideoStalled);
    public bool Healthy => !HasExited && AudioFailure == null && !VideoStalled && SegmentAgeSeconds < 15 && ProgressAgeSeconds < 15;
}
