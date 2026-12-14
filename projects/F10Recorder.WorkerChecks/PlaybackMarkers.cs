namespace F10Recorder;

// Submitting a frame returns a single-sample reader, in the same 100 ns
// clock as the schedule. A null result means the observation is still pending.
internal delegate Func<long?> SubmitMarker(byte id, PlaybackPresentation timing);

internal sealed class PlaybackMarkers(long origin, Func<long> now, SubmitMarker submit, PlaybackSchedule schedule)
{
    // At most a numbered frame and its return to black can overlap.
    readonly Queue<(byte Id, long Start, PlaybackSchedule.Transition Row, Func<long?> Read)> pending = new(2);
    int issued;
    bool showing;
    internal List<PlaybackSignal.Presentation> Cues { get; } = new(PlaybackSignal.CueMs.Length);
    internal bool Settled => !showing && pending.Count == 0 && Cues.Count == issued;
    internal bool Complete => Settled && issued == PlaybackSignal.CueMs.Length;

    long Due => origin + (showing
        ? PlaybackSignal.CueMs[issued - 1] * 10000L + PlaybackSignal.MarkerDuration
        : issued < PlaybackSignal.CueMs.Length ? PlaybackSignal.CueMs[issued] * 10000L : 600000000);

    void Send(long clock)
    {
        if (!showing && pending.Count != 0)
            throw new IOException("Previous return to black was not confirmed.");
        byte id = showing ? (byte)0 : PlaybackSignal.Marker(clock - origin);
        if (!showing && id != 17 + issued)
            throw new IOException("Missing, late or reordered visual cue.");
        var row = schedule?.Enter(id, clock);
        var read = submit(id, row);
        pending.Enqueue((id, clock, row, read));
        showing = id != 0;
        if (showing) issued++;
    }

    internal long Step(long clock)
    {
        // The schedule advances on submission, never on a statistics update.
        if (clock >= Due && (showing || issued < PlaybackSignal.CueMs.Length))
        {
            if (!showing && clock - Due > PlaybackSignal.CueTolerance)
                throw new IOException("Missing, late or reordered visual cue.");
            Send(clock);
        }

        if (!pending.TryPeek(out var frame)) return Due;
        long? observed;
        try { observed = frame.Read(); }
        catch (IOException)
        {
            // A query itself can straddle the deadline. Clear the marker
            // before propagating the failure, without crediting the clear.
            long after = now();
            if (showing && after >= Due) Send(after);
            throw;
        }
        if (observed is long timestamp)
        {
            if (frame.Row != null) frame.Row.Observed100ns = timestamp;
            if (timestamp < frame.Start || timestamp > now())
                throw new IOException("Invalid display observation.");
            if (frame.Id != 0)
            {
                var cue = new PlaybackSignal.Presentation(frame.Id, timestamp);
                PlaybackSignal.CheckCue(origin, Cues.Count, cue);
                Cues.Add(cue);
            }
            pending.Dequeue();
        }
        // Keep pumping audio and focus between observations. Never set the
        // next poll beyond the scheduled transition, even on a stale read.
        return pending.Count == 0 ? Due : Math.Min(Due, now() + TimeSpan.TicksPerMillisecond);
    }
}
