using System.Text.Json;

namespace F10Recorder;

// Serialized by the preparation path and verified again by the executing helper.
internal sealed record RecordingFootprint(string Output, string Scratch, long OutputBudget, long ScratchBudget,
    long MinimumFree, long OutputShutdown, long ScratchShutdown, string OutputRetention, string ScratchRetention)
{
    internal static RecordingFootprint Declare(string output, long budget, long stop, long floor) =>
        new(output, Path.GetFullPath(Environment.GetEnvironmentVariable(LauncherDiskGuard.ScratchVariable) ??
            (output + ".scratch")), budget, 64L << 20, floor, checked(budget - stop), LauncherDiskGuard.ScratchHeadroom,
            "protect qualification and reproduction inputs", "protect until ownership and regeneration are verified");

    internal RecordingFootprintSession Begin(string root, long budget, long stop, long floor, long commitment,
        Func<string, ReplayVolumeCapacity> read = null, TimeProvider clock = null)
    {
        var expected = Declare(root, budget, stop, floor) with { Scratch = this.Scratch };
        if (this != expected || !Path.IsPathFullyQualified(root) || root != Path.GetFullPath(root) ||
            !Path.IsPathFullyQualified(Scratch) || Scratch != Path.GetFullPath(Scratch) ||
            Path.Exists(Scratch) || !Directory.Exists(Path.GetDirectoryName(Scratch)) ||
            budget <= stop || stop <= 0 || floor <= 0 || commitment < OutputShutdown)
            throw new IOException("Missing or invalid reviewed recording footprint or existing scratch.");
        return new(this, commitment, read, clock);
    }
}

internal sealed class RecordingFootprintSession : IDisposable
{
    readonly RecordingFootprint profile;
    readonly string oldTemp = Environment.GetEnvironmentVariable("TEMP"), oldTmp = Environment.GetEnvironmentVariable("TMP");
    readonly LauncherDiskGuard guard;
    internal bool Completed;
    internal RecordingFootprintSession(RecordingFootprint profile, long commitment, Func<string, ReplayVolumeCapacity> read, TimeProvider clock)
    {
        this.profile = profile;
        // The guard rejects overlapping roots and reparse ancestors before use.
        guard = new(profile.Output, profile.Scratch, profile.MinimumFree, profile.ScratchBudget,
            read, clock, outputShutdown: profile.OutputShutdown);
        guard.Admit(commitment);
        Directory.CreateDirectory(profile.Scratch);
        using var marker = new FileStream(Path.Combine(profile.Scratch, "footprint-owner"), FileMode.CreateNew);
        Environment.SetEnvironmentVariable("TEMP", profile.Scratch);
        Environment.SetEnvironmentVariable("TMP", profile.Scratch);
    }

    internal void Poll() => guard.PollIfDue("capture or save wait");

    readonly System.Diagnostics.Stopwatch scanClock = System.Diagnostics.Stopwatch.StartNew();
    long nextScan;
    internal void PollOutput()
    {
        Poll();
        if (scanClock.ElapsedMilliseconds < nextScan) return;
        guard.ObserveOutput(() =>
        {
            long total = MeasureOutput(profile.Output, dir => dir.EnumerateFileSystemInfos());
            if (total >= profile.OutputBudget - profile.OutputShutdown) throw new IOException("Trial output reached the stop threshold.");
        });
        nextScan = scanClock.ElapsedMilliseconds + 500;
    }

    internal static long MeasureOutput(string root, Func<DirectoryInfo, IEnumerable<FileSystemInfo>> enumerate)
    {
        static void CheckDirectory(DirectoryInfo dir)
        {
            // DirectoryInfo from an earlier enumeration can have stale attributes.
            if (File.GetAttributes(dir.FullName).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Linked trial directory.");
        }

        var output = new DirectoryInfo(root);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(output);
        int count = 0;
        long total = 0;
        while (pending.TryPop(out var dir))
        {
            try
            {
                CheckDirectory(dir);
                foreach (var item in enumerate(dir))
                {
                    if (++count > 8192) throw new IOException("Trial output exceeds entry limit.");
                    // Validate directories at traversal, when they may already be gone.
                    if (item is DirectoryInfo child) pending.Push(child);
                    else if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked trial file.");
                    else total = checked(total + ((FileInfo)item).Length);
                }
            }
            catch (Exception error) when (dir != output && error is FileNotFoundException or DirectoryNotFoundException)
            {
                // Replay retirement can remove a queued snapshot during a save.
                // Losing the whole trial root must still fail the guard.
                CheckDirectory(output);
            }
        }
        return total;
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TEMP", oldTemp);
        Environment.SetEnvironmentVariable("TMP", oldTmp);
        Exception failure = null;
        try
        {
            guard.JoinProbe(LauncherDiskGuard.MaximumProbeMilliseconds);
            if (Completed && !guard.Tripped) guard.FinalCheck();
        }
        catch (Exception error) { failure = error; }
        if (Completed && guard.Tripped)
            failure ??= new IOException(guard.Failure);
        var rows = new List<object>();
        long outputBytes = 0;
        foreach (var root in new[] { profile.Output, profile.Scratch })
        {
            if (!Directory.Exists(root)) continue;
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new(root));
            int count = 0;
            while (pending.TryPop(out var folder))
            {
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked inventory root");
                foreach (var item in folder.EnumerateFileSystemInfos())
                {
                    if (++count > 65536 || (item.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Recording inventory exceeds its bound or contains a link");
                    if (item is DirectoryInfo sub) pending.Push(sub);
                    else
                    {
                        long bytes = ((FileInfo)item).Length;
                        if (root == profile.Output) outputBytes = checked(outputBytes + bytes);
                        rows.Add(new
                        {
                            path = item.FullName,
                            bytes,
                            retention = "protected",
                            reason = root == profile.Output ? profile.OutputRetention : "scratch ownership and regeneration require review"
                        });
                    }
                }
            }
        }
        if (Completed && !guard.Tripped && outputBytes >= profile.OutputBudget - profile.OutputShutdown)
            failure ??= new IOException("Final output reached the recording stop threshold.");
        bool completed = Completed && !guard.Tripped && failure == null;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            profile,
            completed,
            files = rows,
            outputBytes,
            guard.OutputVolume,
            guard.ScratchVolume,
            build = typeof(RecordingFootprint).Assembly.ManifestModule.ModuleVersionId,
            error = failure?.Message ?? guard.Failure,
            releaseAfter = completed ? "final hashed evidence review" : "failure investigation and explicit review"
        });
        if (payload.Length > profile.ScratchShutdown - (1 << 20))
            throw new IOException("Inventory exceeds the closure reserve. Preserve the entire run for offline review.");
        using var receipt = new FileStream(Path.Combine(profile.Scratch, "retention-inventory.json"), FileMode.CreateNew);
        receipt.Write(payload);
        receipt.Flush(true);
        if (failure != null) throw new IOException("Recording footprint closure failed: " + failure.Message, failure);
    }
}
