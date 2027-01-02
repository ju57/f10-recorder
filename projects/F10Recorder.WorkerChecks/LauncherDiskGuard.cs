namespace F10Recorder;

// Test-launcher policy. The product's storage admission is unchanged.
internal sealed class LauncherDiskGuard
{
    internal const string ScratchVariable = "F10_TEST_LAUNCHER_DISK_SCRATCH";
    internal const long ScratchHeadroom = 32L << 20;
    readonly object _gate = new();
    readonly string _output, _scratch;
    internal bool Tripped
    {
        get
        {
            lock (_gate)
                return _failure != null;
        }
    }
    internal string Failure
    {
        get
        {
            lock (_gate)
                return _failure;
        }
    }
    readonly long _floor, _scratchBudget, _outputShutdown;
    readonly Func<string, ReplayVolumeCapacity> _read;
    readonly TimeProvider _clock;
    readonly ReplayVolumeCapacity _outputIdentity, _scratchIdentity;
    readonly bool _sameVolume;
    long _lastScratchPoll, _lastPoll, _scratchBytes;
    string _failure;
    internal const int MaximumProbeMilliseconds = 500;
    Task<(ReplayVolumeCapacity Output, ReplayVolumeCapacity Scratch, long Bytes)> _pending;
    internal void JoinProbe(int milliseconds)
    {
        var task = Volatile.Read(ref _pending);
        if (task != null && !((IAsyncResult)task).AsyncWaitHandle.WaitOne(milliseconds))
        {
            throw new IOException("Launcher disk read still pending; retain the reservation.");
        }
    }

    internal string OutputVolume => _outputIdentity.Volume;
    internal string ScratchVolume => _scratchIdentity.Volume;

    internal LauncherDiskGuard(string output, string scratch, long floor, long scratchBudget,
        Func<string, ReplayVolumeCapacity> read, TimeProvider clock, long outputShutdown)
    {
        this._output = Path.GetFullPath(output);
        this._scratch = Path.GetFullPath(scratch);
        this._floor = floor;
        this._outputShutdown = outputShutdown;
        this._scratchBudget = scratchBudget;
        this._read = read ?? ReplayStorage.ObserveCapacity;
        this._clock = clock ?? TimeProvider.System;
        if (floor <= 0 || outputShutdown <= 0 || scratchBudget <= ScratchHeadroom ||
            Contains(this._output, this._scratch) || Contains(this._scratch, this._output))
        {
            throw new IOException("An independent, bounded task scratch directory is required.");
        }
        _outputIdentity = Read(this._output);
        _scratchIdentity = Read(this._scratch);
        _sameVolume = StringComparer.OrdinalIgnoreCase.Equals(_outputIdentity.Volume, _scratchIdentity.Volume);
    }

    static bool Contains(string root, string path) =>
        string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(path),
            StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    ReplayVolumeCapacity Read(string path)
    {
        var existing = new DirectoryInfo(path);
        while (!existing.Exists && existing.Parent != null)
        {
            existing = existing.Parent;
        }
        for (var directory = existing; directory != null; directory = directory.Parent)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"Linked launcher storage is unsupported: {directory.FullName}");
            }
        }
        return _read(existing.FullName);
    }

    static void CheckIdentity(ReplayVolumeCapacity expected, ReplayVolumeCapacity current)
    {
        if (string.IsNullOrWhiteSpace(current.Volume) || !StringComparer.OrdinalIgnoreCase.Equals(expected.Volume, current.Volume) ||
            expected.AllocationUnit != current.AllocationUnit || current.AvailableBytes < 0 ||
            current.AllocationUnit <= 0)
        {
            throw new IOException($"Launcher volume changed or could not be measured: expected {expected.Volume}, measured {current.Volume}.");
        }
    }

    internal sealed class LimitException(string message) : IOException(message);

    static IOException Limit(string phase, string role, string volume, string metric, long measured, long threshold) =>
        new LimitException($"Disk protection ({phase}, {role}, {volume}): {metric} measured {measured} bytes; threshold {threshold} bytes.");

    internal static void RequireCapacity(string phase, string role, ReplayVolumeCapacity capacity, long minimum)
    {
        if (capacity.AvailableBytes < minimum)
        {
            throw Limit(phase, role, capacity.Volume, "free space below minimum", capacity.AvailableBytes, minimum);
        }
    }

    internal static void RequireBudget(string phase, string role, string volume, long used, long limit)
    {
        if (used >= limit)
        {
            throw Limit(phase, role, volume, "occupied bytes at or above stop limit", used, limit);
        }
    }

    internal void Admit(long outputCommitment) => Check("before trial", outputCommitment, admission: true);
    internal void FinalCheck() => Check("after shutdown", _outputShutdown, admission: false, final: true);

    internal void PollIfDue(string phase)
    {
        lock (_gate)
        {
            long now = _clock.GetTimestamp();
            if (_failure == null && _clock.GetElapsedTime(_lastPoll, now) < TimeSpan.FromMilliseconds(500))
            {
                return;
            }
            Check(phase, _outputShutdown, admission: false);
            _lastPoll = now;
        }
    }

    internal void ObserveOutput(Action observe)
    {
        lock (_gate)
        {
            if (_failure != null)
            {
                throw new IOException("Disk protection is latched; further work blocked. " + _failure);
            }
            try { observe(); }
            catch (Exception error) { _failure = error.Message; throw; }
        }
    }

    void Check(string phase, long outputCommitment, bool admission, bool final = false)
    {
        lock (_gate)
        {
            if (_failure != null)
            {
                throw new IOException("Disk protection is latched; further work blocked. " + _failure);
            }
            try
            {
                bool measure = admission || final || _clock.GetElapsedTime(_lastScratchPoll, _clock.GetTimestamp()) >= TimeSpan.FromSeconds(1);
                // Only one read is admitted. On timeout it remains owned and cannot be replaced.
                _pending = Task.Run(() =>
                {
                    var primaryVolume = Read(_output);
                    var scratchVolume = Read(_scratch);
                    return (primaryVolume, scratchVolume, measure ? MeasureScratch(scratchVolume.AllocationUnit, admission) : -1L);
                });
                (ReplayVolumeCapacity outputNow, ReplayVolumeCapacity scratchNow, long bytes) observed;
                try
                {
                    observed = _pending.WaitAsync(TimeSpan.FromMilliseconds(MaximumProbeMilliseconds)).GetAwaiter().GetResult();
                }
                catch (TimeoutException e) { throw new IOException("Launcher disk read exceeded 500 ms; stop and retain pending ownership.", e); }
                _pending = null;
                var (outputNow, scratchNow, bytes) = observed;
                CheckIdentity(_outputIdentity, outputNow);
                CheckIdentity(_scratchIdentity, scratchNow);
                long scratchCommitment = admission ? _scratchBudget : ScratchHeadroom;
                var primary = _sameVolume && scratchNow.AvailableBytes < outputNow.AvailableBytes ? scratchNow : outputNow;
                RequireCapacity(phase, _sameVolume ? "output and scratch" : "output", primary,
                    checked(_floor + outputCommitment + (_sameVolume ? scratchCommitment : 0)));
                if (!_sameVolume)
                {
                    RequireCapacity(phase, "scratch", scratchNow, checked(_floor + scratchCommitment));
                }
                long now = _clock.GetTimestamp();
                if (measure)
                {
                    _scratchBytes = bytes;
                    _lastScratchPoll = now;
                }
                RequireBudget(phase, "scratch", scratchNow.Volume, _scratchBytes, _scratchBudget - ScratchHeadroom);
            }
            catch (Exception error)
            {
                _failure = error.Message;
                throw;
            }
        }
    }

    long MeasureScratch(long unit, bool admission)
    {
        if (admission && !Path.Exists(_scratch))
        {
            return 0;
        }
        int entries = 0;
        long bytes = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(_scratch));
        while (pending.TryPop(out var folder))
        {
            foreach (var item in folder.EnumerateFileSystemInfos())
            {
                if (++entries > 128 || (item.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException($"Scratch inventory exceeded 128 entries or encountered a link on {_scratchIdentity.Volume}: {item.FullName}");
                }
                if (item is DirectoryInfo subdirectory)
                {
                    pending.Push(subdirectory);
                }
                else
                {
                    bytes = checked(bytes + (((FileInfo)item).Length + unit - 1) / unit * unit);
                }
            }
        }
        return bytes;
    }

}
