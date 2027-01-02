using System.Diagnostics;

namespace F10Recorder;

// Optional finite-check instrumentation. The ordinary recorder never installs
// the observer; this does not persist telemetry or change storage decisions.
internal sealed record ReplayStorageTracePhase(string Name, long StartedQpc, long CompletedQpc);
internal sealed class ReplayStorageTrace
{
    public long Ordinal, ParentOrdinal, StartedQpc, CompletedQpc;
    public string Scope, Error, ObserverError;
    public List<ReplayStorageTracePhase> Phases = [];
}

internal sealed partial class ReplayCache
{
    internal Action<ReplayStorageTrace> StorageObservedForChecks;
    StorageTraceScope _storageTrace;
    long _storageTraceOrdinal;

    // Call only inside the cache gate. Nesting correlates a full observation
    // and its estimate with the actual callback, rather than adding maxima.
    StorageTraceScope TraceStorage(string scope, long? startedQpc = null)
        => StorageObservedForChecks == null ? null : new(this, scope, StorageObservedForChecks, startedQpc);

    sealed class StorageTraceScope : IDisposable
    {
        readonly ReplayCache _owner;
        readonly StorageTraceScope _parent;
        readonly Action<ReplayStorageTrace> _observer;
        readonly ReplayStorageTrace _trace;
        string _phase;
        long _phaseAt;
        internal StorageTraceScope(ReplayCache owner, string scope, Action<ReplayStorageTrace> observer,
            long? startedQpc)
        {
            this._owner = owner;
            this._observer = observer;
            _parent = owner._storageTrace;
            _trace = new()
            {
                Ordinal = ++owner._storageTraceOrdinal,
                ParentOrdinal = _parent?._trace.Ordinal ?? 0,
                Scope = scope,
                StartedQpc = startedQpc ?? Stopwatch.GetTimestamp()
            };
            owner._storageTrace = this;
        }
        internal void AddPhase(string name, long started, long completed)
            => _trace.Phases.Add(new(name, started, completed));
        internal void Phase(string next)
        {
            long now = Stopwatch.GetTimestamp();
            if (_phase != null)
            {
                AddPhase(_phase, _phaseAt, now);
            }
            _phase = next;
            _phaseAt = now;
        }
        internal void Failed(Exception error) => _trace.Error = error.ToString();
        public void Dispose()
        {
            Phase(null);
            _trace.CompletedQpc = Stopwatch.GetTimestamp();
            _owner._storageTrace = _parent;
            try
            {
                _observer(_trace);
            }
            catch (Exception error) when (_trace.Error != null)
            {
                _trace.ObserverError = error.ToString();
            } // Never replace the actual storage failure.
        }
    }
}
