using System.Diagnostics;

namespace F10Recorder;

// Admission-only diagnostics. The native sticky history guard remains the
// authority; these observers are disposed before any fixture or media starts.
internal sealed class FrozenHistoryAdmissionEvents : IDisposable
{
    readonly object _gate = new();
    readonly List<FileSystemWatcher> _watchers = new();
    readonly List<object> _events = new();
    readonly DateTime _startedUtc = DateTime.UtcNow;
    readonly long _startedQpc = Stopwatch.GetTimestamp();
    int _count;
    bool _completed;
    bool _accepting = true;
    internal FrozenHistoryAdmissionEvents(string[] roots)
    {
        try
        {
            if (roots.Length is < 1 or > 37)
            {
                throw new IOException("History diagnostic root count bound.");
            }
            foreach (string root in roots)
            {
                var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true,
                    NotifyFilter = (NotifyFilters)0x11f, InternalBufferSize = 16384 };
                _watchers.Add(watcher);
                void Record(string action, string path, string old = null)
                {
                    lock (_gate)
                    {
                        if (!_accepting)
                        {
                            return;
                        }
                        _count++;
                        if (_events.Count < 32)
                        {
                            _events.Add(new { utc = DateTime.UtcNow, qpc = Stopwatch.GetTimestamp(),
                            root = ReplayOutputDemand.Bounded(root, 512), action = ReplayOutputDemand.Bounded(action, 256),
                            path = ReplayOutputDemand.Bounded(path, 512), old = ReplayOutputDemand.Bounded(old, 512) });
                        }
                    }
                }
                watcher.Changed += (_, e) => Record("changed", e.FullPath);
                watcher.Created += (_, e) => Record("created", e.FullPath);
                watcher.Deleted += (_, e) => Record("deleted", e.FullPath);
                watcher.Renamed += (_, e) => Record("renamed", e.FullPath, e.OldFullPath);
                watcher.Error += (_, e) => Record("watch-error:" + e.GetException().Message, root);
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception error)
        {
            Dispose();
            throw new IOException("Cannot arm bounded historical admission diagnostics.", error);
        }
    }
    internal void Complete(Action<object> report, string nativeFailure)
    {
        if (_completed)
        {
            return;
        }
        _completed = true;
        Dispose();
        lock (_gate)
        {
            report(new { startedUtc = _startedUtc, startedQpc = _startedQpc, completedUtc = DateTime.UtcNow, completedQpc = Stopwatch.GetTimestamp(),
                frequency = Stopwatch.Frequency, nativeFailure, eventCount = _count, omitted = Math.Max(0, _count - _events.Count), events = _events,
                scope = "Admission-only supplemental subtree0x11f notifications. Native leases/sticky guard unchanged. No observer survives into capture; an empty log cannot explain an earlier failed run." });
            if (nativeFailure == null && _count != 0)
            {
                throw new IOException("Detailed historical change notification during admission; preserve history-admission-events.json.");
            }
        }
    }
    public void Dispose()
    {
        lock (_gate) _accepting = false;
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }
        _watchers.Clear();
    }
}
