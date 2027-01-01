namespace F10Recorder;

// Borrowed only during one synchronous Update. Never an inter-callback cache.
internal sealed class ReplayReservationEvidence(string owner,
    Func<ReplayVolumeClaim, string, string, ReplayReservationFact> observe) : IDisposable
{
    internal readonly string Owner = owner;
    readonly int _thread = Environment.CurrentManagedThreadId;
    bool _active = true;
    internal ReplayReservationFact Observe(ReplayVolumeClaim claim, string anchor, string anchorIdentity)
    {
        if (!_active || Environment.CurrentManagedThreadId != _thread)
        {
            throw new IOException("Reservation evidence escaped its callback lifetime/thread.");
        }
        return observe(claim, anchor, anchorIdentity);
    }
    public void Dispose() => _active = false;
}
internal sealed record ReplayReservationFact(ReplayFileExtent Extent, string Anchor, string AnchorIdentity);
