#nullable enable
using System.Diagnostics;

namespace F10Recorder;

// The observer can block in a file scan, manifest read or fixture command.
// Never depend on its next poll to stop a live producer.
internal sealed class FunctionalWatchdog : IDisposable
{
    internal const int HeartbeatSeconds = 3;
    internal const int ShutdownSeconds = 5;

    static readonly Lazy<Native.ProcessJob> s_lifetime = new(() =>
    {
        var job = new Native.ProcessJob();
        try
        {
            using var self = Process.GetCurrentProcess();
            job.Add(self);
            return job;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    });

    internal static FunctionalWatchdog Start(TimeSpan limit, Stopwatch clock)
    {
        // Join before launching anything. Even children not yet assigned to
        // their own jobs inherit this one. Windows closes it at process exit.
        _ = s_lifetime.Value;
        return new(limit, () => clock.Elapsed, () =>
        {
            using var self = Process.GetCurrentProcess();
            self.Kill();
        });
    }

    readonly object _gate = new();
    readonly ManualResetEventSlim _finished = new();
    readonly Task _watch;
    readonly Func<TimeSpan> _elapsed;
    readonly Action _terminate;
    readonly TimeSpan _limit;
    readonly TimeSpan _shutdown;
    TimeSpan _observation;
    TimeSpan _heartbeat;
    Action? _stop;
    bool _expired;
    bool _exclusive;

    internal FunctionalWatchdog(TimeSpan limit, Func<TimeSpan> elapsed, Action terminate, TimeSpan? shutdown = null)
    {
        _limit = _observation = limit;
        _shutdown = shutdown ?? TimeSpan.FromSeconds(ShutdownSeconds);
        _elapsed = elapsed;
        _terminate = terminate;
        _watch = Task.Factory.StartNew(Watch, CancellationToken.None, TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    bool Expired(TimeSpan now) =>
        _expired || now >= _limit || now >= _observation || (_stop != null && now >= _heartbeat);

    void Watch()
    {
        while (true)
        {
            _finished.Wait(50);
            Action? stop;
            lock (_gate)
            {
                if (_finished.IsSet && !_exclusive)
                {
                    return;
                }
                if (!_finished.IsSet && !Expired(_elapsed()))
                {
                    continue;
                }
                _expired = true;
                stop = _stop;
            }
            // StopCapture itself can block. Bound both shutdown and controller cleanup.
            var grace = Stopwatch.StartNew();
            try
            {
                if (stop != null && !Task.Run(stop).Wait(_shutdown))
                {
                    _terminate();
                    return;
                }
            }
            catch (AggregateException error)
            {
                if (_exclusive)
                {
                    _terminate();
                }
                else
                {
                    AwaitCleanup();
                }
                throw new IOException("Functional emergency shutdown failed.", error);
            }
            AwaitCleanup();
            return;

            void AwaitCleanup()
            {
                var remaining = _shutdown - grace.Elapsed;
                if (!_finished.IsSet && (remaining <= TimeSpan.Zero || !_finished.Wait(remaining)))
                {
                    _terminate();
                }
            }
        }
    }

    // A write must not refresh the independent observer's heartbeat.
    internal bool IsSupervising(Action stop)
    {
        lock (_gate)
        {
            return !_watch.IsCompleted && !_finished.IsSet && _stop == stop && !Expired(_elapsed());
        }
    }

    internal void Poll()
    {
        lock (_gate)
        {
            var now = _elapsed();
            if (Expired(now))
            {
                _expired = true;
                throw new IOException("Functional controller, observation or capture heartbeat expired.");
            }
            _heartbeat = now + TimeSpan.FromSeconds(HeartbeatSeconds);
        }
    }

    internal void Arm(Action? stop, bool exclusive = false)
    {
        lock (_gate)
        {
            if (_finished.IsSet || _exclusive || (exclusive && _stop != null))
            {
                throw new IOException("Supervisor unavailable or already assigned.");
            }
            Poll();
            _exclusive = exclusive;
            _stop = stop;
        }
    }

    internal void Until(Func<bool> done, double seconds, string reason, Action guard, Action? request = null)
    {
        lock (_gate)
        {
            _observation = _elapsed() + TimeSpan.FromSeconds(seconds);
        }
        try
        {
            request?.Invoke();
            while (true)
            {
                guard();
                bool observed = done();
                Poll();
                if (observed)
                {
                    return;
                }
                Thread.Sleep(20);
            }
        }
        catch (IOException error) when (_expired)
        {
            throw new IOException(reason, error);
        }
        finally
        {
            lock (_gate)
            {
                _observation = _limit;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _finished.Set();
        }
        try
        {
            _watch.GetAwaiter().GetResult();
        }
        finally
        {
            _finished.Dispose();
        }
    }
}
