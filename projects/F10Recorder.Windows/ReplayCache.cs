using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace F10Recorder;

internal readonly record struct ReplaySessionId(Guid Value);
internal sealed class ReplayMaintenanceTiming
{
    public long StartedQpc, GateEnteredQpc, CompletedQpc;
    public double GateWait, Total;
    public double? Capacity, Segments, Reserve, Prune, Lengths, Budget, Health;
    public string Error, FailedPhase;
}
internal sealed record ReplaySessionInfo(string Directory, string Manifest, int ReplaySeconds,
    int BitrateMbps, int FramesPerSecond, string Codec, string Extension, bool ExcludeInitialSegment, bool RecordAudio)
{
    // Include the separate layout in selection identity without changing
    // existing serialized mixed and video-only session identities.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public AudioTrackLayout TrackLayout { get; init; } = AudioTrackLayout.Mixed;
    internal bool SeparateAudio => TrackLayout == AudioTrackLayout.Separate;
    internal long NominalBitsPerSecond => BitrateMbps * 1000000L + (SeparateAudio ? 384000 : 192000);
}

// This seam supplies capture state and process lifetime, not save ordering.
internal interface IReplaySessionSource : IDisposable
{
    ReplaySessionInfo ReplayInfo
    {
        get;
    }
    bool PreserveEvidence => false;
    bool SupportsOwnedExport => false;
    bool SupportsStagedPreparation => false;
    ReplaySavePreparation BeginPreparation(ReplayRootedFiles files, ReplayInterval interval, Segment candidate,
        string partial,
        Action requireAccepted, Action<ReplayProducerProof> producerChanged, Action checkStorage,
        Action<ReplaySavePreparation> takeOwnership) => null;
    bool Stopped
    {
        get;
    }
    string Diagnostics
    {
        get;
    }
    double SaveCutoffAt(long triggerTimestamp);
    void FreezeAt(long stopTimestamp);
    void StopCapture();
    void CheckCaptureHealth(double completedEnd);
    List<Segment> ReadSegments() => ReplaySelection.Read(ReplayInfo.Manifest, ReplayInfo.Directory);
    double InputPrerollSeconds => 0;
    string OutputDemandIdentity => null;
    ReplayOutputDemand OutputDemandStatus => ReplayOutputDemand.Unmeasured("Output/finalization calibration is not available for this source.");
    // Numeric providers must report absence from their owned process handle,
    // including failure paths. An opaque exception is not a cleanup receipt.
    bool OutputProducerStopped => false;
    ReplayProducerProof ProducerProof => null;
    ReplayOutputDemand EstimateOutput(ReplayOutputSelection selection) => ReplayOutputDemand.Unmeasured("Output/finalization calibration is not available for this source.");
    // Periodic policy checks run on the capacity query thread. Production uses
    // a read-only implementation, without overwriting admission diagnostics.
    ReplayOutputDemand RecheckOutputDemand(ReplayOutputSelection selection) => EstimateOutput(selection);
    ReplayValidation ValidateOutput(string path, ReplayInterval interval, Action<ReplayProducerProof> producerChanged,
        Action checkStorage)
        => throw new IOException("Replay source does not support final MP4 validation.");
    ReplayValidation ValidateOutput(ReplayExportRequest request, Action<ReplayProducerProof> producerChanged,
        Action checkStorage)
        => ValidateOutput(request.Partial, request.Interval, producerChanged, checkStorage);
    void Export(IReadOnlyList<string> arguments, string snapshot);
    void Export(ReplayExportRequest request, string snapshot, Action<ReplayProducerProof> producerChanged,
        Action checkStorage)
        => Export(request.LegacyArguments, snapshot, producerChanged, checkStorage);
    void Export(IReadOnlyList<string> arguments, string snapshot,
        Action<ReplayProducerProof> producerChanged) => Export(arguments, snapshot);
    void Export(IReadOnlyList<string> arguments, string snapshot, Action<ReplayProducerProof> producerChanged,
        Action checkStorage)
    {
        checkStorage?.Invoke();
        Export(arguments, snapshot, producerChanged);
        checkStorage?.Invoke();
    }
}

internal sealed record ReplaySaveResult(bool Succeeded, string File, string Error, long Bytes, double Milliseconds,
    ReplayInterval Interval = null, ReplayValidation Validation = null, ReplaySaveTiming Timing = null)
{
    internal ReplayRequestInfo Request
    {
        get; init;
    }
    internal string State
    {
        get; init;
    }
    internal void WriteInterval(RecorderMetrics metrics)
    {
        metrics.LastSaveStart = Interval?.Start ?? 0;
        metrics.LastSaveEnd = Interval?.End ?? 0;
        metrics.LastSaveRequestedSeconds = Interval?.RequestedSeconds ?? 0;
        metrics.LastSaveAvailableSeconds = Interval?.Seconds ?? 0;
        metrics.LastSaveLimitedHistory = Interval?.LimitedHistory ?? false;
        metrics.LastSaveEarlierFootageExpired = Interval?.EarlierFootageExpired ?? false;
        metrics.LastSaveOnlyNewFootage = Request?.OnlyNewFootage ?? false;
        metrics.LastSaveAfterSourceLoss = Request?.AfterSourceLoss;
    }
}
internal sealed record ReplayRequestInfo(Guid RequestId, Guid SessionId, long RequestedQpc, double End,
    string Destination)
{
    internal DateTimeOffset RequestedUtc
    {
        get; init;
    }
    internal bool OnlyNewFootage
    {
        get; init;
    }
    internal ReplaySourceLoss? AfterSourceLoss
    {
        get; init;
    }
}
internal sealed record SaveSubmission(string Rejection, Task<ReplaySaveResult> Completion,
    ReplayOutputDemand AdmissionDemand = null, ReplayInterval Interval = null)
{
    internal ReplayRequestInfo Request
    {
        get; init;
    }
    internal bool Accepted => Completion != null;
    internal bool Queued
    {
        get; init;
    }
}
internal sealed record ReplayCacheStatus(bool Saving, ReplaySaveResult LastSave, long? CacheBytes, string StorageError,
    ReplayOutputDemand OutputDemand = null, string CacheBytesObservedUtc = null);
internal readonly record struct ReplaySessionStatus(double BufferedSeconds, double EligibleSeconds, long CacheBytes);
internal enum ReplayHistoryConfirmation
{
    Insufficient,
    Available,
    Unverified
}
internal sealed class ReplayCacheBudgetExceededException(string message) : IOException(message);

// Named policies keep custom/fault providers conservative unless a fixture
// explicitly promises the corresponding native observation/ownership semantics.
internal enum ReplayFileMode
{
    Conservative, Production, NativeInventoryForChecks, NativeOutputForChecks, OwnedSessionForChecks
}

// Only operations whose failures must be controlled in ownership checks vary.
internal class ReplayFiles(ReplayFileMode mode = ReplayFileMode.Conservative)
{
    internal ReplayFileMode Mode { get; } = mode;
    internal virtual void CreateDirectory(string path) => Directory.CreateDirectory(path);
    internal virtual void WriteText(string path, string text) => File.WriteAllText(path, text, new UTF8Encoding(false));
    internal virtual ReplayNamespaceIdentity ObserveNamespace(string path, ReplayFileExtent enumerated)
    {
        var extent = Mode == ReplayFileMode.Production ? enumerated : ObserveInventory(path, enumerated);
        return new(extent.Volume, extent.Identity);
    }
    internal virtual ReplayNamespaceIdentity ObserveManifestNamespace(string path, ReplayFileExtent enumerated)
    {
        var extent = ObserveManifest(path, enumerated);
        return new(extent.Volume, extent.Identity);
    }
    internal virtual ReplayFileExtent Observe(string path) => ReplayStorage.Observe(path);
    internal virtual ReplayFileExtent ObserveInventory(string path,
        ReplayFileExtent enumerated) => ReplayStorage.ObserveInventory(path, enumerated);
    internal virtual ReplayFileExtent ObserveManifest(string path, ReplayFileExtent enumerated) => enumerated;
    internal virtual ReplayVolumeCapacity ObserveCapacity(string directory) => ReplayStorage.ObserveCapacity(directory);
    internal virtual bool TryHardLink(string copy,
        string original) => Native.CreateHardLink(copy, original, IntPtr.Zero);
    internal virtual void Copy(string original, string copy) => System.IO.File.Copy(original, copy);
    internal virtual void Publish(string partial, string final) => System.IO.File.Move(partial, final);
    internal virtual void Publish(ReplayExportRequest request, string final)
    {
        if (request.ValidatedOutput != null)
        {
            request.ValidatedOutput.Publish(final, request.RequirePublicationFreshness);
        }
        else
        {
            request.RequirePublicationFreshness?.Invoke();
            Publish(request.Partial, final);
        }
    }
    internal virtual void DeleteFile(string path) => System.IO.File.Delete(path);
    internal virtual void DeleteDirectory(string path,
        string workspacePartial = null) => ReplayCacheFileOperations.DeleteTree(path, workspacePartial);
}

// One instance belongs to one protected recording profile. It owns registered
// sources, accepted saves, and the point at which session resources can be freed.
internal sealed partial class ReplayCache : IDisposable
{
    internal const double MinimumSaveSeconds = 1 - 1e-9;

    sealed class Session(IReplaySessionSource source)
    {
        internal readonly IReplaySessionSource Source = source;
        internal readonly ReplaySessionInfo Info = source.ReplayInfo;
        internal readonly HashSet<string> RetainedPins = new(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> Pins = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, Segment> Reserved = new(StringComparer.OrdinalIgnoreCase);
        internal double? PendingEnd;
        double _lastPublished = double.NaN;
        internal double? PublishedEnd => double.IsNaN(Volatile.Read(ref _lastPublished)) ? null :
            Volatile.Read(ref _lastPublished);
        internal void Published(double end) => Volatile.Write(ref _lastPublished, Math.Max(PublishedEnd ?? 0, end));
        internal bool Retiring;
        internal bool PreserveEvidence;
        internal bool PreserveAllSnapshots;
        internal Task Stop, Retirement;
        internal long? StoppedAtQpc;
        // A voluntary pause freezes the same bounds without inventing a source loss.
        internal ReplaySourceLoss? Loss;
        // Every supported transport, including a silent window, can have a CSV
        // endpoint rounded past the last physical picture. Only owned, indexed
        // sources have this proof. Never move an already accepted cutoff.
        internal bool VerifyRetainedBounds => History != null;
        internal double? FrozenSourceEnd;
        internal ReplayHistoryConfirmation Confirmation;
        internal readonly HashSet<Task> Saves = [];
        internal ReplayCompletedHistory History;
        internal double LastEnd;
        internal long Bytes, BytesAt;
    }

    readonly object _gate = new();
    readonly Dictionary<ReplaySessionId, Session> _sessions = new();
    readonly ReplayFiles _files;
    readonly ReplaySnapshotInventory _snapshotInventory;
    readonly bool _reuseCompletedInputMetadata;
    readonly bool _reuseActiveOutputMetadata;
    ReplayActiveOutputObservation _activeOutputObservation;
    internal Action<ReplayActiveOutputObservation> ActiveOutputCreatedForChecks;
    ReplayFiles OutputFiles => _activeOutputObservation ?? _files;
    readonly ReplayVolumeReservations _volumeReservations, _waitingReservations;
    string _volumeReservationOwner;
    bool _volumeReservationHeld;
    IReplaySessionSource _pendingSource;
    string _reservationError;
    readonly TimeProvider _time;
    readonly Func<Task> _waitForSegment;
    readonly Action<string> _diagnostic;
    readonly string[] _cacheDirectories;
    readonly long _cacheBudgetBytes;
    Dictionary<string, long> _pendingAllocations = new(StringComparer.OrdinalIgnoreCase);
    ReplayVolumeCapacity _pendingTarget;
    string _pendingSnapshot;
    sealed class OutputClaim(IReplaySessionSource source, string directory, string partial, ReplayVolumeCapacity target,
        ReplayOutputDemand demand, ReplayOutputSelection selection)
    {
        internal readonly IReplaySessionSource Source = source;
        internal readonly string Directory = directory, Partial = partial;
        internal readonly ReplayVolumeCapacity Target = target;
        internal readonly ReplayOutputDemand Demand = demand;
        internal readonly ReplayOutputSelection Selection = selection;
        internal string MaterializedIdentity;
        internal readonly Dictionary<string, string> WorkIdentities = new(StringComparer.OrdinalIgnoreCase);
    }
    sealed class OutputEvidenceInvalid(string message) : IOException(message);
    OutputClaim _pendingOutput;
    ReplayCapacityObservation<bool> _capacityObservation;
    long _capacityObservedAt;
    bool _capacityQuiescing;
    bool _capacityRequireNext;
    long _capacityLastAttemptAt, _capacityLastPolicyAt;
    long _capacityRequiredPolicyAt;
    int _pendingProducerUpdates;
    ReplayStorageCheckTiming _capacityTiming;
    long _capacityLastTimedQuery;
    ReplayOutputDemand _outputDemand = ReplayOutputDemand.Unmeasured("Output/finalization calibration has not been established.");
    bool _closing, _saving;
    readonly bool _useRequestAuthority;
    readonly bool _useOwnedProductionFiles;
    ReplayRootedFiles _retainedNativeRequest;
    internal Action<ReplayRootedFiles> OwnedRequestCreatedForChecks;
    internal Func<Task> CapacityDelayForChecks;
    // Qualification alone serializes its inventory with namespace mutations.
    // The delegate may take only its observer gate; preparation/callback work
    // happens before this seam, outside Cache and native metadata locks.
    internal Action<Action> SerializeNamespaceMutationForChecks;
    internal bool RetainSourceNamespaceForQualificationChecks;
    IDisposable _pendingAuthoritySession;
    Action _nativeNamespaceChanged;
    ReplaySaveResult _lastSave;
    Task _close;

    internal ReplayCache(ReplayFiles files = null, TimeProvider time = null,
        Func<Task> waitForSegment = null, Action<string> diagnostic = null, string cacheDirectory = null,
        long cacheBudgetBytes = 10_000_000_000, IEnumerable<string> retainedDirectories = null,
        ReplayVolumeReservations volumeReservations = null,
        ReplayFileMode? fileMode = null, bool? reuseCompletedInputMetadata = null)
    {
        this._files = files ?? new ReplayFiles(ReplayFileMode.Production);
        (bool OwnedExport, bool Authority, bool Inventory, bool Output) policy = (fileMode ?? this._files.Mode) switch
        {
            ReplayFileMode.Production => (true, true, true, true),
            ReplayFileMode.Conservative => (false, false, false, false),
            ReplayFileMode.NativeInventoryForChecks => (false, false, true, false),
            ReplayFileMode.NativeOutputForChecks => (false, false, false, true),
            ReplayFileMode.OwnedSessionForChecks => (false, true, true, false),
            _ => throw new ArgumentOutOfRangeException(nameof(fileMode))
        };
        _useOwnedProductionFiles = policy.OwnedExport;
        _useRequestAuthority = policy.Authority;
        if (policy.Inventory)
        {
            _snapshotInventory = new();
        }
        if (reuseCompletedInputMetadata == true && !policy.Inventory)
        {
            throw new ArgumentException("Completed-input metadata reuse requires explicit native inventory semantics.");
        }
        this._reuseCompletedInputMetadata = reuseCompletedInputMetadata ?? policy.Inventory;
        _reuseActiveOutputMetadata = policy.Output;
        this._volumeReservations = volumeReservations;
        _waitingReservations = volumeReservations?.CreatePeer();
        this._time = time ?? TimeProvider.System;
        this._waitForSegment = waitForSegment ?? (() => Task.Delay(TimeSpan.FromMilliseconds(100), this._time));
        this._diagnostic = diagnostic ?? Log.Write;
        _cacheDirectories = cacheDirectory == null && retainedDirectories == null ? null
            : (cacheDirectory == null ? Enumerable.Empty<string>() :
                new[] { cacheDirectory }).Concat(retainedDirectories ??
                []).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (cacheBudgetBytes <= 0)
        {
            throw new ArgumentException("Replay-cache budget must be positive.");
        }
        this._cacheBudgetBytes = cacheBudgetBytes;
    }

    internal ReplaySessionId RegisterSession(IReplaySessionSource source)
    {
        lock (_gate)
        {
            if (_closing)
            {
                throw new InvalidOperationException("Replay cache is closing.");
            }
            if (_sessions.Values.Any(s => ReferenceEquals(s.Source, source)))
            {
                throw new InvalidOperationException("Session already registered.");
            }
            var id = new ReplaySessionId(Guid.NewGuid());
            _nativeNamespaceChanged?.Invoke();
            bool preserve = source.PreserveEvidence;
            var session = new Session(source) { PreserveEvidence = preserve, PreserveAllSnapshots = preserve };
            if (_useOwnedProductionFiles && source.SupportsOwnedExport && ReplaySaveExport.Supports(session.Info))
            {
                session.History = new(session.Info);
            }
            _sessions.Add(id, session);
            if (!_saving && _pendingOutput == null)
            {
                _outputDemand = source.OutputDemandStatus;
            }
            return id;
        }
    }

    internal ReplayCacheStatus Status
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    return new(_saving, _lastSave, ReplayStorage.Bytes(Inventory()), _reservationError, _outputDemand,
                        _cacheBytesObservedUtc);
                }
                catch (Exception ex) when (StorageFailure(ex))
                {
                    return new(_saving, _lastSave, null, ex.Message, _outputDemand);
                }
            }
        }
    }
    long? _lastObservedCacheBytes;
    string _cacheBytesObservedUtc, _inventoryError;
    // Diagnostics only. Current save state is live; byte usage is explicitly the
    // last complete observation. No admission, claim or capacity decision uses it.
    internal ReplayCacheStatus LastKnownStatus
    {
        get
        {
            lock (_gate)
            {
                string error = _reservationError == null ? _inventoryError : _inventoryError == null
                    ? _reservationError : _reservationError + " " + _inventoryError;
                return new(_saving, _lastSave, _lastObservedCacheBytes, error, _outputDemand, _cacheBytesObservedUtc);
            }
        }
    }
    internal bool IsSaving
    {
        get
        {
            lock (_gate)
            {
                return _saving;
            }
        }
    }
    static bool StorageFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or
        System.ComponentModel.Win32Exception or OverflowException;
    // Keep this compound predicate outside the async exception filters. The
    // pinned compiler otherwise reuses its pattern temporary as lockTaken;
    // first-pass filtering can then suppress the monitor's finally release.
    bool RequiresSaveEvidenceRetention(Exception error) => error is OutputEvidenceInvalid or
        ReplayOutputIdentityException
        || _volumeReservationHeld && StorageFailure(error);
    Dictionary<string, ReplayFileExtent> Inventory()
    {
        try
        {
            Dictionary<string, ReplayFileExtent> inventory;
            _snapshotInventory?.BeginScan();
            try
            {
                inventory = ReplayStorage.Inventory(_cacheDirectories == null
                    ? _sessions.Values.Select(s => s.Info.Directory).Where(Directory.Exists) :
                        ReplayCacheLocations.Existing(_cacheDirectories), _snapshotInventory ?? _files);
            }
            finally
            {
                _snapshotInventory?.EndScan();
            }
            // Publish diagnostic data only after the entire scan and handle
            // cleanup succeed. The dictionary itself is never cached or reused.
            _lastObservedCacheBytes = ReplayStorage.Bytes(inventory);
            _cacheBytesObservedUtc = _time.GetUtcNow().ToString("o");
            _inventoryError = null;
            return inventory;
        }
        catch (Exception error) when (StorageFailure(error))
        {
            _lastObservedCacheBytes = null;
            _cacheBytesObservedUtc = null;
            _inventoryError = error.Message;
            throw;
        }
    }

    internal void ValidateBudget(long proposedBudgetBytes)
    {
        if (proposedBudgetBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(proposedBudgetBytes));
        }
        lock (_gate)
        {
            RequireBudget(_pendingAllocations, proposedBudgetBytes);
        }
    }

    void RequireBudget(IReadOnlyDictionary<string, long> proposed, long? ceiling = null,
        Dictionary<string, ReplayFileExtent> observed = null, bool includeActive = false)
    {
        var inventory = observed ?? Inventory();
        long committed = ReplayStorage.Bytes(inventory);
        foreach (var job in _waiting)
        {
            committed = checked(committed + job.InputPeak);
        }
        var claims = includeActive ? proposed.Concat(_pendingAllocations) : proposed;
        foreach (var claim in claims)
        {
            // Observed allocation already affects physical usage. Only its future
            // remainder is a claim; never charge a materializing copy twice.
            long allocated = inventory.TryGetValue(claim.Key, out var extent) ? extent.AllocatedBytes : 0;
            committed = checked(committed + Math.Max(0, claim.Value - allocated));
        }
        if (committed > (ceiling ?? _cacheBudgetBytes))
        {
            throw new ReplayCacheBudgetExceededException("Replay-cache budget cannot hold retained footage and temporary input copies. Increase the budget or release retained material explicitly.");
        }
    }

    string ConcatText(IReadOnlyList<Segment> selection, string extension) => string.Concat(selection.Select((s, i) =>
        "file '" + i.ToString("D6") + extension + "'" + Environment.NewLine + "duration " +
            (s.End - s.Start).ToString("0.000000", CultureInfo.InvariantCulture)
            + Environment.NewLine + "inpoint " + s.Start.ToString("0.000000", CultureInfo.InvariantCulture) +
                Environment.NewLine));

    static long AllocationBytes(long length,
        long unit) => checked((length / unit + (length % unit == 0 ? 0 : 1)) * unit);

    static void RequireTarget(ReplayVolumeCapacity expected, ReplayVolumeCapacity actual)
    {
        if (!string.Equals(expected.Volume, actual.Volume, StringComparison.OrdinalIgnoreCase) ||
            expected.AllocationUnit != actual.AllocationUnit)
        {
            throw new IOException("Known-input capacity target volume or allocation unit changed.");
        }
    }

    void RequireKnownInputCapacity(IReadOnlyDictionary<string, long> proposed, string snapshot,
        ReplayVolumeCapacity target)
        => RequireStorageCapacity(proposed, snapshot, target, _pendingOutput);

    // Periodic capacity does not re-inventory protected inputs or discharge
    // materialized allocation. Full validation remains at admission, rebinding
    // and release; native input/output owners still check identity per callback.
    void RequireAcceptedCapacity(string snapshot, ReplayVolumeCapacity target)
    {
        if (_volumeReservations == null || !_volumeReservationHeld)
        {
            RequireKnownInputCapacity(_pendingAllocations, snapshot, target);
            if (_pendingOutput != null &&
                _pendingOutput.Source.EstimateOutput(_pendingOutput.Selection) != _pendingOutput.Demand)
            {
                throw new OutputEvidenceInvalid("Replay output calibration changed during export; evidence is retained.");
            }
            return;
        }
        if (Stopwatch.GetElapsedTime(_capacityObservedAt).TotalMilliseconds > ReplayCapacityPolicy.CoverageMilliseconds)
        {
            throw new IOException("Accepted replay capacity monitoring exhausted its conservative cover.");
        }
        if (_capacityObservation != null)
        {
            var query = _capacityObservation;
            try
            {
                if (_capacityObservation.TryComplete(out var completed))
                {
                    _capacityObservation = null;
                    if (!completed.Value ||
                        Stopwatch.GetElapsedTime(completed.Started,
                        completed.Finished).TotalMilliseconds > ReplayCapacityPolicy.CoverageMilliseconds)
                    {
                        throw new IOException("Accepted replay capacity query exhausted its conservative cover.");
                    }
                    _capacityObservedAt = Math.Max(_capacityObservedAt, completed.Started);
                    _capacityLastPolicyAt = completed.Started;
                }
            }
            catch (ReplayVolumeReservationBusyException)
            {
                _capacityObservation = null;
            }
            finally
            {
                if (_capacityTiming != null)
                {
                    _capacityTiming.CapacityQueryPending = query.Running;
                    if (!query.Running && query.LastFinished != 0 && query.LastStarted != _capacityLastTimedQuery)
                    {
                        double work = Stopwatch.GetElapsedTime(query.LastStarted, query.LastFinished).TotalMilliseconds;
                        _capacityTiming.CapacityCompletions++;
                        _capacityTiming.CapacityQueryMilliseconds += work;
                        _capacityTiming.MaximumCapacityQueryMilliseconds = Math.Max(_capacityTiming.MaximumCapacityQueryMilliseconds, work);
                        _capacityLastTimedQuery = query.LastStarted;
                    }
                }
            }
        }
        if (_capacityObservation == null && !_capacityQuiescing
            && (_capacityRequiredPolicyAt == 0 || _capacityLastPolicyAt < _capacityRequiredPolicyAt)
            && Stopwatch.GetElapsedTime(_capacityLastAttemptAt).TotalMilliseconds >= ReplayCapacityPolicy.IntervalMilliseconds
            && (_capacityRequireNext ||
                Stopwatch.GetElapsedTime(_capacityObservedAt).TotalMilliseconds >= ReplayCapacityPolicy.IntervalMilliseconds))
        {
            // Immutable request bindings; query work never enters the Cache gate.
            var targets = new List<(string Path, ReplayVolumeCapacity Target)> { (snapshot, target) };
            var output = _pendingOutput;
            if (output != null &&
                !string.Equals(target.Volume, output.Target.Volume, StringComparison.OrdinalIgnoreCase))
            {
                targets.Add((output.Directory, output.Target));
            }
            _capacityObservation = new(() =>
            {
                foreach (var item in targets)
                {
                    var value = _volumeReservations.ObserveUnreserved(item.Path, _files);
                    RequireTarget(item.Target, new(value.Volume, value.AllocationUnit, 0));
                    if (value.Bytes < 0)
                    {
                        throw new IOException("Accepted replay capacity no longer covers all outstanding commitments.");
                    }
                }
                if (output != null && output.Source.RecheckOutputDemand(output.Selection) != output.Demand)
                {
                    throw new OutputEvidenceInvalid("Replay output calibration changed or became unmeasured during export; evidence is retained.");
                }
                return true;
            });
            _capacityObservation.Start();
            if (_capacityTiming != null)
            {
                _capacityTiming.CapacityQueries++;
                _capacityTiming.CapacityQueryPending = true;
            }
            _capacityLastAttemptAt = Stopwatch.GetTimestamp();
            _capacityRequireNext = false;
        }
    }

    ReplayNativeExportScope.Snapshot _nativeSnapshot;
    sealed class DeferredNativeClose(ReplayExportRequest request, IReplaySessionSource source,
        ReplayRootedFiles files, bool ownsFiles, string owner)
    {
        internal readonly ReplayExportRequest Request = request;
        internal readonly IReplaySessionSource Source = source;
        internal readonly ReplayRootedFiles Files = files;
        internal readonly bool OwnsFiles = ownsFiles;
        internal readonly string Owner = owner;
        internal bool LeaseClosed, ScopeClosed, RegistryClosed;
    }
    DeferredNativeClose _deferredNativeClose;

    // Cache gate held; actual producers/readers have already joined. These are
    // idempotent resource closes, never a task/process join under the gate.
    void CloseDeferredNative()
    {
        var deferred = _deferredNativeClose;
        if (deferred == null)
        {
            return;
        }
        if (deferred.Owner != _volumeReservationOwner || !ReferenceEquals(deferred.Source, _pendingSource)
            || !deferred.Source.OutputProducerStopped || !deferred.Request.NativeFiles.CanDispose)
        {
            throw new IOException("Deferred native closure no longer has its exact stopped request owner.");
        }
        if (!deferred.ScopeClosed && !ReferenceEquals(deferred.Files.Active, deferred.Request.NativeFiles))
        {
            throw new IOException("Deferred native registry changed before observer closure.");
        }
        if (!deferred.LeaseClosed)
        {
            deferred.Request.ValidatedOutput?.Dispose();
            deferred.LeaseClosed = true;
        }
        if (!deferred.ScopeClosed)
        {
            deferred.Request.NativeFiles.Dispose();
            deferred.ScopeClosed = deferred.Request.NativeFiles.Closed;
            if (!deferred.ScopeClosed)
            {
                throw new IOException("Deferred native scope closure is unconfirmed.");
            }
        }
        if (deferred.Files.Active != null && !ReferenceEquals(deferred.Files.Active, deferred.Request.NativeFiles))
        {
            throw new IOException("Deferred native registry belongs to another request.");
        }
        deferred.Files.Active = null;
        if (deferred.OwnsFiles && !deferred.RegistryClosed)
        {
            deferred.Files.Dispose();
            deferred.RegistryClosed = true;
        }
        _deferredNativeClose = null;
    }
    long ObserveOutputEvidence(OutputClaim output, IReadOnlyDictionary<string, ReplayNamespaceIdentity> namespaces)
    {
        long outputAllocated = 0;
        if (output != null)
        {
            try
            {
                var attributes = _nativeSnapshot != null ?
                    (FileAttributes)(_nativeSnapshot.Main?.Attributes ?? throw new FileNotFoundException()) :
                    File.GetAttributes(output.Partial);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                {
                    throw new IOException("Replay output is not an ordinary file.");
                }
                var extent = ReplayStorage.Validate(_nativeSnapshot != null ? _nativeSnapshot.Main.Extent :
                    OutputFiles.Observe(output.Partial));
                RequireTarget(output.Target, new(extent.Volume, extent.AllocationUnit, 0));
                if (output.MaterializedIdentity != null &&
                    !string.Equals(output.MaterializedIdentity, extent.Identity, StringComparison.OrdinalIgnoreCase))
                {
                    throw new OutputEvidenceInvalid("Replay output allocation identity changed; output and snapshot are retained.");
                }
                output.MaterializedIdentity = extent.Identity;
                if (namespaces.Any(entry => !string.Equals(entry.Key, output.Partial,
                    StringComparison.OrdinalIgnoreCase)
                    && string.Equals(entry.Value.Volume, extent.Volume, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(entry.Value.Identity, extent.Identity, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new OutputEvidenceInvalid("Replay output aliases retained input storage; output and snapshot are retained.");
                }
                if (extent.AllocatedBytes > output.Demand.PeakAllocatedBytes - (output.Demand.Scratch?.Total ?? 0))
                {
                    throw new OutputEvidenceInvalid("Replay output exceeded its qualified peak allocation; output and snapshot are retained.");
                }
                outputAllocated = extent.AllocatedBytes;
            }
            catch (FileNotFoundException)
            {
                if (output.MaterializedIdentity != null)
                {
                    throw new OutputEvidenceInvalid("Materialized replay output disappeared; snapshot is retained.");
                }
            }
            catch (DirectoryNotFoundException)
            {
                if (output.MaterializedIdentity != null)
                {
                    throw new OutputEvidenceInvalid("Materialized replay output directory disappeared; snapshot is retained.");
                }
            }
            var workspace = _nativeSnapshot?.Work ?? ReplayOutputWorkspace.Observe(output.Partial, _files);
            if (output.WorkIdentities.Keys.Any(path => !workspace.ContainsKey(path)))
            {
                throw new OutputEvidenceInvalid("Materialized replay workspace output disappeared; protected evidence is retained.");
            }
            var workIdentities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (output.MaterializedIdentity != null)
            {
                workIdentities.Add(output.MaterializedIdentity);
            }
            foreach (var member in workspace)
            {
                var extent = member.Value;
                if (output.Demand.Scratch is { } scratch)
                {
                    long limit = ReplayOutputWorkspace.Classify(output.Partial, member.Key) switch
                    {
                        ReplayOutputWorkspace.Member.Assembly => scratch.AssemblyPeakAllocatedBytes,
                        ReplayOutputWorkspace.Member.Boundary => scratch.BoundaryPeakAllocatedBytes,
                        _ => throw new OutputEvidenceInvalid("Replay scratch path is outside its declared claims.")
                    };
                    if (extent.AllocatedBytes > limit)
                    {
                        throw new OutputEvidenceInvalid("Replay scratch exceeded its declared per-file peak.");
                    }
                }
                else if (_volumeReservations != null)
                {
                    throw new OutputEvidenceInvalid("Replay scratch has no declared shared-storage claims.");
                }
                RequireTarget(output.Target, new(extent.Volume, extent.AllocationUnit, 0));
                if (!workIdentities.Add(extent.Identity) ||
                    namespaces.Values.Any(e => e.Volume == extent.Volume && e.Identity == extent.Identity))
                {
                    throw new OutputEvidenceInvalid("Replay scratch aliases another retained allocation; protected evidence is retained.");
                }
                if (output.WorkIdentities.TryGetValue(member.Key, out string identity) && identity != extent.Identity)
                {
                    throw new OutputEvidenceInvalid("Replay scratch identity changed; protected evidence is retained.");
                }
                output.WorkIdentities[member.Key] = extent.Identity;
                outputAllocated = checked(outputAllocated + extent.AllocatedBytes);
            }
            if (outputAllocated > output.Demand.PeakAllocatedBytes)
            {
                throw new OutputEvidenceInvalid("Replay output and scratch exceeded their qualified combined peak allocation.");
            }
        }
        return outputAllocated;
    }

    void RequireStorageCapacity(IReadOnlyDictionary<string, long> proposed, string snapshot,
        ReplayVolumeCapacity target, OutputClaim output,
        Dictionary<string, ReplayFileExtent> observed = null, ReplayProducerProof producer = null,
        ReplayProducerProof waitingProof = null)
    {
        using var trace = TraceStorage("Capacity");
        try
        {
            trace?.Phase("Inventory");
            // Inventory precedes free-space sampling: a newer materialized prefix
            // must not be credited against older, pre-write available capacity.
            // A caller may share one fresh observation across budget/capacity checks
            // in this same locked operation. No observation survives a write.
            var inventory = observed ?? Inventory();
            _ = ReplayStorage.Bytes(inventory); // Reject inconsistent shared-allocation observations, without subtracting them from free space.
            trace?.Phase("OutputEvidence");
            long outputAllocated = ObserveOutputEvidence(output,
                inventory.ToDictionary(e => e.Key, e => new ReplayNamespaceIdentity(e.Value.Volume, e.Value.Identity),
                StringComparer.OrdinalIgnoreCase));
            trace?.Phase("InputCapacity");
            var capacity = ReplayStorage.ValidateCapacity(_files.ObserveCapacity(snapshot));
            RequireTarget(target, capacity);
            trace?.Phase("InputClaims");
            long remaining = 0;
            foreach (var claim in proposed)
            {
                long allocated = 0;
                if (inventory.TryGetValue(claim.Key, out var extent))
                {
                    RequireTarget(target, new(extent.Volume, extent.AllocationUnit, 0));
                    allocated = extent.AllocatedBytes;
                }
                remaining = checked(remaining + Math.Max(0, claim.Value - allocated));
            }
            long knownInputRemaining = remaining;
            if (output != null)
            {
                trace?.Phase("OutputCapacity");
                var outputCapacity = ReplayStorage.ValidateCapacity(_files.ObserveCapacity(output.Directory));
                RequireTarget(output.Target, outputCapacity);
                long outputRemaining = Math.Max(0, output.Demand.PeakAllocatedBytes - outputAllocated);
                if (string.Equals(capacity.Volume, outputCapacity.Volume, StringComparison.OrdinalIgnoreCase))
                {
                    RequireTarget(capacity, outputCapacity);
                    remaining = checked(remaining + outputRemaining);
                    capacity = capacity with
                    {
                        AvailableBytes = Math.Min(capacity.AvailableBytes, outputCapacity.AvailableBytes)
                    };
                }
                else if (outputRemaining > outputCapacity.AvailableBytes)
                {
                    throw new IOException("Replay output capacity cannot hold remaining output/finalization demand on its target volume.");
                }
            }
            if (remaining > capacity.AvailableBytes)
            {
                throw new IOException("Known-input capacity cannot hold remaining replay snapshot copies and concat data on their target volume.");
            }
            if (_volumeReservations != null)
            {
                trace?.Phase("ReservationClaims");
                var claims = new List<ReplayVolumeClaim>();
                if (knownInputRemaining != 0)
                {
                    claims.Add(new(Path.Combine(snapshot, ".known-input-growth"), snapshot, target.Volume,
                        target.AllocationUnit, knownInputRemaining, ReplayVolumeClaimKind.UnmaterializedGrowth));
                }
                if (output != null)
                {
                    var scratch = output.Demand.Scratch;
                    claims.Add(new(output.Partial, output.Directory, output.Target.Volume,
                        output.Target.AllocationUnit, output.Demand.PeakAllocatedBytes - (scratch?.Total ?? 0)));
                    if (scratch != null)
                    {
                        claims.Add(new(ReplayOutputWorkspace.AssemblyPath(output.Partial), output.Directory,
                            output.Target.Volume,
                            output.Target.AllocationUnit, scratch.AssemblyPeakAllocatedBytes));
                        for (int n = 0; n < 2; n++)
                        {
                            claims.Add(new(ReplayOutputWorkspace.BoundaryPath(output.Partial, n), output.Directory,
                                output.Target.Volume, output.Target.AllocationUnit,
                                scratch.BoundaryPeakAllocatedBytes));
                        }
                    }
                }
                trace?.Phase("ReservationLedger");
                using var evidence = _useRequestAuthority && _nativeSnapshot != null
                    ? _nativeSnapshot.Owner?.BorrowReservationEvidence(_nativeSnapshot, _volumeReservationOwner) : null;
                if (_useRequestAuthority && claims.Count != 0)
                {
                    _volumeReservationHeld = true;
                } // A throwing Update may already have persisted.
                _volumeReservations.Update(_volumeReservationOwner, claims, OutputFiles,
                    producer ?? _pendingSource?.ProducerProof, acceptedWork: _saving || waitingProof != null,
                    evidence: evidence, waitingProof: waitingProof);
                _volumeReservationHeld = claims.Count != 0;
                _reservationError = null;
            }
            _capacityObservedAt = Stopwatch.GetTimestamp(); // Successful full capacity boundary, never a callback/busy timestamp.
        }
        catch (Exception error)
        {
            trace?.Failed(error);
            throw;
        }
    }

    OutputClaim PlanOutput(Session session, IReadOnlyList<Segment> selection, double end, string root, string partial,
        bool closed, out ReplayOutputDemand demand, double start)
        => PlanOutput(session, selection, end, root, partial, closed, out demand, out _, false, start);

    OutputClaim PlanOutput(Session session, IReadOnlyList<Segment> selection, double end, string root, string partial,
        bool closed, out ReplayOutputDemand demand, out ReplayOutputSelection binding, bool allowTailReadiness,
        double start)
    {
        binding = null;
        var previous = allowTailReadiness ? null : _pendingOutput;
        string exporter = session.Source.OutputDemandIdentity;
        if (string.IsNullOrWhiteSpace(exporter))
        {
            if (previous != null)
            {
                throw new IOException("Replay exporter identity became unmeasured after reservation.");
            }
            demand = session.Source.OutputDemandStatus;
            if (demand == null || demand.Kind != ReplayOutputEvidenceKind.Unmeasured ||
                string.IsNullOrWhiteSpace(demand.Reason))
            {
                throw new IOException("A source without qualified exporter identity must report explicit unmeasured demand.");
            }
            RequireQualifiedOutput(demand);
            return null;
        }
        binding = ReplayOutputSelection.Create(session.Info, exporter, root, end, closed, selection, _files, start);
        demand = session.Source.EstimateOutput(binding);
        if (demand == null || !Enum.IsDefined(demand.Kind))
        {
            throw new IOException("Replay output demand evidence is invalid.");
        }
        if (demand.Kind == ReplayOutputEvidenceKind.Unmeasured)
        {
            if (previous != null)
            {
                throw new IOException("Replay output demand became unmeasured after reservation.");
            }
            if (string.IsNullOrWhiteSpace(demand.Reason))
            {
                throw new IOException("Unmeasured replay output demand needs a reason.");
            }
            if (allowTailReadiness && _volumeReservations != null && !closed
                && demand.Readiness is { AwaitingCompletedTail: true, ModelIdentity.Length: 64 })
            {
                return null;
            }
            RequireQualifiedOutput(demand);
            return null;
        }
        if (demand.Readiness?.AwaitingCompletedTail == true
            || string.IsNullOrWhiteSpace(demand.Revision) || string.IsNullOrWhiteSpace(binding.ExporterIdentity)
            || demand.ExporterIdentity != binding.ExporterIdentity || demand.SelectionIdentity != binding.Identity
            || demand.AllocationUnit <= 0 || demand.PeakAllocatedBytes <= 0 ||
                demand.PeakAllocatedBytes % demand.AllocationUnit != 0
            || demand.ConcatMaximumBytes is < 1 or > 1048576 || !closed && !demand.CoversOpenTail)
        {
            throw new IOException("Replay output demand is stale, incomplete or does not cover the unfinished tail.");
        }
        if (demand.Scratch is { } scratch &&
            (scratch.AssemblyPeakAllocatedBytes <= 0 || scratch.BoundaryPeakAllocatedBytes <= 0
            || scratch.AssemblyPeakAllocatedBytes % demand.AllocationUnit != 0 ||
                scratch.BoundaryPeakAllocatedBytes % demand.AllocationUnit != 0
            || scratch.Total >= demand.PeakAllocatedBytes))
        {
            throw new IOException("Replay output scratch demand is incomplete or outside its combined peak.");
        }
        if (previous != null &&
            (previous.Demand.Revision != demand.Revision || previous.Demand.ExporterIdentity != demand.ExporterIdentity
            || previous.Demand.ConcatMaximumBytes != demand.ConcatMaximumBytes))
        {
            throw new IOException("Replay output demand revision or exporter changed after reservation.");
        }
        var target = ReplayStorage.ValidateCapacity(_files.ObserveCapacity(root));
        RequireTarget(new(demand.Volume, demand.AllocationUnit, 0), target);
        if (previous != null)
        {
            RequireTarget(previous.Target, target);
        }
        return new(session.Source, root, partial, target, demand, binding);
    }

    void RequireQualifiedOutput(ReplayOutputDemand demand)
    {
        if (!_saving)
        {
            _outputDemand = demand;
        }
        // The production engine always joins the account ledger. A collector
        // without that ledger can still measure an unqualified source, but must
        // not describe its necessary-only admission as storage sufficiency.
        if (_volumeReservations != null)
        {
            throw new IOException("Replay output/finalization demand is unmeasured: " + demand.Reason);
        }
    }

    static void ReserveOpenSnapshot(Dictionary<string, long> plan, string snapshot, ReplayVolumeCapacity target,
        OutputClaim output)
    {
        if (output == null || output.Selection.Closed || !output.Demand.CoversOpenTail)
        {
            return;
        }
        long bound = output.Demand.SnapshotPeakAllocatedBytes ??
            throw new IOException("Open-tail admission needs a complete snapshot allocation envelope.");
        long known = 0;
        foreach (long value in plan.Values)
        {
            known = checked(known + value);
        }
        if (bound < known || bound <= 0 || bound % target.AllocationUnit != 0)
        {
            throw new IOException("Open-tail snapshot allocation envelope is invalid or smaller than its known inputs.");
        }
        plan.Add(Path.Combine(snapshot, ".open-tail-growth"), bound - known);
    }

    static bool OutputStopped(OutputClaim claim)
    {
        if (claim == null)
        {
            return true;
        }
        try
        {
            return claim.Source.OutputProducerStopped;
        }
        catch (Exception)
        {
            return false;
        }
    }

    bool PendingProducerStopped()
    {
        if (_pendingSource == null)
        {
            return OutputStopped(_pendingOutput);
        }
        try
        {
            return _pendingSource.OutputProducerStopped;
        }
        catch (Exception)
        {
            return false;
        }
    }

    bool ReleasePendingStorage()
    {
        if (_capacityObservation?.Running == true || _pendingProducerUpdates != 0)
        {
            _reservationError = "Replay capacity observer closure is unconfirmed; storage remains reserved.";
            Report(_reservationError);
            return false;
        }
        if (_activeOutputObservation?.HasOwnedResources == true)
        {
            _reservationError = "Replay output observer closure is unconfirmed; storage remains reserved.";
            Report(_reservationError);
            return false;
        }
        if (_volumeReservationHeld)
        {
            try
            {
                _volumeReservations.Release(_volumeReservationOwner, acceptedWork: _saving);
            }
            catch (Exception ex) when (StorageFailure(ex))
            {
                _reservationError = "Replay storage release is unconfirmed: " + ex.Message;
                Report(_reservationError);
                return false;
            }
        }
        try
        {
            CloseDeferredNative();
        }
        catch (Exception error) when (StorageFailure(error) || error is ObjectDisposedException or AggregateException)
        {
            _reservationError = "Replay deferred native closure is unconfirmed: " + error.Message;
            Report(_reservationError);
            return false;
        }
        _volumeReservationHeld = false;
        _pendingAllocations.Clear();
        _pendingTarget = null;
        _pendingSnapshot = null;
        _pendingOutput = null;
        _pendingSource = null;
        _capacityObservation = null;
        _capacityQuiescing = false;
        _capacityRequireNext = false;
        _capacityObservedAt = 0;
        _capacityLastAttemptAt = _capacityLastPolicyAt = 0;
        _capacityRequiredPolicyAt = 0;
        _capacityTiming = null;
        _capacityLastTimedQuery = 0;
        _reservationError = null;
        return true;
    }

    Dictionary<string, long> PlanSnapshot(IReadOnlyList<Segment> selection, string extension, string snapshot,
        out ReplayVolumeCapacity target, Action service = null)
    {
        target = ReplayStorage.ValidateCapacity(_files.ObserveCapacity(snapshot));
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < selection.Count; i++)
        {
            service?.Invoke();
            var extent = ReplayStorage.Validate(_files.Observe(selection[i].Path));
            result.Add(Path.Combine(snapshot, i.ToString("D6") + extension),
                AllocationBytes(extent.Length, target.AllocationUnit));
        }
        long length = Encoding.UTF8.GetByteCount(ConcatText(selection, extension));
        result.Add(Path.Combine(snapshot, "concat.txt"), AllocationBytes(length, target.AllocationUnit));
        return result;
    }

    static List<Segment> ReadSourceSegments(Session session)
    {
        var info = session.Info;
        var segments = session.Source.ReadSegments();
        if (info.ExcludeInitialSegment)
        {
            segments.RemoveAll(s => Path.GetFileName(s.Path) == "chunk-000000000" + info.Extension);
        }
        return segments;
    }

    static List<Segment> ReadSegments(Session session)
    {
        try
        {
            return ReadSourceSegments(session);
        }
        catch (IOException)
        {
            return [];
        }
    }

    void ReserveCompleted(Session session, List<Segment> available)
    {
        if (!session.PendingEnd.HasValue)
        {
            return;
        }
        foreach (var segment in SelectInputs(session, available, session.PendingEnd.Value, session.Info.ReplaySeconds))
        {
            session.Reserved.TryAdd(segment.Path, segment);
            session.Pins.Add(segment.Path);
        }
    }

    static List<Segment> SelectInputs(Session session, List<Segment> available, double end, double seconds)
    {
        double context = session.Source.InputPrerollSeconds;
        if (!double.IsFinite(context) || context < 0 || context > 1)
        {
            throw new IOException("Replay input context is invalid.");
        }
        return ReplaySelection.Select(available, end, seconds + context);
    }

    internal ReplaySessionStatus GetStatus(ReplaySessionId id)
    {
        lock (_gate)
        {
            return ReadBuffer(id, onlyNewFootage: false);
        }
    }

    ReplaySessionStatus ReadBuffer(ReplaySessionId id, bool onlyNewFootage)
    {
        if (!_sessions.TryGetValue(id, out var session) || session.Retiring)
        {
            return default;
        }
        try
        {
            var segments = ReadSegments(session);
            if (session.BytesAt == 0 || _time.GetElapsedTime(session.BytesAt).TotalSeconds >= 1)
            {
                session.Bytes = Directory.GetFiles(session.Info.Directory, "chunk-*" + session.Info.Extension)
                    .Sum(path =>
                    {
                        try
                        {
                            return new FileInfo(path).Length;
                        }
                        catch (IOException)
                        {
                            // Maintenance can remove a chunk before the diagnostic size sample.
                            return 0L;
                        }
                    });
                session.BytesAt = _time.GetTimestamp();
            }
            if (segments.Count == 0)
            {
                return new(0, 0, session.Bytes);
            }
            double start = segments[0].Start, end = segments[^1].End;
            if (session.StoppedAtQpc.HasValue)
            {
                if (session.FrozenSourceEnd is not double frozen)
                {
                    return new(0, 0, session.Bytes);
                }
                if (session.VerifyRetainedBounds)
                {
                    start = ReplayHybridPlan.RetainedStart(start, session.Info.FramesPerSecond);
                }
                end = Math.Min(end, frozen);
            }

            // Stopped sources have a fixed tail. Live requests still resolve
            // against actual publication when their turn to export arrives.
            double eligibleStart = session.StoppedAtQpc.HasValue && onlyNewFootage &&
                session.PublishedEnd is double saved
                ? Math.Max(start, saved) : start;
            double Duration(double from) => Math.Clamp(end - from, 0, session.Info.ReplaySeconds);
            return new(Duration(start), Duration(eligibleStart), session.Bytes);
        }
        catch (IOException)
        {
            return default;
        }
        catch (UnauthorizedAccessException)
        {
            return default;
        }
    }

    internal void Maintain(ReplaySessionId id)
    {
        // Only finite checks opt in. Normal capture adds no timer/record allocation.
        var observed = MaintenanceObservedForChecks;
        ReplayMaintenanceTiming timing = observed == null ? null : new();
        long started = timing == null ? 0 : Stopwatch.GetTimestamp(), at = started;
        string phase = null;
        void Phase(string next)
        {
            if (timing == null)
            {
                return;
            }
            long now = Stopwatch.GetTimestamp();
            double elapsed = Stopwatch.GetElapsedTime(at, now).TotalMilliseconds;
            switch (phase)
            {
                case "capacity":
                    timing.Capacity = elapsed;
                    break;
                case "segments":
                    timing.Segments = elapsed;
                    break;
                case "reserve":
                    timing.Reserve = elapsed;
                    break;
                case "prune":
                    timing.Prune = elapsed;
                    break;
                case "lengths":
                    timing.Lengths = elapsed;
                    break;
                case "budget":
                    timing.Budget = elapsed;
                    break;
                case "health":
                    timing.Health = elapsed;
                    break;
            }
            phase = next;
            at = now;
        }
        lock (_gate)
        {
            if (timing != null)
            {
                timing.StartedQpc = started;
                timing.GateEnteredQpc = Stopwatch.GetTimestamp();
                timing.GateWait = Stopwatch.GetElapsedTime(started, timing.GateEnteredQpc).TotalMilliseconds;
                at = timing.GateEnteredQpc;
            }
            try
            {
                if (!_sessions.TryGetValue(id, out var session) || session.Retiring)
                {
                    return;
                }
                Phase("capacity");
                // Qualified output claims remain owned while the synchronous export
                // can grow. Unmeasured sources retain the existing maintenance path.
                if (_pendingOutput != null)
                {
                    RequireAcceptedCapacity(_pendingSnapshot, _pendingTarget);
                }
                Phase("segments");
                var segments = ReadSegments(session);
                Phase("reserve");
                // Reserve newly closed inputs even if the save task has not resumed.
                ReserveCompleted(session, segments);
                foreach (var job in _waiting)
                {
                    if (job.Session == session && job.ProtectionError == null)
                    {
                        try
                        {
                            job.Protect(segments, _files, holdFiles: true);
                        }
                        catch (Exception error) when (StorageFailure(error))
                        {
                            job.ProtectionError = error.Message;
                            session.RetainedPins.UnionWith(SelectInputs(session, segments, job.Interval.End,
                                job.Interval.Seconds).Select(s => s.Path));
                            session.PreserveEvidence = true;
                        }
                    }
                }
                session.History?.Offer(segments);
                Phase(null);
                if (segments.Count == 0)
                {
                    Phase("budget");
                    RequireBudget(_pendingAllocations);
                    Phase("health");
                    session.Source.CheckCaptureHealth(0);
                    Phase(null);
                    return;
                }
                double newest = segments[^1].End;
                if (newest < session.LastEnd)
                {
                    Phase("budget");
                    RequireBudget(_pendingAllocations);
                    Phase("health");
                    session.Source.CheckCaptureHealth(session.LastEnd);
                    Phase(null);
                    return;
                } // Partial rewrite.
                session.LastEnd = newest;
                Phase("prune");
                double threshold = newest - session.Info.ReplaySeconds - 10;
                string oldest = segments.First(s => s.End >= threshold).Path;
                session.History?.Trim(oldest);
                var pruningPins = new HashSet<string>(session.Pins, StringComparer.OrdinalIgnoreCase);
                pruningPins.UnionWith(session.RetainedPins);
                if (session.History != null)
                {
                    pruningPins.UnionWith(session.History.ActivePaths);
                }
                if (_activeJob?.Session == session)
                {
                    pruningPins.UnionWith(_activeJob.Readers.Keys);
                }
                foreach (var job in _waiting)
                {
                    if (job.Session == session)
                    {
                        pruningPins.UnionWith(job.Inputs.Keys);
                    }
                }
                if (RetainSourceNamespaceForQualificationChecks && session.PreserveEvidence)
                { /* Explicit bounded qualification retention; budgets/health still run below. */
                }
                else if (_useOwnedProductionFiles)
                {
                    if (Directory.GetFiles(session.Info.Directory, "chunk-*" + session.Info.Extension)
                        .Any(path => StringComparer.OrdinalIgnoreCase.Compare(path, oldest) < 0 &&
                            !pruningPins.Contains(path)))
                    {
                        Cleanup(() => ReplayCacheFileOperations.Prune(session.Info.Directory,
                            session.Info.Extension, oldest, pruningPins,
                            () => _nativeNamespaceChanged?.Invoke()), session.Info.Directory);
                    }
                }
                else
                {
                    foreach (string path in Directory.GetFiles(session.Info.Directory,
                        "chunk-*" + session.Info.Extension))
                    {
                        if (StringComparer.OrdinalIgnoreCase.Compare(path, oldest) < 0 &&
                            !pruningPins.Contains(path))
                        {
                            Cleanup(() => _files.DeleteFile(path), path);
                        }
                    }
                }
                Phase("lengths");
                long limit = (long)((session.Info.ReplaySeconds + 30) * session.Info.NominalBitsPerSecond / 8 * 1.5);
                // Pruning is finished. One fresh native inventory supplies both EOF
                // and physical allocation for this locked operation; no observation
                // crosses a write or survives into the next maintenance call.
                // Keep custom providers' Observe semantics and count each direct
                // chunk path, including unfinished chunks and hardlink aliases.
                var inventory = _useOwnedProductionFiles ? Inventory() : null;
                bool refreshBudget = false;
                if (Directory.GetFiles(session.Info.Directory, "chunk-*" + session.Info.Extension).Sum(p =>
                {
                    if (inventory != null && inventory.TryGetValue(Path.GetFullPath(p), out var extent))
                    {
                        return extent.Length;
                    }
                    // A newly discovered chunk must not be missing from budget
                    // accounting just because it appeared after the inventory.
                    refreshBudget = true;
                    return _files.Observe(p).Length;
                }) > limit)
                {
                    throw new ReplayCacheBudgetExceededException("Replay cache exceeded its byte limit. Increase the cache budget or change recording settings explicitly.");
                }
                Phase("budget");
                RequireBudget(_pendingAllocations, observed: refreshBudget ? null : inventory);
                Phase("health");
                session.Source.CheckCaptureHealth(newest);
                Phase(null);
            }
            catch (Exception error)
            {
                if (timing != null)
                {
                    timing.FailedPhase = phase;
                    Phase(null);
                    timing.Error = error.ToString();
                }
                throw;
            }
            finally
            {
                if (timing != null)
                {
                    timing.CompletedQpc = Stopwatch.GetTimestamp();
                    timing.Total = Stopwatch.GetElapsedTime(started, timing.CompletedQpc).TotalMilliseconds;
                    // Observer exceptions must not replace a storage/capture failure.
                    try
                    {
                        observed(timing);
                    }
                    catch when (timing.Error != null)
                    {
                    }
                }
            }
        }
    }
    internal Action<ReplayMaintenanceTiming> MaintenanceObservedForChecks;
    internal int? NativeSnapshotHandleCountForChecks => _snapshotInventory?.HandleCount;
    internal ReplayHistoryStatus CompletedHistoryStatusForChecks(ReplaySessionId id)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(id, out var session) ? session.History?.Status : null;
        }
    }
    internal bool ActiveOutputOwnsResourcesForChecks
    {
        get
        {
            lock (_gate)
            {
                return _activeOutputObservation?.HasOwnedResources == true;
            }
        }
    }
    internal bool AuthoritySessionOwnedForChecks
    {
        get
        {
            lock (_gate)
            {
                return _pendingAuthoritySession != null;
            }
        }
    }

    internal SaveSubmission TrySave(ReplaySessionId id, long triggerTimestamp,
        string destination) => TrySave(id, triggerTimestamp, destination, false);

    internal SaveSubmission TrySave(ReplaySessionId id, long triggerTimestamp, string destination, bool onlyNewFootage)
    {
        lock (_gate)
        {
            if (_closing)
            {
                return new("Recorder is stopping.", null);
            }
            if (_retainedNativeRequest != null)
            {
                return new("Previous replay file ownership is uncertain; restart only after its producers are stopped.",
                    null);
            }
            if (CapacityRejection() is { } rejection)
            {
                return new(rejection, null);
            }
            if (!ReleaseAbandonedWaiters())
            {
                return new("A waiting replay still owns a storage reservation.", null);
            }
            if (!_saving &&
                (_pendingSource != null || _pendingOutput != null || _volumeReservationHeld ||
                _activeOutputObservation != null || _pendingAuthoritySession != null))
            {
                if (!PendingProducerStopped())
                {
                    return new("Previous replay exporter cleanup is unconfirmed; retained storage remains reserved.",
                        null);
                }
                if (_activeOutputObservation != null)
                {
                    try
                    {
                        _activeOutputObservation.Dispose();
                        _activeOutputObservation = null;
                    }
                    catch (Exception error) when (StorageFailure(error))
                    {
                        return new("Previous replay output observer closure is unconfirmed: " + error.Message, null);
                    }
                }
                if (!ReleasePendingStorage())
                {
                    return new("Previous replay storage release is unconfirmed; retained claims block another save.",
                        null);
                }
                if (_pendingAuthoritySession != null)
                {
                    try
                    {
                        _pendingAuthoritySession.Dispose();
                        _pendingAuthoritySession = null;
                    }
                    catch (Exception error) when (StorageFailure(error))
                    {
                        return new("Previous authority closure is unconfirmed: " + error.Message, null);
                    }
                }
            }
            if (!_sessions.TryGetValue(id, out var session) || session.Retiring)
            {
                return new("The replay buffer is warming up or recovering.", null);
            }
            if (session.StoppedAtQpc.HasValue && !session.FrozenSourceEnd.HasValue)
            {
                return new("Wait for the completed footage to finish closing.", null);
            }
            double end = session.Source.SaveCutoffAt(triggerTimestamp);
            if (end <= 0)
            {
                return new("The replay buffer is warming up or recovering.", null);
            }
            var available = ReadSegments(session);
            // A source can stop producing frames before we observe its loss.
            // A new press after loss or Pause requests completed history.
            // Previously accepted requests retain their exact endpoints.
            if (session.StoppedAtQpc is long cutoffQpc && session.FrozenSourceEnd is double retainedEnd)
            {
                if (retainedEnd <= 0 || available.Count == 0)
                {
                    return new("No completed footage is available.", null);
                }
                double limit = Math.Min(available[^1].End, retainedEnd);
                if (triggerTimestamp < cutoffQpc && end > limit)
                {
                    return new("Capture stopped before the requested replay endpoint.", null);
                }
                end = Math.Min(end, limit);
            }
            // Admission, cutoff and the lifetime claim are atomic with retirement.
            string root = Path.GetFullPath(destination);
            string final = Path.Combine(root,
                "Replay-" + DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss-fff") + "-" + Guid.NewGuid().ToString("N")[..6] +
                ".mp4");
            string partial = final + ".partial.mp4";
            var request = new ReplayRequestInfo(Guid.NewGuid(), id.Value, triggerTimestamp, end, root)
            {
                OnlyNewFootage = onlyNewFootage,
                AfterSourceLoss = session.StoppedAtQpc is long stop && triggerTimestamp >= stop ? session.Loss : null,
                RequestedUtc = DateTimeOffset.UtcNow - Stopwatch.GetElapsedTime(triggerTimestamp)
            };
            string snapshot = Path.Combine(session.Info.Directory, "save-" + request.RequestId.ToString("N"));
            ReplayInterval intervalAtAdmission;
            long? readinessStarted = null, readinessCompleted = null;
            try
            {
                ReplayInterval RequestedInterval()
                {
                    var full = session.StoppedAtQpc is long stoppedAt && triggerTimestamp >= stoppedAt &&
                        session.VerifyRetainedBounds && available.Count > 0
                        ? ReplayHybridPlan.RetainedInterval(available.Min(s => s.Start), end,
                            session.Info.ReplaySeconds, session.Info.FramesPerSecond)
                        : ReplayInterval.AtRequest(available, end, session.Info.ReplaySeconds,
                            !session.StoppedAtQpc.HasValue && session.VerifyRetainedBounds
                                ? session.Info.FramesPerSecond : 0);
                    return onlyNewFootage ? full.Since(session.PublishedEnd) : full;
                }
                intervalAtAdmission = RequestedInterval();
                if (intervalAtAdmission.Seconds < MinimumSaveSeconds)
                {
                    return new("At least one second of new footage is required.", null);
                }
                var selection = SelectInputs(session, available, end, intervalAtAdmission.Seconds);
                var output = PlanOutput(session, selection, end, root, partial,
                    available.Count > 0 && available[^1].End >= end,
                    out var demand, out var binding, true, intervalAtAdmission.Start);
                if (demand.Readiness?.AwaitingCompletedTail == true && _volumeReservations != null)
                {
                    // This is one initial admission, atomic with retirement. No
                    // job, pins, allocation or ledger credit exist while waiting.
                    // Capture/manifest publication do not acquire this gate.
                    var original = binding;
                    string modelIdentity = demand.Readiness.ModelIdentity;
                    long started = Stopwatch.GetTimestamp();
                    readinessStarted = _time.GetTimestamp();
                    while (demand.Readiness?.AwaitingCompletedTail == true)
                    {
                        if (!_saving)
                        {
                            _outputDemand = demand;
                        }
                        if (session.Source.Stopped)
                        {
                            throw new IOException("Capture stopped before replay admission became ready.");
                        }
                        session.Source.CheckCaptureHealth(available[^1].End);
                        if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 200)
                        {
                            throw new IOException("Completed-segment metadata did not become eligible within the 200 ms admission deadline.");
                        }
                        Thread.Sleep(5);
                        if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 200)
                        {
                            throw new IOException("Completed-segment metadata did not become eligible within the 200 ms admission deadline.");
                        }
                        available = ReadSegments(session);
                        if (session.Source.Stopped)
                        {
                            throw new IOException("Capture stopped before replay admission became ready.");
                        }
                        if (RequestedInterval() != intervalAtAdmission)
                        {
                            throw new IOException("Requested replay history changed before admission became ready.");
                        }
                        session.Source.CheckCaptureHealth(available[^1].End);
                        selection = SelectInputs(session, available, end, intervalAtAdmission.Seconds);
                        output = PlanOutput(session, selection, end, root, partial, available[^1].End >= end,
                            out demand, out binding, true, intervalAtAdmission.Start);
                        if (demand.Readiness?.ModelIdentity != modelIdentity
                            || binding.ExporterIdentity != original.ExporterIdentity)
                        {
                            throw new IOException("Replay calibration or exporter changed before admission became ready.");
                        }
                        foreach (var input in original.Inputs)
                        {
                            if (!binding.Inputs.Contains(input))
                            {
                                throw new IOException("Completed replay input changed before admission became ready.");
                            }
                        }
                        if (session.Source.Stopped)
                        {
                            throw new IOException("Capture stopped before replay admission became ready.");
                        }
                        session.Source.CheckCaptureHealth(available[^1].End);
                        if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 200)
                        {
                            throw new IOException("Completed-segment metadata did not become eligible within the 200 ms admission deadline.");
                        }
                    }
                    readinessCompleted = _time.GetTimestamp();
                }
                var plan = PlanSnapshot(selection, session.Info.Extension, snapshot, out var target);
                ReserveOpenSnapshot(plan, snapshot, target, output);
                RequireBudget(plan, includeActive: _saving);
                var job = new ReplayJob(session, request, intervalAtAdmission, snapshot, final, plan, target, output,
                    new ReplaySaveTiming
                    {
                        Frequency = _time.TimestampFrequency,
                        Requested = triggerTimestamp,
                        AdmissionReadinessStarted = readinessStarted,
                        AdmissionReadinessCompleted = readinessCompleted
                    });
                bool queued = _saving;
                try
                {
                    job.Protect(available, _files, holdFiles: queued);
                }
                catch
                {
                    job.CloseReaders();
                    throw;
                }
                if (queued)
                {
                    try
                    {
                        ReserveWaiting(job);
                    }
                    catch
                    {
                        job.CloseReaders();
                        throw;
                    }
                    _waiting.Add(job);
                }
                else
                {
                    PrepareActive(job, wasWaiting: false);
                }
                job.Timing.Accepted = _time.GetTimestamp();
                session.Saves.Add(job.Completion.Task);
                if (!queued)
                {
                    Start(job);
                }
                return new(null, job.Completion.Task, demand, intervalAtAdmission)
                {
                    Request = request,
                    Queued = queued
                };
            }
            catch (Exception ex) when (StorageFailure(ex))
            {
                return new("Replay storage admission failed: " + ex.Message, null);
            }
        }
    }

    internal void PreserveSession(ReplaySessionId id)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(id, out var session))
            {
                session.PreserveEvidence = session.PreserveAllSnapshots = true;
            }
        }
    }

    internal Task StopWindowAcquisitionAsync(ReplaySessionId id, long lostAtQpc)
        => StopSourceAcquisitionAsync(id, lostAtQpc, ReplaySourceLoss.Window);

    internal Task StopSourceAcquisitionAsync(ReplaySessionId id, long cutoffQpc, ReplaySourceLoss? loss)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var session))
            {
                return Task.CompletedTask;
            }
            if (!session.StoppedAtQpc.HasValue)
            {
                session.Loss = loss;
                session.StoppedAtQpc = cutoffQpc;
            }
            return Stop(session);
        }
    }

    internal bool HasSourceLoss(ReplaySessionId id)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(id, out var session) && !session.Retiring && session.Loss.HasValue;
        }
    }

    internal bool HasConfirmedWindowHistory(ReplaySessionId id)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(id, out var session) && !session.Retiring &&
                session.Loss is ReplaySourceLoss.Window or ReplaySourceLoss.Interruption &&
                session.Confirmation == ReplayHistoryConfirmation.Available;
        }
    }

    // The supervisor confirms both producer absence and release of the
    // capture storage guard. Completing StopCapture alone proves neither.
    internal ReplayHistoryConfirmation ConfirmStoppedHistory(ReplaySessionId id)
    {
        Session session;
        double cutoff;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out session) || session.Retiring ||
                session.StoppedAtQpc is not long cutoffQpc || session.Stop?.IsCompletedSuccessfully != true ||
                !session.Source.Stopped)
            {
                throw new IOException("Capture has not finished closing.");
            }
            if (session.FrozenSourceEnd.HasValue)
            {
                return session.Confirmation;
            }
            cutoff = session.Source.SaveCutoffAt(cutoffQpc);
        }

        // This supervisor owns the stopped source until confirmation returns.
        // Never translate a failed read into proof of an empty recording.
        double frozen = 0;
        var result = ReplayHistoryConfirmation.Insufficient;
        try
        {
            var available = ReadStoppedSegments(session);
            if (available.Count > 0)
            {
                double start = available[0].Start;
                frozen = Math.Min(cutoff, available[^1].End);
                if (session.VerifyRetainedBounds)
                {
                    start = ReplayHybridPlan.RetainedStart(start, session.Info.FramesPerSecond);
                    frozen = Math.Min(frozen, VerifyTail(session, available));
                }
                if (frozen - start >= MinimumSaveSeconds)
                {
                    result = ReplayHistoryConfirmation.Available;
                }
            }
        }
        catch (Exception error) when (StorageFailure(error) ||
            error is NotSupportedException or OperationCanceledException)
        {
            Report("Completed capture could not be verified: " + error.Message);
            result = ReplayHistoryConfirmation.Unverified;
            frozen = 0;
        }
        lock (_gate)
        {
            if (session.Retiring || !_sessions.ContainsKey(id))
            {
                throw new IOException("The stopped recording is no longer available.");
            }
            if (!session.FrozenSourceEnd.HasValue)
            {
                session.FrozenSourceEnd = frozen;
                session.Confirmation = result;
                if (result == ReplayHistoryConfirmation.Unverified)
                {
                    session.PreserveEvidence = true;
                }
            }
            return session.Confirmation;
        }
    }

    static List<Segment> ReadStoppedSegments(Session session)
    {
        // Retry one failed open before sealing the result. A later status
        // poll must never reopen a boundary that failed confirmation.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var segments = ReadSourceSegments(session);
                if (session.LastEnd > 0 && (segments.Count == 0 || segments[^1].End < session.LastEnd))
                {
                    throw new IOException("Completed recording history is missing from its final manifest.");
                }
                return segments;
            }
            catch (IOException) when (attempt == 0)
            {
                continue;
            }
        }
    }

    double VerifyTail(Session session, List<Segment> available)
    {
        // A very short final row may have no AAC. Use the preceding
        // verified boundary only, never the unverified video end.
        try
        {
            return session.History.RetainedEnd(available[^1]);
        }
        catch (Exception error) when (available.Count > 1 &&
            (StorageFailure(error) || error is NotSupportedException or OperationCanceledException))
        {
            Report("Capture tail could not be verified: " + error.Message);
            return session.History.RetainedEnd(available[^2]);
        }
    }

    internal Task StopAcquisitionAsync(ReplaySessionId id)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(id, out var session) ? Stop(session) : Task.CompletedTask;
        }
    }

    Task Stop(Session session)
    {
        if (session.Stop != null)
        {
            return session.Stop;
        }
        // Freeze at request time, before asynchronous process draining.
        session.Source.FreezeAt(session.StoppedAtQpc ?? Stopwatch.GetTimestamp());
        return session.Stop = Task.Run(session.Source.StopCapture);
    }

    internal Task RetireSessionAsync(ReplaySessionId id)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var session))
            {
                return Task.CompletedTask;
            }
            if (session.Retirement != null)
            {
                return session.Retirement;
            }
            session.Retiring = true;
            Task stop = Stop(session);
            Task save = Task.WhenAll(session.Saves);
            return session.Retirement = Task.Run(async () =>
            {
                // Even a stop failure cannot permit disposal while export owns the job.
                try
                {
                    await Task.WhenAll(stop, save).ConfigureAwait(false);
                }
                finally
                {
                    try
                    {
                        session.History?.Dispose();
                    }
                    catch
                    {
                        session.PreserveEvidence = true;
                        throw;
                    }
                    finally
                    {
                        session.Source.Dispose();
                    }
                    lock (_gate)
                    {
                        // Only namespace removal and registration release share
                        // the inventory gate; resource waits/disposal stay above.
                        if (!session.PreserveEvidence && (_pendingSource != session.Source || PendingProducerStopped()))
                        {
                            Cleanup(() => _files.DeleteDirectory(session.Info.Directory), session.Info.Directory);
                            _sessions.Remove(id);
                        }
                    }
                }
            });
        }
    }

    internal Task CloseAsync()
    {
        lock (_gate)
        {
            if (_close != null)
            {
                return _close;
            }
            _closing = true;
            return _close = CloseResources(Task.WhenAll(_sessions.Keys.ToArray().Select(RetireSessionAsync)));
        }
    }

    async Task CloseResources(Task retirement)
    {
        Exception primary = null;
        var cleanup = new List<Exception>();
        try
        {
            await retirement.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            primary = error;
        }
        // Waiting for a read-only observer never owns the Cache stop lock.
        // A timeout keeps its authority session and claims, rather than inferring
        // closure from the already-finished source/export producer.
        if (_capacityObservation?.WaitForClosure(1000) == false)
        {
            cleanup.Add(new IOException("Replay capacity observer closure remains unconfirmed."));
        }
        lock (_gate)
        {
            if (!ReleaseAbandonedWaiters())
            {
                cleanup.Add(new IOException("A waiting replay still owns its storage reservation."));
            }
            try
            {
                _snapshotInventory?.Dispose();
            }
            catch (Exception error)
            {
                cleanup.Add(error);
            }
            bool stopped = PendingProducerStopped();
            if (_activeOutputObservation != null && stopped)
            {
                try
                {
                    _activeOutputObservation.Dispose();
                    _activeOutputObservation = null;
                }
                catch (Exception error)
                {
                    cleanup.Add(error);
                }
            }
            // A failed save may have retained claims until its producer and
            // observer actually stopped. Closing caches have no later TrySave
            // to retry that release. Never reclaim on an attempted close alone.
            if (stopped && cleanup.Count == 0 && _activeOutputObservation == null)
            {
                try
                {
                    if (!ReleasePendingStorage())
                    {
                        cleanup.Add(new IOException(_reservationError));
                    }
                }
                catch (Exception error)
                {
                    cleanup.Add(error);
                }
                if (cleanup.Count == 0 && _pendingAuthoritySession != null)
                {
                    try
                    {
                        _pendingAuthoritySession.Dispose();
                        _pendingAuthoritySession = null;
                    }
                    catch (Exception error)
                    {
                        cleanup.Add(error);
                    }
                }
            }
        }
        foreach (var error in cleanup)
        {
            Report("Replay shutdown cleanup failed: " + error);
        }
        if (primary != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
        }
        if (cleanup.Count != 0)
        {
            throw new AggregateException("Replay shutdown ownership cleanup is unconfirmed.", cleanup);
        }
    }

    public void Dispose()
    {
        CloseAsync().GetAwaiter().GetResult();
        lock (_gate)
        {
            _snapshotInventory?.Dispose();
        }
    }

    async Task<(string File, long Bytes, ReplayValidation Validation)> SaveAsync(Session session,
        ReplayInterval interval, string root, string snapshot, string final, string partial, ReplaySaveTiming timing)
    {
        lock (_gate)
        {
            _capacityTiming = timing.StorageChecks ??= new();
        }
        ReplayFiles saveFiles = _files;
        ReplayRootedFiles ownedFiles = null;
        ReplaySavePreparation preparation = null;
        ReplayCompletedHistory.Snapshot preparedInputs = null;
        ReplayExportRequest acceptedExport = null;
        ReplaySaveObservation<ReplayNativeExportScope.Snapshot> earlyObservation = null;
        Action phaseCheck = null;
        Action phaseChanged = null;
        void PumpPreparation() => preparation?.Pump();
        var job = _activeJob;
        void CheckPhase() => phaseCheck?.Invoke();
        void CheckPhaseAndPump()
        {
            PumpPreparation();
            CheckPhase();
            PumpPreparation();
        }
        void ProducerChanged(ReplayProducerProof proof)
        {
            bool persist;
            lock (_gate)
            {
                persist = _volumeReservationHeld;
                if (persist)
                {
                    _pendingProducerUpdates++;
                }
            }
            try
            {
                if (persist)
                {
                    _volumeReservations.SetProducer(_volumeReservationOwner, proof, acceptedWork: true);
                }
            }
            finally
            {
                if (persist)
                {
                    lock (_gate)
                    {
                        _pendingProducerUpdates--;
                    }
                }
            }
            lock (_gate)
            {
                if (_pendingSource != session.Source || !_saving)
                {
                    throw new OutputEvidenceInvalid("Replay producer seal lost accepted ownership; evidence is retained.");
                }
                phaseChanged?.Invoke();
            }
        }
        var info = session.Info;
        double end = interval.End;
        bool retainEvidence = false;
        bool published = false;
        bool canceled = false;
        bool snapshotCreated = false;
        bool preparationUncertain = false;
        bool namespaceObservationRegistered = false;
        IDisposable completedInputMetadata = null;
        bool preparationClosed = false;
        void ClosePreparation()
        {
            if (preparation == null || preparationClosed || preparationUncertain)
            {
                return;
            }
            try
            {
                preparation.Dispose();
                preparationClosed = true;
            }
            catch (Exception error)
            {
                preparationUncertain = true;
                retainEvidence = true;
                session.PreserveEvidence = true;
                ownedFiles?.RetainDependent(new object[] { preparation, completedInputMetadata, session.Source });
                _retainedNativeRequest = ownedFiles;
                Report("Staged preparation closure uncertain: " + error.Message);
            }
        }
        void CloseCompletedInputMetadata()
        {
            if (completedInputMetadata == null)
            {
                return;
            }
            using var trace = TraceStorage("CompletedInputMetadataClose");
            try
            {
                completedInputMetadata.Dispose();
                completedInputMetadata = null;
            }
            catch (Exception error)
            {
                trace?.Failed(error);
                throw;
            }
        }
        try
        {
            job.CheckCancellation();
            Segment candidate = null;
            if (_useOwnedProductionFiles && session.Source.SupportsOwnedExport &&
                session.Source.SupportsStagedPreparation)
            {
                lock (_gate)
                {
                    if (_pendingSource != session.Source || !_saving)
                    {
                        throw new OutputEvidenceInvalid("Staging lost the accepted request owner.");
                    }
                    // Unmeasured qualification training keeps the ordinary path.
                    // A capability alone is not an accepted scratch reservation.
                    if (_pendingOutput?.Demand.Scratch != null && _volumeReservationHeld &&
                        _pendingAuthoritySession != null)
                    {
                        candidate = session.Reserved.Values.SingleOrDefault(s => s.Start <= interval.Start &&
                            s.End > interval.Start);
                    }
                    if (ReplaySavePreparation.Candidate(info, interval, candidate) != null)
                    {
                        var inventory = Inventory();
                        if (!inventory.TryGetValue(candidate.Path, out var extent) || extent.Length > 8388608)
                        {
                            candidate = null;
                        }
                    }
                    else
                    {
                        candidate = null;
                    }
                }
            }
            if (candidate != null)
            {
                ownedFiles = new ReplayRootedFiles();
                saveFiles = ownedFiles;
                ownedFiles.Root(info.Directory);
                OwnedRequestCreatedForChecks?.Invoke(ownedFiles);
                ownedFiles.EnsureOutputRoot(root);
                bool ObserveEarlyGlobal()
                {
                    RequireBudget(_pendingAllocations);
                    try
                    {
                        RequireAcceptedCapacity(snapshot, _pendingTarget);
                    }
                    catch (ReplayVolumeReservationBusyException)
                    {
                        return false;
                    }
                    return true;
                }
                void ObserveEarlyConservative()
                {
                    var roots = _cacheDirectories == null ?
                        _sessions.Values.Select(s => s.Info.Directory).Where(Directory.Exists) :
                        ReplayCacheLocations.Existing(_cacheDirectories);
                    _ = ObserveOutputEvidence(_pendingOutput, ReplayStorage.InventoryNamespaces(roots, saveFiles));
                }
                timing.StorageChecks ??= new();
                earlyObservation = new(body =>
                {
                    lock (_gate)
                    {
                        body();
                    }
                }, () => preparation != null,
                    () =>
                    {
                        var observed = preparation.Observe();
                        _nativeSnapshot = observed;
                        try
                        {
                            _ = ObserveOutputEvidence(_pendingOutput, new Dictionary<string, ReplayNamespaceIdentity>());
                        }
                        finally
                        {
                            _nativeSnapshot = null;
                        }
                        return observed;
                    },
                    ObserveEarlyConservative,
                    observed =>
                    {
                        _nativeSnapshot = observed;
                        try
                        {
                            return ObserveEarlyGlobal();
                        }
                        finally
                        {
                            _nativeSnapshot = null;
                        }
                    },
                    ObserveEarlyGlobal, timing.StorageChecks, completedEvidenceAt: () => _capacityObservedAt);
                phaseCheck = () => earlyObservation.Check();
                phaseChanged = earlyObservation.MarkChanged;
                lock (_gate)
                {
                    _nativeNamespaceChanged = phaseChanged;
                    namespaceObservationRegistered = true;
                }
                earlyObservation.Check(true);
                session.Source.BeginPreparation(ownedFiles, interval, candidate, partial,
                    () =>
                    {
                        lock (_gate)
                        {
                            if (!_saving || _pendingSource != session.Source || _pendingOutput?.Partial != partial)
                            {
                                throw new OutputEvidenceInvalid("Staged launch lost accepted ownership.");
                            }
                        }
                    },
                    ProducerChanged, CheckPhase, owned => preparation = owned);
                earlyObservation.Check(true);
                PumpPreparation();
            }
            List<Segment> selection = null;
            long started = _time.GetTimestamp();
            while (_time.GetElapsedTime(started).TotalSeconds < 5)
            {
                // Once staging owns scratch, reach the request cleanup scope
                // before unwinding so its reservation and files close together.
                if (preparation == null)
                {
                    job.CheckCancellation();
                }
                lock (_gate)
                {
                    var available = ReadSegments(session);
                    ReserveCompleted(session, available);
                    // The bounded manifest may no longer list inputs reserved at
                    // admission. Keep their authoritative boundaries with the pins.
                    available = available.Concat(session.Reserved.Values).DistinctBy(s => s.Path,
                        StringComparer.OrdinalIgnoreCase).OrderBy(s => s.Start).ToList();
                    if (session.Source.Stopped && (available.Count == 0 || available[^1].End < end))
                    {
                        throw new OutputEvidenceInvalid("Capture stopped before the original requested replay endpoint; protected footage is retained.");
                    }
                    if (available.Count > 0 && available[^1].End >= end)
                    {
                        selection = SelectInputs(session, available, end, interval.Seconds);
                        if (selection.Count == 0)
                        {
                            throw new IOException("No replay frames are available yet.");
                        }
                        interval.RequireCoverage(selection);
                        session.PendingEnd = null;
                        selection = selection.Select(s => new Segment
                        {
                            Path = s.Path,
                            Start = s.Start,
                            End = s.End
                        }).ToList();
                        foreach (var segment in selection)
                        {
                            session.Pins.Add(segment.Path);
                        }
                        if (_reuseCompletedInputMetadata)
                        {
                            completedInputMetadata = _snapshotInventory.LeaseCompletedInputs(selection.Select(s => s.Path));
                        }
                        break;
                    }
                }
                if (preparation == null)
                {
                    await _waitForSegment().ConfigureAwait(false);
                }
                else
                {
                    var waiting = _waitForSegment();
                    ReplaySavePreparation.WaitForTail(waiting, _time, started, CheckPhaseAndPump,
                        () => session.Source.Diagnostics);
                }
            }
            if (selection == null)
            {
                throw new IOException("Capture did not finish the current segment in time. " +
                    session.Source.Diagnostics);
            }
            timing.TailClosed = _time.GetTimestamp();
            // Preserve the original tail deadline and overlap startup with it.
            // Materialization waits for the launch worker's job/ledger seal,
            // pumping guards outside the cache stop lock.
            preparation?.WaitForReady();
            timing.ProtectionStarted ??= _time.GetTimestamp();
            // Borrowing pinned history cannot allocate snapshot files. The accepted
            // observer already checks the live budget, claimed capacity and output.
            // Rebind the full claim once the selected inputs and output are known.
            void CheckHistoryCapacity()
            {
                if (preparation == null)
                {
                    job.CheckCancellation();
                }
                if (earlyObservation != null)
                {
                    CheckPhaseAndPump();
                }
                else
                {
                    lock (_gate)
                    {
                        RequireKnownInputCapacity(_pendingAllocations, snapshot, _pendingTarget);
                    }
                }
            }
            preparedInputs = session.History?.Acquire(selection, CheckHistoryCapacity);
            timing.PreparedOwnedInputs = preparedInputs?.Count ?? 0;
            lock (_gate)
            {
                var plan = PlanSnapshot(selection, info.Extension, snapshot, out var target, PumpPreparation);
                RequireTarget(_pendingTarget, target);
                var output = PlanOutput(session, selection, end, root, partial, true, out var demand, interval.Start);
                PumpPreparation();
                var rebindInventory = Inventory();
                RequireBudget(plan, observed: rebindInventory);
                RequireStorageCapacity(plan, snapshot, target, output, rebindInventory);
                _pendingAllocations = plan;
                _pendingOutput = output;
                _outputDemand = demand;
                if (_useOwnedProductionFiles && session.Source.SupportsOwnedExport)
                {
                    timing.StorageChecks ??= new();
                    var setupObservation = new ReplayStorageObservationGate(() =>
                    {
                        RequireKnownInputCapacity(_pendingAllocations, snapshot, _pendingTarget);
                        return true;
                    }, 100, ReplayStorageCoordinator.MaximumObservationGapMilliseconds, timing.StorageChecks,
                        error: message => new OutputEvidenceInvalid(message));
                    PumpPreparation();
                    setupObservation.CheckNow();
                    void CheckSetup()
                    {
                        if (preparation == null)
                        {
                            job.CheckCancellation();
                        }
                        // No payload is allocated while admitting these input
                        // capabilities. Use the already-bound budget and volume
                        // observer between full rebind and final admission.
                        // Running two independent inventory clocks here can
                        // make each scan immediately trigger the other.
                        if (earlyObservation != null)
                        {
                            CheckPhaseAndPump();
                        }
                        else
                        {
                            setupObservation.Check();
                        }
                    }
                    ownedFiles ??= new ReplayRootedFiles();
                    ownedFiles.Root(info.Directory);
                    if (preparation == null)
                    {
                        OwnedRequestCreatedForChecks?.Invoke(ownedFiles);
                    }
                    CheckSetup();
                    ownedFiles.EnsureOutputRoot(root);
                    CheckSetup();
                    var originalsInventory = Inventory();
                    CheckSetup();
                    for (int i = 0; i < selection.Count; i++)
                    {
                        CheckSetup();
                        var input = selection[i];
                        if (!originalsInventory.TryGetValue(input.Path, out var expected))
                        {
                            throw new OutputEvidenceInvalid("Completed source is absent from the fresh protection inventory.");
                        }
                        if (preparedInputs?.Contains(input.Path) == true)
                        {
                            ownedFiles.AdmitPreparedInput(input.Path, expected, preparedInputs);
                        }
                        else
                        {
                            ownedFiles.Admit(input.Path, expected, false);
                        }
                        CheckSetup();
                    }
                    setupObservation.CheckNow();
                    saveFiles = ownedFiles;
                }
            }
            CheckPhaseAndPump();
            saveFiles.CreateDirectory(snapshot);
            snapshotCreated = true;
            var originals = selection.Select(s => s.Path).ToArray();
            timing.ProtectionStarted ??= _time.GetTimestamp();
            try
            {
                // Slow copies never hold the cache lock. Pruning honors every pin.
                long snapshotObserved = Stopwatch.GetTimestamp();
                for (int i = 0; i < selection.Count; i++)
                {
                    if (preparation == null)
                    {
                        job.CheckCancellation();
                    }
                    if (preparation != null)
                    {
                        CheckPhaseAndPump();
                    }
                    string copy = Path.Combine(snapshot, i.ToString("D6") + info.Extension);
                    if (preparedInputs?.Contains(originals[i]) == true)
                    {
                        lock (_gate)
                        {
                            _pendingAllocations.Remove(copy);
                        }
                        continue; // Stable original pathname remains pinned by the accepted owner.
                    }
                    if (i == 0 || Stopwatch.GetElapsedTime(snapshotObserved).TotalMilliseconds >= 200)
                    {
                        lock (_gate)
                        {
                            RequireKnownInputCapacity(_pendingAllocations, snapshot, _pendingTarget);
                        }
                        snapshotObserved = Stopwatch.GetTimestamp();
                    }
                    long linkStarted = _time.GetTimestamp();
                    bool linked = saveFiles.TryHardLink(copy, originals[i]);
                    timing.HardLinkMilliseconds += _time.GetElapsedTime(linkStarted).TotalMilliseconds;
                    if (linked)
                    {
                        timing.HardLinkedInputs++;
                    }
                    if (!linked)
                    {
                        lock (_gate)
                        {
                            // Copy growth still needs a fresh observation before
                            // every copy, including a failed hard-link fallback.
                            RequireKnownInputCapacity(_pendingAllocations, snapshot, _pendingTarget);
                            var plan = new Dictionary<string, long>(_pendingAllocations,
                                StringComparer.OrdinalIgnoreCase);
                            plan[copy] = AllocationBytes(ReplayStorage.Validate(saveFiles.Observe(originals[i])).Length,
                                _pendingTarget.AllocationUnit);
                            var inventory = Inventory();
                            RequireBudget(plan, observed: inventory);
                            RequireStorageCapacity(plan, snapshot, _pendingTarget, _pendingOutput, inventory);
                            _pendingAllocations = plan;
                        }
                        long copyStarted = _time.GetTimestamp();
                        saveFiles.Copy(originals[i], copy);
                        timing.CopyMilliseconds += _time.GetElapsedTime(copyStarted).TotalMilliseconds;
                        timing.CopiedInputs++;
                        lock (_gate)
                        {
                            RequireKnownInputCapacity(_pendingAllocations, snapshot, _pendingTarget);
                        }
                        snapshotObserved = Stopwatch.GetTimestamp();
                    }
                    lock (_gate)
                    {
                        // A successful hard link allocates no second payload.
                        // Discharge its copy claim; periodic/final observations
                        // still account real inventory and concurrent disk use.
                        _pendingAllocations.Remove(copy);
                    }
                    selection[i].Path = copy;
                }
            }
            finally
            {
                lock (_gate)
                {
                    job.CloseReaders();
                    if (preparedInputs == null)
                    {
                        session.Pins.Clear();
                        session.Reserved.Clear();
                    }
                }
            }
            saveFiles.CreateDirectory(root);
            string concat = Path.Combine(snapshot, "concat.txt");
            lock (_gate)
            {
                PumpPreparation();
                var inventory = Inventory();
                RequireBudget(_pendingAllocations, observed: inventory);
                RequireStorageCapacity(_pendingAllocations, snapshot, _pendingTarget, _pendingOutput, inventory);
            }
            PumpPreparation();
            string concatText = ConcatText(selection, info.Extension);
            if (_pendingOutput != null &&
                Encoding.UTF8.GetByteCount(concatText) > _pendingOutput.Demand.ConcatMaximumBytes)
            {
                throw new OutputEvidenceInvalid("Replay concat metadata exceeds its reserved reference envelope.");
            }
            saveFiles.WriteText(concat, concatText);
            lock (_gate)
            {
                _pendingAllocations.Remove(concat);
            }
            var exportInputs = new ReplayOutputInput[selection.Count];
            for (int i = 0; i < selection.Count; i++)
            {
                PumpPreparation();
                var segment = selection[i];
                exportInputs[i] = new(segment.Path, segment.Start, segment.End,
                    ReplayStorage.Validate(saveFiles.Observe(segment.Path)));
            }
            var exportRequest = new ReplayExportRequest(info, interval, Array.AsReadOnly(exportInputs), concat, partial,
                timing);
            acceptedExport = exportRequest;
            exportRequest.PreparedInputs = preparedInputs;
            exportRequest.Preparation = preparation;
            exportRequest.ConcatSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(concatText)));
            if (saveFiles is ReplayRootedFiles rooted)
            {
                if (rooted.Active != null)
                {
                    throw new OutputEvidenceInvalid("Prior native request still owns uncertain resources.");
                }
                exportRequest.NativeFiles = rooted.Active = new(rooted, exportRequest);
                preparation?.BindRequest(exportRequest);
            }
            try
            {
                lock (_gate)
                {
                    // Copies have new file identities. Bind the evidence to the
                    // actual immutable snapshot consumed by this export.
                    var output = PlanOutput(session, selection, end, root, partial, true, out var demand,
                        interval.Start);
                    _snapshotInventory?.Seal(snapshot);
                    PumpPreparation();
                    RequireStorageCapacity(_pendingAllocations, snapshot, _pendingTarget, output);
                    _pendingOutput = output;
                    _outputDemand = demand;
                    if (_useRequestAuthority && _volumeReservations != null && output != null &&
                        exportRequest.NativeFiles != null)
                    {
                        exportRequest.NativeFiles.RegisterReservationObservation(_volumeReservations,
                            _volumeReservationOwner,
                            demand.PeakAllocatedBytes - (demand.Scratch?.Total ?? 0));
                    }
                    if (saveFiles is not ReplayRootedFiles && _reuseActiveOutputMetadata && output != null)
                    {
                        if (_activeOutputObservation != null)
                        {
                            throw new OutputEvidenceInvalid("Previous output observer still owns accepted work.");
                        }
                        _activeOutputObservation = new(saveFiles, partial);
                        ActiveOutputCreatedForChecks?.Invoke(_activeOutputObservation);
                    }
                }
                timing.StorageChecks ??= new();
                bool ObserveExportStorage()
                {
                    using var trace = TraceStorage("FullObservation");
                    try
                    {
                        trace?.Phase("Capacity");
                        try
                        {
                            RequireAcceptedCapacity(snapshot, _pendingTarget);
                        }
                        catch (ReplayVolumeReservationBusyException)
                        {
                            return false;
                        }
                        return true;
                    }
                    catch (Exception error)
                    {
                        trace?.Failed(error);
                        throw;
                    }
                }
                var storageObservation = new ReplayStorageObservationGate(ObserveExportStorage, 100,
                    ReplayStorageCoordinator.MaximumObservationGapMilliseconds, timing.StorageChecks,
                    error: message => new OutputEvidenceInvalid(message),
                    completedEvidenceAt: () => _capacityObservedAt);
                void ConservativeLocal()
                {
                    var roots = _cacheDirectories == null ?
                        _sessions.Values.Select(s => s.Info.Directory).Where(Directory.Exists) :
                        ReplayCacheLocations.Existing(_cacheDirectories);
                    _ = ObserveOutputEvidence(_pendingOutput, ReplayStorage.InventoryNamespaces(roots, saveFiles));
                }
                ReplaySaveObservation<ReplayNativeExportScope.Snapshot> nativeObservation = null;
                if (exportRequest.NativeFiles != null)
                {
                    nativeObservation = new(body =>
                    {
                        lock (_gate)
                        {
                            body();
                        }
                    }, () => exportRequest.NativeFiles.Eligible,
                        () =>
                        {
                            var snapshot = exportRequest.NativeFiles.Observe();
                            _nativeSnapshot = snapshot;
                            try
                            {
                                _ = ObserveOutputEvidence(_pendingOutput,
                                    new Dictionary<string, ReplayNamespaceIdentity>());
                            }
                            finally
                            {
                                _nativeSnapshot = null;
                            }
                            return snapshot;
                        },
                        ConservativeLocal,
                        snapshot =>
                        {
                            _nativeSnapshot = snapshot;
                            try
                            {
                                return ObserveExportStorage();
                            }
                            finally
                            {
                                _nativeSnapshot = null;
                            }
                        },
                        ObserveExportStorage, timing.StorageChecks, completedEvidenceAt: () => _capacityObservedAt);
                }
                if (nativeObservation != null)
                {
                    lock (_gate)
                    {
                        _nativeNamespaceChanged = nativeObservation.MarkChanged;
                        namespaceObservationRegistered = true;
                    }
                }
                void CheckExportStorageCore(bool force)
                {
                    if (_pendingOutput == null && !_volumeReservationHeld)
                    {
                        return;
                    }
                    long waitStarted = Stopwatch.GetTimestamp();
                    lock (_gate)
                    {
                        using var trace = TraceStorage(force ? "ForcedCallback" : "Callback", waitStarted);
                        try
                        {
                            trace?.AddPhase("GateWait", waitStarted, Stopwatch.GetTimestamp());
                            double wait = Stopwatch.GetElapsedTime(waitStarted).TotalMilliseconds;
                            timing.StorageChecks.GateWaitMilliseconds += wait;
                            timing.StorageChecks.MaximumGateWaitMilliseconds = Math.Max(timing.StorageChecks.MaximumGateWaitMilliseconds, wait);
                            if (nativeObservation != null)
                            {
                                try
                                {
                                    nativeObservation.Check(force);
                                }
                                catch (Exception error) when (StorageFailure(error))
                                {
                                    throw new OutputEvidenceInvalid("Native replay observation failed; evidence is retained: " + error.Message);
                                }
                                return;
                            }
                            storageObservation.RequireFreshness();
                            trace?.Phase("Namespace");
                            // Namespace/identity/peak checks remain per callback.
                            // Enumeration identities never supply allocation credit.
                            long started = Stopwatch.GetTimestamp();
                            try
                            {
                                if (_pendingOutput != null)
                                {
                                    var roots = _cacheDirectories == null
                                        ? _sessions.Values.Select(s => s.Info.Directory).Where(Directory.Exists)
                                        : ReplayCacheLocations.Existing(_cacheDirectories);
                                    var namespaces = ReplayStorage.InventoryNamespaces(roots, saveFiles);
                                    _ = ObserveOutputEvidence(_pendingOutput, namespaces);
                                }
                            }
                            catch (Exception error) when (StorageFailure(error) && error is not OutputEvidenceInvalid)
                            {
                                throw new OutputEvidenceInvalid("Replay namespace observation is uncertain; output and snapshot are retained: " + error.Message);
                            }
                            finally
                            {
                                double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                                timing.StorageChecks.NamespaceMilliseconds += elapsed;
                                timing.StorageChecks.MaximumNamespaceMilliseconds = Math.Max(timing.StorageChecks.MaximumNamespaceMilliseconds, elapsed);
                            }
                            trace?.Phase("ObservationGate");
                            if (force)
                            {
                                storageObservation.CheckNow();
                            }
                            else
                            {
                                storageObservation.Check();
                            }
                        }
                        catch (Exception error)
                        {
                            trace?.Failed(error);
                            throw;
                        }
                    }
                }
                void CheckExportStorage()
                {
                    PumpPreparation();
                    CheckExportStorageCore(false);
                    PumpPreparation();
                    if (!exportRequest.ClosingProducers)
                    {
                        job.CheckCancellation();
                    }
                }
                void CheckExportStorageNow() => CheckExportStorageCore(true);
                exportRequest.NativeFiles?.BindBarrier(CheckExportStorageNow);
                PumpPreparation();
                if (earlyObservation != null)
                {
                    earlyObservation.Check(true);
                }
                PumpPreparation();
                CheckExportStorageNow();
                earlyObservation?.RequireFreshness();
                phaseCheck = () => CheckExportStorageCore(false);
                phaseChanged = () =>
                {
                    if (nativeObservation != null)
                    {
                        nativeObservation.MarkChanged();
                    }
                    else
                    {
                        storageObservation.MarkChanged();
                    }
                };
                timing.Protected = _time.GetTimestamp();
                bool fallbackMaterializationStarted = false;
                if (preparedInputs != null)
                {
                    exportRequest.MaterializePreparedFallback = () =>
                    {
                        if (fallbackMaterializationStarted)
                        {
                            throw new IOException("Prepared fallback materialization is single-use.");
                        }
                        fallbackMaterializationStarted = true;
                        long started = Stopwatch.GetTimestamp();
                        try
                        {
                            for (int n = 0; n < originals.Length; n++)
                            {
                                if (!preparedInputs.Contains(originals[n]))
                                {
                                    continue;
                                }
                                CheckExportStorage();
                                string copy = Path.Combine(snapshot, n.ToString("D6") + info.Extension);
                                var sourceExtent = preparedInputs.Extent(originals[n]);
                                lock (_gate)
                                {
                                    var plan = new Dictionary<string, long>(_pendingAllocations,
                                        StringComparer.OrdinalIgnoreCase)
                                    {
                                        [copy] = AllocationBytes(sourceExtent.Length, _pendingTarget.AllocationUnit)
                                    };
                                    RequireBudget(plan);
                                    RequireStorageCapacity(plan, snapshot, _pendingTarget, _pendingOutput);
                                    _pendingAllocations = plan;
                                }
                                bool linked = saveFiles.TryHardLink(copy, originals[n]);
                                if (linked)
                                {
                                    timing.HardLinkedInputs++;
                                }
                                else
                                {
                                    saveFiles.Copy(originals[n], copy);
                                    timing.CopiedInputs++;
                                }
                                var alias = exportRequest.NativeFiles.OpenInput(copy,
                                    exportRequest.NativeFiles.Extent(copy), true);
                                exportRequest.SourceProtection.Add(alias);
                                exportRequest.Closure.SourceOpened();
                                if (!linked)
                                {
                                    using var original = exportRequest.NativeFiles.OpenInput(originals[n], sourceExtent,
                                        true);
                                    // This is fallback-only copy evidence. Neither
                                    // cached index bytes nor path equality prove it.
                                    byte[] Hash(Stream source)
                                    {
                                        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                                        byte[] block = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
                                        var guard = new ReplayPlanningGuard(CheckExportStorage);
                                        long total = 0;
                                        try
                                        {
                                            guard.CheckNow();
                                            int read;
                                            while ((read = source.Read(block, 0, block.Length)) != 0)
                                            {
                                                hash.AppendData(block, 0, read);
                                                total = checked(total + read);
                                                if (total > sourceExtent.Length)
                                                {
                                                    throw new IOException("Prepared fallback copy grew.");
                                                }
                                                guard.Check();
                                            }
                                            guard.CheckNow();
                                            if (total != sourceExtent.Length)
                                            {
                                                throw new IOException("Prepared fallback copy was truncated.");
                                            }
                                            return hash.GetHashAndReset();
                                        }
                                        finally
                                        {
                                            System.Buffers.ArrayPool<byte>.Shared.Return(block);
                                        }
                                    }
                                    byte[] expected = Hash(original);
                                    byte[] actual = Hash(alias);
                                    if (!expected.AsSpan().SequenceEqual(actual))
                                    {
                                        throw new IOException("Prepared fallback copy differs from its owned source.");
                                    }
                                    alias.Position = 0;
                                }
                                lock (_gate)
                                {
                                    _pendingAllocations.Remove(copy);
                                }
                                timing.PreparedFallbackInputs++;
                                phaseChanged?.Invoke();
                                CheckExportStorage();
                            }
                        }
                        finally
                        {
                            timing.PreparedFallbackMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        }
                    };
                }
                timing.ExportStarted = _time.GetTimestamp();
                job.CheckCancellation();
                try
                {
                    session.Source.Export(exportRequest, snapshot, ProducerChanged, CheckExportStorage);
                }
                catch (ReplayRequestCanceledException)
                {
                    // A canceled managed writer still owns an unpublished partial.
                    // Inspect ownership here, after the exporter finally blocks
                    // have joined the readers and released the producer lifetime.
                    if (exportRequest.ManagedMux is { Closed: true } && PendingProducerStopped())
                    {
                        exportRequest.NativeFiles?.CompleteExport();
                    }
                    throw;
                }
                if (exportRequest.NativeFiles != null)
                {
                    exportRequest.NativeFiles.CompleteExport();
                    exportRequest.NativeFiles.AttachLease();
                }
                timing.ExportCompleted = _time.GetTimestamp();
                job.CheckCancellation();
                if (_useRequestAuthority && completedInputMetadata != null)
                {
                    if (!PendingProducerStopped() || !exportRequest.Closure.SourcesClosed ||
                        !exportRequest.IndexReaders.Joined || !exportRequest.FallbackIndexReaders.Joined
                        || !exportRequest.PacketReaders.Joined ||
                            exportRequest.NativeFiles != null && !exportRequest.NativeFiles.CanDispose)
                    {
                        throw new IOException("Source readers have not joined before metadata handoff.");
                    }
                    lock (_gate)
                    {
                        CloseCompletedInputMetadata();
                    }
                }
                CheckExportStorageNow();
                if (!PendingProducerStopped())
                {
                    throw new IOException("Replay exporter cleanup is unconfirmed; output and inputs are retained.");
                }
                if (_pendingOutput != null)
                {
                    lock (_gate)
                    {
                        RequireKnownInputCapacity(_pendingAllocations, snapshot, _pendingTarget);
                    }
                }
                if (!File.Exists(partial) || new FileInfo(partial).Length < 1000)
                {
                    throw new IOException("Replay save failed: output is missing or incomplete.");
                }
                timing.ValidationStarted = _time.GetTimestamp();
                var validation = session.Source.ValidateOutput(exportRequest, ProducerChanged, CheckExportStorage);
                job.CheckCancellation();
                exportRequest.NativeFiles?.BindDecodedPublication(exportRequest.ValidatedOutput);
                timing.ValidationCompleted = _time.GetTimestamp();
                if ((ReplaySaveExport.IsHybridRecipe(exportRequest.Recipe) ||
                    exportRequest.Recipe == ReplayExactExport.Recipe)
                    && exportRequest.ValidatedOutput == null)
                {
                    throw new IOException("Replay validation did not retain its checked-output publication lease.");
                }
                CheckExportStorageNow();
                if (!PendingProducerStopped())
                {
                    throw new IOException("Replay validator cleanup is unconfirmed; output and inputs are retained.");
                }
                if (_activeOutputObservation != null)
                {
                    timing.OutputObserverCloseStarted = _time.GetTimestamp();
                    lock (_gate)
                    {
                        _activeOutputObservation.Complete(exportRequest.ValidatedOutput);
                    }
                    timing.OutputObserverCloseCompleted = _time.GetTimestamp();
                    CheckExportStorageNow(); // Fresh actual allocation AFTER observer closure.
                }
                if (completedInputMetadata != null)
                {
                    // Close the experimental observer before the publication
                    // point, then refresh actual storage after those closes.
                    lock (_gate)
                    {
                        CloseCompletedInputMetadata();
                    }
                    CheckExportStorageNow();
                }
                long bytes = new FileInfo(partial).Length;
                // Join the one read-only capacity query before releasing its
                // authority session/claims or mutating publication paths. While
                // waiting, normal callbacks retain their original cover/deadline.
                _capacityQuiescing = true;
                while (_capacityObservation?.Running == true)
                {
                    CheckExportStorageNow();
                    // Staged capabilities must close on their original Save
                    // owner. This Save already runs off the UI thread; keep
                    // bounded capacity waits outside the cache gate without
                    // moving its final publication/cleanup to another thread.
                    if (preparation != null)
                    {
                        Thread.Sleep(5);
                    }
                    else
                    {
                        await (CapacityDelayForChecks?.Invoke() ?? Task.Delay(5)).ConfigureAwait(false);
                    }
                }
                CheckExportStorageNow();
                // Recheck the final immutable binding and current qualification,
                // even for a save completed inside one sampling interval.
                long requiredPolicyAt = Stopwatch.GetTimestamp();
                _capacityRequiredPolicyAt = requiredPolicyAt;
                _capacityQuiescing = false;
                if (_volumeReservations != null && _volumeReservationHeld)
                {
                    while (_capacityLastPolicyAt < requiredPolicyAt)
                    {
                        _capacityRequireNext = true;
                        CheckExportStorageNow();
                        if (preparation != null)
                        {
                            Thread.Sleep(5);
                        }
                        else
                        {
                            await (CapacityDelayForChecks?.Invoke() ?? Task.Delay(5)).ConfigureAwait(false);
                        }
                    }
                }
                _capacityQuiescing = true;
                _capacityRequiredPolicyAt = 0;
                // Export/finalization is over. End durable growth ownership before
                // rename/cleanup can remove paths another profile still validates.
                // If release fails, retain inspectable inputs/partial and report
                // failure before publication, never a successful moved stale claim.
                bool requiresPublicationFreshness = _useRequestAuthority &&
                    (_pendingOutput != null || _volumeReservationHeld);
                timing.ReleaseStarted = _time.GetTimestamp();
                if (_volumeReservationHeld || _pendingOutput != null)
                {
                    lock (_gate)
                    {
                        if (!ReleasePendingStorage())
                        {
                            throw new OutputEvidenceInvalid("Replay storage release failed before publication; partial output and snapshot are retained.");
                        }
                    }
                }
                if (_pendingAuthoritySession != null)
                {
                    lock (_gate)
                    {
                        if (!PendingProducerStopped())
                        {
                            throw new OutputEvidenceInvalid("Authority session still has a producer before publication.");
                        }
                        _pendingAuthoritySession.Dispose();
                        _pendingAuthoritySession = null;
                    }
                }
                if (requiresPublicationFreshness)
                {
                    exportRequest.RequirePublicationFreshness = nativeObservation != null
                        ? nativeObservation.RequireFreshness : storageObservation.RequireFreshness;
                    exportRequest.RequirePublicationFreshness();
                }
                timing.Released = _time.GetTimestamp();
                timing.PublicationStarted = _time.GetTimestamp();
                // Prepare diagnostics before the success point; no allocation
                // or new failure decision may reverse an already-published file.
                var identityBoundValidation = exportRequest.ValidatedOutput == null ? validation : validation with
                {
                    PublicationIdentityBound = true
                };
                var requireFreshness = exportRequest.RequirePublicationFreshness;
                exportRequest.RequirePublicationFreshness = () =>
                {
                    requireFreshness?.Invoke();
                    job.BeginPublication();
                };
                try
                {
                    if (saveFiles is ReplayRootedFiles)
                    {
                        lock (_gate)
                        {
                            if (SerializeNamespaceMutationForChecks == null)
                            {
                                saveFiles.Publish(exportRequest, final);
                            }
                            else
                            {
                                SerializeNamespaceMutationForChecks(() => saveFiles.Publish(exportRequest, final));
                            }
                        }
                    }
                    else
                    {
                        saveFiles.Publish(exportRequest, final);
                    }
                }
                catch (Exception error) when (exportRequest.ValidatedOutput != null &&
                    error is not ReplayRequestCanceledException)
                {
                    // A changed namespace may contain another owner's file.
                    // Retain the checked object and current paths for review;
                    // ordinary partial cleanup must not unlink a substitute.
                    throw new OutputEvidenceInvalid("Validated replay publication failed; output identities are retained: " + error.Message);
                }
                session.Published(end);
                published = true;
                timing.Published = _time.GetTimestamp();
                if (exportRequest.ValidatedOutput?.Published == true)
                {
                    validation = identityBoundValidation;
                }
                // Publication is the success point. Logging/cleanup must not reverse it.
                Report("Saved " + final + "; requested end=" + end.ToString(CultureInfo.InvariantCulture));
                return (final, bytes, validation);
            }
            catch (Exception ex) when (RequiresSaveEvidenceRetention(ex))
            {
                retainEvidence = true;
                throw;
            }
            finally
            {
                // A failure before the exporter takes ownership leaves the staged
                // encoder waiting for input. Join it outside the cache gate while
                // the reservation and its boundary observer are still active.
                if (exportRequest.SourceProtection == null && preparation is { Joined: false })
                {
                    try
                    {
                        preparation.Cancel();
                    }
                    catch (Exception error)
                    {
                        retainEvidence = true;
                        session.PreserveEvidence = true;
                        Report("Staged replay abort failed: " + error.Message);
                    }
                }
                bool mayCloseNativeObservers = true;
                bool deferredKnownClose = false;
                if (exportRequest.NativeFiles?.HasReservationObservation == true && _volumeReservationHeld)
                {
                    lock (_gate)
                    {
                        bool stopped = PendingProducerStopped() && exportRequest.NativeFiles.CanDispose;
                        mayCloseNativeObservers = stopped && ReleasePendingStorage();
                        if (stopped && !mayCloseNativeObservers)
                        {
                            _deferredNativeClose = new(exportRequest, _pendingSource, (ReplayRootedFiles)saveFiles,
                                ReferenceEquals(ownedFiles, saveFiles), _volumeReservationOwner);
                            deferredKnownClose = true;
                        }
                    }
                    if (!mayCloseNativeObservers)
                    {
                        retainEvidence = true;
                        session.PreserveEvidence = true;
                    }
                }
                // Custom/unmeasured paths have no output observer. Their
                // partial-file cleanup must remain independent of a concurrent
                // snapshot inventory holding the cache gate.
                if (_activeOutputObservation != null)
                {
                    lock (_gate)
                    {
                        if (_activeOutputObservation != null && PendingProducerStopped())
                        {
                            try
                            {
                                _activeOutputObservation.Dispose();
                                _activeOutputObservation = null;
                            }
                            catch (Exception error)
                            {
                                retainEvidence = true;
                                session.PreserveEvidence = true;
                                Report("Replay output metadata observer cleanup failed: " + error.Message);
                            }
                        }
                    }
                }
                if (exportRequest.ValidatedOutput != null && mayCloseNativeObservers)
                {
                    timing.ValidationLeaseCloseStarted = _time.GetTimestamp();
                    try
                    {
                        exportRequest.ValidatedOutput.Dispose();
                    }
                    catch (Exception error)
                    {
                        retainEvidence = true;
                        session.PreserveEvidence = true;
                        Report("Replay checked lease closure uncertain: " + error.Message);
                    }
                    finally
                    {
                        timing.ValidationLeaseCloseCompleted = _time.GetTimestamp();
                    }
                }
                if (exportRequest.NativeFiles != null)
                {
                    if (mayCloseNativeObservers && PendingProducerStopped() && exportRequest.NativeFiles.CanDispose)
                    {
                        try
                        {
                            exportRequest.NativeFiles.Dispose();
                        }
                        catch (Exception error)
                        {
                            retainEvidence = true;
                            session.PreserveEvidence = true;
                            Report("Native scope closure uncertain: " + error.Message);
                        }
                    }
                    else
                    {
                        if (!deferredKnownClose)
                        {
                            exportRequest.NativeFiles.RetainUncertain();
                        }
                        retainEvidence = true;
                        session.PreserveEvidence = true;
                    }
                }
                // Detach actual registrations under the gate. A custom path
                // without one must keep partial cleanup independent of inventory.
                if (namespaceObservationRegistered)
                {
                    lock (_gate)
                    {
                        _nativeNamespaceChanged = null;
                    }
                }
                if (saveFiles is ReplayRootedFiles nativeFiles && exportRequest.NativeFiles.Closed)
                {
                    nativeFiles.Active = null;
                }
                // An aborted feed still holds its untransferred boundary observer.
                // Close it after ledger release and before deleting owned scratch.
                if (!retainEvidence && PendingProducerStopped())
                {
                    ClosePreparation();
                }
                if (!retainEvidence && PendingProducerStopped())
                {
                    if (!Cleanup(() => saveFiles.DeleteFile(partial), partial))
                    {
                        retainEvidence = true;
                        session.PreserveEvidence = true;
                    }
                    if (exportRequest.OwnWorkDirectory &&
                        !Cleanup(() => saveFiles.DeleteDirectory(exportRequest.WorkDirectory, exportRequest.Partial),
                        exportRequest.WorkDirectory))
                    {
                        retainEvidence = true;
                        session.PreserveEvidence = true;
                    }
                }
            }
        }
        catch (ReplayRequestCanceledException)
        {
            canceled = true;
            throw;
        }
        catch (Exception ex) when (RequiresSaveEvidenceRetention(ex))
        {
            // A durable holder can still name these paths after a failed update
            // or release. Do not turn a local failure into missing global anchors.
            retainEvidence = true;
            lock (_gate)
            {
                session.PreserveEvidence = true;
            }
            throw;
        }
        // Inventory and removal own the same namespace. Export and copying have
        // already finished; no task/resource wait occurs while holding the gate.
        finally
        {
            ClosePreparation();
            if (preparedInputs != null && acceptedExport?.SourceProtection == null)
            {
                // Export never acquired a child/reader owner. Otherwise its
                // SourceProtection (including unknown-exit retention) owns refs.
                if (!preparationUncertain)
                {
                    preparedInputs.Dispose();
                }
                else
                {
                    ownedFiles?.RetainDependent(preparedInputs);
                }
            }
            lock (_gate)
            {
                // Failure cleanup cannot mask the original error. Success
                // already closed these observers before publication above.
                try
                {
                    if (!preparationUncertain)
                    {
                        CloseCompletedInputMetadata();
                    }
                }
                catch (Exception error)
                {
                    retainEvidence = true;
                    session.PreserveEvidence = true;
                    Report("Replay input metadata observer cleanup failed: " + error.Message);
                }
                // A failed predecessor can retain the session without owning
                // this published request's private snapshot. Explicit session
                // holds and any uncertainty on this request still take priority.
                bool keepSnapshot = session.PreserveAllSnapshots ||
                    (session.PreserveEvidence && !published && !canceled);
                if ((!canceled || snapshotCreated) && !retainEvidence && !keepSnapshot && PendingProducerStopped()
                    && !Cleanup(() => saveFiles.DeleteDirectory(snapshot), snapshot))
                {
                    session.PreserveEvidence = retainEvidence = true;
                }
                job.CleanupUncertain = retainEvidence;
                if (ownedFiles != null && !preparationUncertain &&
                    !ReferenceEquals(_deferredNativeClose?.Files, ownedFiles))
                {
                    try
                    {
                        if (ownedFiles.Active is { Closed: false })
                        {
                            throw new IOException("Native request users have not closed.");
                        }
                        ownedFiles.Dispose();
                    }
                    catch (Exception error)
                    {
                        ownedFiles.RetainUncertain();
                        _retainedNativeRequest = ownedFiles;
                        session.PreserveEvidence = true;
                        Report("Replay operation registry remains retained: " + error.Message);
                    }
                }
                _nativeNamespaceChanged = null;
            }
        }
    }

    bool Cleanup(Action action, string path)
    {
        try
        {
            // Directory retirement already owns the inventory gate at its call
            // sites. Partial-output unlinking must keep its independent path.
            if (SerializeNamespaceMutationForChecks == null)
            {
                if (_snapshotInventory != null && Directory.Exists(path))
                {
                    lock (_gate)
                    {
                        _snapshotInventory.ReleaseUnder(path);
                    }
                }
                action();
            }
            else
            {
                lock (_gate)
                {
                    SerializeNamespaceMutationForChecks(() =>
                    {
                        if (_snapshotInventory != null && Directory.Exists(path))
                        {
                            _snapshotInventory.ReleaseUnder(path);
                        }
                        action();
                    });
                }
            }
            return true;
        }
        catch (IOException ex)
        {
            Report("Replay cleanup failed for " + path + ": " + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            Report("Replay cleanup failed for " + path + ": " + ex.Message);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Report("Replay cleanup failed for " + path + ": " + ex.Message);
        }
        return false;
    }
    void Report(string message)
    {
        try
        {
            _diagnostic(message);
        }
        catch (Exception)
        { /* Diagnostics cannot own save completion. */
        }
    }
}
