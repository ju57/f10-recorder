using System.Diagnostics;

namespace F10Recorder;

// Only for serial CPU planning over immutable indexed evidence. I/O, producer
// transitions and publication keep their own immediate guards. This schedule
// never supplies capacity evidence; the callback owns the real freshness check.
internal sealed class ReplayPlanningGuard
{
    readonly Action _check;
    readonly Func<long> _timestamp;
    readonly long _frequency;
    long _lastRead, _started;
    bool _hasCheckedOnce, _hasFailed;

    internal ReplayPlanningGuard(Action check, Func<long> timestamp = null, long frequency = 0)
    {
        if (frequency < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frequency));
        }
        _check = check;
        _timestamp = timestamp ?? Stopwatch.GetTimestamp;
        _frequency = frequency == 0 ? Stopwatch.Frequency : frequency;
        _lastRead = _timestamp();
    }

    internal void Check() => Observe(false);
    internal void CheckNow() => Observe(true);
    void Observe(bool force)
    {
        if (_hasFailed)
        {
            throw new IOException("Replay planning cannot resume after a failed guard.");
        }
        try
        {
            long now = _timestamp();
            if (now < _lastRead)
            {
                throw new IOException("Replay planning clock moved backwards.");
            }
            _lastRead = now;
            if (!force && _hasCheckedOnce && (now - (double)_started) * 1000 / _frequency < 100)
            {
                return;
            }
            // Start cadence includes the callback's lock/filesystem work. A
            // skipped call does not renew either this clock or storage evidence.
            _started = now;
            _check?.Invoke();
            long completed = _timestamp();
            if (completed < _lastRead)
            {
                throw new IOException("Replay planning clock moved backwards during observation.");
            }
            _lastRead = completed;
            _hasCheckedOnce = true;
        }
        catch
        {
            _hasFailed = true;
            throw;
        }
    }
}
