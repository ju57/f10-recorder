namespace F10Recorder;

// A shared mux clock can keep advancing on audio alone. Count encoded
// pictures separately. Equal pixel values in a static scene are legitimate.
internal sealed class CaptureVideoProgress
{
    // Allow two supervisor polls inside the two-second failure budget.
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
}

// An observation, retained before shutdown changes process/audio state.
internal sealed record CaptureHealthSnapshot(bool HasExited, int? ExitCode, string AudioFailure,
    double ElapsedSeconds, double ProgressSeconds, double ProgressAgeSeconds,
    double CompletedSegmentEnd, double SegmentAgeSeconds, long EncodedFrames, string Diagnostics)
{
    internal bool VideoStalled { get; init; }
    // A broken pipe can be the consequence of encoder exit. Both observations
    // must use the same snapshot when choosing between retention and retry.
    internal bool VideoOnlyStall => VideoStalled && AudioFailure == null && !HasExited;
    internal bool WindowVideoInterrupted => HasExited || VideoOnlyStall;
    public bool Healthy => !HasExited && AudioFailure == null && !VideoStalled && SegmentAgeSeconds < 15 && ProgressAgeSeconds < 15;
}
