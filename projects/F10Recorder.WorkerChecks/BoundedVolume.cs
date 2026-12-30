#nullable enable
namespace F10Recorder;

// One fresh tree on one volume, including profile and scratch. Charge every copy independently.
// These are ceilings for the whole run, never predictions from the requested encoder bitrate.
internal sealed class BoundedVolume
{
    // The scenario permits one writer group per volume. Serialize independent local plans too.
    // Live callers still need the cross-worktree ledger before entering this process.
    static readonly HashSet<string> s_reserved = new(StringComparer.OrdinalIgnoreCase);
    int _claimed;

    BoundedVolume(ReplayVolumeCapacity capacity, Allocation[] allocations)
    {
        Capacity = capacity;
        Allocations = Array.AsReadOnly(allocations);
    }

    internal bool Interruption
    {
        get; private init;
    }

    public ReplayVolumeCapacity Capacity
    {
        get;
    }
    public IReadOnlyList<Allocation> Allocations
    {
        get;
    }

    internal void Claim()
    {
        if (Interlocked.Exchange(ref _claimed, 1) != 0)
        {
            throw new IOException("Private commitment already used. Obtain a fresh reservation.");
        }
        lock (s_reserved)
        {
            if (!s_reserved.Add(Capacity.Volume))
            {
                throw new IOException("Another private trial already holds this volume.");
            }
        }
    }

    internal void Release()
    {
        lock (s_reserved)
        {
            s_reserved.Remove(Capacity.Volume);
        }
    }

    internal sealed record Allocation(string Role, long PayloadBytes, int Entries, long ReservedBytes);

    public long MinimumFreeBytes => 100L << 30;
    public long CommitmentBytes => Allocations.Sum(row => row.ReservedBytes);
    internal IEnumerable<Allocation> Spendable => Allocations.Where(row => row.Role is not ("observation" or "shutdown"));
    public long StopBytes => Spendable.Sum(row => row.ReservedBytes);

    internal string[] Refusals(long? competingBytes, BoundedWriter? writer)
    {
        List<string> reasons = [];
        if (competingBytes is null or < 0)
        {
            reasons.Add("Obtain a fresh shared reservation covering this volume and all competing commitments.");
        }
        long remaining = Capacity.AvailableBytes - MinimumFreeBytes - CommitmentBytes;
        if (remaining < competingBytes.GetValueOrDefault() || remaining < 0)
        {
            reasons.Add($"Insufficient space on {Capacity.Volume}. Preserve the free-space floor after all commitments.");
        }
        if (writer?.Volume != this)
        {
            reasons.Add("Bind every producer to this write ceiling or require independently verified capacity isolation.");
        }
        return reasons.ToArray();
    }

    internal static BoundedVolume Plan(ReplayVolumeCapacity capacity, bool interruption = false)
    {
        long unit = capacity.AllocationUnit;
        if (string.IsNullOrWhiteSpace(capacity.Volume) || capacity.AvailableBytes < 0
            || unit <= 0 || unit > 1 << 20 || (unit & (unit - 1)) != 0)
        {
            throw new IOException("Missing volume identity, allocation unit or caller-visible free space.");
        }
        // Allow a full additional allocation unit per entry. No credit for links, rotation or retirement.
        Allocation Reserve(string role, int mib, int entries)
        {
            int copies = interruption ? 2 : 1;
            return new(role, (long)mib * copies << 20, entries * copies,
                checked(((long)mib << 20) + unit * entries) * copies);
        }

        return new(capacity, [
            Reserve("capture", 128, 128),
            Reserve("rolling cache", 128, 128),
            Reserve("protected inputs", 128, 128),
            Reserve("snapshots", 128, 128),
            Reserve("export", 128, 16),
            Reserve("scratch", 64, 128),
            Reserve("retention", 32, 128),
            Reserve("observation", 32 * FunctionalWatchdog.HeartbeatSeconds, 128),
            Reserve("shutdown", 32 * FunctionalWatchdog.ShutdownSeconds, 128)
        ])
        {
            Interruption = interruption
        };
    }
}

internal sealed class BoundedWriter(BoundedVolume volume)
{
    // Only producers that debit their maximum allocation BEFORE each write can use this path.
    // External encoders with independent file handles need separate hard isolation.
    readonly object _gate = new();
    FunctionalWatchdog? _watch;
    long _requiredFree;
    Lazy<Task>? _stop;
    long _remaining;
    bool _closed;
    internal bool SafetyStopped
    {
        get; private set;
    }

    internal void Start(long? competingBytes, FunctionalWatchdog watch, Action stopAndVerifyRelease)
    {
        ArgumentNullException.ThrowIfNull(stopAndVerifyRelease);
        lock (_gate)
        {
            string[] reasons = Volume.Refusals(competingBytes, this);
            if (reasons.Length > 0 || _stop != null || _closed)
            {
                throw new IOException("Private writer admission refused. " + string.Join(" ", reasons));
            }
            Volume.Claim();
            try
            {
                watch.Arm(Stop, exclusive: true);
                if (!watch.IsSupervising(Stop))
                {
                    throw new IOException("Independent supervision is unavailable.");
                }
            }
            catch
            {
                // No writer was admitted.
                Volume.Release();
                throw;
            }
            _remaining = Volume.StopBytes;
            _requiredFree = checked(Volume.MinimumFreeBytes + Volume.CommitmentBytes + competingBytes.GetValueOrDefault());
            _watch = watch;
            _stop = new(() => Task.Run(() =>
            {
                stopAndVerifyRelease();
                Volume.Release();
            }));
        }
    }

    internal void Observe(ReplayVolumeCapacity? sample)
    {
        lock (_gate)
        {
            // Keep the entire commitment until release. A debit may still be in flight.
            if (!_closed && _watch?.IsSupervising(Stop) == true && sample != null
                && sample.Volume == Volume.Capacity.Volume
                && sample.AllocationUnit == Volume.Capacity.AllocationUnit && sample.AvailableBytes >= _requiredFree)
            {
                _watch.Poll();
                return;
            }
            SafetyStopped = true;
        }
        Stop();
        throw new IOException("Missing or changed private volume observation or insufficient reserved space.");
    }

    internal void RequireOpen()
    {
        lock (_gate)
        {
            if (_closed || _stop == null || _watch?.IsSupervising(Stop) != true)
            {
                throw new IOException("Private supervision unavailable.");
            }
        }
    }

    internal void BeforeWrite(long maximumAllocatedBytes)
    {
        lock (_gate)
        {
            if (_stop == null || _closed)
            {
                throw new IOException("No open private writer.");
            }
            if (_watch?.IsSupervising(Stop) == true
                && maximumAllocatedBytes > 0 && maximumAllocatedBytes <= _remaining)
            {
                _remaining -= maximumAllocatedBytes;
                return;
            }
        }
        Stop();
        throw new IOException("Private supervision ended or the write exceeds the storage limit.");
    }

    internal void Stop()
    {
        Lazy<Task>? stop;
        lock (_gate)
        {
            if (!_closed && _watch != null && !_watch.IsSupervising(Stop))
            {
                SafetyStopped = true;
            }
            _closed = true;
            stop = _stop;
        }
        // All stop paths join the same shutdown, including a stalled controller.
        stop?.Value.GetAwaiter().GetResult();
    }

    internal BoundedVolume Volume { get; } = volume;
}
