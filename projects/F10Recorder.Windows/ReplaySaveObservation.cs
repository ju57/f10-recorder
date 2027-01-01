namespace F10Recorder;

internal interface IReplaySaveObservationScope : IDisposable
{
    bool RequiresConservative
    {
        get;
    }
}
// Observation half of the V5 request owner. The host serializer is the actual
// Cache gate; no data producer may hold owner metadata locks when entering it.
// One gate serves BOTH eligible snapshots and the full conservative path.
internal sealed class ReplaySaveObservation<T> where T : class, IReplaySaveObservationScope
{
    readonly Action<Action> _serialize;
    readonly Func<bool> _eligible;
    readonly Func<T> _observeLocal;
    readonly Action _conservativeLocal;
    readonly Func<T, bool> _observeGlobal;
    readonly Func<bool> _conservativeGlobal;
    readonly ReplayStorageObservationGate _freshness;
    readonly List<T> _uncertainScopes = [];
    T _current;
    bool _active;
    volatile bool _poisoned;
    bool _hasCompletedEvidence;

    internal ReplaySaveObservation(Action<Action> serialize, Func<bool> eligible, Func<T> observeLocal,
        Action conservativeLocal, Func<T, bool> observeGlobal, Func<bool> conservativeGlobal,
        ReplayStorageCheckTiming timing = null, Func<long> timestamp = null, long frequency = 0,
        long? admittedAt = null, Func<long> completedEvidenceAt = null)
    {
        this._serialize = serialize ?? throw new ArgumentNullException(nameof(serialize));
        this._eligible = eligible ?? throw new ArgumentNullException(nameof(eligible));
        this._observeLocal = observeLocal ?? throw new ArgumentNullException(nameof(observeLocal));
        this._conservativeLocal = conservativeLocal ?? throw new ArgumentNullException(nameof(conservativeLocal));
        this._observeGlobal = observeGlobal ?? throw new ArgumentNullException(nameof(observeGlobal));
        this._conservativeGlobal = conservativeGlobal ?? throw new ArgumentNullException(nameof(conservativeGlobal));
        // An actual host may supply the completion tick of its genuine prior
        // admission observation, in this exact clock/frequency. Construction
        // time is never relabelled as a native observation. Without an admitted
        // epoch, the first global observation must complete (busy cannot defer).
        var clock = timestamp ?? System.Diagnostics.Stopwatch.GetTimestamp;
        bool initializing = true;
        long ReadClock()
        {
            if (initializing)
            {
                initializing = false;
                return admittedAt ?? clock();
            }
            return clock();
        }
        _hasCompletedEvidence = admittedAt.HasValue;
        _freshness = new(CompleteGlobal, 100, ReplayCapacityPolicy.CoverageMilliseconds, timing, ReadClock, frequency,
            completedEvidenceAt: completedEvidenceAt);
    }
    bool CompleteGlobal()
    {
        try
        {
            bool complete;
            if (_current == null)
            {
                complete = _conservativeGlobal();
            }
            else if (_current.RequiresConservative)
            {
                _conservativeLocal();
                RequireNotPoisoned();
                complete = _conservativeGlobal();
            }
            else
            {
                complete = _observeGlobal(_current);
            }
            RequireNotPoisoned();
            return complete;
        }
        finally
        {
            DisposeScope();
            RequireNotPoisoned();
        }
    }
    void DisposeScope()
    {
        var scope = _current;
        _current = null;
        try
        {
            scope?.Dispose();
        }
        catch
        {
            if (scope != null)
            {
                _uncertainScopes.Add(scope);
            }
            _poisoned = true;
            throw;
        }
    }
    void Require()
    {
        if (_poisoned || _active)
        {
            throw new IOException("Accepted-save observation is uncertain or reentrant.");
        }
    }
    void RequireNotPoisoned()
    {
        if (_poisoned)
        {
            throw new IOException("An inner observation failure cannot be swallowed or repaired.");
        }
    }
    // Ownership may close after claim release. Assert the same completed
    // evidence epoch without running callbacks or renewing its timestamp.
    internal void RequireFreshness() => Serialized(() =>
    {
        if (!_hasCompletedEvidence)
        {
            throw new IOException("No completed accepted-save evidence.");
        }
        _freshness.RequireFreshness();
    });
    void Serialized(Action body)
    {
        int thread = Environment.CurrentManagedThreadId, calls = 0;
        bool completed = false;
        try
        {
            _serialize(() =>
            {
                bool entered = false;
                try
                {
                    if (Environment.CurrentManagedThreadId != thread || Interlocked.Increment(ref calls) != 1)
                    {
                        throw new IOException("Observation serializer must invoke synchronously, once, on this thread.");
                    }
                    Require();
                    _active = true;
                    entered = true;
                    body();
                    RequireNotPoisoned();
                    completed = true;
                }
                catch
                {
                    _poisoned = true;
                    throw;
                }
                finally
                {
                    if (entered)
                    {
                        _active = false;
                    }
                }
            });
            RequireNotPoisoned();
            if (calls != 1 || !completed)
            {
                throw new IOException("Observation serializer returned without completing its operation.");
            }
        }
        catch
        {
            _poisoned = true;
            throw;
        }
    }
    // Unsupported is solely a pre-query context result. In particular, failed
    // native observation, expiry, poison and serializer errors never return it.
    internal bool TryCheck(bool force = false)
    {
        bool supported = false;
        Serialized(() =>
        {
            bool supportedContext = _eligible();
            RequireNotPoisoned();
            if (!supportedContext)
            {
                return;
            }
            try
            {
                _freshness.RequireFreshness();
                _current = _observeLocal() ??
                    throw new IOException("Eligible observation returned no scoped output evidence.");
                RequireNotPoisoned();
                if (force || _current.RequiresConservative || !_hasCompletedEvidence)
                {
                    _freshness.CheckNow();
                }
                else
                {
                    _freshness.Check();
                }
                _hasCompletedEvidence = true;
                _freshness.RequireFreshness();
                supported = true;
            }
            finally
            {
                // Scope disposal is checking work too. It cannot be hidden
                // after a successful freshness result or before Saved.
                try
                {
                    DisposeScope();
                }
                finally
                {
                    _current = null;
                }
                _freshness.RequireFreshness();
            }
        });
        return supported;
    }
    internal void Check(bool force = false)
    {
        if (!TryCheck(force))
        {
            CheckConservative(force);
        }
    }
    internal void CheckConservative(bool force = false)
    {
        Serialized(() =>
        {
            try
            {
                _freshness.RequireFreshness();
                _conservativeLocal(); // Every callback; no scoped snapshot sharing.
                RequireNotPoisoned();
                if (force || !_hasCompletedEvidence)
                {
                    _freshness.CheckNow();
                }
                else
                {
                    _freshness.Check();
                }
                _hasCompletedEvidence = true;
                _freshness.RequireFreshness();
            }
            finally
            {
                RequireNotPoisoned();
            }
        });
    }
    internal void MarkChanged() => Serialized(_freshness.MarkChanged);
}
