using Microsoft.Win32.SafeHandles;

namespace F10Recorder;

// Reuse metadata handles, never allocation values. Every scan enumerates names
// and identities and refreshes actual allocation/EOF through each live handle.
// This is local to the experiment observer; ordinary replay inventory is unchanged.
internal class ReplayInventoryReader : ReplayFiles, IDisposable
{
    readonly List<string> _roots;
    readonly Func<string, bool> _mayRetain;
    readonly bool _reuseRenamedOutputs;
    internal Action<string, string, double> OperationTimed;
    internal Action<CalibrationFileOperationTiming> OperationObserved;
    internal Action<SafeFileHandle, string> InventoryOpenedForChecks;
    internal string TimingFailure { get; private set; }
    internal Action<string, ReplayFileExtent> OutputObserved;
    internal ReplayInventoryReader(IEnumerable<string> metadataHandleRoots, Func<string, bool> mayRetain = null, bool reuseRenamedOutputs = false)
    { _roots = metadataHandleRoots.Select(r => Path.GetFullPath(r).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).ToList(); this._mayRetain = mayRetain; this._reuseRenamedOutputs = reuseRenamedOutputs; }
    T Timed<T>(string path, string operation, Func<T> action)
    {
        bool detailed = OperationObserved != null && (path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));
        CalibrationOperationClock.Reading context = default;
        if (detailed)
        {
            try { context = CalibrationOperationClock.Read(); }
            catch (Exception ex) { TimingFailure ??= ex.GetType().Name; detailed = false; }
        }
        bool succeeded = false;
        long at = System.Diagnostics.Stopwatch.GetTimestamp();
        try { var result = action(); succeeded = true; return result; }
        finally
        {
            // Diagnostics must not replace a primary error or prevent an opened
            // handle from reaching its owner. Sampler invalidates qualification
            // after the scan; a failed native operation keeps its own exception.
            try
            {
                if (path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                {
                    OperationTimed?.Invoke(path, operation, System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds);
                }
                if (detailed)
                {
                    OperationObserved(CalibrationOperationClock.Complete(context, path, operation, succeeded));
                }
            }
            catch (Exception ex) { TimingFailure ??= ex.GetType().Name; }
        }
    }
    void Close(string path, Entry entry) => Timed(path, "close", () => { entry.Handle.Dispose(); return true; });
    SafeFileHandle Open(string path) => Timed(path, "open", () =>
    {
        var handle = ReplayStorage.OpenInventory(path);
        if (!handle.IsInvalid)
        {
            return handle;
        }
        int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw new System.ComponentModel.Win32Exception(error);
    });
    ReplayFileExtent Report(string path, ReplayFileExtent extent)
    { if (path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
    {
        OutputObserved?.Invoke(path, extent);
    }
    return extent; }
    internal bool Retains(string path) => _handles.ContainsKey(path);
    internal void RetainHandlesUnder(string root)
    {
        string full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!_roots.Contains(full, StringComparer.OrdinalIgnoreCase))
        {
            _roots.Add(full);
        }
    }
    sealed record Entry(SafeFileHandle Handle, ReplayFileExtent Established);
    readonly Dictionary<string, Entry> _handles = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    internal int OpenCount { get; private set; }
    internal int HandleCount => _handles.Count;

    internal void BeginScan() { _seen.Clear(); OpenCount = 0; }
    internal void EndScan()
    {
        foreach (string path in _handles.Keys.Where(p => !_seen.Contains(p)).ToArray())
        { Close(path, _handles[path]); _handles.Remove(path); }
    }
    internal override ReplayFileExtent ObserveInventory(string path, ReplayFileExtent enumerated)
    {
        string full = Path.GetFullPath(path);
        if (!_roots.Any(r => full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) || _mayRetain?.Invoke(path) == false)
        {
            if (_handles.Remove(path, out var old))
            {
                Close(path, old);
            }
            var handle = Open(path); OpenCount++;
            try
            {
                InventoryOpenedForChecks?.Invoke(handle, path);
                return Report(path, Timed(path, "observe", () => ReplayStorage.ObserveInventory(handle, enumerated)));
            }
            finally { Timed(path, "close", () => { handle.Dispose(); return true; }); }
        }
        if (_handles.TryGetValue(path, out var previous)
            && (!previous.Established.Volume.Equals(enumerated.Volume, StringComparison.OrdinalIgnoreCase)
                || previous.Established.Identity != enumerated.Identity || previous.Established.AllocationUnit != enumerated.AllocationUnit))
        { Close(path, previous); _handles.Remove(path); }
        if (!_handles.ContainsKey(path) && _reuseRenamedOutputs && path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            var alias = _handles.FirstOrDefault(item => !_seen.Contains(item.Key) && item.Key.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                && item.Value.Established.Volume == enumerated.Volume && item.Value.Established.Identity == enumerated.Identity
                && item.Value.Established.AllocationUnit == enumerated.AllocationUnit);
            if (alias.Key != null) { _handles.Remove(alias.Key); _handles.Add(path, alias.Value); }
        }
        if (!_handles.TryGetValue(path, out var entry))
        {
            var handle = Open(path); OpenCount++;
            try
            {
                var observed = Timed(path, "observe", () => ReplayStorage.ObserveInventory(handle, enumerated));
                _handles.Add(path, new(handle, observed)); _seen.Add(path); return Report(path, observed);
            }
            catch { Timed(path, "close", () => { handle.Dispose(); return true; }); throw; }
        }
        _seen.Add(path);
        return Report(path, Timed(path, "refresh", () => ReplayStorage.RefreshInventoryAllocation(entry.Handle, entry.Established)));
    }
    internal void ReleaseHandles()
    {
        foreach (var entry in _handles)
        {
            Close(entry.Key, entry.Value);
        }
        _handles.Clear(); _seen.Clear();
    }
    internal void ReleaseOutputHandles()
    {
        foreach (string path in _handles.Keys.Where(p => p.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)).ToArray())
        { Close(path, _handles[path]); _handles.Remove(path); }
    }
    public void Dispose() => ReleaseHandles();
}
