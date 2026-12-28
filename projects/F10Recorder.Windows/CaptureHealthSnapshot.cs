namespace F10Recorder;

// A shared mux clock can keep advancing on audio alone. Count encoded
// pictures separately. Equal pixel values in a static scene are legitimate.
internal sealed class CaptureVideoProgress
{
    // Allow two supervisor polls inside the two-second failure budget.
    internal const double StallSeconds = 1.5;
    long frames = -1;
    double advancedAt;
    long _pendingLaunchQpc;
    internal long? LastAdvanceQpc { get; private set; }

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
        if (count <= frames) return;
        if (frames <= 0 && count > 0)
        {
            Volatile.Write(ref _pendingLaunchQpc, 0);
        }
        if (count > 0)
        {
            LastAdvanceQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        }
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
    internal long? VideoProgressQpc { get; init; }
    // A broken pipe can be the consequence of encoder exit. Both observations
    // must use the same snapshot when choosing between retention and retry.
    internal bool VideoOnlyStall => VideoStalled && AudioFailure == null && !HasExited;
    internal bool WindowVideoInterrupted => HasExited || VideoOnlyStall;
    // AudioFailure contains private diagnostics. The public recovery notice
    // names the failed stream only while the producer is still running.
    internal string AudioInterruption => AudioFailure != null && !HasExited
        ? "Audio capture failed. Retrying recording." : null;
    public bool Healthy => !HasExited && AudioFailure == null && !VideoStalled && SegmentAgeSeconds < 15 && ProgressAgeSeconds < 15;
}
