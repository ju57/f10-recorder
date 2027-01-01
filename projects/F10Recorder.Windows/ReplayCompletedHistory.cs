using System.Diagnostics;

namespace F10Recorder;

internal sealed record ReplayHistoryStatus(int Entries, int Pending, bool Parsing, long OwnedBytes,
    long MetadataBytes, long PreparedSources, long PreparedReadBytes, long PreparedAllocatedBytes,
    double PreparationMilliseconds, long BorrowedSources, long PreparationFailures);

// One capture session. Disk payloads remain in their original completed files;
// history refs and request refs share immutable native owners, never file data.
internal sealed class ReplayCompletedHistory : IDisposable
{
    const int MaximumEntries = 2048, MaximumPending = 2;
    const long MaximumMetadata = 64L * 1024 * 1024, MaximumPreparedInput = 8L * 1024 * 1024;
    sealed class Entry(Segment segment, ReplayGuardDirectory.FileTicket ticket, ReplayFileExtent extent)
    {
        internal readonly Segment Segment = segment;
        internal readonly ReplayGuardDirectory.FileTicket Ticket = ticket;
        internal readonly ReplayFileExtent Extent = extent;
        internal ReplayTransportIndex Index;
        internal long Allowance;
        internal int References = 1; // rolling history (or the active builder)
    }
    readonly object _gate = new();
    readonly ReplaySessionInfo _info;
    readonly ReplayGuardDirectory _directory;
    readonly long _maximumBytes;
    readonly int _maximumEntries;
    readonly long _maximumMetadata;
    internal Action<CancellationToken> BeforeParseForChecks;
    readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<Segment> _queue = new();
    readonly HashSet<string> _scheduled = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationTokenSource _cancellation = new();
    readonly Task _worker;
    string _oldest = "";
    string _preparingPath;
    Entry _active;
    int _liveEntries;
    long _bytes, _metadata, _prepared, _readBytes, _allocated, _borrowed, _preparationFailures;
    double _milliseconds;
    bool _closing, _directoryClosed;
    static readonly List<ReplayCompletedHistory> s_retained = [];

    internal ReplayCompletedHistory(ReplaySessionInfo info, int maximumEntries = MaximumEntries,
        long maximumMetadata = MaximumMetadata)
    {
        if (maximumEntries is < 1 or > MaximumEntries || maximumMetadata is < 0 or > MaximumMetadata)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));
        }
        this._maximumEntries = maximumEntries;
        this._maximumMetadata = maximumMetadata;
        this._info = info;
        _maximumBytes = checked((long)((info.ReplaySeconds + 30) * info.NominalBitsPerSecond / 8d * 1.5));
        var capacity = ReplayStorage.ObserveCapacity(info.Directory);
        _directory = new(info.Directory, Native.DirectoryIdentity(info.Directory), capacity.Volume);
        _worker = Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    internal ReplayHistoryStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new(_liveEntries, _queue.Count, _active != null, _bytes, _metadata, _prepared, _readBytes, _allocated,
                    _milliseconds, _borrowed, _preparationFailures);
            }
        }
    }

    internal void Offer(IEnumerable<Segment> completed)
    {
        lock (_gate)
        {
            if (_closing)
            {
                return;
            }
            foreach (var segment in completed)
            {
                if (_queue.Count == MaximumPending)
                {
                    break;
                }
                if (StringComparer.OrdinalIgnoreCase.Compare(segment.Path, _oldest) < 0 ||
                    _scheduled.Contains(segment.Path))
                {
                    continue;
                }
                if (_scheduled.Count >= _maximumEntries + MaximumPending)
                {
                    break;
                }
                _scheduled.Add(segment.Path);
                _queue.Enqueue(new()
                {
                    Path = segment.Path,
                    Start = segment.Start,
                    End = segment.End
                });
            }
            Monitor.PulseAll(_gate);
        }
    }

    // Called by the source supervisor after producer closure, outside the
    // replay admission lock. A final manifest row can cover more video than
    // AAC when acquisition stops. Each inspection leases one immutable input.
    internal double RetainedEnd(Segment tail)
    {
        var extent = ReplayStorage.Observe(tail.Path);
        if (extent.Length > MaximumPreparedInput)
        {
            throw new IOException("Replay tail exceeds the inspection limit.");
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var ticket = _directory.OpenAsyncRead(Path.GetFileName(tail.Path), extent);
        using var source = ticket.OpenHistoryRead(timeout.Token);
        // Use the session layout. The separate-track reader also requires
        // identical AAC sample coverage before either track can bound a save.
        var index = ReplayTransportReader.ReadForExport(source, extent.Length, _info.FramesPerSecond,
            _info.RecordAudio, _info.TrackLayout, timeout.Token.ThrowIfCancellationRequested);
        return ReplayHybridPlan.RetainedEnd(new(tail.Start, tail.End, index), _info.FramesPerSecond, _info.RecordAudio);
    }

    void Work()
    {
        while (true)
        {
            Segment segment;
            lock (_gate)
            {
                while (!_closing && _queue.Count == 0)
                {
                    Monitor.Wait(_gate);
                }
                if (_closing)
                {
                    return;
                }
                segment = _queue.Dequeue();
                _preparingPath = segment.Path;
            }
            Entry entry = null;
            long started = Stopwatch.GetTimestamp(), before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                _cancellation.Token.ThrowIfCancellationRequested();
                var extent = ReplayStorage.Observe(segment.Path);
                if (extent.Length <= 0 || extent.Length > MaximumPreparedInput)
                {
                    continue;
                }
                lock (_gate)
                {
                    if (_closing || _liveEntries >= _maximumEntries || extent.Length > _maximumBytes - _bytes
                        || StringComparer.OrdinalIgnoreCase.Compare(segment.Path, _oldest) < 0)
                    {
                        continue;
                    }
                }
                var ticket = _directory.OpenAsyncRead(Path.GetFileName(segment.Path), extent);
                entry = new(segment, ticket, extent);
                lock (_gate)
                {
                    _active = entry;
                    _liveEntries++;
                    _bytes = checked(_bytes + extent.Length);
                }
                BeforeParseForChecks?.Invoke(_cancellation.Token);
                using (var source = ticket.OpenHistoryRead(_cancellation.Token))
                {
                    void Check()
                    {
                        _cancellation.Token.ThrowIfCancellationRequested();
                        if (Stopwatch.GetElapsedTime(started).TotalSeconds > 30)
                        {
                            throw new TimeoutException("Completed replay preparation deadline exceeded.");
                        }
                    }
                    var index = ReplayTransportReader.ReadForExport(source, extent.Length, _info.FramesPerSecond,
                        _info.RecordAudio, _info.TrackLayout, Check);
                    long allowance = ReplayPreparedIndexAcquisition.Allowance(index);
                    lock (_gate)
                    {
                        _readBytes = checked(_readBytes + extent.Length);
                        _prepared++;
                        if (allowance <= _maximumMetadata - _metadata)
                        {
                            entry.Index = index;
                            entry.Allowance = allowance;
                            _metadata += allowance;
                        }
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.ComponentModel.Win32Exception
                or NotSupportedException or OperationCanceledException or TimeoutException or OverflowException)
            {
                // No failed parse is a healthy metadata hit. A request performs
                // its ordinary fresh parse; source corruption is not certified
                // or replaced by an unsupported result from this background job.
                lock (_gate)
                {
                    if (error is not OperationCanceledException || !_cancellation.IsCancellationRequested)
                    {
                        _preparationFailures++;
                    }
                    if (entry?.Index != null)
                    {
                        _metadata -= entry.Allowance;
                        entry.Allowance = 0;
                        entry.Index = null;
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    _allocated = checked(_allocated + GC.GetAllocatedBytesForCurrentThread() - before);
                    _milliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    _active = null;
                    _preparingPath = null;
                    if (entry != null)
                    {
                        if (!_closing && StringComparer.OrdinalIgnoreCase.Compare(segment.Path, _oldest) >= 0)
                        {
                            _entries.Add(segment.Path, entry);
                        }
                        else
                        {
                            Release(entry);
                        }
                    }
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }

    // Caller already pinned selection against pruning under ReplayCache.gate.
    // Take refs before doing native observations/copies outside that cache gate.
    internal Snapshot Acquire(IReadOnlyList<Segment> selection, Action check = null)
        => Snapshot.Acquire(this, selection, check);

    internal void Trim(string keepFrom)
    {
        lock (_gate)
        {
            _oldest = keepFrom;
            foreach (string path in _entries.Keys.Where(p => StringComparer.OrdinalIgnoreCase.Compare(p,
                _oldest) < 0).ToArray())
            {
                var entry = _entries[path];
                _entries.Remove(path);
                Release(entry);
            }
            _scheduled.RemoveWhere(p => StringComparer.OrdinalIgnoreCase.Compare(p, _oldest) < 0 && p != _preparingPath);
        }
    }
    internal string[] ActivePaths
    {
        get
        {
            lock (_gate)
            {
                return _preparingPath == null ? [] : [_preparingPath];
            }
        }
    }

    void Release(Entry entry)
    {
        if (entry.References > 1)
        {
            entry.References--;
            return;
        }
        if (entry.References != 1)
        {
            throw new IOException("Completed replay reference was already released.");
        }
        try
        {
            entry.Ticket.Dispose();
        }
        catch
        {
            lock (s_retained)
            {
                if (!s_retained.Contains(this))
                {
                    s_retained.Add(this);
                }
            }
            throw;
        }
        entry.References = 0;
        _liveEntries--;
        _bytes -= entry.Extent.Length;
        _metadata -= entry.Allowance;
        if (_closing && _liveEntries == 0 && !_directoryClosed)
        {
            _directory.Dispose();
            _directoryClosed = true;
        }
    }

    internal sealed class Snapshot : IDisposable
    {
        readonly ReplayCompletedHistory _owner;
        readonly Dictionary<string, Entry> _owned;
        readonly Dictionary<string, ReplayTransportIndex> _indices = new(StringComparer.OrdinalIgnoreCase);
        bool _disposed;
        Snapshot(ReplayCompletedHistory owner, Dictionary<string, Entry> owned)
        {
            this._owner = owner;
            this._owned = owned;
        }
        internal static Snapshot Acquire(ReplayCompletedHistory owner, IReadOnlyList<Segment> selection, Action check)
        {
            var owned = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            lock (owner._gate)
            {
                if (owner._closing)
                {
                    return null;
                }
                foreach (var segment in selection)
                {
                    if (owner._entries.TryGetValue(segment.Path, out var entry) &&
                        entry.Segment.Start == segment.Start && entry.Segment.End == segment.End)
                    {
                        entry.References++;
                        owned.Add(segment.Path, entry);
                        owner._borrowed++;
                    }
                }
            }
            if (owned.Count == 0)
            {
                return null;
            }
            var snapshot = new Snapshot(owner, owned);
            try
            {
                snapshot.Prepare(check);
                return snapshot;
            }
            catch
            {
                snapshot.Dispose();
                throw;
            }
        }
        internal int Count => _owned.Count;
        void Prepare(Action check)
        {
            var guard = new ReplayPlanningGuard(check);
            guard.CheckNow();
            foreach (var pair in _owned)
            {
                guard.Check();
                _ = Extent(pair.Key);
                if (pair.Value.Index != null)
                {
                    _indices.Add(pair.Key, ReplayPreparedIndexAcquisition.Copy(pair.Value.Index));
                }
            }
            guard.CheckNow();
        }
        internal ReplayTransportIndex Index(string path)
        {
            Require();
            return _indices.GetValueOrDefault(path);
        }
        internal bool Contains(string path)
        {
            Require();
            return _owned.ContainsKey(path);
        }
        void Require()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(Snapshot));
            }
        }
        internal ReplayFileExtent Extent(string path)
        {
            Require();
            var entry = _owned[path];
            var actual = entry.Ticket.Observe().Extent;
            if (actual.Volume != entry.Extent.Volume || actual.Identity != entry.Extent.Identity ||
                actual.Length != entry.Extent.Length
                || actual.AllocationUnit != entry.Extent.AllocationUnit)
            {
                throw new IOException("Completed replay owner changed.");
            }
            return actual;
        }
        internal ReplayFileExtent Admit(string path, ReplayGuardDirectory target)
        {
            Require();
            if (target.OriginalPath != _owner._directory.OriginalPath || target.Identity != _owner._directory.Identity)
            {
                throw new IOException("Prepared replay input is outside its owned session directory.");
            }
            return Extent(path);
        }
        public void Dispose()
        {
            lock (_owner._gate)
            {
                if (_disposed)
                {
                    return;
                }
                List<Exception> errors = [];
                foreach (var pair in _owned.ToArray())
                {
                    try
                    {
                        _owner.Release(pair.Value);
                        _owned.Remove(pair.Key);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
                if (errors.Count != 0)
                {
                    throw new AggregateException("Completed replay snapshot closure is uncertain.", errors);
                }
                _disposed = true;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_closing)
            {
                _closing = true;
                _queue.Clear();
                _cancellation.Cancel();
                Monitor.PulseAll(_gate);
            }
        }
        // A timeout retains the task/tickets and directory; it never certifies
        // closure or allows the caller to delete their source namespace.
        if (!_worker.Wait(2000))
        {
            lock (s_retained)
            {
                if (!s_retained.Contains(this))
                {
                    s_retained.Add(this);
                }
            }
            throw new IOException("Completed replay history reader closure is uncertain.");
        }
        _worker.GetAwaiter().GetResult();
        lock (_gate)
        {
            foreach (var pair in _entries.ToArray())
            {
                Release(pair.Value);
                _entries.Remove(pair.Key);
            }
            _scheduled.Clear();
            if (_liveEntries == 0 && !_directoryClosed)
            {
                _directory.Dispose();
                _directoryClosed = true;
            }
        }
    }
}
