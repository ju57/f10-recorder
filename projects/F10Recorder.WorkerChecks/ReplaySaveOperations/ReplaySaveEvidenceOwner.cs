namespace F10Recorder;

// Isolated integration prototype, not selected by the maintained recorder.
// This owner is deliberately limited to managed, serialized output writers.
// Its storage consumer must not launch a producer or write between consumers
// of one snapshot. External-child and custom-provider paths are ineligible.
internal sealed class ReplaySaveEvidenceOwner : IDisposable
{
    internal enum Role { Main, Scratch }
    internal sealed record Member(string Leaf, ReplayGuardDirectory.Observation Observation);
    internal sealed class Snapshot
    {
        readonly IReadOnlyList<Member> _members;
        bool _active = true;
        internal Snapshot(IEnumerable<Member> members) => this._members = Array.AsReadOnly(members.ToArray());
        internal IReadOnlyList<Member> Members => _active ? _members : throw new IOException("Output evidence scope ended.");
        internal void End() => _active = false;
    }
    sealed class Output(string leaf, long limit, Role role, ReplayGuardDirectory.FileTicket writer,
        ReplayGuardDirectory.FileTicket observer)
    {
        internal readonly string Leaf = leaf;
        internal readonly long Limit = limit;
        internal readonly Role Role = role;
        internal ReplayGuardDirectory.FileTicket Writer = writer, Observer = observer, Checked, Publication;
        internal ReplayFileExtent Closed;
        internal ReplayIntegrityResult Validation;
        internal bool Writing, Published;
    }
    readonly ReplayGuardDirectory _directory;
    readonly Func<Snapshot, bool> _observeGlobal;
    readonly ReplayStorageObservationGate _global;
    readonly Dictionary<string, Output> _outputs = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ReplayMp4Expectation> _expectations = new(StringComparer.OrdinalIgnoreCase);
    readonly object _sync = new();
    readonly long _combinedLimit;
    Snapshot _current;
    bool _poisoned, _disposed, _callback, _publishing;
    int _inputStages;

    // Directory lifetime transfers to this owner. The exact native volume,
    // directory ID, filesystem support and path policy were admitted upstream.
    internal ReplaySaveEvidenceOwner(ReplayGuardDirectory directory, long combinedLimit,
        Func<Snapshot, bool> observeGlobal, Func<long> timestamp = null, long frequency = 0)
    {
        this._directory = directory ?? throw new ArgumentNullException(nameof(directory));
        if (combinedLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(combinedLimit));
        }
        this._combinedLimit = combinedLimit;
        this._observeGlobal = observeGlobal ?? throw new ArgumentNullException(nameof(observeGlobal));
        _global = new(() => this._observeGlobal(_current ?? throw new IOException("Global evidence has no current output scope.")),
            100, 500, timestamp: timestamp, frequency: frequency);
    }
    void Require(bool publicationCheck = false)
    {
        if (_disposed || _poisoned)
        {
            throw new IOException("Accepted-save evidence owner is closed or uncertain.");
        }
        if (_callback)
        {
            throw new IOException("Evidence callbacks cannot reenter owned operations.");
        }
        if (_publishing && !publicationCheck)
        {
            throw new IOException("Publication owns this evidence lifetime.");
        }
    }
    internal void Check(bool force = false) { lock (_sync) CheckCore(force); }
    void CheckCore(bool force)
    {
        Require(publicationCheck: true); _callback = true;
        try
        {
            _global.RequireFreshness();
            var fresh = new List<Member>(_outputs.Count);
            var identities = new HashSet<(string Volume, string Identity)>();
            long total = 0;
            bool conservative = false;
            foreach (var output in _outputs.Values.Where(o => !o.Published))
            {
                var actual = (output.Observer ?? output.Publication ?? throw new IOException("Owned output has no live pathname-pinning observation owner.")).Observe();
                if (actual.Extent.AllocatedBytes > output.Limit || actual.Extent.Length > output.Limit)
                {
                    throw new IOException("Owned output exceeded its declared per-file envelope.");
                }
                if (!identities.Add((actual.Extent.Volume, actual.Extent.Identity)))
                {
                    throw new IOException("Owned output members alias one another.");
                }
                if (output.Closed != null && actual.Extent.Length != output.Closed.Length)
                {
                    throw new IOException("Closed output grew or shrank before publication.");
                }
                total = checked(total + Math.Max(actual.Extent.Length, actual.Extent.AllocatedBytes));
                // A new hardlink invalidates the cheap uniqueness certificate.
                // It requires the old global ownership check THIS callback;
                // it never waits for the next scheduled global observation.
                conservative |= actual.Links != 1;
                fresh.Add(new(output.Leaf, actual));
            }
            if (total > _combinedLimit)
            {
                throw new IOException("Owned output exceeded its combined envelope.");
            }
            _current = new(fresh);
            try { if (force || conservative)
            {
                _global.CheckNow();
            }
            else
            {
                _global.Check();
            }
            }
            finally { _current.End(); _current = null; }
            // This includes all local output checks and global checking work.
            _global.RequireFreshness();
        }
        catch { lock (_sync) _poisoned = true; throw; }
        finally { _callback = false; }
    }

    // The actual index batch must return its joined task, including all failed
    // or cancelled readers. No caller receives ownership of a native ticket.
    // The directory cannot close while that task owns any source stream.
    internal async Task<T> WithInputsAsync<T>(ReplayGuardDirectory inputDirectory,
        IReadOnlyList<(string Leaf, ReplayFileExtent Expected)> inputs,
        Func<IReadOnlyList<FileStream>, Task<T>> joinedBatch)
    {
        lock (_sync)
        {
            Require();
            if (_inputStages != 0 || _outputs.Values.Any(o => o.Writing))
            {
                throw new IOException("Input stage overlaps an unsupported producer.");
            }
            _inputStages++;
        }
        var tickets = new List<ReplayGuardDirectory.FileTicket>();
        try
        {
            foreach (var input in inputs)
            {
                Check();
                tickets.Add(inputDirectory.OpenAsyncRead(input.Leaf, input.Expected));
            }
            var streams = Array.AsReadOnly(tickets.Select(t => t.Data()).ToArray());
            if (streams.Any(s => !s.IsAsync))
            {
                throw new IOException("Native input did not preserve asynchronous reader semantics.");
            }
            return await joinedBatch(streams).ConfigureAwait(false);
        }
        catch { lock (_sync) _poisoned = true; throw; }
        finally
        {
            Exception closeError = null;
            foreach (var ticket in tickets)
            {
                try { ticket.Dispose(); } catch (Exception error) { closeError ??= error; }
            }
            lock (_sync)
            {
                _inputStages--;
                if (closeError != null) { _poisoned = true; throw new IOException("Input batch closed with uncertain ownership.", closeError); }
            }
        }
    }

    internal void FreezeExpectation(string leaf, ReplayMp4Expectation expectation)
    {
        lock (_sync)
        {
            Require(); ReplayGuardDirectory.ValidateLeaf(leaf);
            if (expectation == null || _outputs.ContainsKey(leaf) || !_expectations.TryAdd(leaf, expectation))
            {
                throw new IOException("Source proof must be frozen once before creating the output it will check.");
            }
        }
    }
    internal void WriteManaged(string leaf, long limit, Role role, Action<FileStream, Action> write)
    { lock (_sync) WriteManagedCore(leaf, limit, role, write); }
    void WriteManagedCore(string leaf, long limit, Role role, Action<FileStream, Action> write)
    {
        Require();
        if (_outputs.Values.Any(o => o.Writing) || _outputs.ContainsKey(leaf)
            || limit <= 0 || limit > _combinedLimit || !Enum.IsDefined(role)
            || role == Role.Main && !_expectations.ContainsKey(leaf))
        {
            throw new IOException("Managed output stage lacks its role, pre-write proof or envelope.");
        }
        Check(force: true);
        ReplayGuardDirectory.FileTicket creator = null, observer = null;
        Output output = null;
        try
        {
            creator = _directory.CreateNew(leaf);
            if (!creator.CreatedNew || creator.AllowsOtherWriters)
            {
                throw new IOException("Managed output lacks exclusive creation evidence.");
            }
            observer = _directory.OpenObservation(leaf, creator.Observe().Extent);
            output = new(leaf, limit, role, creator, observer) { Writing = true };
            _outputs.Add(leaf, output); creator = observer = null;
            write(output.Writer.Data(), () => Check());
            output.Writer.Data().Flush();
            output.Writer.Dispose(); output.Writer = null; output.Writing = false;
            output.Closed = output.Observer.Observe().Extent;
            Check(force: true);
        }
        catch { _poisoned = true; throw; }
        finally
        {
            creator?.Dispose(); observer?.Dispose();
            // A synchronous managed callback has returned before close. An
            // external or unjoined asynchronous writer cannot use this route.
            if (output?.Writer != null)
            {
                try { output.Writer.Dispose(); output.Writer = null; output.Writing = false; }
                catch { _poisoned = true; throw; }
            }
        }
    }

    internal ReplayIntegrityResult Validate(string leaf,
        ReplayInterval interval, int framesPerSecond, bool audio)
    { lock (_sync) return ValidateCore(leaf, interval, framesPerSecond, audio); }
    ReplayIntegrityResult ValidateCore(string leaf, ReplayInterval interval, int framesPerSecond, bool audio)
    {
        Require();
        if (!_outputs.TryGetValue(leaf, out var output) || output.Role != Role.Main || output.Writing || output.Published
            || output.Closed == null || output.Checked != null || output.Validation != null
            || !_expectations.TryGetValue(leaf, out var expectation))
        {
            throw new IOException("Output has no eligible closed producer or independent source expectation.");
        }
        try
        {
            Check(force: true);
            output.Checked = _directory.OpenPublicationRead(leaf, output.Closed);
            var stream = output.Checked.Data();
            var index = ReplayMp4Reader.Read(stream, output.Closed.Length, interval, framesPerSecond, audio,
                () => Check(), includeVideoPayloadDigest: false);
            var result = expectation.Verify(index, () => Check());
            if (stream.Length != output.Closed.Length)
            {
                throw new IOException("Validated output EOF changed.");
            }
            Check(force: true);
            output.Validation = result;
            return result;
        }
        catch { _poisoned = true; throw; }
    }

    internal void Publish(string leaf, ReplayGuardDirectory destination, string finalLeaf, Action releaseClaims)
    { lock (_sync) PublishCore(leaf, destination, finalLeaf, releaseClaims); }
    void PublishCore(string leaf, ReplayGuardDirectory destination, string finalLeaf, Action releaseClaims)
    {
        Require();
        if (!_outputs.TryGetValue(leaf, out var output) || output.Validation == null
            || output.Checked == null || output.Published || output.Writing)
        {
            throw new IOException("Publication requires this owner's checked immutable output.");
        }
        try
        {
            _publishing = true;
            Check(force: true);
            output.Observer.Dispose(); output.Observer = null;
            // The immutable checked reader allows DELETE sharing. Acquire a
            // verified DELETE-capable/no-delete-sharing ticket BEFORE another
            // callback so the actual leaf cannot be replaced during release.
            output.Publication = _directory.OpenForRemoval(leaf, output.Closed);
            Check(force: true);
            releaseClaims();
            Check(force: true);
            output.Publication.RenameTo(destination, finalLeaf);
            output.Published = true; // No later observer failure can undo publication.
        }
        catch { _poisoned = true; throw; }
        finally { _publishing = false; }
    }
    public void Dispose() { lock (_sync) DisposeCore(); }
    void DisposeCore()
    {
        if (_disposed)
        {
            return;
        }
        if (_callback || _publishing || _inputStages != 0 || _outputs.Values.Any(o => o.Writing))
        {
            throw new IOException("Cannot close evidence while a producer or reader stage remains live.");
        }
        List<Exception> failures = [];
        foreach (var output in _outputs.Values)
        {
            foreach (var owner in new[] { output.Writer, output.Observer, output.Checked, output.Publication })
            {
                try { owner?.Dispose(); } catch (Exception error) { failures.Add(error); }
            }
        }
        try { _directory.Dispose(); } catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0) { _poisoned = true; throw new AggregateException("Accepted-save evidence closure is uncertain.", failures); }
        _disposed = true;
    }
}

