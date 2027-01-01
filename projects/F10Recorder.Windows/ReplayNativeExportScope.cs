using System.Collections.ObjectModel;
namespace F10Recorder;

// Managed fixed-file path only. Data bodies and guard callbacks never execute
// under sync; Cache serializes observation before briefly acquiring this lock.
internal sealed class ReplayNativeExportScope : IDisposable
{
    internal sealed class Snapshot(ReplayNativeExportScope owner, ReplayGuardDirectory.Observation main,
        Dictionary<string, ReplayFileExtent> work, bool conservative) : IReplaySaveObservationScope
    {
        internal readonly ReplayGuardDirectory.Observation Main = main;
        internal readonly IReadOnlyDictionary<string, ReplayFileExtent> Work = new ReadOnlyDictionary<string, ReplayFileExtent>(work);
        public bool RequiresConservative => conservative;
        internal readonly ReplayNativeExportScope Owner = owner;
        internal bool Disposed;
        public void Dispose()
        {
            Disposed = true;
        }
    }
    sealed record Member(ReplayGuardDirectory.FileTicket Creator, ReplayGuardDirectory.FileTicket Observer);
    readonly object _sync = new();
    readonly ReplayRootedFiles _files;
    readonly ReplayExportRequest _request;
    readonly int _producerThread = Environment.CurrentManagedThreadId;
    readonly List<ReplayGuardDirectory.FileTicket> _inputs = [];
    readonly Dictionary<string, Member> _members = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _externalWriters = new(StringComparer.OrdinalIgnoreCase);
    bool _disposed, _exportClosed, _uncertainOwnership;
    internal bool Closed => _disposed;
    Action _forceObservation;
    internal void BindBarrier(Action force) => _forceObservation = force;
    internal bool MainWriterClosed
    {
        get
        {
            lock (_sync)
            {
                return !_members.TryGetValue(_request.Partial, out var main) || main.Creator.DataOwnerClosed;
            }
        }
    }
    internal bool CanDispose
    {
        get
        {
            lock (_sync)
            {
                return !_uncertainOwnership && _decoderOwner == null && _externalWriters.Count == 0 &&
                    _request.IndexReaders.Joined && _request.FallbackIndexReaders.Joined &&
                    _request.PacketReaders.Joined && _request.PacketRead is not { Joined: false }
                    && _request.Closure.SourcesClosed && (_request.SourceProtection?.DependenciesClosed ?? true)
                    && _inputs.All(i => i.DataOwnerClosed) &&
                        _members.Values.All(m => m.Creator == null || m.Creator.DataOwnerClosed);
            }
        }
    }
    internal void RetainUncertain()
    {
        lock (_sync)
        {
            _uncertainOwnership = true;
        }
    }
    ReplayPublicationLease _lease;
    ReplayDecodeLease _decoderOwner;
    ReplayDecodeLease _endedDecoderOwner;
    ReplayReservationObservations.Registration _reservationObservation;
    long _reservationMainPeak;
    Exception _reservationObservationError;
    internal bool HasReservationObservation => _reservationObservation != null;
    internal bool Eligible => !_disposed && Environment.CurrentManagedThreadId == _producerThread;
    internal ReplayNativeExportScope(ReplayRootedFiles files, ReplayExportRequest request)
    {
        this._files = files;
        this._request = request;
    }
    internal void RegisterReservationObservation(ReplayVolumeReservations reservations, string owner, long mainPeak)
    {
        lock (_sync)
        {
            Require();
            if (reservations == null || _reservationObservation != null || mainPeak < 0)
            {
                throw new IOException("Native reservation observation is already owned or incomplete.");
            }
            _reservationMainPeak = mainPeak;
            _reservationObservation = reservations.RegisterObservation(owner, ObserveReservation);
        }
    }

    // Metadata only: never relax producer-thread permissions on data mutation.
    // Caller releases sync before entering any ledger operation.
    internal Snapshot ObserveMaintenance()
    {
        lock (_sync)
        {
            RequireObservationHealthy();
            if (_reservationObservation?.Active != true || _disposed)
            {
                return null;
            }
            try
            {
                if (_uncertainOwnership)
                {
                    throw new IOException("Native reservation ownership is uncertain.");
                }
                if (ReadProtectedMain() == null)
                {
                    return null;
                }
                var snapshot = Observe();
                try
                {
                    _reservationObservation.RequireActive();
                    if (!snapshot.RequiresConservative)
                    {
                        return snapshot;
                    }
                }
                catch
                {
                    snapshot.Dispose();
                    throw;
                }
                snapshot.Dispose();
                return null;
            }
            catch (Exception error) when (ObservationFailure(error))
            {
                _reservationObservationError ??= error;
                throw;
            }
        }
    }

    static bool ObservationFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or System.ComponentModel.Win32Exception or ObjectDisposedException or OverflowException;
    void RequireObservationHealthy()
    {
        if (_reservationObservationError != null)
        {
            throw new IOException("An owned reservation observation previously failed; healthy metadata cannot repair it.", _reservationObservationError);
        }
        if (_reservationObservation is { Active: false, Released: false })
        {
            throw new IOException("Reservation observation was revoked without confirmed durable release.");
        }
    }

    internal void RequireHealthyPublication()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                throw new IOException("Publication owner is already closed.");
            }
            RequireObservationHealthy();
        }
    }

    void RequireReservationConsumption()
    {
        RequireObservationHealthy();
        if (_reservationObservation is { Active: false })
        {
            throw new IOException("Producer reservation evidence outlived its registered request authority.");
        }
    }

    ReplayGuardDirectory.Observation ReadProtectedMain()
    {
        if (!_members.TryGetValue(_request.Partial, out var main))
        {
            return null;
        }
        bool exclusive = main.Creator is { DataOwnerClosed: false, CreatedNew: true, AllowsOtherWriters: false };
        bool immutable = _lease != null && _lease.Stream.CanRead && !_lease.Published;
        // Keep the existing decoder/external handoff path until it has an
        // explicitly supported protection; a previous decoder is not authority.
        if (!exclusive && !immutable)
        {
            return null;
        }
        var current = immutable ? _lease.ObserveNative() : main.Observer.Observe();
        if (current.Links != 1 ||
            (current.Attributes & (uint)(FileAttributes.Compressed | FileAttributes.SparseFile)) != 0)
        {
            return null;
        }
        if (current.Extent.AllocatedBytes > _reservationMainPeak)
        {
            throw new IOException("Owned replay output exceeded its registered main allocation envelope.");
        }
        return current;
    }

    ReplayReservationFact ObserveReservation(ReplayReservationObservations.Registration registration,
        ReplayVolumeClaim claim, string priorAnchor, string priorIdentity)
    {
        lock (_sync)
        {
            RequireObservationHealthy();
            try
            {
                registration.RequireActive();
                if (_disposed || _uncertainOwnership)
                {
                    throw new IOException("Native reservation observer is unavailable.");
                }
                if (!claim.Path.Equals(_request.Partial, StringComparison.OrdinalIgnoreCase))
                {
                    if (claim.Kind == ReplayVolumeClaimKind.UnmaterializedGrowth
                        || ReplayOutputWorkspace.Classify(_request.Partial, claim.Path) != null)
                    {
                        return null;
                    }
                    throw new IOException("Owned reservation claim is outside its request output.");
                }
                if (claim.Kind != ReplayVolumeClaimKind.FilePeak || claim.PeakAllocatedBytes != _reservationMainPeak)
                {
                    throw new IOException("Owned reservation kind or peak changed.");
                }
                var directory = _files.DirectoryOwner(Path.GetDirectoryName(_request.Partial)).Native;
                string anchor = directory.OriginalPath, identity = directory.Identity;
                if (!claim.Directory.Equals(anchor, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("Owned reservation target or anchor changed.");
                }
                RequireReservationAnchor(directory, priorAnchor, priorIdentity);
                var current = ReadProtectedMain();
                registration.RequireActive();
                if (current == null)
                {
                    return null;
                }
                if (current.Extent.Volume != claim.Volume || current.Extent.AllocationUnit != claim.AllocationUnit)
                {
                    throw new IOException("Owned reservation target volume or allocation unit changed.");
                }
                return new(current.Extent, anchor, identity);
            }
            catch (Exception error) when (ObservationFailure(error))
            {
                _reservationObservationError ??= error;
                throw;
            }
        }
    }
    static void RequireReservationAnchor(ReplayGuardDirectory directory, string priorAnchor, string priorIdentity)
    {
        if (priorAnchor == null)
        {
            return;
        }
        if (priorAnchor.Equals(directory.OriginalPath, StringComparison.OrdinalIgnoreCase))
        {
            if (priorIdentity != directory.Identity)
            {
                throw new IOException("Owned reservation target or anchor changed.");
            }
            return;
        }
        // Admission can precede output-folder creation and retain an existing
        // ancestor. Verify that recorded identity freshly while pinned, inside
        // this observer's failure boundary. Returning null before this check
        // would let a peer's generic failure escape the sticky owner error.
        string prefix = Path.EndsInDirectorySeparator(priorAnchor) ? priorAnchor :
            priorAnchor + Path.DirectorySeparatorChar;
        if (!directory.OriginalPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Owned reservation target or anchor changed.");
        }
        using var pins = TrustedStorage.PinDirectories(priorAnchor);
        if (Native.DirectoryIdentity(priorAnchor) != priorIdentity)
        {
            throw new IOException("Owned reservation ancestor identity changed.");
        }
    }
    void Require()
    {
        if (_disposed || !Eligible)
        {
            throw new IOException("Native export operation is outside its serialized managed producer.");
        }
    }
    internal ReplayFileExtent Extent(string path)
    {
        var directory = _files.DirectoryOwner(Path.GetDirectoryName(path));
        return directory.Files[Path.GetFileName(path)].Extent;
    }
    internal FileStream OpenInput(string path, ReplayFileExtent expected, bool asynchronous)
    {
        lock (_sync)
        {
            Require();
            var root = _files.DirectoryOwner(Path.GetDirectoryName(path)).Native;
            var ticket = asynchronous ? root.OpenAsyncRead(Path.GetFileName(path), expected) :
                root.OpenRead(Path.GetFileName(path), expected);
            _inputs.Add(ticket);
            return ticket.Data();
        }
    }
    internal void CreateWorkspace()
    {
        Require();
        _forceObservation?.Invoke();
        _files.CreateDirectory(_request.WorkDirectory);
        _request.OwnWorkDirectory = true;
        _forceObservation?.Invoke();
    }
    internal void AdoptPreparedBoundary()
    {
        Require();
        var preparation = _request.Preparation ?? throw new IOException("No request-owned preparation.");
        var observer = preparation.TransferClosed(_request);
        lock (_sync)
        {
            _members.Add(preparation.Boundary, new(null, observer));
        }
        _forceObservation?.Invoke();
    }
    internal FileStream CreateMain(bool asynchronous = false)
    {
        Require();
        _forceObservation?.Invoke();
        FileStream result;
        lock (_sync)
        {
            Require();
            if (_request.Integrity == null)
            {
                throw new IOException("Main creation precedes frozen source proof.");
            }
            var root = _files.DirectoryOwner(Path.GetDirectoryName(_request.Partial)).Native;
            var creator = root.CreateNew(Path.GetFileName(_request.Partial), asynchronous);
            try
            {
                var observer = root.OpenObservation(Path.GetFileName(_request.Partial), creator.Observe().Extent);
                _members.Add(_request.Partial, new(creator, observer));
                result = creator.Data();
            }
            catch
            {
                creator.Dispose();
                throw;
            }
        }
        _forceObservation?.Invoke();
        return result;
    }
    internal void CopyBoundary(string original, string target)
    {
        Require();
        _forceObservation?.Invoke();
        _files.Copy(original, target);
        lock (_sync)
        {
            var root = _files.DirectoryOwner(Path.GetDirectoryName(target)).Native;
            _members.Add(target, new(null, root.OpenObservation(Path.GetFileName(target), Extent(target))));
        }
        _forceObservation?.Invoke();
    }
    // The path-consuming codec opens this already-created direct leaf. These
    // handles allow its writes but deny unlink/rename; the retained parent
    // capability prevents an ancestor redirect throughout the child lifetime.
    internal void BeginExternal(string path)
    {
        Require();
        _forceObservation?.Invoke();
        lock (_sync)
        {
            Require();
            if (!path.Equals(_request.Partial, StringComparison.OrdinalIgnoreCase)
                &&
                    (!_request.OwnWorkDirectory ||
                    ReplayOutputWorkspace.Classify(_request.Partial, path) != ReplayOutputWorkspace.Member.Boundary))
            {
                throw new IOException("External producer output is outside the admitted recipe.");
            }
            if (_members.ContainsKey(path))
            {
                throw new IOException("External output already has an owner.");
            }
            var root = _files.DirectoryOwner(Path.GetDirectoryName(path)).Native;
            var creator = root.CreateExternalScratch(Path.GetFileName(path));
            try
            {
                var observer = root.OpenObservation(Path.GetFileName(path), creator.Observe().Extent);
                _members.Add(path, new(creator, observer));
                _externalWriters.Add(path);
            }
            catch
            {
                creator.Dispose();
                throw;
            }
        }
        _forceObservation?.Invoke();
    }
    // Caller supplies actual owned-child absence, never a timeout assumption.
    internal void CompleteExternal(string path)
    {
        lock (_sync)
        {
            Require();
            if (!_externalWriters.Contains(path))
            {
                throw new IOException("External producer does not own this leaf.");
            }
            var member = _members[path];
            var expected = member.Observer.Observe().Extent;
            member.Creator.Dispose(); // Immutable admission must deny this writer too.
            _files.Admit(path, expected, true);
            _externalWriters.Remove(path);
        }
        _forceObservation?.Invoke();
    }
    internal void CloseFailedExternal(string path, bool producersAbsent)
    {
        lock (_sync)
        {
            if (!_externalWriters.Contains(path))
            {
                return;
            }
            if (!producersAbsent)
            {
                _uncertainOwnership = true;
                return;
            }
        }
        try
        {
            CompleteExternal(path);
        }
        catch
        {
            lock (_sync)
            {
                if (_externalWriters.Contains(path))
                {
                    _uncertainOwnership = true;
                }
            }
            // Preserve the original producer/guard error. If the only failure
            // was its already-poisoned final guard, actual users still closed.
        }
    }
    internal void BindDecodedPublication(ReplayPublicationLease checkedOutput)
    {
        if (_request.Recipe != ReplayExactExport.Recipe || checkedOutput == null)
        {
            return;
        }
        lock (_sync)
        {
            Require();
            if (!_exportClosed || _externalWriters.Count != 0 || _lease != null)
            {
                throw new IOException("Decoded publication precedes producer closure or already has an owner.");
            }
            var expected = checkedOutput.CheckedIdentity;
            var main = _members[_request.Partial];
            var actual = main.Observer.Observe().Extent;
            if (actual.Volume != expected.Volume || actual.Identity != expected.Identity ||
                actual.Length != expected.Length)
            {
                throw new IOException("Decoded object differs from the held external producer output.");
            }
            main.Observer.Dispose();
            var root = _files.DirectoryOwner(Path.GetDirectoryName(_request.Partial)).Native;
            checkedOutput.BindRootedPublication(root, root.OpenForRemoval(Path.GetFileName(_request.Partial), expected));
            _lease = checkedOutput;
        }
        _forceObservation?.Invoke();
    }
    internal Snapshot Observe()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                throw new IOException("Native output observer is closed.");
            }
            RequireObservationHealthy();
            ReplayGuardDirectory.Observation main = null;
            bool conservative = false;
            bool OutputLeafExists(string path) =>
                _files.DirectoryOwner(Path.GetDirectoryName(path)).Native.LeafExists(Path.GetFileName(path));
            if (!_request.OwnWorkDirectory && OutputLeafExists(_request.WorkDirectory))
            {
                throw new IOException("Unowned entry appeared at the reserved workspace name.");
            }
            if (_lease != null)
            {
                main = _lease.ObserveNative();
            }
            else if (_members.TryGetValue(_request.Partial, out var member))
            {
                main = member.Observer.Observe();
            }
            else
            {
                // Absence is checked anew; a foreign reserved name is not
                // silently adopted as a created output or allocation credit.
                if (OutputLeafExists(_request.Partial))
                {
                    throw new IOException("Unowned file appeared at the reserved output name.");
                }
            }
            if (main != null)
            {
                conservative |= main.Links != 1;
            }
            var work = new Dictionary<string, ReplayFileExtent>(StringComparer.OrdinalIgnoreCase);
            if (_request.OwnWorkDirectory)
            {
                var root = _files.DirectoryOwner(_request.WorkDirectory).Native;
                var prepared = _request.Preparation?.ObserveWork();
                var listed = root.EnumerateLeaves(3);
                foreach (var entry in listed)
                {
                    if (prepared != null && prepared.TryGetValue(entry.Path, out var preparedExtent))
                    {
                        if ((entry.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint |
                            FileAttributes.Compressed | FileAttributes.SparseFile)) != 0
                            || entry.Extent.Identity != preparedExtent.Identity ||
                                entry.Extent.Volume != preparedExtent.Volume)
                        {
                            throw new IOException("Prepared namespace differs from its held boundary.");
                        }
                        work.Add(entry.Path, preparedExtent);
                        continue;
                    }
                    if ((entry.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint |
                        FileAttributes.Compressed | FileAttributes.SparseFile)) != 0
                        || !_members.TryGetValue(entry.Path, out var owned) ||
                            ReplayOutputWorkspace.Classify(_request.Partial, entry.Path) == null)
                    {
                        throw new IOException("Owned workspace contains an unregistered or unsupported member.");
                    }
                    var fresh = owned.Observer.Observe();
                    if (entry.Extent.Identity != fresh.Extent.Identity || entry.Extent.Volume != fresh.Extent.Volume)
                    {
                        throw new IOException("Workspace namespace differs from its held file.");
                    }
                    conservative |= fresh.Links != 1;
                    work.Add(entry.Path, fresh.Extent); // Numeric facts ONLY from the held file.
                    if (Math.Max(fresh.Extent.Length, fresh.Extent.AllocatedBytes) > ReplaySaveExport.BoundaryLimit)
                    {
                        throw new IOException("Native boundary exceeded its recipe envelope.");
                    }
                }
                if (_members.Keys.Where(p => !p.Equals(_request.Partial,
                    StringComparison.OrdinalIgnoreCase)).Any(p => !work.ContainsKey(p)))
                {
                    throw new IOException("Native workspace member disappeared.");
                }
                if (work.Values.Sum(e => Math.Max(e.Length,
                    e.AllocatedBytes)) > ReplaySaveExport.WorkDemand(_request.Inputs.Sum(i => i.Extent.Length),
                    4096).Total)
                {
                    throw new IOException("Native workspace exceeded its combined recipe envelope.");
                }
            }
            return new(this, main, work, conservative);
        }
    }
    internal void BindDecoderObservation(ReplayDecodeLease decoder, string path)
    {
        lock (_sync)
        {
            Require();
            if (_request.Recipe != ReplayExactExport.Recipe || !_exportClosed || _externalWriters.Count != 0
                || decoder == null || _decoderOwner != null || _endedDecoderOwner != null || _lease != null ||
                    _uncertainOwnership
                || !path.Equals(_request.Partial, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Decoder metadata precedes closed output ownership or is already bound.");
            }
            var current = _members[_request.Partial].Observer.Observe();
            _ = decoder.ObserveReservation(current.Extent);
            _decoderOwner = decoder;
        }
    }
    internal void EndDecoderObservation(ReplayDecodeLease decoder, bool uncertain)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_decoderOwner, decoder) && !ReferenceEquals(_endedDecoderOwner, decoder))
            {
                throw new IOException("Decoder metadata revocation has a different owner.");
            }
            _decoderOwner = null;
            _endedDecoderOwner = decoder;
            _uncertainOwnership |= uncertain;
        }
    }
    internal ReplayReservationEvidence BorrowReservationEvidence(Snapshot snapshot, string reservationOwner)
    {
        lock (_sync)
        {
            Require();
            RequireReservationConsumption();
            if (snapshot == null || snapshot.Owner != this || snapshot.Disposed)
            {
                throw new IOException("Reservation snapshot provenance/lifetime mismatch.");
            }
            if (snapshot.RequiresConservative || snapshot.Main == null)
            {
                return null;
            }
            bool exclusive = _members.TryGetValue(_request.Partial, out var main) &&
                main.Creator is { DataOwnerClosed: false, CreatedNew: true, AllowsOtherWriters: false };
            bool immutable = _lease != null && _lease.Stream.CanRead && !_lease.Published;
            var decoder = _decoderOwner;
            if (!exclusive && !immutable && decoder == null)
            {
                return null;
            } // Unprotected handoff stays conservative.
            var directory = _files.DirectoryOwner(Path.GetDirectoryName(_request.Partial)).Native;
            string anchor = directory.OriginalPath, anchorIdentity = directory.Identity;
            return new(reservationOwner, (claim, priorAnchor, priorIdentity) =>
            {
                lock (_sync)
                {
                    Require();
                    RequireReservationConsumption();
                    if (snapshot.Disposed || snapshot.Owner != this)
                    {
                        throw new IOException("Expired native reservation snapshot.");
                    }
                    if (claim.Kind != ReplayVolumeClaimKind.FilePeak ||
                        !claim.Path.Equals(_request.Partial, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                    RequireReservationAnchor(directory, priorAnchor, priorIdentity);
                    if (decoder != null)
                    {
                        if (!ReferenceEquals(_decoderOwner, decoder))
                        {
                            throw new IOException("Decoder metadata protection ended inside callback.");
                        }
                        var current = _members[_request.Partial].Observer.Observe();
                        if (current.Links != 1 || current.Extent.Volume != snapshot.Main.Extent.Volume
                        || current.Extent.Identity != snapshot.Main.Extent.Identity
                        || current.Extent.Length != snapshot.Main.Extent.Length)
                        {
                            throw new IOException("Decoder output namespace, links or extent changed.");
                        }
                        return new(decoder.ObserveReservation(current.Extent), anchor, anchorIdentity);
                    }
                    if (exclusive && (!_members.TryGetValue(_request.Partial, out var now) || now.Creator.DataOwnerClosed)
                    || immutable && (_lease == null || !_lease.Stream.CanRead || _lease.Published))
                    {
                        throw new IOException("Owned reservation protection ended inside callback.");
                    }
                    return new(snapshot.Main.Extent, anchor, anchorIdentity);
                }
            });
        }
    }
    // Actual batch/extraction finally has returned and closed every FileStream.
    // Tickets close only now; no join/wait occurs under sync or Cache.gate.
    internal void CompleteExport()
    {
        Require();
        if (!CanDispose)
        {
            RetainUncertain();
            throw new IOException("Actual source batch/writer closure is not confirmed.");
        }
        foreach (var input in _inputs)
        {
            input.Dispose();
        }
        _inputs.Clear();
        lock (_sync)
        {
            if (_members.TryGetValue(_request.Partial, out var main))
            {
                main.Creator.Dispose();
                if (_request.Recipe != ReplayExactExport.Recipe)
                {
                    _files.Admit(_request.Partial, main.Observer.Observe().Extent, true);
                }
            }
            _exportClosed = true;
        }
    }
    internal void AttachLease()
    {
        if (_request.Recipe == ReplayExactExport.Recipe)
        {
            return;
        } // Full decoder retains its existing immutable lease.
        Require();
        if (!_exportClosed)
        {
            throw new IOException("Native source users have not closed.");
        }
        _request.AttachNativePublication(() =>
        {
            ReplayPublicationLease result;
            lock (_sync)
            {
                Require();
                var root = _files.DirectoryOwner(Path.GetDirectoryName(_request.Partial)).Native;
                var reader = _request.PacketPipelineSelected ?
                    root.OpenAsyncPublicationRead(Path.GetFileName(_request.Partial), _request.ManagedMux.FinalOutput) :
                    root.OpenPublicationRead(Path.GetFileName(_request.Partial), _request.ManagedMux.FinalOutput);
                try
                {
                    _members[_request.Partial].Observer.Dispose();
                    _lease = new(_request.Partial, root, reader, _request.ManagedMux.FinalOutput);
                    result = _lease;
                }
                catch
                {
                    reader.Dispose();
                    throw;
                }
            }
            _forceObservation?.Invoke();
            return result;
        });
    }
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            if (_reservationObservation?.Active == true)
            {
                throw new IOException("Native reservation observation must be revoked under the ledger before closure.");
            }
            if (!CanDispose)
            {
                _uncertainOwnership = true;
                throw new IOException("Unknown native producer/read ownership remains retained.");
            }
            foreach (var input in _inputs)
            {
                input.Dispose();
            }
            _inputs.Clear();
            foreach (var item in _members.Values)
            {
                item.Creator?.Dispose();
                item.Observer.Dispose();
            }
            _disposed = true;
        }
    }
}
