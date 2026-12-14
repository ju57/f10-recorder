namespace F10Recorder;

// Test-launcher policy. The product's storage admission is unchanged.
internal sealed class LauncherDiskGuard
{
    internal const string ScratchVariable = "F10_TEST_LAUNCHER_DISK_SCRATCH";
    internal const long ScratchHeadroom = 32L << 20;
    readonly object gate = new();
    readonly string output, scratch;
    internal bool Tripped { get { lock (gate) return failure != null; } }
    internal string Failure { get { lock (gate) return failure; } }
    readonly long floor, scratchBudget, outputShutdown;
    readonly Func<string, ReplayVolumeCapacity> read;
    readonly TimeProvider clock;
    readonly ReplayVolumeCapacity outputIdentity, scratchIdentity;
    readonly bool sameVolume;
    long lastScratchPoll, lastPoll, scratchBytes;
    string failure;
    internal const int MaximumProbeMilliseconds = 500;
    Task<(ReplayVolumeCapacity Output, ReplayVolumeCapacity Scratch, long Bytes)> pending;
    internal void JoinProbe(int milliseconds)
    {
        var task = Volatile.Read(ref pending);
        if (task != null && !((IAsyncResult)task).AsyncWaitHandle.WaitOne(milliseconds))
            throw new IOException("Launcher disk read still pending; retain the reservation.");
    }

    internal string OutputVolume => outputIdentity.Volume;
    internal string ScratchVolume => scratchIdentity.Volume;

    internal LauncherDiskGuard(string output, string scratch, long floor, long scratchBudget,
        Func<string, ReplayVolumeCapacity> read, TimeProvider clock, long outputShutdown)
    {
        this.output = Path.GetFullPath(output);
        this.scratch = Path.GetFullPath(scratch);
        this.floor = floor;
        this.outputShutdown = outputShutdown;
        this.scratchBudget = scratchBudget;
        this.read = read ?? ReplayStorage.ObserveCapacity;
        this.clock = clock ?? TimeProvider.System;
        if (floor <= 0 || outputShutdown <= 0 || scratchBudget <= ScratchHeadroom ||
            Contains(this.output, this.scratch) || Contains(this.scratch, this.output))
            throw new IOException("An independent, bounded task scratch directory is required.");
        outputIdentity = Read(this.output);
        scratchIdentity = Read(this.scratch);
        sameVolume = StringComparer.OrdinalIgnoreCase.Equals(outputIdentity.Volume, scratchIdentity.Volume);
    }

    static bool Contains(string root, string path) =>
        string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(path),
            StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    ReplayVolumeCapacity Read(string path)
    {
        var existing = new DirectoryInfo(path);
        while (!existing.Exists && existing.Parent != null) existing = existing.Parent;
        for (var directory = existing; directory != null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Linked launcher storage is unsupported: {directory.FullName}");
        return read(existing.FullName);
    }

    static void CheckIdentity(ReplayVolumeCapacity expected, ReplayVolumeCapacity current)
    {
        if (string.IsNullOrWhiteSpace(current.Volume) || !StringComparer.OrdinalIgnoreCase.Equals(expected.Volume, current.Volume) ||
            expected.AllocationUnit != current.AllocationUnit || current.AvailableBytes < 0 ||
            current.AllocationUnit <= 0)
            throw new IOException($"Launcher volume changed or could not be measured: expected {expected.Volume}, measured {current.Volume}.");
    }

    internal sealed class LimitException(string message) : IOException(message);

    static IOException Limit(string phase, string role, string volume, string metric, long measured, long threshold) =>
        new LimitException($"Disk protection ({phase}, {role}, {volume}): {metric} measured {measured} bytes; threshold {threshold} bytes.");

    internal static void RequireCapacity(string phase, string role, ReplayVolumeCapacity capacity, long minimum)
    {
        if (capacity.AvailableBytes < minimum)
            throw Limit(phase, role, capacity.Volume, "free space below minimum", capacity.AvailableBytes, minimum);
    }

    internal static void RequireBudget(string phase, string role, string volume, long used, long limit)
    {
        if (used >= limit) throw Limit(phase, role, volume, "occupied bytes at or above stop limit", used, limit);
    }

    internal void Admit(long outputCommitment) => Check("before trial", outputCommitment, admission: true);
    internal void FinalCheck() => Check("after shutdown", outputShutdown, admission: false, final: true);

    internal void PollIfDue(string phase)
    {
        lock (gate)
        {
            long now = clock.GetTimestamp();
            if (failure == null && clock.GetElapsedTime(lastPoll, now) < TimeSpan.FromMilliseconds(500)) return;
            Check(phase, outputShutdown, admission: false);
            lastPoll = now;
        }
    }

    internal void ObserveOutput(Action observe)
    {
        lock (gate)
        {
            if (failure != null) throw new IOException("Disk protection is latched; further work blocked. " + failure);
            try { observe(); }
            catch (Exception error) { failure = error.Message; throw; }
        }
    }

    void Check(string phase, long outputCommitment, bool admission, bool final = false)
    {
        lock (gate)
        {
            if (failure != null) throw new IOException("Disk protection is latched; further work blocked. " + failure);
            try
            {
                bool measure = admission || final || clock.GetElapsedTime(lastScratchPoll, clock.GetTimestamp()) >= TimeSpan.FromSeconds(1);
                // Only one read is admitted. On timeout it remains owned and cannot be replaced.
                pending = Task.Run(() =>
                {
                    var primaryVolume = Read(output);
                    var scratchVolume = Read(scratch);
                    return (primaryVolume, scratchVolume, measure ? MeasureScratch(scratchVolume.AllocationUnit, admission) : -1L);
                });
                (ReplayVolumeCapacity outputNow, ReplayVolumeCapacity scratchNow, long bytes) observed;
                try { observed = pending.WaitAsync(TimeSpan.FromMilliseconds(MaximumProbeMilliseconds)).GetAwaiter().GetResult(); }
                catch (TimeoutException e) { throw new IOException("Launcher disk read exceeded 500 ms; stop and retain pending ownership.", e); }
                pending = null;
                var (outputNow, scratchNow, bytes) = observed;
                CheckIdentity(outputIdentity, outputNow);
                CheckIdentity(scratchIdentity, scratchNow);
                long scratchCommitment = admission ? scratchBudget : ScratchHeadroom;
                var primary = sameVolume && scratchNow.AvailableBytes < outputNow.AvailableBytes ? scratchNow : outputNow;
                RequireCapacity(phase, sameVolume ? "output and scratch" : "output", primary,
                    checked(floor + outputCommitment + (sameVolume ? scratchCommitment : 0)));
                if (!sameVolume)
                    RequireCapacity(phase, "scratch", scratchNow, checked(floor + scratchCommitment));
                long now = clock.GetTimestamp();
                if (measure)
                {
                    scratchBytes = bytes;
                    lastScratchPoll = now;
                }
                RequireBudget(phase, "scratch", scratchNow.Volume, scratchBytes, scratchBudget - ScratchHeadroom);
            }
            catch (Exception error)
            {
                failure = error.Message;
                throw;
            }
        }
    }

    long MeasureScratch(long unit, bool admission)
    {
        if (admission && !Path.Exists(scratch)) return 0;
        int entries = 0;
        long bytes = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(scratch));
        while (pending.TryPop(out var folder))
            foreach (var item in folder.EnumerateFileSystemInfos())
            {
                if (++entries > 128 || (item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Scratch inventory exceeded 128 entries or encountered a link on {scratchIdentity.Volume}: {item.FullName}");
                if (item is DirectoryInfo subdirectory) pending.Push(subdirectory);
                else bytes = checked(bytes + (((FileInfo)item).Length + unit - 1) / unit * unit);
            }
        return bytes;
    }

}
