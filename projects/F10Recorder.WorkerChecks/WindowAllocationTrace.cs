using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

// Diagnostic sampling only. The output guard and reservation ledger are separate.
// Track physical file identities so snapshot links and renames are counted once.
internal sealed class WindowAllocationTrace : IDisposable
{
    readonly string _root, _cache, _clips;
    readonly ReplayFiles _files = new();
    readonly ManualResetEventSlim _finish = new(false);
    readonly Task _sampler;
    readonly StreamWriter _log;
    readonly Dictionary<string, long> _previous = [];
    volatile string _phase = "prepare";
    int _misses;
    long _total;
    internal void Phase(string name) => _phase = name;
    internal void Check()
    {
        if (_sampler.IsCompleted)
        {
            _sampler.GetAwaiter().GetResult();
        }
    }

    internal WindowAllocationTrace(string root, string cache, string clips)
    {
        this._root = root; this._cache = cache; this._clips = clips;
        _log = new(Path.Combine(root, "allocation.jsonl")) { AutoFlush = true };
        try { Observe(); }
        catch { _log.Dispose(); _finish.Dispose(); throw; }
        _sampler = Task.Run(() =>
        {
            while (!_finish.Wait(75))
            {
                Observe();
            }
            Observe();
        });
    }

    void Observe()
    {
        long start = Stopwatch.GetTimestamp();
        string stage = _phase;
        var capacity = ReplayStorage.ObserveCapacity(_root);
        if (capacity.AvailableBytes < (100L << 30))
        {
            throw new IOException("Storage floor crossed.");
        }
        Dictionary<string, ReplayFileExtent> inventory;
        try
        {
            inventory = ReplayStorage.Inventory([_cache, _clips], _files, 1024, 128);
        }
        catch (Exception e) when (stage == "export" && e is FileNotFoundException or DirectoryNotFoundException
            or System.ComponentModel.Win32Exception { NativeErrorCode: 2 or 3 })
        {
            // A transient export namespace can disappear during a scan.
            // Report the miss, never substitute a zero sample.
            _log.WriteLine(JsonSerializer.Serialize(new { start, stage, missed = e.Message }));
            if (++_misses > 5)
            {
                throw;
            }
            return;
        }
        var unique = new Dictionary<string, long>();
        var originals = new HashSet<string>();
        long inputs = 0, outputs = 0, growth = 0;
        foreach (var (path, file) in inventory)
        {
            if (file.Volume != capacity.Volume)
            {
                throw new IOException("Unexpected storage volume.");
            }
            var key = file.Volume + file.Identity;
            if (Path.GetFileName(path).StartsWith("chunk-", StringComparison.Ordinal)
                && Path.GetDirectoryName(Path.GetDirectoryName(path)) == _cache && originals.Add(key))
            {
                inputs += file.AllocatedBytes;
                growth += Math.Max(0, file.AllocatedBytes - _previous.GetValueOrDefault(key));
                _previous[key] = file.AllocatedBytes;
            }
            if (path.StartsWith(_clips + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                outputs += file.AllocatedBytes;
            }
            unique[key] = Math.Max(unique.GetValueOrDefault(key), file.AllocatedBytes);
        }
        _total += growth;
        _log.WriteLine(JsonSerializer.Serialize(new { start, at = Stopwatch.GetTimestamp(), stage, capacity.Volume,
            free = capacity.AvailableBytes, unit = capacity.AllocationUnit, inputs, outputs, combined = unique.Values.Sum(), total = _total, growth }));
    }
    public void Dispose()
    {
        _finish.Set();
        if (Task.WaitAny([_sampler], TimeSpan.FromSeconds(5)) < 0)
        {
            throw new IOException("Storage sampler failed to close.");
        }
        try
        {
            _sampler.GetAwaiter().GetResult();
        }
        finally { _log.Dispose(); _finish.Dispose(); }
    }
}
