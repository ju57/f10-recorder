using System.Diagnostics;

namespace F10Recorder;

// An accepted request owns a rooted workspace before its final immutable export
// request exists. Only a CLOSED boundary capability can cross that boundary.
internal sealed class ReplaySavePreparation : IDisposable
{
    readonly int _owner = Environment.CurrentManagedThreadId;
    readonly ReplayRootedFiles _files;
    readonly ReplaySessionInfo _info;
    readonly ReplayInterval _interval;
    readonly double _sourceStart, _sourceEnd;
    readonly int _first, _count;
    readonly Action _check;
    readonly string _directoryIdentity;
    readonly ReplayGuardDirectory.FileTicket _creator, _observer;
    ReplayStagedProcess _process;
    ReplayGuardDirectory.FileTicket _feedOwner;
    ReplayBoundaryProjection _projection;
    ReplayTransportInput _projectedSource;
    bool _started, _closed, _transferred, _disposed;
    bool _receiptRecorded;
    internal Action<ReplayExportProcessReceipt> RecordReceipt;
    volatile bool _launchPending;
    internal readonly string Partial, WorkDirectory, Boundary;
    internal ReplayStagedProcessTiming Timing => _process?.Timing;
    internal bool Stopped => !_launchPending && (_process?.Stopped ?? true);
    internal bool Joined => (_closed || _disposed) && Stopped;

    internal static (int First, int Count)? Candidate(ReplaySessionInfo info, ReplayInterval interval, Segment source)
    {
        if (!ReplaySaveExport.Supports(info) || source == null || source.End - source.Start > 2.001)
        {
            return null;
        }
        long start = (long)Math.Round(source.Start * info.FramesPerSecond), end = (long)Math.Round(source.End * info.FramesPerSecond);
        var part = ReplayHybridPlan.ProjectPictures((start, end),
            ReplayHybridPlan.FrameAtOrAfter(interval.Start, info.FramesPerSecond),
            ReplayHybridPlan.FrameAtOrAfter(interval.End, info.FramesPerSecond));
        return part.First > 0 && part.Count > 0 ? (part.First, part.Count) : null;
    }
    internal static void WaitForTail(Task waiting, TimeProvider time, long started, Action checkAndPump,
        Func<string> diagnostics)
    {
        while (!waiting.IsCompleted)
        {
            if (time.GetElapsedTime(started).TotalSeconds >= 5)
            {
                throw new IOException("Capture did not finish the current segment in time. " + diagnostics());
            }
            checkAndPump();
            Thread.Sleep(2);
        }
        waiting.GetAwaiter().GetResult();
        checkAndPump();
    }
    internal ReplaySavePreparation(ReplayRootedFiles files, ReplaySessionInfo info, ReplayInterval interval,
        Segment candidate, string partial, Action guard)
    {
        this._files = files;
        this._info = info;
        this._interval = interval;
        _check = guard;
        (_first, _count) = Candidate(info, interval, candidate) ??
            throw new IOException("No bounded staged boundary candidate.");
        _sourceStart = candidate.Start;
        _sourceEnd = candidate.End;
        Partial = partial;
        WorkDirectory = partial + ".work";
        Boundary = ReplayOutputWorkspace.BoundaryPath(partial, 0);
        guard();
        if (Directory.Exists(WorkDirectory) || File.Exists(WorkDirectory))
        {
            throw new IOException("Staged workspace is not exclusive.");
        }
        files.CreateDirectory(WorkDirectory);
        _directoryIdentity = files.DirectoryOwner(WorkDirectory).Native.Identity;
        // Constructor does not publish a producer yet; caller forces evidence
        // immediately after installing this owner, before Start can launch.
        var root = files.DirectoryOwner(WorkDirectory).Native;
        _creator = root.CreateExternalScratch(Path.GetFileName(Boundary));
        try
        {
            _observer = root.OpenObservation(Path.GetFileName(Boundary), _creator.Observe().Extent);
        }
        catch
        {
            _creator.Dispose();
            throw;
        }
    }
    void Require()
    {
        if (_disposed || _owner != Environment.CurrentManagedThreadId)
        {
            throw new IOException($"Staged workspace owner or native identity changed; disposed={_disposed}; ownerThread={_owner}; currentThread={Environment.CurrentManagedThreadId}.");
        }
        if (_files.DirectoryOwner(WorkDirectory).Native.Identity != _directoryIdentity)
        {
            throw new IOException("Staged workspace native directory identity changed.");
        }
    }
    internal void Start(Func<IReadOnlyList<string>, ReplaySavePreparation, ReplayStagedProcess> launch)
    {
        Require();
        if (_started)
        {
            throw new IOException("Staged preparation starts once.");
        }
        _started = true;
        _check();
        var arguments = ReplaySaveExport.BoundaryArguments(_info, "pipe:0", _first, _count, Boundary).ToList();
        int input = arguments.IndexOf("-i");
        arguments.InsertRange(input, ["-f", "mpegts"]);
        _launchPending = true;
        try
        {
            _process = launch(arguments, this) ?? throw new IOException("Staged launcher returned no request owner.");
        }
        finally
        {
            _launchPending = false;
        }
    }
    internal void Pump()
    {
        Require();
        _process?.Pump();
    }
    internal void WaitForReady()
    {
        Require();
        _process.WaitForReady();
    }
    internal ReplayNativeExportScope.Snapshot Observe()
    {
        Require();
        var parent = _files.DirectoryOwner(Path.GetDirectoryName(Partial)).Native;
        if (parent.LeafExists(Path.GetFileName(Partial)))
        {
            throw new IOException("Staged preparation must not create the main output.");
        }
        var work = ObserveWork();
        return new(null, null, work, work.Values.Any(e => e.Identity == null));
    }
    internal Dictionary<string, ReplayFileExtent> ObserveWork()
    {
        Require();
        var result = new Dictionary<string, ReplayFileExtent>(StringComparer.OrdinalIgnoreCase);
        var entries = _files.DirectoryOwner(WorkDirectory).Native.EnumerateLeaves(3);
        if (!_transferred &&
            (entries.Count != 1 || !entries[0].Path.Equals(Boundary, StringComparison.OrdinalIgnoreCase)))
        {
            throw new IOException("Staged workspace has an unowned or missing member.");
        }
        if (!_transferred)
        {
            var observed = _observer.Observe();
            RequireBoundary(entries[0], observed);
            result.Add(Boundary, observed.Extent);
        }
        return result;
    }
    internal static void RequireBoundary(ReplayStorage.DirectoryEntry listed, ReplayGuardDirectory.Observation observed)
    {
        const FileAttributes unsupported = FileAttributes.Directory | FileAttributes.ReparsePoint |
            FileAttributes.Compressed | FileAttributes.SparseFile;
        if (listed == null || observed == null || (listed.Attributes & unsupported) != 0 ||
            ((FileAttributes)observed.Attributes & unsupported) != 0
            || listed.Extent.Identity != observed.Extent.Identity || listed.Extent.Volume != observed.Extent.Volume
            || observed.Links != 1 || observed.Extent.Length > ReplaySaveExport.BoundaryLimit ||
                observed.Extent.AllocatedBytes > ReplaySaveExport.BoundaryLimit)
        {
            throw new IOException("Staged boundary attributes/identity/link/growth contract failed.");
        }
    }
    internal void BindRequest(ReplayExportRequest request)
    {
        Require();
        if (request.Preparation != this || request.NativeFiles == null || request.Partial != Partial ||
            request.Interval != _interval || request.OwnWorkDirectory)
        {
            throw new IOException("Staged workspace cannot bind this export request.");
        }
        request.OwnWorkDirectory = true;
    }
    internal int CandidateInput(ReplayExportRequest request)
    {
        Require();
        var candidates = request.Inputs.Select((input,
            ordinal) => (input, ordinal)).Where(pair => pair.input.Start == _sourceStart &&
            pair.input.End == _sourceEnd).ToArray();
        if (candidates.Length != 1)
        {
            throw new IOException("Protected selection changed the staged source.");
        }
        return candidates[0].ordinal;
    }
    internal void Feed(ReplayExportRequest request, int ordinal, ReplayTransportIndex index)
    {
        Require();
        if (_projection != null || ordinal != CandidateInput(request))
        {
            throw new IOException("Staged source can bind once.");
        }
        var input = request.Inputs[ordinal];
        _projectedSource = new(input.Start, input.End, index);
        _projection = ReplayBoundaryProjection.Create(ordinal, _projectedSource, index, request.Interval,
            _info.FramesPerSecond);
        if (_projection == null || _projection.First != _first || _projection.Count != _count)
        {
            throw new IOException("Indexed physical boundary differs from the staged fixed arguments.");
        }
        _feedOwner = _files.DirectoryOwner(Path.GetDirectoryName(input.Path)).Native.OpenAsyncRead(Path.GetFileName(input.Path), input.Extent);
        _process.Feed(_feedOwner.Data(), input.Extent.Length, index.Sha256, () =>
        {
            Require();
            _check();
            if (request.SourceProtection == null || request.SourceProtection.Inputs.Count != request.Inputs.Count + 1)
            {
                throw new IOException("Every selected source and concat must be protected before staged input release.");
            }
            if (_feedOwner.Observe().Extent != input.Extent)
            {
                throw new IOException("Staged source native extent changed.");
            }
        });
    }
    internal void Complete(ReplayExportRequest request, ReplayHybridPlan fullPlan, ReplayTransportIndex finalIndex)
    {
        Require();
        var actual = request.Inputs[CandidateInput(request)];
        var finalSource = new ReplayTransportInput(actual.Start, actual.End, finalIndex);
        RequireFinalBoundary(_projection, fullPlan, finalSource, request.Interval, _info.FramesPerSecond);
        try
        {
            _process.Join();
        }
        finally
        {
            ObserveReceipt();
        }
        _feedOwner.Data().Dispose();
        _feedOwner.Dispose();
        _feedOwner = null;
        var expected = _observer.Observe().Extent;
        _creator.Dispose();
        _files.Admit(Boundary, expected, true);
        _closed = true;
        _check();
    }
    internal static void RequireFinalBoundary(ReplayBoundaryProjection projection, ReplayHybridPlan plan,
        ReplayTransportInput finalSource, ReplayInterval interval, int fps)
    {
        if (projection == null || !projection.Matches(plan, finalSource, interval, fps))
        {
            throw new IOException("Whole-source plan differs from the staged local boundary.");
        }
    }
    internal ReplayGuardDirectory.FileTicket TransferClosed(ReplayExportRequest request)
    {
        Require();
        if (!Joined || _transferred || request.Preparation != this || !request.OwnWorkDirectory)
        {
            throw new IOException("Boundary transfer requires a single closed request-owned capability.");
        }
        _transferred = true;
        return _observer;
    }
    internal void Cancel()
    {
        Require();
        try
        {
            _process?.AbortAndJoin();
        }
        finally
        {
            ObserveReceipt();
        }
        _feedOwner?.Data().Dispose();
        _feedOwner?.Dispose();
        _feedOwner = null;
        if (!_closed)
        {
            var expected = _observer.Observe().Extent;
            _creator.Dispose();
            _files.Admit(Boundary, expected, true);
            _closed = true;
        }
        _check();
    }
    void ObserveReceipt()
    {
        var receipt = _process?.ObservedReceipt;
        if (_receiptRecorded || receipt == null)
        {
            return;
        }
        RecordReceipt?.Invoke(receipt);
        _receiptRecorded = true;
    }
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        Require();
        try
        {
            _process?.Dispose();
        }
        finally
        {
            ObserveReceipt();
        }
        if (_process != null && !_process.Stopped)
        {
            _files.RetainUncertain();
            throw new IOException("Staged users remain live.");
        }
        _feedOwner?.Data().Dispose();
        _feedOwner?.Dispose();
        _feedOwner = null;
        _creator.Dispose();
        if (!_transferred)
        {
            _observer.Dispose();
        }
        _disposed = true;
    }
}
