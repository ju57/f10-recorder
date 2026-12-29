using System.Diagnostics;
using System.Text.Json.Serialization;

namespace F10Recorder;

public sealed class ReplayStorageCheckTiming
{
    [JsonInclude] public long Callbacks, ObservationAttempts, Observations, Coalesced, Deferred;
    [JsonInclude] public double ObservationMilliseconds, MaximumObservationMilliseconds;
    [JsonInclude] public double NamespaceMilliseconds, MaximumNamespaceMilliseconds;
    [JsonInclude] public double GateWaitMilliseconds, MaximumGateWaitMilliseconds;
    [JsonInclude] public long CapacityQueries, CapacityCompletions;
    [JsonInclude] public double CapacityQueryMilliseconds, MaximumCapacityQueryMilliseconds;
    [JsonInclude] public bool CapacityQueryPending;
}

// One accepted request, serialized by its owner. Cheap callbacks never renew
// freshness. False means a known busy observer deferred without new evidence.
internal sealed class ReplayStorageObservationGate
{
    readonly Func<bool> _observe;
    readonly Func<long> _timestamp;
    readonly Func<string, Exception> _error;
    readonly long _frequency;
    readonly double _interval, _maximumGap;
    readonly ReplayStorageCheckTiming _timing;
    readonly Func<long> _completedEvidenceAt;
    long _observedAt, _lastReadAt, _lastWorkCompletedAt;
    bool _isDirty = true;
    internal ReplayStorageObservationGate(Func<bool> observe, double intervalMilliseconds,
        double maximumGapMilliseconds,
        ReplayStorageCheckTiming timing = null, Func<long> timestamp = null, long frequency = 0,
            Func<string, Exception> error = null,
        Func<long> completedEvidenceAt = null)
    {
        if (observe == null || !double.IsFinite(intervalMilliseconds) || !double.IsFinite(maximumGapMilliseconds)
            || intervalMilliseconds <= 0 || intervalMilliseconds >= maximumGapMilliseconds || frequency < 0)
        {
            throw new ArgumentException("Invalid storage observation cadence.");
        }
        _observe = observe;
        _interval = intervalMilliseconds;
        _maximumGap = maximumGapMilliseconds;
        _timestamp = timestamp ?? Stopwatch.GetTimestamp;
        _frequency = frequency == 0 ? Stopwatch.Frequency : frequency;
        _error = error ?? (message => new IOException(message));
        _timing = timing ?? new();
        _completedEvidenceAt = completedEvidenceAt;
        _lastReadAt = _timestamp();
        _observedAt = completedEvidenceAt?.Invoke() ?? _lastReadAt;
        _lastWorkCompletedAt = _lastReadAt;
    }
    long ReadTimestamp()
    {
        long now = _timestamp();
        if (now < _lastReadAt)
        {
            throw _error("Storage observation clock moved backwards; evidence is retained.");
        }
        _lastReadAt = now;
        return now;
    }
    double Age(long now)
    {
        if (now < _observedAt)
        {
            throw _error("Storage observation clock moved backwards; evidence is retained.");
        }
        return (now - (double)_observedAt) * 1000 / _frequency;
    }
    void RequireFresh(long now)
    {
        if (Age(now) > _maximumGap)
        {
            throw _error("Replay export storage observation exceeded "
            + _maximumGap.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " ms including filesystem work; evidence is retained.");
        }
    }
    internal void MarkChanged() => _isDirty = true;
    internal void RequireFreshness() => RequireFresh(ReadTimestamp());
    internal void Check() => Check(false);
    internal void CheckNow() => Check(true);
    void Check(bool force)
    {
        _timing.Callbacks++;
        long now = ReadTimestamp();
        RequireFresh(now);
        // External capacity evidence can legitimately predate this full check.
        // Its age still controls expiry, but must not turn the100ms work cadence
        // into an inventory on every callback until the next query completes.
        // The observer also consumes completed capacity queries. Near expiry,
        // keep checking so coalescing cannot strand an already available result
        // behind the older epoch's deadline.
        if (!force && !_isDirty && Age(now) < _maximumGap - _interval
            && (now - (double)_lastWorkCompletedAt) * 1000 / _frequency < _interval)
        {
            _timing.Coalesced++;
            return;
        }
        _isDirty = true;
        _timing.ObservationAttempts++;
        long started = Stopwatch.GetTimestamp();
        bool complete;
        try
        {
            complete = _observe();
        }
        finally
        {
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            _timing.ObservationMilliseconds += elapsed;
            _timing.MaximumObservationMilliseconds = Math.Max(_timing.MaximumObservationMilliseconds, elapsed);
        }
        now = ReadTimestamp();
        RequireFresh(now);
        if (!complete)
        {
            _timing.Deferred++;
            if (force || Age(now) >= _maximumGap)
            {
                throw _error("Required replay storage observation could not complete; evidence is retained.");
            }
            return;
        }
        long evidenceAt = _completedEvidenceAt?.Invoke() ?? now;
        if (evidenceAt < _observedAt || evidenceAt > now)
        {
            throw _error("Storage observation evidence epoch is invalid.");
        }
        if (evidenceAt != _observedAt || _timing.Observations == 0)
        {
            _timing.Observations++;
        }
        else
        {
            _timing.Coalesced++;
        }
        _observedAt = evidenceAt;
        RequireFresh(now);
        _lastWorkCompletedAt = now;
        _isDirty = false;
    }
}
