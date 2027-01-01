using System.Diagnostics;

namespace F10Recorder;

// Only capacity queries run here. File identity/write/publication failures stay
// with their existing sticky owners. One unjoined query prevents its replacement.
internal static class ReplayCapacityPolicy
{
    internal const int IntervalMilliseconds = 200;
    internal const int CoverageMilliseconds = 2000;
}

internal sealed class ReplayCapacityObservation<T>
{
    internal sealed record Completed(T Value, long Started, long Finished);
    readonly Func<T> _observe;
    readonly Func<long> _timestamp;
    Task<Completed> _pending;
    long _lastStarted, _lastFinished;
    internal long LastStarted => Volatile.Read(ref _lastStarted);
    internal long LastFinished => Volatile.Read(ref _lastFinished);
    internal ReplayCapacityObservation(Func<T> observe, Func<long> timestamp = null)
    {
        _observe = observe ?? throw new ArgumentNullException(nameof(observe));
        _timestamp = timestamp ?? Stopwatch.GetTimestamp;
    }
    // Called only by the serialized supervisor. The query never enters its
    // owner's stop lock, and no cancellation pretends to establish query absence.
    internal bool Start()
    {
        if (_pending != null)
        {
            return false;
        }
        long started = _timestamp();
        Volatile.Write(ref _lastStarted, started);
        Volatile.Write(ref _lastFinished, 0);
        _pending = Task.Run(() =>
        {
            T value;
            try
            {
                value = _observe();
            }
            finally
            {
                Volatile.Write(ref _lastFinished, _timestamp());
            }
            long finished = LastFinished;
            if (finished < started)
            {
                throw new IOException("Capacity observation clock moved backwards.");
            }
            return new Completed(value, started, finished);
        });
        return true;
    }
    internal bool Running => Volatile.Read(ref _pending) is { IsCompleted: false };
    internal bool WaitForClosure(int milliseconds)
    {
        if (milliseconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds));
        }
        if (_pending == null)
        {
            return true;
        }
        try
        {
            return _pending.Wait(milliseconds);
        }
        catch (AggregateException)
        {
            return true;
        } // TryComplete observes the original error.
    }
    internal bool TryComplete(out Completed completed)
    {
        completed = null;
        if (_pending == null || !_pending.IsCompleted)
        {
            return false;
        }
        var finished = _pending;
        _pending = null;
        completed = finished.GetAwaiter().GetResult();
        return true;
    }
}
