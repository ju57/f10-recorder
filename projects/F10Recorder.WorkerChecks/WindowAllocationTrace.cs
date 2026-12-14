using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

// Diagnostic sampling only. The output guard and reservation ledger are separate.
// Track physical file identities so snapshot links and renames are counted once.
internal sealed class WindowAllocationTrace : IDisposable
{
    readonly string root, cache, clips;
    readonly ReplayFiles files = new();
    readonly ManualResetEventSlim finish = new(false);
    readonly Task sampler;
    readonly StreamWriter log;
    readonly Dictionary<string, long> previous = [];
    volatile string phase = "prepare";
    int misses;
    long total;
    internal void Phase(string name) => phase = name;
    internal void Check()
    {
        if (sampler.IsCompleted) sampler.GetAwaiter().GetResult();
    }

    internal WindowAllocationTrace(string root, string cache, string clips)
    {
        this.root = root; this.cache = cache; this.clips = clips;
        log = new(Path.Combine(root, "allocation.jsonl")) { AutoFlush = true };
        try { Observe(); }
        catch { log.Dispose(); finish.Dispose(); throw; }
        sampler = Task.Run(() =>
        {
            while (!finish.Wait(75)) Observe();
            Observe();
        });
    }

    void Observe()
    {
        long start = Stopwatch.GetTimestamp();
        string stage = phase;
        var capacity = ReplayStorage.ObserveCapacity(root);
        if (capacity.AvailableBytes < (100L << 30)) throw new IOException("Storage floor crossed.");
        Dictionary<string, ReplayFileExtent> inventory;
        try { inventory = ReplayStorage.Inventory([cache, clips], files, 1024, 128); }
        catch (Exception e) when (stage == "export" && e is FileNotFoundException or DirectoryNotFoundException
            or System.ComponentModel.Win32Exception { NativeErrorCode: 2 or 3 })
        {
            // A transient export namespace can disappear during a scan.
            // Report the miss, never substitute a zero sample.
            log.WriteLine(JsonSerializer.Serialize(new { start, stage, missed = e.Message }));
            if (++misses > 5) throw;
            return;
        }
        var unique = new Dictionary<string, long>();
        var originals = new HashSet<string>();
        long inputs = 0, outputs = 0, growth = 0;
        foreach (var (path, file) in inventory)
        {
            if (file.Volume != capacity.Volume) throw new IOException("Unexpected storage volume.");
            var key = file.Volume + file.Identity;
            if (Path.GetFileName(path).StartsWith("chunk-", StringComparison.Ordinal)
                && Path.GetDirectoryName(Path.GetDirectoryName(path)) == cache && originals.Add(key))
            {
                inputs += file.AllocatedBytes;
                growth += Math.Max(0, file.AllocatedBytes - previous.GetValueOrDefault(key));
                previous[key] = file.AllocatedBytes;
            }
            if (path.StartsWith(clips + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                outputs += file.AllocatedBytes;
            unique[key] = Math.Max(unique.GetValueOrDefault(key), file.AllocatedBytes);
        }
        total += growth;
        log.WriteLine(JsonSerializer.Serialize(new { start, at = Stopwatch.GetTimestamp(), stage, capacity.Volume,
            free = capacity.AvailableBytes, unit = capacity.AllocationUnit, inputs, outputs, combined = unique.Values.Sum(), total, growth }));
    }
    public void Dispose()
    {
        finish.Set();
        if (Task.WaitAny([sampler], TimeSpan.FromSeconds(5)) < 0) throw new IOException("Storage sampler failed to close.");
        try { sampler.GetAwaiter().GetResult(); }
        finally { log.Dispose(); finish.Dispose(); }
    }
}
