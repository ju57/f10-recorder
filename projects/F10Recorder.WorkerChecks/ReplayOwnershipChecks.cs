using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace F10Recorder;

// These are file/ownership fixtures, not playable media. No CaptureSession,
// RecorderHost, encoder, window, shortcut or dependency provisioning is started.
internal static class ReplayOwnershipChecks
{
    static readonly TimeSpan s_deadline = TimeSpan.FromSeconds(10);
    static void Require(bool condition, string message) { if (!condition)
    {
        throw new InvalidOperationException(message);
    }
    }
    static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    static async Task<ReplaySaveResult> Finish(SaveSubmission save)
    {
        Require(save.Accepted, save.Rejection);
        return await save.Completion.WaitAsync(s_deadline);
    }

    sealed class Source : IReplaySessionSource
    {
        internal readonly long Epoch;
        readonly ReplaySaveClock _clock;
        public ReplaySessionInfo ReplayInfo { get; }
        public bool Stopped { get; private set; }
        public string Diagnostics => "controlled source";
        internal bool Disposed;
        internal int ExportCount;
        internal Action ExportAction;
        internal Action<string> OutputWritten;
        internal Action BeforeContentRead;
        internal int ContentReads, StorageChecks;
        internal double ConcatReadMilliseconds, ContentReadMilliseconds, MaximumContentReadMilliseconds,
            ExportWaitMilliseconds, ExportHookMilliseconds, OutputWriteMilliseconds, MaximumStorageIdleMilliseconds, MaximumStorageWorkMilliseconds;
        internal string ExportStage = "not-started";
        long _storageObserved;
        internal object ExportObservation => new { ExportStage, ContentReads, StorageChecks, ConcatReadMilliseconds,
            ContentReadMilliseconds, MaximumContentReadMilliseconds, ExportWaitMilliseconds, ExportHookMilliseconds,
            OutputWriteMilliseconds, MaximumStorageIdleMilliseconds, MaximumStorageWorkMilliseconds };
        internal readonly TaskCompletionSource ExportEntered = Signal();
        internal readonly TaskCompletionSource StopEntered = Signal();
        internal TaskCompletionSource StopRelease;
        internal readonly TaskCompletionSource DisposeEntered = Signal();
        internal TaskCompletionSource ExportRelease;
        internal string[] Arguments, Concat;
        internal string Contents;
        internal int OutputBytes = 2048;
        internal bool MissingOutput;
        Action _storageCheck;
        internal Func<ReplayOutputSelection, ReplayOutputDemand> OutputEstimate;
        internal string ExporterIdentity = "controlled-exporter-v1";
        public string OutputDemandIdentity => ExporterIdentity;
        internal bool ProducerAbsent = true;
        internal Action ValidationAction;
        public bool OutputProducerStopped => ProducerAbsent; // Controlled ownership observation; no actual media process.
        public ReplayValidation ValidateOutput(string path, ReplayInterval interval, Action<ReplayProducerProof> changed, Action check)
        {
            ValidationAction?.Invoke();
            return new("ControlledNonmedia", (long)Math.Round(interval.Seconds * ReplayInfo.FramesPerSecond), 0);
        }
        internal void StorageBurst(int count) { for (int n = 0; n < count; n++)
        {
            ObserveExportStorage();
        }
        }
        public ReplayOutputDemand EstimateOutput(ReplayOutputSelection selection) => OutputEstimate?.Invoke(selection)
            ?? ReplayOutputDemand.Unmeasured("Controlled source has no qualified estimate.");

        internal Source(string directory, string codec = "h264_nvenc", bool audio = false, double age = 200, int replaySeconds = 60)
        {
            Directory.CreateDirectory(directory);
            string extension = codec == "av1_nvenc" ? ".mkv" : ".ts";
            ReplayInfo = new(directory, Path.Combine(directory, "segments.csv"), replaySeconds, 5, 60, codec, extension, audio, audio);
            Epoch = Stopwatch.GetTimestamp() - (long)(Stopwatch.Frequency * age);
            _clock = new(new MediaClock(Epoch, Stopwatch.Frequency, 0, 0));
        }
        internal long Trigger(double seconds) => Epoch + (long)(seconds * Stopwatch.Frequency);
        internal string Chunk(int number) => Path.Combine(ReplayInfo.Directory, "chunk-" + number.ToString("D9") + ReplayInfo.Extension);
        internal void Segments(int first, int count, string[] labels = null, bool finalNewline = true)
        {
            var lines = new List<string>();
            for (int i = 0; i < count; i++)
            {
                int n = first + i;
                File.WriteAllText(Chunk(n), labels == null ? "picture-" + n : labels[i]);
                lines.Add(Path.GetFileName(Chunk(n)) + "," + n.ToString(CultureInfo.InvariantCulture) + "," + (n + 1).ToString(CultureInfo.InvariantCulture));
            }
            File.WriteAllText(ReplayInfo.Manifest, string.Join("\n", lines) + (finalNewline ? "\n" : ""));
        }
        public double SaveCutoffAt(long timestamp) => _clock.PositionAt(timestamp);
        public void FreezeAt(long timestamp) => _clock.StopAt(timestamp);
        public void StopCapture()
        {
            StopEntered.TrySetResult();
            StopRelease?.Task.WaitAsync(s_deadline).GetAwaiter().GetResult();
            Stopped = true;
        }
        public void CheckCaptureHealth(double end) { Require(!Disposed, "Maintenance reached a disposed source."); }
        void ObserveExportStorage()
        {
            if (_storageCheck == null)
            {
                return;
            }
            long started = Stopwatch.GetTimestamp(); StorageChecks++;
            MaximumStorageIdleMilliseconds = Math.Max(MaximumStorageIdleMilliseconds, Stopwatch.GetElapsedTime(_storageObserved, started).TotalMilliseconds);
            try { _storageCheck(); }
            finally
            {
                long completed = Stopwatch.GetTimestamp();
                MaximumStorageWorkMilliseconds = Math.Max(MaximumStorageWorkMilliseconds, Stopwatch.GetElapsedTime(started, completed).TotalMilliseconds);
                _storageObserved = completed;
            }
        }
        string ReadContent(string path)
        {
            ExportStage = "content-read"; long started = Stopwatch.GetTimestamp();
            try { BeforeContentRead?.Invoke(); return File.ReadAllText(path); }
            finally
            {
                ContentReads++; double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                ContentReadMilliseconds += elapsed; MaximumContentReadMilliseconds = Math.Max(MaximumContentReadMilliseconds, elapsed);
            }
        }
        public void Export(IReadOnlyList<string> arguments, string snapshot, Action<ReplayProducerProof> producerChanged, Action checkStorage)
        {
            _storageCheck = checkStorage;
            _storageObserved = Stopwatch.GetTimestamp(); ExportStage = "entry";
            ContentReads = StorageChecks = 0;
            ConcatReadMilliseconds = ContentReadMilliseconds = MaximumContentReadMilliseconds = ExportWaitMilliseconds
                = ExportHookMilliseconds = OutputWriteMilliseconds = MaximumStorageIdleMilliseconds = MaximumStorageWorkMilliseconds = 0;
            try { ObserveExportStorage(); Export(arguments, snapshot); ObserveExportStorage(); }
            finally { _storageCheck = null; }
        }
        public void Export(IReadOnlyList<string> arguments, string snapshot)
        {
            Require(!Disposed, "Export reached a disposed source.");
            ExportCount++;
            Arguments = arguments.ToArray();
            ExportStage = "concat-read"; long started = Stopwatch.GetTimestamp();
            Concat = File.ReadAllLines(Path.Combine(snapshot, "concat.txt"));
            ConcatReadMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var contents = new List<string>(); long contentObserved = Stopwatch.GetTimestamp();
            foreach (string entry in Concat.Where(s => s.StartsWith("file '")))
            {
                contents.Add(ReadContent(Path.Combine(snapshot, entry[6..^1])));
                // This synchronous stand-in must cooperate like the real process
                // runner while reading a full replay. A single read beyond the
                // capacity coverage fails; aggregate smaller reads need not.
                if (Stopwatch.GetElapsedTime(contentObserved).TotalMilliseconds >= 100)
                {
                    ObserveExportStorage(); contentObserved = Stopwatch.GetTimestamp();
                }
            }
            Contents = string.Join("|", contents);
            ExportEntered.TrySetResult();
            ExportStage = "wait"; started = Stopwatch.GetTimestamp();
            if (ExportRelease != null)
            {
                var waiting = Stopwatch.StartNew();
                while (!ExportRelease.Task.Wait(100))
                {
                    Require(waiting.Elapsed < s_deadline, "Controlled export wait expired.");
                    ObserveExportStorage();
                }
            }
            ExportWaitMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Require(!Disposed && Directory.Exists(snapshot), "Retirement removed export resources.");
            ExportStage = "hook"; started = Stopwatch.GetTimestamp();
            ExportAction?.Invoke();
            ExportHookMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            ExportStage = "output"; started = Stopwatch.GetTimestamp();
            if (!MissingOutput) { File.WriteAllBytes(arguments[^1], new byte[OutputBytes]); OutputWritten?.Invoke(arguments[^1]); }
            OutputWriteMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        public void Dispose() { Require(Stopped, "Resources released before acquisition stopped."); Disposed = true; DisposeEntered.TrySetResult(); }
    }

    sealed class Files : ReplayFiles
    {
        internal Action<string, string> BeforeCopy;
        internal Action BeforeLink;
        internal Action Published;
        internal Action BeforeRename;
        internal Action<string> DeletedFile;
        internal Action<string> DeletedDirectory;
        internal bool RealHardLinks, FailPublish, FailCleanup;
        internal int Copies, LinkAttempts, LinkError;
        internal long InventoryLeafReads;
        internal readonly ConcurrentQueue<string> Cleaned = new();
        internal Func<string, ReplayFileExtent> Observation;
        internal Func<string, ReplayVolumeCapacity> CapacityObservation;
        internal override ReplayFileExtent Observe(string path) => Observation?.Invoke(path) ?? base.Observe(path);
        internal override ReplayFileExtent ObserveInventory(string path, ReplayFileExtent enumerated)
        { Interlocked.Increment(ref InventoryLeafReads); return Observation?.Invoke(path) ?? base.ObserveInventory(path, enumerated); }
        internal override ReplayFileExtent ObserveManifest(string path, ReplayFileExtent enumerated) => Observation?.Invoke(path) ?? base.ObserveManifest(path, enumerated);
        internal override ReplayVolumeCapacity ObserveCapacity(string path) => CapacityObservation == null ? base.ObserveCapacity(path) : CapacityObservation(path);
        internal override bool TryHardLink(string copy, string original)
        {
            BeforeLink?.Invoke();
            LinkAttempts++;
            if (!RealHardLinks)
            {
                return false;
            }
            bool linked = base.TryHardLink(copy, original);
            if (!linked)
            {
                LinkError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            }
            return linked;
        }
        internal override void Copy(string original, string copy) { Copies++; BeforeCopy?.Invoke(original, copy); base.Copy(original, copy); }
        internal override void Publish(string partial, string final)
        {
            if (FailPublish)
            {
                throw new IOException("controlled publication failure");
            }
            base.Publish(partial, final);
            Published?.Invoke();
        }
        internal override void Publish(ReplayExportRequest request, string final)
        {
            BeforeRename?.Invoke();
            if (request.ValidatedOutput == null) { base.Publish(request, final); return; }
            if (FailPublish)
            {
                throw new IOException("controlled publication failure");
            }
            base.Publish(request, final); Published?.Invoke();
        }
        internal override void DeleteFile(string path)
        {
            Cleaned.Enqueue(path);
            if (FailCleanup)
            {
                throw new IOException("controlled cleanup failure");
            }
            base.DeleteFile(path);
            DeletedFile?.Invoke(path);
        }
        internal override void DeleteDirectory(string path, string workspacePartial = null)
        {
            Cleaned.Enqueue(path);
            if (FailCleanup)
            {
                throw new UnauthorizedAccessException("controlled directory cleanup failure");
            }
            base.DeleteDirectory(path, workspacePartial);
            DeletedDirectory?.Invoke(path);
        }
    }

    sealed class ManualTime : TimeProvider
    {
        long _ticks = 1;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _ticks;
        internal void Advance() => _ticks += 1000;
    }

    sealed class Fixture : IDisposable
    {
        internal readonly string Root, Destination, Existing;
        internal readonly Files Files = new();
        internal readonly ConcurrentQueue<string> Diagnostics = new();
        internal readonly Source Source;
        internal readonly ReplayCache Cache;
        internal readonly ReplaySessionId Id;
        internal Fixture(string root, string codec = "h264_nvenc", bool audio = false,
            TimeProvider time = null, Func<Task> wait = null, long budget = 10_000_000_000, ReplayVolumeReservations reservations = null, int replaySeconds = 60, double age = 200)
        {
            Root = root; Destination = Path.Combine(root, "clips"); Directory.CreateDirectory(Destination);
            Existing = Path.Combine(Destination, "existing.mp4"); File.WriteAllText(Existing, "preserve this saved video");
            Source = new(Path.Combine(root, "buffer", "session-fixture"), codec, audio, replaySeconds: replaySeconds, age: age);
            Source.Segments(0, 3);
            Cache = new(Files, time, wait, Diagnostics.Enqueue, Path.Combine(root, "buffer"), budget, volumeReservations: reservations); Id = Cache.RegisterSession(Source);
        }
        internal void EnableQueueDemand()
        {
            var volume = Files.ObserveCapacity(Destination);
            Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "queue-fixture", s.Identity,
                s.ExporterIdentity, volume.Volume, volume.AllocationUnit, volume.AllocationUnit * 8, !s.Closed, null,
                s.Closed ? null : volume.AllocationUnit * 12);
        }
        internal SaveSubmission NewFootage(double end) => Cache.TrySave(Id, Source.Trigger(end), Destination, true);
        internal SaveSubmission Save(double end = 3) => Cache.TrySave(Id, Source.Trigger(end), Destination);
        public void Dispose()
        {
            Source.ExportRelease?.TrySetResult();
            Cache.Dispose();
            Require(File.ReadAllText(Existing) == "preserve this saved video", "Existing saved media changed.");
        }
    }

    internal static int Run(string root, bool queueOnly = false) => RunAsync(root, queueOnly).GetAwaiter().GetResult();
    static async Task CheckExportReadCadence(string path, bool stalled, int cooperativeReadMilliseconds = 110)
    {
        using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
        f.Source.Segments(0, 6);
        var capacity = ReplayStorage.ObserveCapacity(path);
        f.Source.OutputEstimate = selection => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-read-cadence",
            selection.Identity, selection.ExporterIdentity, capacity.Volume, capacity.AllocationUnit,
            ReplayReferenceModel.Round(16384, capacity.AllocationUnit), false, null);
        int coverageMilliseconds = ReplayCapacityPolicy.CoverageMilliseconds;
        int readMilliseconds = stalled ? coverageMilliseconds + 250 : cooperativeReadMilliseconds;
        bool published = false; f.Files.Published = () => published = true;
        f.Source.BeforeContentRead = () => Thread.Sleep(readMilliseconds);
        var accepted = f.Save(6); Require(accepted.Accepted, accepted.Rejection);
        var saved = await accepted.Completion.WaitAsync(s_deadline);
        File.WriteAllText(Path.Combine(path, "read-cadence.json"), JsonSerializer.Serialize(new {
            stalled, readMilliseconds, coverageMilliseconds, published, saved, f.Source.ExportObservation
        }, new JsonSerializerOptions { IncludeFields = true }));
        if (stalled)
        {
            Require(!saved.Succeeded && saved.Error.Contains(coverageMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms")
                && f.Source.ContentReads == 1 && f.Source.MaximumContentReadMilliseconds > coverageMilliseconds && !published
                && !Directory.GetFiles(f.Destination, "Replay-*.mp4").Any(file => !file.EndsWith(".partial.mp4", StringComparison.Ordinal)),
                "One over-horizon read must reject stale storage before publication: " + saved.Error);
        }
        else
        {
            Require(saved.Succeeded && published && f.Source.ContentReads == 6 && f.Source.ContentReadMilliseconds >= 600
                && f.Source.MaximumContentReadMilliseconds < coverageMilliseconds
                && (cooperativeReadMilliseconds <= 500 || f.Source.MaximumContentReadMilliseconds > 500)
                && f.Source.StorageChecks >= 3 && saved.Timing.StorageChecks.CapacityCompletions > 0
                && f.Source.Contents == "picture-0|picture-1|picture-2|picture-3|picture-4|picture-5",
                "Aggregate slow reads must preserve contents and real storage freshness: " + saved.Error);
        }
    }
    internal static int RunExportCadence(string root)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Export cadence checks require fresh evidence.");
        }
        Directory.CreateDirectory(root); Log.DirectoryPath = root;
        int failed = 0;
        foreach (bool stalled in new[] { false, true })
        {
            try { CheckExportReadCadence(Path.Combine(root, stalled ? "uninterrupted-stall" : "cooperative-reads"), stalled).GetAwaiter().GetResult(); }
            catch (Exception error) { failed++; Console.Error.WriteLine(error); }
        }
        try { CheckExportReadCadence(Path.Combine(root, "under-horizon-reads"), false, 650).GetAwaiter().GetResult(); }
        catch (Exception error) { failed++; Console.Error.WriteLine(error); }
        Console.WriteLine($"Export read cadence: {3 - failed}/3 passed"); return failed == 0 ? 0 : 1;
    }
    // Before observing new motion the previous producer has closed. A busy ledger
    // must block sampling, and no previous capacity or calibration can be reused.
    static void CheckWindowReturnContention(string root)
    {
        Directory.CreateDirectory(root);
        var authority = Path.Combine(root, "private");
        var capacity = ReplayStorage.ObserveCapacity(root);
        var scope = new string('C', 64);
        var headroom = new ReplayCaptureHeadroom(scope, capacity.Volume, capacity.AllocationUnit, 4096, 8192,
            ReplayCapacityPolicy.CoverageMilliseconds);
        var settings = new Settings
        {
            CaptureMode = "window",
            WindowExecutable = Path.Combine(root, "fixture.exe"),
            WindowClass = "fixture",
            PlaybackEndpointId = "controlled",
            ReplayMinutes = 1,
            OutputDirectory = root
        };
        var model = new ReplayReferenceModel("controlled-window", scope, capacity.Volume, capacity.AllocationUnit,
            0, 0, [], headroom, settings.ReplayMinutes)
        {
            WindowProfile = new WindowReplayProfile(scope, ReplayReferenceModel.Hash(settings.PlaybackEndpointId))
            {
                Canvas = WindowCanvas.Native900
            }
        };
        var files = new Files();
        int reads = 0;
        files.CapacityObservation = _ =>
        {
            reads++;
            return capacity;
        };
        var store = new ReplayVolumeReservations(authority, ReplayStorageSafety.MinimumBytes);
        using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(root, authority), store, files,
            catalog: () => new(model, null), applicable: (_, _) => true);
        var probe = new WindowReturnProbe();
        bool Admit() => probe.TryAdmit(storage, root, settings, WindowCanvas.Native900);
        IDisposable HoldLedger() => TrustedStorage.AcquireLock(authority, "replay-volume-reservations");

        Require(Admit() && reads == 1, "The original window profile was not eligible.");
        using (HoldLedger())
        {
            Require(!Admit() && reads == 1, "A busy ledger admitted the return reader.");
        }
        Require(Admit() && reads == 2, "Return did not require a new observation after contention.");
        // A writer can acquire and release the ledger between the two
        // samples without keeping the lock. Never reuse that capacity.
        var original = files.CapacityObservation;
        var peer = store.CreatePeer();
        var owner = Guid.NewGuid().ToString("N");
        var claim = new ReplayVolumeClaim(Path.Combine(root, "future"), root, capacity.Volume,
            capacity.AllocationUnit, capacity.AllocationUnit);
        files.CapacityObservation = _ =>
        {
            peer.Update(owner, [claim], new ReplayFiles());
            peer.Release(owner);
            return capacity;
        };
        Require(!Admit(), "Return used a capacity sample with intervening commitments.");
        files.CapacityObservation = original;
        Require(Admit(), "A stable observation did not re-establish return eligibility.");
        using (HoldLedger())
        {
            Require(!Admit(), "The contention budget did not reset after success.");
            probe.ProducerAttached();
            Require(!Admit(), "A different producer inherited an earlier deferred check.");
        }
        probe.ProducerAttached();
        using (HoldLedger())
        {
            Require(!Admit(), "A second interruption lost its deferral.");
        }
        capacity = capacity with { AvailableBytes = 0 };
        bool lowSpace = false;
        try
        {
            Admit();
        }
        catch (IOException error) when (error is not ReplayVolumeReservationBusyException)
        {
            lowSpace = true;
        }
        Require(lowSpace && reads == 4, "The deferred check reused headroom after space ran out.");

        probe = new WindowReturnProbe();
        using (HoldLedger())
        {
            Require(!Admit(), "An initial conflict did not block the reader.");
            bool persistent = false;
            try
            {
                Admit();
            }
            catch (ReplayVolumeReservationBusyException)
            {
                persistent = true;
            }
            Require(persistent && reads == 4, "Persistent contention did not reach the storage failure path.");
        }
        probe = new WindowReturnProbe();
        using (HoldLedger())
        {
            Require(!Admit(), "Expected an unavailable reservation.");
        }
        model = null;
        bool withdrawn = false;
        try
        {
            Admit();
        }
        catch (IOException error) when (error.Message.Contains("headroom", StringComparison.Ordinal))
        {
            withdrawn = true;
        }
        Require(withdrawn && reads == 4, "A deferred check reused a withdrawn model.");
    }

    internal static int RunContention(string root)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Contention checks require fresh evidence.");
        }
        Directory.CreateDirectory(root); Log.DirectoryPath = root;
        var results = new List<object>(); int failures = 0;
        foreach (bool persistent in new[] { false, true })
        {
            string path = Path.Combine(root, persistent ? "persistent" : "transient"); Directory.CreateDirectory(path);
            ReplayStorageCoordinator coordinator = null; Fixture f = null;
            IDisposable ledgerLock = null;
            Task releaseLock = null;
            int injected = 0; bool stopped = false;
            var clock = Stopwatch.StartNew(); ReplaySaveResult saved = null; Exception failure = null;
            try
            {
                var store = new ReplayVolumeReservations(Path.Combine(path, "private"), ReplayStorageSafety.MinimumBytes);
                f = new Fixture(path, reservations: store, replaySeconds: 300);
                f.Source.Segments(0, 300); f.Files.RealHardLinks = true;
                var capacity = ReplayStorage.ObserveCapacity(path); string scope = new('C', 64);
                var headroom = new ReplayCaptureHeadroom(scope, capacity.Volume, capacity.AllocationUnit, 4096, 8192, ReplayCapacityPolicy.CoverageMilliseconds);
                var model = new ReplayReferenceModel("controlled-contention", scope, capacity.Volume, capacity.AllocationUnit, 0, 0, [], headroom);
                f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-contention", s.Identity,
                    s.ExporterIdentity, capacity.Volume, capacity.AllocationUnit, ReplayReferenceModel.Round(16384, capacity.AllocationUnit), false, null);
                Directory.CreateDirectory(Path.Combine(path, "profile"));
                coordinator = new(new ReplayStorageStopLatch(Path.Combine(path, "profile"), Path.Combine(path, "private")), store,
                    f.Files, () => new(model, null), (_, _) => true);
                coordinator.BeginCapture(scope, f.Source.ReplayInfo.Directory, f.Destination, () => stopped = true);
                f.Files.BeforeLink = () =>
                {
                    if (injected != 0)
                    {
                        return;
                    }
                    ledgerLock = TrustedStorage.AcquireLock(Path.Combine(path, "private"), "replay-volume-reservations");
                    injected++;
                    coordinator.StartSupervision();
                    if (!persistent)
                    {
                        releaseLock = Task.Run(async () => { await Task.Delay(80); Interlocked.Exchange(ref ledgerLock, null)?.Dispose(); });
                    }
                };
                var submission = f.Save(300);
                Require(submission.Accepted, "Controlled initial admission rejected: " + submission.Rejection);
                saved = submission.Completion.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
                Require(injected == 1, "The accepted snapshot never overlapped a held reservation ledger lock.");
                if (persistent)
                {
                    Require(!saved.Succeeded && saved.Error.Contains("lock is busy") && f.Source.ExportCount == 0
                        && Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Length == 1
                        && Directory.GetFiles(f.Destination, "Replay-*.mp4").Length == 0,
                        "Persistent contention must reject bounded accepted work and retain inputs before export/publication.");
                    Require(clock.Elapsed.TotalSeconds < 5, "Persistent contention did not terminate promptly.");
                }
                else
                {
                    Require(saved.Succeeded && f.Source.ExportCount == 1 && !stopped && File.Exists(saved.File),
                    "Transient accepted-work contention failed: " + saved.Error);
                }
            }
            catch (Exception ex) { failure = ex; failures++; }
            finally
            {
                releaseLock?.GetAwaiter().GetResult();
                Interlocked.Exchange(ref ledgerLock, null)?.Dispose();
                coordinator?.CompleteCapture(true); coordinator?.Dispose(); f?.Dispose();
            }
            results.Add(new { name = persistent ? "persistent-accepted-contention-retains-before-export" : "transient-accepted-contention-completes-300-input-snapshot",
                passed = failure == null, error = failure?.ToString(), injected, stopped, saved, elapsedSeconds = clock.Elapsed.TotalSeconds });
        }
        {
            string path = Path.Combine(root, "stale-capture"); Directory.CreateDirectory(path);
            string profile = Path.Combine(path, "profile"), authority = Path.Combine(path, "private"); Directory.CreateDirectory(profile);
            var store = new ReplayVolumeReservations(authority, ReplayStorageSafety.MinimumBytes);
            var capacity = ReplayStorage.ObserveCapacity(path); string scope = new('C', 64);
            var headroom = new ReplayCaptureHeadroom(scope, capacity.Volume, capacity.AllocationUnit, 4096, 8192, ReplayCapacityPolicy.CoverageMilliseconds);
            var model = new ReplayReferenceModel("controlled-stale-contention", scope, capacity.Volume, capacity.AllocationUnit, 0, 0, [], headroom);
            var latch = new ReplayStorageStopLatch(profile, authority); using var stop = new ManualResetEventSlim(); Exception failure = null;
            using var coordinator = new ReplayStorageCoordinator(latch, store, catalog: () => new(model, null), applicable: (_, _) => true);
            try
            {
                var freshness = Stopwatch.StartNew();
                coordinator.BeginCapture(scope, path, path, stop.Set);
                using (TrustedStorage.AcquireLock(authority, "replay-volume-reservations"))
                {
                    coordinator.StartSupervision();
                    Require(stop.Wait(ReplayStorageCoordinator.MaximumObservationGapMilliseconds + 1000) && coordinator.Stopped,
                        "Persistent contention refreshed stale evidence beyond its qualified coverage.");
                    Require(freshness.ElapsedMilliseconds >= ReplayStorageCoordinator.MaximumObservationGapMilliseconds,
                        "Contention stopped before the declared freshness interval.");
                }
                coordinator.CompleteCapture(true);
                var hold = latch.Read();
                Require(hold.Held && hold.Durable && !coordinator.CapturePending
                    && (hold.Reason.Contains("cover", StringComparison.OrdinalIgnoreCase) || hold.Reason.Contains("lock is busy")),
                    "Confirmed producer closure must preserve the durable capacity or contention stop cause: " + hold.Reason);
            }
            catch (Exception ex) { failure = ex; failures++; }
            finally { coordinator.CompleteCapture(true); }
            results.Add(new { name = "persistent-capture-contention-stops-at-unchanged-freshness-boundary", passed = failure == null, error = failure?.ToString(), stopped = stop.IsSet });
        }
        foreach (bool sealing in new[] { true, false })
        {
            string path = Path.Combine(root, sealing ? "producer-sealing" : "claim-release"); Directory.CreateDirectory(path);
            string authority = Path.Combine(path, "private"), owner = Guid.NewGuid().ToString("N");
            var store = new ReplayVolumeReservations(authority); var capacity = ReplayStorage.ObserveCapacity(path);
            using var job = new Native.ProcessJob(recoverable: true);
            var proof = ReplayProducerProof.Current(job.Name, false);
            store.Update(owner, [new(Path.Combine(path, "growth"), path, capacity.Volume, capacity.AllocationUnit, 4096,
                ReplayVolumeClaimKind.UnmaterializedGrowth)], new ReplayFiles(), proof);
            Exception failure = null; IDisposable held = null; Task mutation = null;
            try
            {
                held = TrustedStorage.AcquireLock(authority, "replay-volume-reservations");
                var entered = Signal();
                mutation = Task.Run(() => { entered.SetResult(); if (sealing)
                {
                    store.SetProducer(owner, proof with { Sealed = true }, acceptedWork: true);
                }
                else
                {
                    store.Release(owner, acceptedWork: true);
                }
                });
                entered.Task.WaitAsync(s_deadline).GetAwaiter().GetResult(); Thread.Sleep(80);
                Require(!mutation.IsCompleted, "Controlled accepted mutation bypassed a held ledger lock.");
                held.Dispose(); held = null;
                mutation.WaitAsync(s_deadline).GetAwaiter().GetResult();
                using var ledger = JsonDocument.Parse(File.ReadAllText(Path.Combine(authority, "replay-volume-reservations.json")));
                var owners = ledger.RootElement.GetProperty("Owners");
                Require(sealing ? owners.GetArrayLength() == 1 && owners[0].GetProperty("Producer").GetProperty("Sealed").GetBoolean()
                    : owners.GetArrayLength() == 0, "Accepted mutation did not commit the expected sealed producer/claim release.");
            }
            catch (Exception ex) { failure = ex; failures++; }
            finally
            {
                held?.Dispose();
                if (mutation != null)
                {
                    try { mutation.WaitAsync(s_deadline).GetAwaiter().GetResult(); } catch { }
                }
                store.Release(owner);
            }
            results.Add(new { name = sealing ? "accepted-producer-sealing-recovers-transient-contention" : "accepted-claim-release-recovers-transient-contention", passed = failure == null, error = failure?.ToString() });
        }
        {
            Exception failure = null;
            try
            {
                CheckWindowReturnContention(Path.Combine(root, "window-return"));
            }
            catch (Exception error)
            {
                failure = error;
                failures++;
            }
            results.Add(new
            {
                name = "window-return-rechecks-reservations-before-reading",
                passed = failure == null,
                error = failure?.ToString()
            });
        }
        File.WriteAllText(Path.Combine(root, "contention-checks.json"), JsonSerializer.Serialize(new { failures, results,
            effects = "Actual native ledger, capture coordinator, replay snapshot/export lifecycle with300tiny text inputs and controlled80ms/persistent lock schedules. Export is a2048byte stand-in; no child, engine, media, GPU, audio, UI, shortcut, startup or account catalog action." }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Accepted replay contention: {results.Count - failures}/{results.Count} passed");
        return failures == 0 ? 0 : 1;
    }
    static async Task<int> RunAsync(string root, bool queueOnly)
    {
        Directory.CreateDirectory(root);
        Log.DirectoryPath = root;
        var results = new List<object>();
        int failed = 0;
        async Task Check(string name, Func<string, Task> check)
        {
            if (queueOnly && !name.StartsWith("fifo-", StringComparison.Ordinal))
            {
                return;
            }
            try { await check(Path.Combine(root, name)); results.Add(new { name, result = "passed" }); }
            catch (Exception ex) { failed++; results.Add(new { name, result = "failed", error = ex.ToString() }); }
        }



        await Check("loaded-catalog-reaches-replay-and-status-with-withdrawal", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")), replaySeconds: 300);
            string catalog = Path.Combine(path, "catalog"); TrustedStorage.CreatePrivateDirectory(catalog);
            var controlledReceipt = ReplayCalibrationCatalogChecks.Fixture(catalog);
            string receiptPath = Path.Combine(catalog, ReplayCalibrationCatalog.FileName);
            File.WriteAllBytes(receiptPath, JsonSerializer.SerializeToUtf8Bytes(controlledReceipt));
            f.Source.Segments(0, 300);
            f.Source.ExporterIdentity = ReplayReferenceModel.ExporterIdentity;
            f.Source.OutputEstimate = selection => ReplayCalibrationCatalog.LoadFrom(catalog, ReplayCalibrationCatalogChecks.ControlledHost)
                .Estimate(selection, controlledReceipt.Model.Scope, f.Source.ReplayInfo.Directory, ReplayCalibrationCatalogChecks.ControlledHost);
            var elapsed = Stopwatch.StartNew();
            var accepted = f.Save(300); Require(accepted.Accepted, accepted.Rejection);
            var saved = await accepted.Completion.WaitAsync(TimeSpan.FromSeconds(60));
            if (!saved.Succeeded)
            {
                File.WriteAllText(Path.Combine(path, "failed-save-diagnostics.json"), JsonSerializer.Serialize(new { saved, diagnostics = f.Diagnostics.TakeLast(8).ToArray(), f.Source.ExportObservation }));
            }
            Require(saved.Succeeded, saved.Error);
            File.WriteAllText(Path.Combine(path, "full-selection-cost.json"), JsonSerializer.Serialize(new { elapsedMilliseconds = elapsed.Elapsed.TotalMilliseconds, f.Files.InventoryLeafReads, f.Files.Copies, f.Source.ExportObservation }));
            var metrics = new RecorderMetrics(); f.Cache.Status.OutputDemand.WriteMetrics(metrics);
            Require(metrics.ReplayOutputDemandKind == "CalibratedEstimate" && metrics.ReplayOutputDemandRevision == controlledReceipt.Model.Revision
                && metrics.ReplayOutputDemandReason == null, "Loaded evidence must reach actual replay admission and ordinary metrics projection.");
            File.Delete(receiptPath); // Controlled task receipt, never an installed catalog.
            accepted = f.Save(300); Require(!accepted.Accepted && accepted.Rejection.Contains("unmeasured"), "Withdrawal must reject before accepting an unreserved output.");
            f.Cache.Status.OutputDemand.WriteMetrics(metrics);
            Require(metrics.ReplayOutputDemandKind == "Unmeasured" && metrics.ReplayOutputDemandRevision == null
                && !string.IsNullOrWhiteSpace(metrics.ReplayOutputDemandReason),
                "Withdrawal must remain explicit after rejection.");
        });

        await Check("aggregate-content-reads-keep-storage-fresh", path => CheckExportReadCadence(path, stalled: false));
        await Check("uninterrupted-content-read-rejects-stale-storage", path => CheckExportReadCadence(path, stalled: true));
        await Check("under-horizon-content-reads-keep-storage-fresh", path => CheckExportReadCadence(path, stalled: false, cooperativeReadMilliseconds: 650));

        await Check("shared-volume-ordinary-replay-admission", async path =>
        {
            var authority = new ReplayVolumeReservations(Path.Combine(path, "authority"));
            using var first = new Fixture(Path.Combine(path, "first"), reservations: authority);
            using var second = new Fixture(Path.Combine(path, "second"), reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            long free = 20480;
            foreach (var f in new[] { first, second })
            {
                f.Source.Segments(0, 1);
                f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-shared-reference", s.Identity,
                    s.ExporterIdentity, "shared-volume", 4096, 4096, false, null);
                f.Files.CapacityObservation = _ => new("shared-volume", 4096, free);
                f.Files.Observation = p => new("shared-volume", p, 4096, new FileInfo(p).Length, 4096);
            }
            first.Source.ExportRelease = Signal();
            var accepted = first.Save(1);
            await first.Source.ExportEntered.Task.WaitAsync(s_deadline);
            try
            {
                // First snapshot has materialized; its output still needs 4096.
                // Second's own 12288 fits, but 4096 + 12288 cannot fit 12288.
                free = 12288;
                var rejected = second.Save(1);
                if (rejected.Accepted)
                {
                    await Finish(rejected);
                }
                Require(!rejected.Accepted && second.Files.Copies == 0 && second.Source.ExportCount == 0,
                    "Another profile's remaining output promise must reject this otherwise exact-fit ordinary replay.");
            }
            finally { first.Source.ExportRelease.TrySetResult(); }
            Require((await Finish(accepted)).Succeeded, "The first accepted replay must retain successful publication.");
            Require((await Finish(second.Save(1))).Succeeded, "Confirmed completion must release the first promise for the next exact-fit replay.");
        });

        await Check("shared-volume-open-tail-reserves-before-acceptance", async path =>
        {
            var entered = Signal(); var release = Signal(); Fixture fixture = null;
            var authority = new ReplayVolumeReservations(Path.Combine(path, "authority"));
            using var f = fixture = new Fixture(path, reservations: authority, wait: async () =>
            {
                entered.TrySetResult(); await release.Task.WaitAsync(s_deadline); fixture.Source.Segments(0, 2);
            });
            f.Source.Segments(0, 1);
            var target = ReplayStorage.ObserveCapacity(f.Destination);
            f.Files.CapacityObservation = _ => target with { AvailableBytes = 4_000_000_000 };
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-open-envelope", s.Identity,
                s.ExporterIdentity, target.Volume, target.AllocationUnit, 2 * target.AllocationUnit, !s.Closed, null,
                s.Closed ? null : 4 * target.AllocationUnit);
            try
            {
                var accepted = f.Save(2); Require(accepted.Accepted, accepted.Rejection);
                await entered.Task.WaitAsync(s_deadline);
                Require(authority.ObserveUnreserved(f.Destination, f.Files).Bytes == 4_000_000_000 - 6 * target.AllocationUnit,
                    "Accepted unfinished-tail work must charge the entire copy/concat plus output envelope, before any copying.");
                Require(f.Files.Copies == 0 && f.Source.ExportCount == 0, "Tail waiting must not copy or export incomplete input.");
                release.TrySetResult();
                Require((await Finish(accepted)).Succeeded, "Closed selection must replace, rather than add to, its initial envelope.");
                Require(authority.ObserveUnreserved(f.Destination, f.Files).Bytes == 4_000_000_000, "Successful closed export must release all future promises.");
            }
            finally { release.TrySetResult(); }
        });
        await Check("shared-volume-unmeasured-rejects-before-acceptance", path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            var rejected = f.Save();
            Require(!rejected.Accepted && rejected.Rejection.Contains("unmeasured") && f.Source.ExportCount == 0 && f.Files.Copies == 0,
                "Account-wide promises cannot treat unknown output demand as zero.");
            Require(Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Length == 0, "Rejected work must create no snapshot.");
            return Task.CompletedTask;
        });
        await Check("stopped-capture-export-observes-external-pressure", async path =>
        {
            var authority = new ReplayVolumeReservations(Path.Combine(path, "authority"), ReplayStorageSafety.MinimumBytes);
            using var f = new Fixture(path, reservations: authority);
            f.Source.Segments(0, 1); f.Source.StopCapture();
            var target = ReplayStorage.ObserveCapacity(f.Destination); long free = 3_000_000_000;
            long promise = 2 * target.AllocationUnit;
            long coveredFree = ReplayStorageSafety.MinimumBytes + promise - 1;
            var coveredSamples = Signal(); int coveredQueries = 0, pressureQueries = 0, callbacks = 0;
            f.Files.CapacityObservation = _ =>
            {
                long sample = Volatile.Read(ref free);
                if (sample == coveredFree && Interlocked.Increment(ref coveredQueries) >= 2)
                {
                    coveredSamples.TrySetResult();
                }
                if (sample == promise - 1)
                {
                    Interlocked.Increment(ref pressureQueries);
                }
                return target with { AvailableBytes = sample };
            };
            f.Cache.StorageObservedForChecks = trace => { if (trace.Scope == "Callback")
            {
                Interlocked.Increment(ref callbacks);
            }
            };
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-pressure", s.Identity,
                s.ExporterIdentity, target.Volume, target.AllocationUnit, promise, false, null);
            bool published = false; f.Files.Published = () => published = true;
            f.Source.ExportRelease = Signal();
            var accepted = f.Save(1); await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            // Capture's acquisition floor is distinct from accepted-work cover.
            // Two queries prove the single pending observer consumed the first
            // below-floor sample and continued polling while export remained held.
            Volatile.Write(ref free, coveredFree);
            await coveredSamples.Task.WaitAsync(s_deadline);
            Require(!accepted.Completion.IsCompleted && Volatile.Read(ref callbacks) >= 2,
                "Covered stopped-capture export must remain active and guarded below the acquisition floor.");
            Volatile.Write(ref free, promise - 1);
            var result = await Finish(accepted);
            File.WriteAllText(Path.Combine(path, "pressure-evidence.json"), JsonSerializer.Serialize(new {
                promise, coveredFree, pressureFree = promise - 1, coveredQueries, pressureQueries, callbacks, published,
                result, f.Source.ExportObservation }));
            Require(!result.Succeeded && f.Source.ExportCount == 1 && File.Exists(f.Source.Chunk(0))
                && Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Length == 1,
                "Pressure while acquisition is stopped must fail the owned export and retain its inputs without retry.");
            Require(pressureQueries > 0 && !published && result.Error.Contains("no longer covers all outstanding commitments"),
                "Actual commitment undercoverage must reach the guard and fail before publication: " + result.Error);
        });
        await Check("accepted-export-materialization-preserves-minimum-floor", async path =>
        {
            var authority = new ReplayVolumeReservations(Path.Combine(path, "authority"), ReplayStorageSafety.MinimumBytes);
            using var f = new Fixture(path, reservations: authority);
            f.Source.Segments(0, 1); f.Source.StopCapture();
            var target = ReplayStorage.ObserveCapacity(f.Destination); long free = 3_000_000_000;
            f.Files.CapacityObservation = _ => target with { AvailableBytes = Volatile.Read(ref free) };
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-materialization-floor", s.Identity,
                s.ExporterIdentity, target.Volume, target.AllocationUnit, 2 * target.AllocationUnit, false, null);
            bool published = false; f.Files.Published = () => published = true;
            f.Source.ExportRelease = Signal();
            var accepted = f.Save(1); await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            // Still covers the complete accepted promise, but final allocation
            // validation must preserve the configured minimum-unreserved floor.
            Volatile.Write(ref free, ReplayStorageSafety.MinimumBytes - 1);
            f.Source.ExportRelease.TrySetResult();
            var result = await Finish(accepted);
            Require(!result.Succeeded && !published && result.Error.Contains("minimum unreserved floor")
                && File.Exists(f.Source.Chunk(0)) && Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Length == 1,
                "Materialization must retain its minimum floor and unpublished evidence: " + result.Error);
        });
        await Check("shared-volume-qualified-exporter-absence", async path =>
        {
            var authority = new ReplayVolumeReservations(Path.Combine(path, "authority"));
            using var f = new Fixture(path, reservations: authority);
            f.Source.Segments(0, 1);
            var target = ReplayStorage.ObserveCapacity(f.Destination);
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-absence", s.Identity,
                s.ExporterIdentity, target.Volume, target.AllocationUnit, 2 * target.AllocationUnit, false, null);
            f.Source.ExportAction = () => f.Source.ProducerAbsent = false;
            var result = await Finish(f.Save(1));
            Require(!result.Succeeded && Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Length == 1,
                "Unknown producer absence must retain inputs and qualified output claims.");
            var blocked = f.Save(1);
            Require(!blocked.Accepted, "A retained shared promise must block a second replay while producer absence is unknown.");
            f.Source.ProducerAbsent = true; f.Source.ExportAction = null;
            Require((await Finish(f.Save(1))).Succeeded, "Confirmed later absence permits new work without erasing retained media.");
        });
        await Check("stopped-capture-export-observes-model-withdrawal", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.Source.Segments(0, 1); f.Source.StopCapture();
            var target = ReplayStorage.ObserveCapacity(f.Destination); bool withdrawn = false;
            f.Source.OutputEstimate = s => Volatile.Read(ref withdrawn) ? ReplayOutputDemand.Unmeasured("Controlled model withdrawal.")
                : new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-withdrawal", s.Identity,
                    s.ExporterIdentity, target.Volume, target.AllocationUnit, 2 * target.AllocationUnit, false, null);
            f.Source.ExportRelease = Signal();
            var accepted = f.Save(1); await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            Volatile.Write(ref withdrawn, true);
            var result = await Finish(accepted);
            Require(!result.Succeeded && result.Error.Contains("calibration changed") && File.Exists(f.Source.Chunk(0))
                && Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Length == 1,
                "Model withdrawal must fail stopped-source export without losing protected footage or retrying.");
        });

        await Check("shared-volume-release-before-publication-and-cleanup", async path =>
        {
            var authority = new ReplayVolumeReservations(Path.Combine(path, "authority"));
            using var f = new Fixture(path, reservations: authority);
            var target = ReplayStorage.ObserveCapacity(f.Destination);
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-release-reference", s.Identity,
                s.ExporterIdentity, target.Volume, target.AllocationUnit, 2 * target.AllocationUnit, false, null);
            int observations = 0;
            void ObserveOtherProfile()
            {
                var remaining = authority.ObserveUnreserved(f.Destination, f.Files);
                Require(remaining.Bytes > 0, "Another profile must observe released growth after producer absence.");
                observations++;
            }
            f.Files.Published = ObserveOtherProfile;
            f.Files.DeletedDirectory = p => { if (Path.GetFileName(p).StartsWith("save-"))
            {
                ObserveOtherProfile();
            }
            };
            var saved = await Finish(f.Save());
            Require(saved.Succeeded && observations == 2 && string.IsNullOrEmpty(f.Cache.Status.StorageError),
                "Publication and snapshot cleanup must not leave durable claims naming disappeared paths.");
        });

        await Check("shared-volume-publication-stays-saved-after-ledger-lock", async path =>
        {
            string authorityPath = Path.Combine(path, "authority");
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(authorityPath));
            var target = ReplayStorage.ObserveCapacity(f.Destination);
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-release-reference", s.Identity,
                s.ExporterIdentity, target.Volume, target.AllocationUnit, 2 * target.AllocationUnit, false, null);
            FileStream block = null;
            try
            {
                f.Files.Published = () => block = new FileStream(Path.Combine(authorityPath, "replay-volume-reservations.json"),
                    FileMode.Open, FileAccess.Read, FileShare.Read);
                var saved = await Finish(f.Save());
                Require(saved.Succeeded && File.Exists(saved.File) && string.IsNullOrEmpty(f.Cache.Status.StorageError),
                    "A ledger lock after publication cannot recreate completed ownership or reverse Saved.");
                Require(!f.Save().Accepted, "A newly inaccessible ledger still blocks fresh admission.");
                block.Dispose(); block = null; f.Files.Published = null;
                Require((await Finish(f.Save())).Succeeded, "A restored ledger permits a new replay without stale prior growth.");
            }
            finally { block?.Dispose(); f.Files.Published = null; }
        });

        await Check("shared-volume-prepublication-failure-retains-anchors", async path =>
        {
            string authorityPath = Path.Combine(path, "authority");
            var authority = new ReplayVolumeReservations(authorityPath);
            using var f = new Fixture(path, reservations: authority);
            var target = ReplayStorage.ObserveCapacity(f.Destination);
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-release-reference", s.Identity,
                s.ExporterIdentity, target.Volume, target.AllocationUnit, 2 * target.AllocationUnit, false, null);
            FileStream block = null; bool published = false;
            try
            {
                f.Files.Published = () => published = true;
                f.Source.OutputWritten = _ => block = new FileStream(Path.Combine(authorityPath, "replay-volume-reservations.json"),
                    FileMode.Open, FileAccess.Read, FileShare.Read);
                var failed = await Finish(f.Save());
                Require(!failed.Succeeded && !published && !string.IsNullOrEmpty(f.Cache.Status.StorageError),
                    "Unreleased durable growth must fail before publication and report the blocker.");
                Require(Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Length == 1
                    && Directory.GetFiles(f.Destination, "*.partial.mp4").Length == 1,
                    "Failed update/release must retain inspectable output and snapshot anchors.");
                block.Dispose(); block = null;
                Require(authority.ObserveUnreserved(f.Destination, f.Files).Bytes > 0,
                    "Another profile must validate the retained holder after the I/O fault ends.");
                f.Source.OutputWritten = null;
                Require((await Finish(f.Save())).Succeeded, "Confirmed producer absence and successful release permit a later replay.");
            }
            finally { block?.Dispose(); f.Source.OutputWritten = null; }
        });
        await Check("output-storage-routine-refresh-coalesces", async path =>
        {
            using var f = new Fixture(path);
            var capacity = ReplayStorage.ObserveCapacity(path);
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-cadence",
                s.Identity, s.ExporterIdentity, capacity.Volume, capacity.AllocationUnit,
                ReplayReferenceModel.Round(16384, capacity.AllocationUnit), false, null);
            f.Source.ExportAction = () => f.Source.StorageBurst(1000);
            var saved = await Finish(f.Save());
            Require(saved.Succeeded && saved.Timing.StorageChecks is { Coalesced: >= 900, Observations: >= 3 },
                "Routine numeric-demand callbacks must coalesce while initial/export/validation boundaries actually refresh.");
        });
        await Check("optional-storage-traces-correlate-real-callbacks", async path =>
        {
            using var f = new Fixture(path);
            var capacity = ReplayStorage.ObserveCapacity(path);
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-trace",
                s.Identity, s.ExporterIdentity, capacity.Volume, capacity.AllocationUnit, 16384, false, null);
            var traces = new List<ReplayStorageTrace>();
            f.Cache.StorageObservedForChecks = traces.Add;
            f.Source.ExportAction = () => f.Source.StorageBurst(4);
            var saved = await Finish(f.Save());
            Require(saved.Succeeded && traces.Any(t => t.Scope == "Callback") && traces.Any(t => t.Scope == "FullObservation")
                && traces.Any(t => t.Scope == "Capacity" && t.ParentOrdinal != 0), "Actual nested storage trace missing.");
            foreach (var trace in traces)
            {
                Require(trace.Error == null && trace.CompletedQpc >= trace.StartedQpc && trace.Phases.All(s => s.StartedQpc >= trace.StartedQpc
                    && s.CompletedQpc >= s.StartedQpc && s.CompletedQpc <= trace.CompletedQpc), "Invalid trace clock/error.");
                if (trace.ParentOrdinal != 0)
                {
                    Require(traces.Any(t => t.Ordinal == trace.ParentOrdinal), "Missing trace parent.");
                }
            }
            f.Cache.StorageObservedForChecks = null;
        });
        await Check("optional-trace-observer-cannot-mask-storage-failure", async path =>
        {
            using var f = new Fixture(path);
            var capacity = ReplayStorage.ObserveCapacity(path);
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "controlled-trace-error",
                s.Identity, s.ExporterIdentity, capacity.Volume, capacity.AllocationUnit, 16384, false, null);
            var traces = new List<ReplayStorageTrace>();
            f.Cache.StorageObservedForChecks = trace => {
                traces.Add(trace);
                if (trace.Error != null)
                {
                    throw new IOException("diagnostic observer sentinel");
                }
            };
            f.Source.OutputWritten = _ => f.Files.CapacityObservation = _ => throw new IOException("primary storage sentinel");
            try
            {
                var saved = await Finish(f.Save());
                Require(!saved.Succeeded && saved.Error.Contains("primary storage sentinel", StringComparison.Ordinal)
                    && traces.Any(t => t.Error?.Contains("primary storage sentinel", StringComparison.Ordinal) == true
                        && t.ObserverError?.Contains("diagnostic observer sentinel", StringComparison.Ordinal) == true),
                    "Optional observer replaced or hid the real storage failure.");
            }
            finally { f.Files.CapacityObservation = null; f.Cache.StorageObservedForChecks = null; }
        });
        foreach (bool duringValidation in new[] { false, true })
        {
            await Check("output-storage-forced-check-detects-fast-" + (duringValidation ? "validation" : "export") + "-demand-change", async path =>
            {
                using var f = new Fixture(path);
                var capacity = ReplayStorage.ObserveCapacity(path); bool changed = false;
                f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, changed ? "controlled-new" : "controlled-original",
                    s.Identity, s.ExporterIdentity, capacity.Volume, capacity.AllocationUnit,
                    ReplayReferenceModel.Round(16384, capacity.AllocationUnit), false, null);
                if (duringValidation)
                {
                    f.Source.ValidationAction = () => changed = true;
                }
                else
                {
                    f.Source.OutputWritten = _ => changed = true;
                }
                var saved = await Finish(f.Save());
                Require(!saved.Succeeded && saved.Error.Contains("calibration", StringComparison.OrdinalIgnoreCase)
                    && !Directory.GetFiles(f.Destination, "Replay-*.mp4").Any(file => !file.EndsWith(".partial.mp4", StringComparison.Ordinal)),
                    "A changed demand inside the coalesced interval must fail its forced check before publication.");
                Require(Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Length == 1,
                    "Forced storage-evidence rejection must retain its protected snapshot.");
            });
        }
        await Check("output-reservation-actual-volume-tracer", async path =>
        {
            using var f = new Fixture(path);
            f.Source.Segments(0, 1);
            long outputFree = 4095;
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "fixture-only-r1", s.Identity,
                s.ExporterIdentity, "volume-B", 4096, 4096, false, null);
            f.Files.CapacityObservation = p => p.StartsWith(f.Destination, StringComparison.OrdinalIgnoreCase)
                ? new("volume-B", 4096, outputFree) : new("volume-A", 4096, 1_000_000);
            f.Files.Observation = p => new(p.StartsWith(f.Destination, StringComparison.OrdinalIgnoreCase) ? "volume-B" : "volume-A",
                p, Path.GetFileName(p).StartsWith("chunk-") ? 1024 : p.EndsWith(".ts") || p.EndsWith("concat.txt") ? 4096 : 0,
                new FileInfo(p).Length, Path.GetFileName(p).StartsWith("chunk-") ? 1024 : 4096);
            var rejected = f.Save(1);
            if (rejected.Accepted)
            {
                await Finish(rejected);
            }
            Require(!rejected.Accepted && rejected.Rejection.Contains("output", StringComparison.OrdinalIgnoreCase)
                && f.Files.Copies == 0 && f.Source.ExportCount == 0,
                "One byte short on output volume B must reject before copies/export despite spare cache volume A.");
            outputFree = 4096;
            Require((await Finish(f.Save(1))).Succeeded, "Exact output allocation capacity must admit the real replay export path.");
        });

        await Check("output-reservation-same-volume-and-materialization", async path =>
        {
            using var f = new Fixture(path);
            f.Source.Segments(0, 1);
            long free = 12287;
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "fixture-only-r1", s.Identity,
                s.ExporterIdentity, "volume-V", 4096, 4096, false, null);
            f.Files.CapacityObservation = _ => new("volume-V", 4096, free);
            f.Files.Observation = p => new("volume-V", p,
                Path.GetFileName(p).StartsWith("chunk-") || p.EndsWith(".ts") || p.EndsWith("concat.txt") || p.EndsWith(".partial.mp4") ? 4096 : 0,
                new FileInfo(p).Length, 4096);
            var rejected = f.Save(1);
            if (rejected.Accepted)
            {
                await Finish(rejected);
            }
            Require(!rejected.Accepted, "Shared-volume 8192 input/concat plus 4096 output must reject 12287 free bytes.");
            free = 12288;
            f.Files.BeforeCopy = (_, _) => free = 8192;
            f.Source.ExportAction = () => free = 4096; // Both snapshot files now occupy their own extents.
            f.Source.OutputWritten = _ =>
            {
                free = 0; // Output is also materialized: there is no remaining allocation promise.
                f.Cache.Maintain(f.Id);
            };
            Require((await Finish(f.Save(1))).Succeeded, "Materialized snapshot/output bytes must not be subtracted again from current free capacity.");
        });

        await Check("output-reservation-late-tail-extension", async path =>
        {
            Fixture fixture = null;
            using var f = fixture = new Fixture(path, wait: () =>
            {
                fixture.Source.Segments(0, 2);
                return Task.CompletedTask;
            });
            f.Source.Segments(0, 1);
            f.Files.CapacityObservation = p => p.StartsWith(f.Destination, StringComparison.OrdinalIgnoreCase)
                ? new("volume-B", 4096, 4096) : new("volume-A", 4096, 1_000_000);
            f.Files.Observation = p => new("volume-A", p, Path.GetFileName(p).StartsWith("chunk-") ? 4096 : 0, new FileInfo(p).Length, 4096);
            f.Source.OutputEstimate = s => s.Closed
                ? new(ReplayOutputEvidenceKind.CalibratedEstimate, "fixture-only-r1", s.Identity, s.ExporterIdentity, "volume-B", 4096, 8192, false, null)
                : ReplayOutputDemand.Unmeasured("Tail has not closed; initial admission is provisional.");
            var accepted = f.Save(2);
            Require(accepted.Accepted, accepted.Rejection);
            var result = await Finish(accepted);
            Require(!result.Succeeded && result.Error.Contains("output capacity") && f.Source.ExportCount == 0 && f.Files.Copies == 0
                && File.Exists(f.Source.Chunk(0)) && File.Exists(f.Source.Chunk(1)),
                "A newly known tail must extend demand before copying/export, fail truthfully when it cannot fit, and preserve inputs.");
        });

        await Check("output-reservation-binding-and-unmeasured", async path =>
        {
            using var f = new Fixture(path);
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "fixture-only-r1", "stale-selection",
                s.ExporterIdentity, "not-consulted", 4096, 4096, false, null);
            var stale = f.Save();
            if (stale.Accepted)
            {
                await Finish(stale);
            }
            Require(!stale.Accepted && stale.Rejection.Contains("stale") && f.Source.ExportCount == 0, "Stale selection evidence must fail before export.");
            f.Source.OutputEstimate = null;
            Require((await Finish(f.Save())).Succeeded && f.Cache.Status.OutputDemand.Kind == ReplayOutputEvidenceKind.Unmeasured,
                "An unmeasured source must stay explicitly unmeasured while ordinary saves remain viable.");
        });

        await Check("output-reservation-publication-and-failed-cleanup", async path =>
        {
            using var f = new Fixture(path);
            f.Source.Segments(0, 1);
            f.Files.CapacityObservation = _ => new("volume-V", 4096, 1_000_000);
            f.Files.Observation = p => new("volume-V", p, 4096, new FileInfo(p).Length, 4096);
            f.Source.OutputEstimate = s => new(ReplayOutputEvidenceKind.CalibratedEstimate, "fixture-only-r1", s.Identity,
                s.ExporterIdentity, "volume-V", 4096, 4096, false, null);
            f.Files.FailCleanup = true;
            var result = await Finish(f.Save(1));
            Require(result.Succeeded && File.Exists(result.File) && !f.Cache.IsSaving
                && Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Length == 1,
                "Published output must remain Saved while failed cleanup keeps its allocated inputs observable.");
            Require((await Finish(f.Save(1))).Succeeded, "A stopped exporter must release future growth even when retained cleanup fails.");
        });

        await Check("known-input-capacity-equality-and-rejection", async path =>
        {
            using var f = new Fixture(path);
            f.Source.Segments(0, 1);
            long available = 8191;
            f.Files.CapacityObservation = _ => new("target-volume", 4096, available);
            f.Files.Observation = p => Path.GetFileName(p).StartsWith("chunk-")
                ? new("source-volume", p, 1024, 1000, 1024)
                : new("target-volume", p, p.EndsWith(".ts") || p.EndsWith("concat.txt") ? 4096 : 0, new FileInfo(p).Length, 4096);
            var rejected = f.Save(1);
            if (rejected.Accepted)
            {
                await Finish(rejected);
            }
            Require(!rejected.Accepted && rejected.Rejection.Contains("capacity", StringComparison.OrdinalIgnoreCase)
                && f.Files.Copies == 0 && f.Source.ExportCount == 0 && !Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Any(),
                "One 1000-byte input and concat need 8192 target bytes; 8191 must reject before responsibility or writes.");
            available = 8192;
            Require((await Finish(f.Save(1))).Succeeded && f.Files.Copies == 1 && f.Source.ExportCount == 1,
                "Literal known-input equality must admit an ordinary export; source allocation is already reflected in free space.");
        });

        await Check("known-input-target-unit-and-shared-pool", async path =>
        {
            using var f = new Fixture(path);
            f.Source.Segments(0, 2);
            File.WriteAllText(f.Source.Chunk(1), File.ReadAllText(f.Source.Chunk(0)));
            long unit = 4096, available = 12287;
            f.Files.CapacityObservation = _ => new("target-volume", unit, available);
            f.Files.Observation = p => new(Path.GetFileName(p).StartsWith("chunk-") ? "other-source-volume" : "target-volume", p,
                p.EndsWith(".ts") || p.EndsWith("concat.txt") ? unit : 0, 1000, unit);
            Require(!f.Save(2).Accepted, "Two copy names on one target need12288 total, not separate8192 allowances.");
            available = 12288;
            Require((await Finish(f.Save(2))).Succeeded, "Shared target finite equality failed.");
            f.Source.Segments(0, 1);
            unit = 65536; available = 131071;
            f.Files.Observation = p => Path.GetFileName(p).StartsWith("chunk-") ? new("source-volume", p, 4096, 1000, 4096)
                : new("target-volume", p, p.EndsWith(".ts") || p.EndsWith("concat.txt") ? 65536 : 0, 1000, 65536);
            Require(!f.Save(1).Accepted, "A source4096 unit cannot fund target65536 copy+concat demand131072.");
            available = 131072;
            Require((await Finish(f.Save(1))).Succeeded, "Target-unit equality failed.");
        });

        await Check("known-input-materialized-remainder-and-sampling", async path =>
        {
            foreach (bool enough in new[] { true, false })
            {
                using var f = new Fixture(Path.Combine(path, enough ? "equal655" : "short654"));
                f.Source.Segments(0, 1);
                long available = 1055;
                bool copying = false;
                f.Files.CapacityObservation = _ => new("volume-V", 1, available);
                f.Files.BeforeCopy = (_, _) => copying = true;
                f.Files.Observation = p =>
                {
                    if (Path.GetFileName(p) == "000000.ts")
                    {
                        Require(copying, "Snapshot was observed before copy setup.");
                        available = enough ? 655 : 654; // Post-materialization free, set by inventory BEFORE capacity.
                        return new("volume-V", p, 400, 1000, 1);
                    }
                    return new("volume-V", p, 0, Path.GetFileName(p).StartsWith("chunk-") ? 1000 : new FileInfo(p).Length, 1);
                };
                var result = await Finish(f.Save(1));
                Require(result.Succeeded == enough && f.Files.Copies == 1 && f.Source.ExportCount == (enough ? 1 : 0),
                    "Remaining600 + exact concat55 must fit655, reject654, without crediting materialization against pre-write free.");
                if (enough)
                {
                    Require(Encoding.UTF8.GetByteCount(string.Join(Environment.NewLine, f.Source.Concat) + Environment.NewLine) == 55,
                    "The Windows one-input concat including its explicit inpoint must be55 bytes.");
                }
            }
        });

        await Check("known-input-link-discharge-and-fallback", async path =>
        {
            foreach (bool linked in new[] { true, false })
            {
                using var f = new Fixture(Path.Combine(path, linked ? "linked" : "fallback"));
                f.Source.Segments(0, 1);
                long available = 8192;
                f.Files.RealHardLinks = linked;
                f.Files.CapacityObservation = _ => new("volume-V", 4096, available);
                f.Files.Observation = p => new("volume-V", linked && Path.GetFileName(p) == "000000.ts" ? f.Source.Chunk(0) : p,
                    p.EndsWith(".ts") ? 4096 : 0, p.EndsWith(".ts") ? 1000 : 0, 4096);
                f.Files.BeforeLink = () => available = linked ? 4096 : 4095;
                var result = await Finish(f.Save(1));
                Require(result.Succeeded == linked && f.Files.Copies == 0 && f.Source.ExportCount == (linked ? 1 : 0),
                    "Successful hard link must discharge copy demand while reserving concat; failed fallback must recheck capacity before copying. Native link error=" + f.Files.LinkError);
            }
        });

        await Check("known-input-target-retargeting-cannot-credit-old-claim", async path =>
        {
            foreach (string changed in new[] { "capacity-volume", "capacity-unit", "extent-volume", "extent-unit" })
            {
                using var f = new Fixture(Path.Combine(path, changed));
                f.Source.Segments(0, 1);
                bool retargeted = false;
                f.Files.CapacityObservation = _ => new(retargeted && changed == "capacity-volume" ? "volume-W" : "volume-V",
                    retargeted && changed == "capacity-unit" ? 8192 : 4096, 8192);
                f.Files.Observation = p => new(retargeted && changed == "extent-volume" && Path.GetFileName(p) == "000000.ts" ? "volume-W" : "volume-V", p,
                    p.EndsWith(".ts") ? 4096 : 0, p.EndsWith(".ts") ? 1000 : 0,
                    retargeted && changed == "extent-unit" && Path.GetFileName(p) == "000000.ts" ? 8192 : 4096);
                f.Files.BeforeLink = () => retargeted = true;
                var failed = await Finish(f.Save(1));
                Require(!failed.Succeeded && failed.Error.Contains("target", StringComparison.OrdinalIgnoreCase)
                    && f.Source.ExportCount == 0 && !f.Cache.IsSaving && f.Files.Copies == (changed.StartsWith("extent-") ? 1 : 0),
                    "A changed target observation cannot discharge or migrate an accepted volume-V claim: " + changed);
                retargeted = false; f.Files.BeforeLink = null;
                Require((await Finish(f.Save(1))).Succeeded, "Retarget failure leaked a claim or poisoned the next valid request.");
            }
        });

        await Check("known-input-invalid-capacity-and-coherent-sampling", async path =>
        {
            using var f = new Fixture(path);
            f.Source.Segments(0, 1);
            f.Files.Observation = p => new("volume-V", p, p.EndsWith(".ts") ? 4096 : 0, p.EndsWith(".ts") ? 1000 : 0, 4096);
            foreach (var observe in new Func<string, ReplayVolumeCapacity>[] {
                _ => throw new UnauthorizedAccessException("controlled capacity denial"),
                _ => throw new System.ComponentModel.Win32Exception(5),
                _ => null,
                _ => new("", 4096, 8192), _ => new("volume-V", 0, 8192),
                _ => new("volume-V", 4096, -1), _ => new("volume-V", 4096, 0),
                _ => new("volume-V", long.MaxValue, long.MaxValue) })
            {
                f.Files.CapacityObservation = observe;
                var failed = f.Save(1);
                Require(!failed.Accepted && !string.IsNullOrEmpty(failed.Rejection) && !f.Cache.IsSaving
                    && f.Files.Copies == 0 && f.Source.ExportCount == 0 && !Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Any(),
                    "Unknown/denied/invalid/overflow capacity must reject before responsibility, rather than use unlimited or zero-demand fallback.");
            }
            int observations = 0;
            f.Files.CapacityObservation = _ => new("volume-V", 4096, Interlocked.Increment(ref observations) == 1 ? 8192 : 8191);
            Require(!f.Save(1).Accepted, "Later lower same-volume availability cannot be maximized with an earlier sample.");
            f.Files.CapacityObservation = _ => new("volume-V", 4096, 8192);
            Require((await Finish(f.Save(1))).Succeeded, "Capacity failure poisoned a later valid ordinary export.");
        });

        await Check("known-input-late-selection-extension", async path =>
        {
            Fixture fixture = null;
            var time = new ManualTime();
            using var f = fixture = new Fixture(path, time: time, wait: () =>
            {
                fixture.Source.Segments(0, 2); time.Advance(); return Task.CompletedTask;
            });
            f.Source.Segments(0, 1);
            long available = 8192;
            f.Files.CapacityObservation = _ => new("volume-V", 4096, available);
            f.Files.Observation = p => new("volume-V", p, p.EndsWith(".ts") ? 4096 : 0, p.EndsWith(".ts") ? 1000 : 0, 4096);
            var accepted = f.Save(2);
            Require(accepted.Accepted, "Initially known single input should fit; no invented unfinished-tail bound.");
            var failed = await Finish(accepted);
            Require(!failed.Succeeded && failed.Error.Contains("capacity", StringComparison.OrdinalIgnoreCase)
                && f.Files.Copies == 0 && f.Source.ExportCount == 0 && !f.Cache.IsSaving,
                "Later two-input plan needs12288 and must fail explicitly before copies when only8192 is available.");
            available = 12288;
            Require((await Finish(f.Save(2))).Succeeded, "Failed late-plan extension leaked the accepted request's claim.");
        });

        await Check("known-input-preserves-budget-and-maintenance-seams", async path =>
        {
            using var f = new Fixture(path);
            f.Source.Segments(0, 1);
            bool denied = false, checkedBudget = false;
            int observations = 0;
            f.Files.CapacityObservation = _ => { observations++; return denied ? throw new UnauthorizedAccessException("controlled later capacity denial") : new("volume-V", 4096, 8192); };
            f.Files.Observation = p => new("volume-V", p, p.EndsWith(".ts") ? 4096 : 0, p.EndsWith(".ts") ? 1000 : 0, 4096);
            f.Files.BeforeCopy = (_, _) =>
            {
                denied = true;
                int before = observations;
                f.Cache.ValidateBudget(1_000_000);
                f.Cache.Maintain(f.Id);
                Require(observations == before && f.Cache.IsSaving, "Unrelated P05/maintenance consulted capacity or discarded the accepted claim.");
                checkedBudget = true;
            };
            var failed = await Finish(f.Save(1));
            Require(checkedBudget && !failed.Succeeded && failed.Error.Contains("capacity denial") && !f.Cache.IsSaving,
                "Only subsequent known-input growth should observe the capacity denial and fail the accepted request.");
            denied = false; f.Files.BeforeCopy = null;
            Require((await Finish(f.Save(1))).Succeeded, "Capacity denial poisoned an explicit later safe request.");
        });

        await Check("known-input-concurrent-rejection-and-retirement", async path =>
        {
            using var f = new Fixture(path);
            f.Source.Segments(0, 1);
            long available = 8192;
            var entered = Signal(); var release = Signal();
            f.Files.CapacityObservation = _ => new("volume-V", 4096, available);
            f.Files.Observation = p => new("volume-V", p, p.EndsWith(".ts") ? 4096 : 0, p.EndsWith(".ts") ? 1000 : 0, 4096);
            f.Files.BeforeCopy = (_, _) => { entered.TrySetResult(); release.Task.WaitAsync(s_deadline).GetAwaiter().GetResult(); };
            var accepted = f.Save(1);
            Task retirement = null;
            try
            {
                await entered.Task.WaitAsync(s_deadline);
                string otherDestination = Path.Combine(path, "different-destination");
                var replacement = new Source(Path.Combine(path, "buffer", "session-replacement")); replacement.Segments(0, 3);
                var id = f.Cache.RegisterSession(replacement);
                Require(!f.Cache.TrySave(id, replacement.Trigger(3), otherDestination).Accepted && f.Cache.IsSaving,
                    "A concurrent submission replaced or cleared an accepted request's claims.");
                retirement = f.Cache.RetireSessionAsync(f.Id);
                Require(!retirement.IsCompleted && !f.Source.Disposed, "Retirement reclaimed accepted input-copy resources.");
            }
            finally { release.TrySetResult(); }
            var saved = await Finish(accepted);
            if (retirement != null)
            {
                await retirement.WaitAsync(s_deadline);
            }
            Require(saved.Succeeded && Path.GetDirectoryName(saved.File) == f.Destination && f.Source.Disposed
                && f.Source.Concat[1] == "duration 1.000000" && !f.Cache.IsSaving,
                "Concurrent/retired save lost its original destination, cutoff or completion lifetime.");
        });

        await Check("known-input-production-capacity-observer", path =>
        {
            Directory.CreateDirectory(path);
            string sentinel = Path.Combine(path, "ordinary-file");
            File.WriteAllText(sentinel, "task-owned capacity sentinel");
            var files = new ReplayFiles();
            var direct = files.ObserveCapacity(path);
            var alias = files.ObserveCapacity(Path.Combine(path, "."));
            string absent = Path.Combine(path, "not-created", "child");
            var future = files.ObserveCapacity(absent);
            var extent = files.Observe(sentinel);
            Require(!string.IsNullOrWhiteSpace(direct.Volume) && direct.AllocationUnit > 0 && direct.AvailableBytes >= 0
                && direct.Volume == alias.Volume && direct.Volume == future.Volume && direct.Volume == extent.Volume
                && direct.AllocationUnit == alias.AllocationUnit && direct.AllocationUnit == future.AllocationUnit
                && direct.AllocationUnit == extent.AllocationUnit && !Directory.Exists(Path.Combine(path, "not-created"))
                && File.ReadAllText(sentinel) == "task-owned capacity sentinel", "Native observer lost actual-volume identity or created/changed its inspected paths.");
            bool rejected = false;
            try { files.ObserveCapacity(Path.Combine(sentinel, "child")); } catch (IOException) { rejected = true; }
            Require(rejected, "A regular-file ancestor was mistaken for safely absent directory storage.");
            File.WriteAllText(Path.Combine(path, "capacity-smoke.json"), JsonSerializer.Serialize(new { direct, alias, future, extent }, WorkerProtocol.Json));
            return Task.CompletedTask;
        });

        await Check("budget-reduction-validates-without-changing-current-budget", async path =>
        {
            using var f = new Fixture(path, budget: 100_000_000);
            f.Files.CapacityObservation = _ => new("volume-C", 1, long.MaxValue);
            string retained = Path.Combine(path, "buffer", "session-retained", "retained.ts");
            Directory.CreateDirectory(Path.GetDirectoryName(retained)); File.WriteAllText(retained, "protected");
            f.Files.Observation = p => new("volume-C", p, p == f.Source.Chunk(0) ? 30_000_000 : p == retained ? 25_000_000 : 0,
                p == f.Source.Chunk(0) ? 30_000_000 : 0, 1);
            bool rejected = false;
            try { f.Cache.ValidateBudget(50_000_000); } catch (IOException) { rejected = true; }
            Require(rejected && f.Cache.Status.CacheBytes == 55_000_000 && File.ReadAllText(retained) == "protected",
                "B01: a 50M reduction must reject 55M retained demand without deleting it.");
            // The original 100M ceiling still admits 55M actual plus 30M copies.
            Require((await Finish(f.Save())).Succeeded, "Rejected preflight changed the current cache budget or poisoned save admission.");
        });

        await Check("budget-reduction-equality-identities-and-unknown", path =>
        {
            using var f = new Fixture(path, budget: 100_000_000);
            f.Files.Observation = p => new("volume-C", p, p == f.Source.Chunk(0) ? 30_000_000 : p == f.Source.Chunk(1) ? 20_000_000 : 0, 0, 1);
            f.Cache.ValidateBudget(50_000_000); // Literal known equality B02.
            f.Files.Observation = p => new("volume-C", p.EndsWith(".ts") ? "shared-A" : p, p.EndsWith(".ts") ? 45_000_000 : 0, 0, 1);
            f.Cache.ValidateBudget(50_000_000); // Several names, one allocation B03.
            File.WriteAllText(f.Source.Chunk(1), File.ReadAllText(f.Source.Chunk(0)));
            f.Files.Observation = p => new("volume-C", p, p == f.Source.Chunk(0) || p == f.Source.Chunk(1) ? 30_000_000 : 0, 0, 1);
            bool copiedRejected = false; try { f.Cache.ValidateBudget(50_000_000); } catch (IOException) { copiedRejected = true; }
            Require(copiedRejected, "B04: equal-content distinct copied allocations must reject a 50M reduction with60M demand.");
            foreach (var observation in new Func<string, ReplayFileExtent>[] {
                _ => throw new UnauthorizedAccessException("controlled denied observation"),
                p => new("", p, 1, 1, 1), p => new("volume-C", p, -1, 1, 1),
                p => new("volume-C", p, long.MaxValue, 1, 1),
                p => new("volume-C", "same-identity", p == f.Source.Chunk(0) ? 100 : 200, 0, 1) })
            {
                f.Files.Observation = observation; bool rejected = false;
                try { f.Cache.ValidateBudget(50_000_000); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException) { rejected = true; }
                Require(rejected, "B06: unknown/denied/inconsistent/overflow cannot imply empty demand.");
            }
            return Task.CompletedTask;
        });
        await Check("budget-reduction-keeps-pending-copy-obligations", async path =>
        {
            using var f = new Fixture(path, budget: 100_000_000);
            f.Files.CapacityObservation = _ => new("volume-C", 1, long.MaxValue);
            var entered = Signal(); var release = Signal();
            f.Files.Observation = p => new("volume-C", p, p == f.Source.Chunk(0) ? 30_000_000 : 0, p == f.Source.Chunk(0) ? 30_000_000 : 0, 1);
            f.Files.BeforeCopy = (_, _) => { entered.TrySetResult(); release.Task.WaitAsync(s_deadline).GetAwaiter().GetResult(); };
            var accepted = f.Save();
            try
            {
                await entered.Task.WaitAsync(s_deadline);
                bool rejected = false; try { f.Cache.ValidateBudget(50_000_000); } catch (IOException) { rejected = true; }
                Require(rejected && f.Cache.Status.Saving, "Pending copy demand was ignored or an accepted save was displaced.");
            }
            finally { release.TrySetResult(); }
            Require((await Finish(accepted)).Succeeded, "A rejected reduction harmed the accepted save.");
        });

        await Check("storage-shared-extent-status", path =>
        {
            using var f = new Fixture(path);
            // Three names model the same physical extent; manifests are separately modeled empty.
            f.Files.Observation = p => new("volume-C", Path.GetFileName(p).StartsWith("chunk-") ? "extent-A" : p,
                Path.GetFileName(p).StartsWith("chunk-") ? 1000 : 0, 1000, 1);
            Require(f.Cache.Status.CacheBytes == 1000, "E01: hard-link names and lifetime pins must charge one physical extent once.");
            return Task.CompletedTask;
        });
        await Check("storage-retained-input-copy-admission", async path =>
        {
            using var f = new Fixture(path, budget: 6500);
            f.Files.CapacityObservation = _ => new("volume-C", 1, long.MaxValue);
            f.Files.Observation = p => new("volume-C", p, Path.GetFileName(p).StartsWith("chunk-") ? 1000 : new FileInfo(p).Length,
                Path.GetFileName(p).StartsWith("chunk-") ? 1000 : new FileInfo(p).Length, 1);
            string retained = Path.Combine(path, "buffer", "session-retained", "chunk-old.ts");
            Directory.CreateDirectory(Path.GetDirectoryName(retained)); File.WriteAllText(retained, "protected retained input");
            var rejected = f.Save();
            Require(!rejected.Accepted && rejected.Rejection.Contains("budget", StringComparison.OrdinalIgnoreCase) && !f.Cache.Status.Saving && f.Files.Copies == 0,
                "E04/E06: retained old input plus worst-case fallback copies must reject before accepting or copying.");
            Require(File.ReadAllText(retained) == "protected retained input", "Rejected admission deleted protected old footage.");
            // Fixture capacity control: represent the old file as released, while keeping its bytes/sentinel untouched.
            f.Files.Observation = p => new("volume-C", p, p == retained ? 0 : Path.GetFileName(p).StartsWith("chunk-") ? 1000 : new FileInfo(p).Length,
                Path.GetFileName(p).StartsWith("chunk-") ? 1000 : new FileInfo(p).Length, 1);
            Require((await Finish(f.Save())).Succeeded, "Positive capacity control could not save the same footage.");
        });
        await Check("storage-fallback-rechecks-external-growth", async path =>
        {
            using var f = new Fixture(path, budget: 6500);
            f.Files.CapacityObservation = _ => new("volume-C", 1, long.MaxValue);
            f.Files.Observation = p => new("volume-C", p, p.EndsWith(".ts") ? 1000 : new FileInfo(p).Length,
                p.EndsWith(".ts") ? 1000 : new FileInfo(p).Length, 1);
            string retained = Path.Combine(path, "buffer", "external-retained.ts");
            f.Files.BeforeLink = () => File.WriteAllText(retained, "never delete to admit a save");
            var save = f.Save(); Require(save.Accepted, save.Rejection);
            var result = await Finish(save);
            Require(!result.Succeeded && result.Error.Contains("budget", StringComparison.OrdinalIgnoreCase) && f.Files.Copies == 0,
                "E06/T03: fallback must recheck external cache growth before copying, then report the accepted save's failure.");
            Require(File.ReadAllText(retained) == "never delete to admit a save" && !f.Cache.Status.Saving, "Failed save harmed retained data or left admission busy.");
        });
        await Check("storage-copies-retiring-session-and-cleanup", async path =>
        {
            using var f = new Fixture(path, budget: 6500);
            f.Files.CapacityObservation = _ => new("volume-C", 1, long.MaxValue);
            f.Files.Observation = p => new("volume-C", p, p.EndsWith(".ts") ? 1000 : 0, p.EndsWith(".ts") ? 1000 : 0, 1);
            f.Source.ExportRelease = Signal();
            var accepted = f.Save(); Require(accepted.Accepted, accepted.Rejection);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            Require(f.Cache.Status.CacheBytes == 6000, "E02: three originals plus three copied snapshot extents must count as 6,000 bytes.");
            var retirement = f.Cache.RetireSessionAsync(f.Id);
            var next = new Source(Path.Combine(path, "buffer", "session-new")); next.Segments(0, 3);
            var id = f.Cache.RegisterSession(next);
            Require(f.Cache.Status.CacheBytes == 9000, "E04: retiring accepted inputs/copies must still count alongside a new session.");
            bool blocked = false; try { f.Cache.Maintain(id); } catch (IOException ex) { blocked = ex.Message.Contains("budget", StringComparison.OrdinalIgnoreCase); }
            Require(blocked && !f.Source.Disposed, "Aggregate pressure must not dispose the accepted export's old source.");
            Require(!f.Cache.TrySave(id, next.Trigger(3), f.Destination).Accepted, "T01: a new request displaced an accepted old-session export.");
            f.Files.FailCleanup = true;
            f.Source.ExportRelease.SetResult();
            Require((await Finish(accepted)).Succeeded, "T02: cleanup failure reversed final publication success.");
            await retirement.WaitAsync(s_deadline);
            Require(f.Cache.Status.CacheBytes == 9000, "E05: failed cleanup fabricated free cache capacity.");
            Require(!f.Cache.TrySave(id, next.Trigger(3), f.Destination).Accepted, "Failed-cleanup extents were omitted from subsequent admission.");
        });
        await Check("storage-distinct-identities-and-volumes", path =>
        {
            using var f = new Fixture(path);
            f.Files.Observation = p => new(p == f.Source.Chunk(2) ? "volume-D" : "volume-C", "same-file-id",
                p.EndsWith(".ts") ? 1000 : 0, p.EndsWith(".ts") ? 1000 : 0, 1);
            // The manifest has its own identity; otherwise zero allocation would contradict extent A.
            var observations = f.Files.Observation;
            f.Files.Observation = p => p.EndsWith(".ts") ? observations(p) : new("volume-C", p, 0, 0, 1);
            Require(f.Cache.Status.CacheBytes == 2000, "E03: equal file IDs on different volumes are two allocations; aliases on one volume are one.");
            f.Files.Observation = p => new("volume-C", p, p.EndsWith(".ts") ? 1000 : 0, p.EndsWith(".ts") ? 1000 : 0, 1);
            Require(f.Cache.Status.CacheBytes == 3000, "E03: different identities with equal length/content must count separately.");
            return Task.CompletedTask;
        });
        await Check("storage-pressure-before-first-completed-segment", path =>
        {
            using var f = new Fixture(path, budget: 2500);
            f.Source.Segments(0, 0);
            f.Files.Observation = p => new("volume-C", p, p.EndsWith(".ts") ? 1000 : 0, p.EndsWith(".ts") ? 1000 : 0, 1);
            bool blocked = false; try { f.Cache.Maintain(f.Id); } catch (IOException ex) { blocked = ex.Message.Contains("budget", StringComparison.OrdinalIgnoreCase); }
            Require(blocked, "Aggregate storage pressure must be checked even while no completed segment is yet available.");
            return Task.CompletedTask;
        });
        await Check("storage-observation-failures-reject-without-mutation", async path =>
        {
            using var f = new Fixture(path);
            foreach (var observation in new Func<string, ReplayFileExtent>[] {
                _ => throw new UnauthorizedAccessException("controlled inventory permission denial"),
                p => new("volume-C", p, -1, 1, 1),
                p => new("volume-C", p, 1, 1, 0),
                p => new("volume-C", p, 1, long.MaxValue, 2),
                p => new("volume-C", p, long.MaxValue, 1, 1) })
            {
                f.Files.Observation = observation;
                var rejected = f.Save();
                Require(!rejected.Accepted && !string.IsNullOrEmpty(rejected.Rejection) && !f.Cache.Status.Saving && f.Cache.Status.CacheBytes == null
                    && !string.IsNullOrEmpty(f.Cache.Status.StorageError) && f.Files.Copies == 0,
                    "V08: unknown/invalid/overflowed storage must reject with a reason, without inventing free capacity or accepting work.");
            }
            f.Files.Observation = null;
            Require((await Finish(f.Save())).Succeeded, "An earlier inventory failure poisoned later valid admission.");
        });
        await Check("storage-materializing-copy-not-double-counted", async path =>
        {
            using var f = new Fixture(path, budget: 6500);
            f.Files.CapacityObservation = _ => new("volume-C", 1, long.MaxValue);
            f.Files.Observation = p => new("volume-C", p, p.EndsWith(".ts") ? 1000 : 0, p.EndsWith(".ts") ? 1000 : 0, 1);
            f.Files.BeforeCopy = (_, copy) =>
            {
                if (f.Files.Copies != 1)
                {
                    return;
                }
                File.WriteAllText(copy, "modeled partial copy");
                try { f.Cache.Maintain(f.Id); }
                finally { File.Delete(copy); }
            };
            Require((await Finish(f.Save())).Succeeded,
                "V06 cache analogue: materialized copy allocation must replace its future claim, not be charged alongside the full claim.");
        });
        await Check("storage-snapshot-cleanup-versus-maintenance", async path =>
        {
            using var f = new Fixture(path);
            using var observed = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            using var deleted = new ManualResetEventSlim();
            var published = Signal();
            var cleanupRequested = Signal();
            int armed = 0, entered = 0, observing = 0, deletedDuringObservation = 0;
            f.Source.ExportRelease = Signal();
            f.Files.Published = () => published.TrySetResult();
            f.Files.DeletedFile = p => { if (p.EndsWith(".partial.mp4"))
            {
                cleanupRequested.TrySetResult();
            }
            };
            f.Files.DeletedDirectory = p =>
            {
                if (!Path.GetFileName(p).StartsWith("save-"))
                {
                    return;
                }
                if (Volatile.Read(ref observing) != 0)
                {
                    Volatile.Write(ref deletedDuringObservation, 1);
                }
                deleted.Set();
            };
            f.Files.Observation = p =>
            {
                if (Volatile.Read(ref armed) == 0 || Path.GetFileName(p) != "000000.ts" || !Path.GetFileName(Path.GetDirectoryName(p)).StartsWith("save-") || Interlocked.Exchange(ref entered, 1) != 0)
                {
                    return null;
                }
                long bytes = new FileInfo(p).Length;
                Volatile.Write(ref observing, 1);
                observed.Set();
                try { Require(resume.Wait(s_deadline), "Inventory observation was not released."); }
                finally { Volatile.Write(ref observing, 0); }
                return new("controlled-volume", p, bytes, bytes, 1);
            };
            var save = f.Save();
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            Volatile.Write(ref armed, 1);
            Exception maintenanceError = null;
            var maintenance = Task.Run(() => { try { f.Cache.Maintain(f.Id); } catch (Exception ex) { maintenanceError = ex; } });
            try
            {
                Require(observed.Wait(s_deadline), "Inventory did not reach the protected snapshot.");
                f.Source.ExportRelease.SetResult();
                await published.Task.WaitAsync(s_deadline);
                await cleanupRequested.Task.WaitAsync(s_deadline);
                // Allow the old ungated deletion to finish, or the corrected
                // deletion to defer. Never require cleanup while inventory owns it.
                deleted.Wait(TimeSpan.FromSeconds(1));
            }
            finally { resume.Set(); }
            await maintenance.WaitAsync(s_deadline);
            var result = await Finish(save);
            Require(result.Succeeded && maintenanceError == null && deletedDuringObservation == 0 && deleted.IsSet && f.Cache.Status.StorageError == null,
                "R01: snapshot deletion overlapped its held observation or broke continuing maintenance: " + maintenanceError);
        });
        await Check("storage-retirement-cleanup-versus-maintenance", async path =>
        {
            using var f = new Fixture(path);
            var next = new Source(Path.Combine(path, "buffer", "session-next")); next.Segments(0, 3);
            var nextId = f.Cache.RegisterSession(next);
            using var observed = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            using var deleted = new ManualResetEventSlim();
            int entered = 0, observing = 0, deletedDuringObservation = 0;
            Task retirement = null;
            f.Files.DeletedDirectory = p =>
            {
                if (p != f.Source.ReplayInfo.Directory)
                {
                    return;
                }
                if (Volatile.Read(ref observing) != 0)
                {
                    Volatile.Write(ref deletedDuringObservation, 1);
                }
                deleted.Set();
            };
            f.Files.Observation = p =>
            {
                if (p != f.Source.Chunk(0) || Interlocked.Exchange(ref entered, 1) != 0)
                {
                    return null;
                }
                long bytes = new FileInfo(p).Length;
                Volatile.Write(ref observing, 1);
                // Reentrant public retirement starts the independent cleanup
                // while this unrelated session owns a stable inventory scan.
                retirement = f.Cache.RetireSessionAsync(f.Id);
                observed.Set();
                try { Require(resume.Wait(s_deadline), "Retirement inventory observation was not released."); }
                finally { Volatile.Write(ref observing, 0); }
                return new("controlled-volume", p, bytes, bytes, 1);
            };
            Exception maintenanceError = null;
            var maintenance = Task.Run(() => { try { f.Cache.Maintain(nextId); } catch (Exception ex) { maintenanceError = ex; } });
            try
            {
                Require(observed.Wait(s_deadline), "Inventory did not reach the retiring session.");
                // Disposal must remain outside the inventory gate, even though
                // directory removal must wait until the observation is released.
                await f.Source.DisposeEntered.Task.WaitAsync(s_deadline);
                deleted.Wait(TimeSpan.FromSeconds(1));
            }
            finally { resume.Set(); }
            await maintenance.WaitAsync(s_deadline);
            Require(retirement != null, "Retirement was not requested.");
            await retirement.WaitAsync(s_deadline);
            Require(maintenanceError == null && deletedDuringObservation == 0 && deleted.IsSet && f.Source.Disposed
                && f.Cache.GetStatus(nextId).BufferedSeconds > 0 && f.Cache.Status.StorageError == null,
                "R02: retirement deletion overlapped its held observation or broke unrelated maintenance: " + maintenanceError);
        });

        await Check("storage-stop-preserves-footage-and-owned-export", async path =>
        {
            using var f = new Fixture(path);
            f.Source.ExportRelease = Signal();
            var save = f.Save();
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            f.Cache.PreserveSession(f.Id);
            var retirement = f.Cache.RetireSessionAsync(f.Id);
            Require(!retirement.IsCompleted && !f.Source.Disposed, "A storage stop must leave accepted export ownership intact.");
            f.Source.ExportRelease.SetResult();
            var result = await Finish(save);
            await retirement.WaitAsync(s_deadline);
            Require(result.Succeeded && File.Exists(result.File) && f.Source.Disposed,
                "Accepted output must finish before source disposal during a storage stop.");
            Require(Directory.Exists(f.Source.ReplayInfo.Directory) && File.Exists(f.Source.Chunk(0)),
                "A storage stop must retain source footage after capture resources are disposed.");
            long retained = ReplayStorage.Bytes(ReplayStorage.Inventory([f.Source.ReplayInfo.Directory], f.Files));
            Require(retained > 0 && f.Cache.Status.CacheBytes >= retained,
                "Retained source allocation must remain charged after retirement.");
        });
        await Check("pins-prune-retire", async path =>
        {
            using var f = new Fixture(path);
            var copying = Signal(); var resume = Signal();
            f.Source.ExportRelease = Signal();
            f.Files.BeforeCopy = (_, _) => { if (f.Files.Copies == 1) { copying.TrySetResult(); resume.Task.WaitAsync(s_deadline).GetAwaiter().GetResult(); } };
            var save = f.Save();
            try
            {
                await copying.Task.WaitAsync(s_deadline);
                f.Source.Segments(100, 3); f.Cache.Maintain(f.Id);
                Require(Enumerable.Range(0, 3).All(i => File.Exists(f.Source.Chunk(i))), "Pruning removed pinned originals during copy.");
                resume.SetResult(); await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
                f.Cache.Maintain(f.Id);
                Require(Enumerable.Range(0, 3).All(i => !File.Exists(f.Source.Chunk(i))), "Original pins leaked after snapshot creation.");
                var retirement = f.Cache.RetireSessionAsync(f.Id);
                await f.Source.StopEntered.Task.WaitAsync(s_deadline);
                Require(!retirement.IsCompleted && !f.Source.Disposed && Directory.Exists(f.Source.ReplayInfo.Directory), "Retirement did not wait for export.");
                Require(!f.Save().Accepted, "Retiring session accepted another save.");
                f.Source.ExportRelease.SetResult(); var result = await Finish(save); await retirement.WaitAsync(s_deadline);
                Require(result.Succeeded && File.Exists(result.File), "Protected export failed.");
                Require(f.Source.Contents == "picture-0|picture-1|picture-2", "Export lost its original snapshot.");
                Require(f.Source.Disposed && !Directory.Exists(f.Source.ReplayInfo.Directory), "Retirement did not reclaim the session.");
            }
            finally { resume.TrySetResult(); }
        });

        await Check("copy-failure-recovery", async path =>
        {
            using var f = new Fixture(path);
            f.Files.BeforeCopy = (_, _) => { if (f.Files.Copies == 2)
            {
                throw new IOException("controlled second copy failure");
            }
            };
            var result = await Finish(f.Save());
            Require(!result.Succeeded && f.Source.ExportCount == 0 && !f.Cache.Status.Saving, "Copy failure left a save active or started export.");
            Require(!Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Any(), "Failed snapshot was not cleaned.");
            f.Source.Segments(100, 3); f.Cache.Maintain(f.Id);
            Require(Enumerable.Range(0, 3).All(i => !File.Exists(f.Source.Chunk(i))), "Copy failure leaked pins.");
            f.Files.BeforeCopy = null;
            Require((await Finish(f.Save(103))).Succeeded, "A later save could not recover.");
        });

        foreach (string failure in new[] { "start", "timeout", "exit", "missing", "short", "publish" })
        {
            await Check("export-failure-" + failure, async path =>
            {
                using var f = new Fixture(path);
                f.Source.ExportAction = () =>
                {
                    File.WriteAllBytes(f.Source.Arguments[^1], new byte[2048]);
                    if (failure == "start")
                    {
                        throw new IOException("controlled start failure");
                    }
                    if (failure == "timeout")
                    {
                        throw new TimeoutException("controlled export timeout");
                    }
                    if (failure == "exit")
                    {
                        throw new IOException("controlled nonzero exit");
                    }
                    if (failure == "missing")
                    {
                        File.Delete(f.Source.Arguments[^1]);
                    }
                };
                f.Source.MissingOutput = failure == "missing"; f.Source.OutputBytes = failure == "short" ? 10 : 2048;
                f.Files.FailPublish = failure == "publish";
                var result = await Finish(f.Save());
                Require(!result.Succeeded && !f.Cache.Status.Saving && f.Source.ExportCount == 1, "Failure was successful, busy, or automatically retried.");
                Require(Directory.GetFiles(f.Destination).SequenceEqual(new[] { f.Existing }), "Failure published a final file or left a partial output.");
                Require(!Directory.GetDirectories(f.Source.ReplayInfo.Directory, "save-*").Any(), "Export failure left a snapshot.");
                f.Source.ExportAction = null; f.Source.MissingOutput = false; f.Source.OutputBytes = 2048; f.Files.FailPublish = false;
                Require((await Finish(f.Save())).Succeeded, "Failure prevented a new save.");
            });
        }

        await Check("cleanup-separate-from-result", async path =>
        {
            using var f = new Fixture(path);
            f.Files.FailCleanup = true;
            var result = await Finish(f.Save());
            Require(result.Succeeded && File.Exists(result.File), "Cleanup reversed publication success.");
            Require(f.Diagnostics.Any(s => s.Contains("cleanup failed")), "Cleanup failure was not diagnosed.");
            f.Source.ExportAction = () => throw new IOException("primary export error");
            var failure = await Finish(f.Save());
            Require(!failure.Succeeded && failure.Error == "primary export error", "Cleanup hid the primary failure.");
            f.Files.FailCleanup = false;
        });

        await Check("stop-during-segment-wait", async path =>
        {
            var waiting = Signal(); var resume = Signal();
            using var f = new Fixture(path, wait: () => { waiting.TrySetResult(); return resume.Task; });
            f.Source.Segments(0, 2);
            var save = f.Save(3.5);
            try
            {
                await waiting.Task.WaitAsync(s_deadline);
                await f.Cache.StopAcquisitionAsync(f.Id).WaitAsync(s_deadline);
                resume.SetResult(); var result = await Finish(save);
                Require(!result.Succeeded && !f.Source.Disposed && f.Source.ExportCount == 0
                    && result.Error.Contains("requested", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(f.Source.Chunk(0)), "Source loss must fail the incomplete original request without losing retained footage.");
                // A later explicit request may use a completed endpoint. It is
                // a new request, never a silent shortening of the first one.
                Require((await Finish(f.Save(2))).Succeeded, "Stopped completed footage was no longer explicitly savable.");
                int trim = Array.IndexOf(f.Source.Arguments, "-vf");
                Require(f.Source.Arguments[trim + 1].Contains("trim=start=0:end=2,"), "Explicit completed-endpoint request changed its endpoint.");
            }
            finally { resume.TrySetResult(); }
        });

        await Check("retire-during-wait", async path =>
        {
            var waiting = Signal(); var resume = Signal();
            using var f = new Fixture(path, wait: () => { waiting.TrySetResult(); return resume.Task; });
            f.Source.Segments(0, 2); var save = f.Save(4);
            try
            {
                await waiting.Task.WaitAsync(s_deadline);
                f.Source.Segments(0, 4); // Close the entire accepted endpoint before retirement.
                var retirement = f.Cache.RetireSessionAsync(f.Id);
                await f.Source.StopEntered.Task.WaitAsync(s_deadline);
                Require(!f.Source.Disposed && !retirement.IsCompleted, "Retirement removed waiting save inputs.");
                resume.SetResult(); Require((await Finish(save)).Succeeded, "Accepted waiting save did not finish.");
                int trim = Array.IndexOf(f.Source.Arguments, "-vf");
                Require(f.Source.Arguments[trim + 1].Contains("trim=start=0:end=4,"), "Retirement shortened the accepted request.");
                await retirement.WaitAsync(s_deadline);
            }
            finally { resume.TrySetResult(); }
        });

        await Check("admission-reserves-before-segment-wait", async path =>
        {
            var waiting = Signal(); var resume = Signal();
            using var f = new Fixture(path, wait: () => { waiting.TrySetResult(); return resume.Task; });
            var save = f.Save(4);
            try
            {
                await waiting.Task.WaitAsync(s_deadline);
                // The current GOP closes while the save task remains suspended.
                f.Source.Segments(0, 4); f.Cache.Maintain(f.Id);
                // Manifest rotation must not erase metadata for the reserved inputs.
                f.Source.Segments(100, 3); f.Cache.Maintain(f.Id);
                Require(Enumerable.Range(0, 4).All(i => File.Exists(f.Source.Chunk(i))), "Accepted waiting save lost inputs to pruning.");
                resume.SetResult(); Require((await Finish(save)).Succeeded, "Reserved input metadata was lost after manifest rotation.");
                Require(f.Source.Contents == "picture-0|picture-1|picture-2|picture-3", "Waiting save changed its requested footage.");
            }
            finally { resume.TrySetResult(); }
        });

        await Check("retire-during-copy", async path =>
        {
            using var f = new Fixture(path);
            var copying = Signal(); var resume = Signal();
            f.Files.BeforeCopy = (_, _) => { copying.TrySetResult(); resume.Task.WaitAsync(s_deadline).GetAwaiter().GetResult(); };
            var save = f.Save();
            try
            {
                await copying.Task.WaitAsync(s_deadline); var retirement = f.Cache.RetireSessionAsync(f.Id);
                await f.Source.StopEntered.Task.WaitAsync(s_deadline);
                Require(!retirement.IsCompleted && !f.Source.Disposed, "Retirement removed copy inputs.");
                resume.SetResult(); Require((await Finish(save)).Succeeded, "Accepted copying save did not finish.");
                await retirement.WaitAsync(s_deadline);
            }
            finally { resume.TrySetResult(); }
        });

        await Check("busy-new-session-and-close", async path =>
        {
            using var f = new Fixture(path); f.Source.ExportRelease = Signal();
            var save = f.Save(); await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var replacement = new Source(Path.Combine(path, "buffer", "session-replacement"), age: 0); replacement.Segments(0, 3);
            var next = f.Cache.RegisterSession(replacement);
            Require(f.Cache.ReadSnapshot(next, false) is { Saving: true, HasCapacity: false, EligibleSeconds: 3 },
                "An active export without reservation support advertised a waiting slot.");
            Require(f.Cache.TrySave(next, replacement.Trigger(3), f.Destination).Rejection.Contains("already"), "Busy exclusion did not span sessions.");
            var close = f.Cache.CloseAsync();
            await f.Source.StopEntered.Task.WaitAsync(s_deadline);
            Require(!close.IsCompleted && !f.Source.Disposed, "Close abandoned an accepted save.");
            Require(!f.Save().Accepted, "Close accepted another save.");
            f.Source.ExportRelease.SetResult(); Require((await Finish(save)).Succeeded, "Close interrupted save.");
            await close.WaitAsync(s_deadline); Require(replacement.Disposed && f.Source.Disposed, "Close leaked source resources.");
        });

        await Check("admission-versus-retirement", async path =>
        {
            for (int i = 0; i < 20; i++)
            {
                using var f = new Fixture(Path.Combine(path, i.ToString()));
                var go = Signal();
                var saving = Task.Run(async () => { await go.Task; return f.Save(); });
                var retiring = Task.Run(async () => { await go.Task; await f.Cache.RetireSessionAsync(f.Id); });
                go.SetResult(); var submission = await saving.WaitAsync(s_deadline);
                if (submission.Accepted)
                {
                    Require((await Finish(submission)).Succeeded, "Accepted save lost the admission race.");
                }
                await retiring.WaitAsync(s_deadline);
                Require(f.Source.Disposed && !f.Cache.Status.Saving, "Admission race leaked ownership.");
            }
        });

        await Check("window-unavailable-display-reset-respects-owner", path =>
        {
            var owner = new CaptureLifecycle(false, _ => { });
            owner.Restart(environmentChange: true);
            long previous = owner.ResetRequest;
            owner.Restart(environmentChange: true);
            owner.AcknowledgeUnavailableEnvironmentChange(previous);
            Require(!owner.AllowsReplaySave, "Stale observation consumed a newer display reset.");
            owner.AcknowledgeUnavailableEnvironmentChange(owner.ResetRequest);
            owner.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            Require(owner.AllowsReplaySave && !owner.ReadCaptureStatus().Ready,
                "Display reset discarded a retained replay or reported live capture.");
            owner.Restart();
            owner.Restart(environmentChange: true);
            owner.AcknowledgeUnavailableEnvironmentChange(owner.ResetRequest);
            Require(owner.RestartPending && !owner.AllowsReplaySave, "Display reset erased an explicit reset.");
            owner.CompleteReset(owner.ResetRequest);
            owner.Pause(true);
            owner.Restart(environmentChange: true);
            owner.AcknowledgeUnavailableEnvironmentChange(owner.ResetRequest);
            Require(owner.Paused && !owner.AllowsReplaySave, "Display reset bypassed pause.");
            return Task.CompletedTask;
        });

        await Check("window-poll-respects-video-deadline", path =>
        {
            var video = new CaptureVideoProgress();
            Require(video.PollDelayMilliseconds(8) == 250, "No-report startup changed cadence.");
            video.Observe(0, 8);
            video.Observe(0, 9.25);
            Require(video.PollDelayMilliseconds(9.25) == 250, "Ordinary poll shortened.");
            for (int offset = 1; offset <= 250; offset++)
            {
                double now = 9.5 - offset / 1000d;
                int delay = video.PollDelayMilliseconds(now);
                Require(delay >= offset && delay <= Math.Min(250, offset + 1) && !video.Stalled(now),
                    "A poll slept through the deadline or declared a stall early.");
            }
            Require(video.PollDelayMilliseconds(9.4999) == 1 &&
                video.PollDelayMilliseconds(9.5) == 0 && video.PollDelayMilliseconds(11) == 0,
                "An expired deadline added another wait.");
            video.Observe(1, 11);
            Require(!video.Stalled(11.01) && video.PollDelayMilliseconds(11.01) == 250,
                "The wait decision latched a loss before the supervisor checked delivery.");
            video.Observe(1, 12.375);
            Require(video.PollDelayMilliseconds(12.375) == 125, "Repeated frames moved the deadline.");
            video.Observe(2, 12.4375);
            Require(!video.Stalled(12.5) && video.PollDelayMilliseconds(12.5) == 250,
                "Fresh video during a short wait did not restore normal polling.");
            return Task.CompletedTask;
        });

        await Check("monitor-retry-keeps-original-display", path =>
        {
            var monitor = new MonitorReplayBinding();
            Require(!monitor.Accept(1, 0, "other") && !monitor.Accept(0, 0, null)
                && monitor.Accept(0, 0, "original") && !monitor.Accept(0, 0, "other")
                && !monitor.Accept(0, 1, "original") && monitor.Accept(1, 1, "original"),
                "A retry changed display identity or ignored the selected output.");
            var applied = new Settings { CaptureMode = "monitor", DisplayIndex = -1 };
            var shortcut = new Settings { CaptureMode = "monitor", DisplayIndex = -1, SaveKey = 115 };
            var selected = MonitorReplayBinding.ForSelection(shortcut, monitor);
            Require(RecorderHost.KeepsSession(applied, shortcut) && ReferenceEquals(selected, monitor) &&
                !selected.Accept(0, 0, "substitute") && selected.Accept(0, 0, "original"),
                "Changing the shortcut changed the selected monitor.");
            shortcut.ReplayMinutes = applied.ReplayMinutes == 5 ? 1 : 5;
            Require(!RecorderHost.KeepsSession(applied, shortcut) &&
                !MonitorReplayBinding.ForSelection(shortcut, monitor).Accept(0, 0, "substitute"),
                "A replay duration change retargeted the replacement engine.");
            shortcut.CaptureMode = "window";
            var cleared = MonitorReplayBinding.ForSelection(shortcut, monitor);
            Require(cleared == null && MonitorReplayBinding.ForSelection(applied, cleared).Accept(0, 0, "substitute"),
                "An explicit new source selection inherited the previous display.");
            return Task.CompletedTask;
        });

        await Check("monitor-screenshot-preserves-replay-selection", path =>
        {
            var monitor = new MonitorReplayBinding();
            var original = new PrimaryMonitor(1, 23, "original");
            var current = original;
            var unbound = monitor.PrepareScreenshot(() => current);
            Require(unbound.Output == 1 && unbound.StillSelected(), "The initial paused primary was refused.");
            Require(monitor.Accept(0, 0, "another") && !unbound.StillSelected(),
                "The pending screenshot selected a replay monitor or ignored a new binding.");
            try
            {
                monitor.PrepareScreenshot(() => original);
                throw new InvalidOperationException("The replacement primary was accepted for a screenshot.");
            }
            catch (IOException error) when (error.Message.Contains("selected display is unavailable"))
            {
                // The selected monitor is missing. A newly designated primary must not replace it.
            }
            current = new PrimaryMonitor(0, 17, "Another");
            var bound = monitor.PrepareScreenshot(() => current);
            Require(bound.Output == 0 && bound.StillSelected(), "The bound monitor was unavailable.");
            current = current with { Identity = "replacement" };
            Require(!bound.StillSelected(), "The same output number authorized a replacement display.");
            current = new PrimaryMonitor(0, 19, "another");
            Require(!bound.StillSelected(), "A changed monitor handle survived the screenshot request.");
            current = default;
            Require(!bound.StillSelected() && monitor.Accept(1, 1, "another"),
                "A missing monitor was accepted or the replay binding changed.");
            return Task.CompletedTask;
        });

        await Check("monitor-video-stall-retains-completed-history", async path =>
        {
            using var f = new Fixture(path);
            var video = new CaptureVideoProgress();
            video.Observe(600, 10);
            video.Observe(600, 11.25);
            var health = new CaptureHealthSnapshot(false, null, null, 11.5, 11.5, 0, 10, 1.5, 600, "")
                { VideoStalled = video.Stalled(11.5) };
            Require(!health.Healthy && health.VideoOnlyStall && !video.Stalled(11.49), "Advancing audio masked stalled monitor video.");
            Require(!(health with { AudioFailure = "Broken pipe" }).VideoOnlyStall &&
                !(health with { HasExited = true }).VideoOnlyStall,
                "A producer failure was classified as a display video stall.");
            await f.Cache.StopSourceAcquisitionAsync(f.Id, f.Source.Trigger(3.25), ReplaySourceLoss.Display);
            Require(!f.Save(5).Accepted, "Monitor history opened before confirmed closure.");
            f.Cache.ConfirmStoppedHistory(f.Id);
            var next = new Source(Path.Combine(path, "buffer", "session-return"));
            var fresh = f.Cache.RegisterSession(next);
            ReplaySessionId Selected(double bufferedSeconds) => ReplayEngine.SaveSource(f.Id, fresh, bufferedSeconds);
            Require(Selected(0) == f.Id && Selected(.99) == f.Id, "An empty replacement displaced retained footage.");
            var saved = await Finish(f.Cache.TrySave(Selected(0), f.Source.Trigger(6), f.Destination));
            Require(saved.Succeeded && saved.Request.End == 3 && SavedNotice(saved).Contains("No footage after display loss."),
                "The retained Save must disclose display loss and end at the last complete segment.");
            next.Segments(0, 3);
            Require(Selected(1) == fresh && Selected(f.Cache.GetStatus(fresh).BufferedSeconds) == fresh,
                "A healthy new session failed to replace the frozen history.");
            await f.Cache.RetireSessionAsync(f.Id);
            var resumed = await Finish(f.Cache.TrySave(fresh, next.Trigger(3), f.Destination));
            Require(resumed.Succeeded && resumed.Request.SessionId == fresh.Value && !resumed.Request.AfterSourceLoss.HasValue,
                "The next session inherited the display interruption.");
        });

        await Check("window-zero-output-after-progress-starts", path =>
        {
            var video = new CaptureVideoProgress();
            Require(!video.Stalled(8), "Startup before the first frame report timed out.");
            video.Observe(0, 8);
            video.Observe(0, 9.25);
            Require(!video.Stalled(9.49), "Zero-output detection fired early.");
            var health = new CaptureHealthSnapshot(false, null, null, 9.5, 0, 9.5, 0, 9.5, 0, "")
                { VideoStalled = video.Stalled(9.5) };
            Require(!health.Healthy && health.WindowVideoInterrupted,
                "Repeated zero-frame reports hid a stalled window.");
            var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 71, Generation = 7 };
            long? interrupted = null;
            Require(!WindowReplayProfile.CheckDelivery(target, ref interrupted, health.WindowVideoInterrupted).Available,
                "A zero-output window stayed available.");

            var slow = new CaptureVideoProgress();
            slow.Observe(0, 8);
            slow.Observe(1, 9.25);
            Require(!slow.Stalled(9.5) && slow.Stalled(10.75),
                "First video output did not reset the deadline.");
            return Task.CompletedTask;
        });

        await Check("window-stalled-video-retains-save-until-restore", async path =>
        {
            using var f = new Fixture(path);
            var video = new CaptureVideoProgress();
            var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 71, Generation = 7 };
            long? interrupted = null;
            Require(!video.Stalled(3), "Startup was mistaken for a stalled session.");
            video.Observe(30, 3);
            video.Observe(60, 4);
            video.Observe(60, 5);
            Require(!video.Stalled(5.49) && video.Stalled(5.50),
                "A repeated progress sample moved the frame deadline.");
            var health = new CaptureHealthSnapshot(false, null, null, 5.5, 5, .5, 4, 1.5, 60, "")
                { VideoStalled = video.Stalled(5.5) };
            Require(!health.Healthy && health.WindowVideoInterrupted, "Audio progress hid stalled video.");
            var broken = health with { AudioFailure = "Broken pipe" };
            Require(!broken.WindowVideoInterrupted && !broken.Healthy, "Live audio failure bypassed recovery.");
            var binding = new WindowReplayBinding();
            Require(binding.CheckDelivery(target, broken.WindowVideoInterrupted).Available && broken.AudioInterruption != null,
                "An audio failure alone latched a window interruption.");
            var both = broken with { WindowInputLost = true };
            var waiting = binding.CheckDelivery(target, both.WindowVideoInterrupted);
            Require(!waiting.Available && waiting.Phase == CapturePhase.WaitingForTarget &&
                !binding.CheckDelivery(target, false).Available && binding.InterruptedGeneration == target.Generation,
                "A simultaneous audio failure bypassed the window's fresh motion check.");
            Require((broken with { HasExited = true, VideoStalled = false }).WindowVideoInterrupted,
                "A broken pipe masked encoder exit.");
            var lost = WindowReplayProfile.CheckDelivery(target, ref interrupted, health.WindowVideoInterrupted);
            Require(!lost.Available && lost.Phase == CapturePhase.WaitingForTarget && interrupted == 7,
                "A live window hid interrupted video.");
            video.Observe(61, 5.51);
            var resumed = health with { VideoStalled = video.Stalled(5.52) };
            Require(resumed.Healthy && !WindowReplayProfile.CheckDelivery(target, ref interrupted,
                resumed.WindowVideoInterrupted).Available, "A late frame erased a detected stall before the next poll.");
            await f.Cache.StopWindowAcquisitionAsync(f.Id, f.Source.Trigger(3.25));
            Require(!f.Save(5).Accepted, "Save opened before confirmed producer and storage closure.");
            f.Cache.ConfirmStoppedHistory(f.Id);
            Require(!WindowReplayProfile.CheckDelivery(target, ref interrupted, false).Available &&
                (await Finish(f.Save(6))).Succeeded, "Idle HWND replaced retained footage.");
            var minimized = new WindowTargetSnapshot { Phase = CapturePhase.TargetMinimized, Generation = 8 };
            Require(WindowReplayProfile.CheckDelivery(minimized, ref interrupted, false) == minimized,
                "The actual source state was hidden.");
            target.Generation = 8;
            Require(WindowReplayProfile.CheckDelivery(target, ref interrupted, false).Available && interrupted == null,
                "Restored original was unable to start a fresh session.");
        });

        await Check("window-loss-waits-for-confirmed-drain", async path =>
        {
            using var f = new Fixture(path);
            f.Source.StopRelease = Signal();
            var stop = f.Cache.StopWindowAcquisitionAsync(f.Id, f.Source.Trigger(3.25));
            try
            {
                await f.Source.StopEntered.Task.WaitAsync(s_deadline);
                Require(!f.Save(5).Accepted && f.Cache.GetStatus(f.Id).BufferedSeconds == 0, "A draining source appeared savable.");
            }
            finally { f.Source.StopRelease.TrySetResult(); }
            await stop.WaitAsync(s_deadline);
            Require(!f.Save(5).Accepted && f.Cache.GetStatus(f.Id).BufferedSeconds == 0,
                "Process exit alone reopened Save before storage closure.");
            f.Cache.ConfirmStoppedHistory(f.Id);
            Require(!f.Save(3.125).Accepted, "A delayed trigger lost its requested endpoint.");
            Require(f.Cache.GetStatus(f.Id).BufferedSeconds == 3, "Closed history did not become available.");
        });

        await Check("window-loss-unreadable-final-manifest-stays-unavailable", async path =>
        {
            using var f = new Fixture(path);
            await f.Cache.StopWindowAcquisitionAsync(f.Id, f.Source.Trigger(3.25));
            using (File.Open(f.Source.ReplayInfo.Manifest, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                f.Cache.ConfirmStoppedHistory(f.Id);
            }
            Require(!f.Save(5).Accepted && f.Cache.GetStatus(f.Id).BufferedSeconds == 0,
                "A later read reopened unverified window footage.");
        });

        await Check("window-loss-after-encoder-exit-keeps-first-cutoff", async path =>
        {
            using var f = new Fixture(path);
            f.Source.FreezeAt(f.Source.Trigger(2.5));
            await f.Cache.StopAcquisitionAsync(f.Id);
            await f.Cache.StopWindowAcquisitionAsync(f.Id, f.Source.Trigger(5));
            f.Cache.ConfirmStoppedHistory(f.Id);
            Require((await Finish(f.Save(6))).Interval.End == 2.5, "Late loss moved an earlier frozen endpoint.");
        });

        static string SavedNotice(ReplaySaveResult result)
        {
            var metrics = new RecorderMetrics();
            result.WriteInterval(metrics);
            string detail = null;
            var notices = new RecorderNotifications(item => detail = item.Message);
            notices.SaveFinished(result.File, result.Succeeded, metrics);
            return detail;
        }

        await Check("window-loss-saves-only-the-completed-tail", async path =>
        {
            using var f = new Fixture(path, audio: true, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            await f.Cache.StopWindowAcquisitionAsync(f.Id, f.Source.Trigger(3.25));
            f.Cache.ConfirmStoppedHistory(f.Id);
            var save = f.NewFootage(9);
            Require(save.Accepted && save.Request.End == 3 && save.Interval.Start == 1 && save.Interval.End == 3,
                $"After loss, expected the closed interval [1,3]. Actual end {save.Request?.End}. {save.Rejection}");
            var result = await Finish(save);
            Require(result.Succeeded && result.Interval.LimitedHistory, result.Error ?? "Expected a short retained save.");
            string notice = SavedNotice(result);
            Require(notice.Contains("No footage after window loss.") && notice.Contains("Saved 2 s of"),
                $"Retained save did not disclose the missing tail and duration: {notice}");
            var retained = f.Cache.ReadSnapshot(f.Id, onlyNewFootage: true);
            Require(!f.NewFootage(10).Accepted && retained is { BufferedSeconds: 2, EligibleSeconds: 0 } &&
                f.Cache.GetStatus(f.Id).BufferedSeconds == 2, "Retained footage availability ignored the saved endpoint.");
            await f.Cache.RetireSessionAsync(f.Id);
            Require(!f.Save(11).Accepted, "A retired window still accepted saves.");
        });

        await Check("window-loss-does-not-shorten-an-accepted-save", async path =>
        {
            var waiting = Signal(); var resume = Signal();
            using var f = new Fixture(path, wait: () => { waiting.TrySetResult(); return resume.Task; });
            var save = f.Save(3.125);
            try
            {
                await waiting.Task.WaitAsync(s_deadline);
                await f.Cache.StopWindowAcquisitionAsync(f.Id, f.Source.Trigger(3.25));
                f.Cache.ConfirmStoppedHistory(f.Id);
                resume.SetResult();
                var result = await Finish(save);
                Require(!result.Succeeded && save.Request.End == 3.125 && f.Source.ExportCount == 0,
                    "Loss silently changed an accepted endpoint.");
                var later = await Finish(f.Save(5));
                Require(later.Succeeded && later.Interval.End == 3, "New Save could not use completed history.");
            }
            finally { resume.TrySetResult(); }
        });

        await Check("window-loss-respects-preroll-and-frozen-time", async path =>
        {
            using var f = new Fixture(path, audio: true);
            await f.Cache.StopWindowAcquisitionAsync(f.Id, f.Source.Trigger(2.5));
            f.Cache.ConfirmStoppedHistory(f.Id);
            var saved = await Finish(f.Save(7));
            Require(saved.Succeeded && saved.Interval.End == 2.5, "Post-loss output extended beyond the stop clock.");
            Require(SavedNotice(saved).Contains("No footage after window loss."), "Retained Save omitted window loss.");
            var earlier = await Finish(f.Save(2));
            Require(earlier.Interval.End == 2, "Earlier trigger moved forward.");
            Require(!SavedNotice(earlier).Contains("window loss"), "Earlier trigger reported a later interruption.");
            using var full = new Fixture(Path.Combine(path, "full"), replaySeconds: 2);
            await full.Cache.StopWindowAcquisitionAsync(full.Id, full.Source.Trigger(3));
            full.Cache.ConfirmStoppedHistory(full.Id);
            var atLoss = await Finish(full.Save(3));
            Require(atLoss.Succeeded && !atLoss.Interval.LimitedHistory &&
                SavedNotice(atLoss) == "No footage after window loss. Saved 2 s.",
                "A full interval requested at loss must still identify the interruption.");
            using var shortBuffer = new Fixture(Path.Combine(path, "short"), audio: true);
            await shortBuffer.Cache.StopWindowAcquisitionAsync(shortBuffer.Id, shortBuffer.Source.Trigger(1.75));
            shortBuffer.Cache.ConfirmStoppedHistory(shortBuffer.Id);
            Require(shortBuffer.Cache.GetStatus(shortBuffer.Id).BufferedSeconds == 0.75 && !shortBuffer.Save(4).Accepted,
                "Less than one usable second was reported or saved incorrectly.");
        });

        await Check("stale-trigger-and-first-stop", async path =>
        {
            using var f = new Fixture(path);
            Require(!f.Cache.TrySave(f.Id, f.Source.Epoch - 1, f.Destination).Accepted && !f.Cache.Status.Saving, "Stale trigger borrowed session footage.");
            f.Source.FreezeAt(f.Source.Trigger(1.5));
            await f.Cache.StopAcquisitionAsync(f.Id);
            f.Source.FreezeAt(f.Source.Trigger(20));
            Require(f.Source.SaveCutoffAt(f.Source.Trigger(50)) == 1.5, "A later stop moved the first cutoff.");
            Require(f.Source.SaveCutoffAt(f.Source.Trigger(1)) == 1, "Stop changed an earlier trigger.");
            Require((await Finish(f.Save(20))).Succeeded, "First-stop save failed.");
            int trim = Array.IndexOf(f.Source.Arguments, "-vf");
            Require(f.Source.Arguments[trim + 1].Contains("trim=start=0:end=1.5,"), "First-stop cutoff did not reach export.");
        });

        await Check("monitor-application-sequence", async path =>
        {
            using var f = new Fixture(path);
            f.Source.Segments(0, 3, ["fullscreen-game", "browser", "files"]);
            f.Source.ExportRelease = Signal(); var save = f.Save(); await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            f.Source.Segments(0, 4, ["fullscreen-game", "browser", "files", "after-trigger"]);
            f.Source.ExportRelease.SetResult(); var result = await Finish(save);
            Require(result.Succeeded && Path.GetDirectoryName(result.File) == f.Destination, "Save destination changed.");
            Require(f.Source.Contents == "fullscreen-game|browser|files", "Application change filtered footage or extended the accepted request.");
        });

        foreach (string codec in new[] { "h264_nvenc", "hevc_nvenc", "av1_nvenc" })
        {
            await Check("manifest-and-export-" + codec, async path =>
            {
                using var f = new Fixture(path, codec, audio: true);
                f.Source.Segments(0, 3, finalNewline: false);
                File.WriteAllText(f.Source.Chunk(999999999), "new chunk absent from partial manifest");
                f.Cache.Maintain(f.Id);
                Require(f.Cache.GetStatus(f.Id).BufferedSeconds == 1, "Readiness included pre-roll or unfinished manifest entry.");
                var result = await Finish(f.Save(2)); Require(result.Succeeded, result.Error);
                Require(f.Source.Contents == "picture-1" && f.Source.Concat[1] == "duration 1.000000", "Pre-roll/incomplete manifest exclusion or authoritative duration changed.");
                Require(File.Exists(f.Source.Chunk(999999999)), "Pruning removed a newer unlisted chunk.");
                Require(f.Source.Arguments.Contains("0:a:0") && f.Source.Arguments.Contains("+faststart"), "Audio map or MP4 finalization missing.");
                Require(f.Source.Arguments.Contains("hvc1") == (codec == "hevc_nvenc"), "HEVC tag changed.");
                Require(f.Source.Arguments.Contains(codec) && f.Source.Arguments.Contains("passthrough") && !f.Source.Arguments.Contains("copy"), "Precise export must encode actual trimmed frames without CFR padding.");
                Require(!Directory.GetFiles(f.Destination, "*.partial.mp4").Any(), "Successful save left a partial output.");
            });
        }

        await Check("hard-links-and-fallback", async path =>
        {
            using var f = new Fixture(path); f.Files.RealHardLinks = true;
            var result = await Finish(f.Save());
            Require(result.Succeeded && f.Files.Copies == 0 && f.Files.LinkAttempts == 3,
                $"Local hard-link snapshot failed: success={result.Succeeded}; copies={f.Files.Copies}; attempts={f.Files.LinkAttempts}; Win32={f.Files.LinkError}; {result.Error}");
            f.Files.RealHardLinks = false;
            Require((await Finish(f.Save())).Succeeded && f.Files.Copies == 3, "Copy fallback failed.");
        });

        await Check("bounded-segment-wait", async path =>
        {
            var time = new ManualTime();
            using var f = new Fixture(path, time: time, wait: () => { time.Advance(); return Task.CompletedTask; });
            f.Source.Segments(0, 1);
            var result = await Finish(f.Save(10));
            Require(!result.Succeeded && result.Error.Contains("finish the current segment") && !f.Cache.Status.Saving, "Segment timeout did not release admission.");
        });

        await Check("retention-byte-limit", path =>
        {
            using var f = new Fixture(path);
            long limit = (long)((60 + 30) * (5 * 1000000L + 192000) / 8 * 1.5);
            f.Files.Observation = p => p == f.Source.Chunk(2) ? new("volume-C", p, limit + 1, limit + 1, 1) : null;
            bool rejected = false;
            try { f.Cache.Maintain(f.Id); } catch (IOException ex) { rejected = ex.Message.Contains("byte limit"); }
            Require(rejected, "Retention stopped enforcing its byte limit.");
            return Task.CompletedTask;
        });

        await Check("fractional-manifest-durations", async path =>
        {
            using var f = new Fixture(path);
            File.WriteAllText(f.Source.ReplayInfo.Manifest,
                Path.GetFileName(f.Source.Chunk(0)) + ",0.25,1.5\n" + Path.GetFileName(f.Source.Chunk(1)) + ",1.5,2.75\n");
            Require((await Finish(f.Save(2.5))).Succeeded, "Fractional-boundary export failed.");
            Require(f.Source.Concat[1] == "duration 1.250000" && f.Source.Concat[4] == "duration 1.250000", "Concat used container probes instead of manifest boundaries.");
            int trim = Array.IndexOf(f.Source.Arguments, "-vf");
            Require(f.Source.Arguments[trim + 1].Contains("trim=start=0.25:end=2.5,"), "Trigger trim ignored the selected keyframe start.");
        });

        await Check("exact-head-and-window", async path =>
        {
            using var f = new Fixture(path); f.Source.Segments(0, 64);
            Require((await Finish(f.Save(62.5))).Succeeded, "Keyframe selection failed.");
            Require(f.Source.Contents.StartsWith("picture-2|") && f.Source.Contents.EndsWith("|picture-62"), "Replay did not retain the preceding head for exact trimming.");
            int trim = Array.IndexOf(f.Source.Arguments, "-vf");
            Require(f.Source.Arguments[trim + 1].Contains("trim=start=2.5:end=62.5,"), "Replay length or frozen fractional end changed.");
        });

        await Check("throwing-notification-observers", async path =>
        {
            using var f = new Fixture(path);
            int started = 0, finished = 0;
            Action start = () => throw new IOException("controlled start observer failure"); start += () => started++;
            Action<string, bool> finish = (_, _) => throw new IOException("controlled finish observer failure");
            finish += (_, success) => { Require(success, "Observer saw an incorrect result."); finished++; };
            var save = f.Save();
            var observed = new ReplaySaveNotifications().Observe(save.Completion, start, finish);
            var result = await Finish(save); await observed.WaitAsync(s_deadline);
            Require(result.Succeeded && started == 1 && finished == 1 && !f.Cache.Status.Saving, "Observer error altered save completion.");
            Require((await Finish(f.Save())).Succeeded, "Observer failure stranded admission.");
        });

        await Check("missing-cache-status", path =>
        {
            using var f = new Fixture(path);
            Directory.Delete(f.Source.ReplayInfo.Directory, true);
            var status = f.Cache.GetStatus(f.Id);
            Require(status.BufferedSeconds == 0 && status.CacheBytes == 0, "Missing cache reported available footage.");
            return Task.CompletedTask;
        });

        await Check("client-save-cutoff-through-delayed-pipe", async path =>
        {
            using var f = new Fixture(path, age: 2);
            f.Source.Segments(0, 10);
            using var deadline = new CancellationTokenSource(s_deadline);
            var request = new WorkerRequest { Command = "save" };
            long previous = 0;
            for (int i = 0; i < 2; i++)
            {
                using var server = new NamedPipeServerStream(WorkerIdentity.PipeName(path), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                long before = Stopwatch.GetTimestamp();
                var call = WorkerProtocol.CallAsync(path, request, deadline.Token);
                long after = Stopwatch.GetTimestamp();
                await server.WaitForConnectionAsync(deadline.Token);
                await Task.Delay(40, deadline.Token);
                var received = await WorkerProtocol.ReadAsync<WorkerRequest>(server, deadline.Token);
                long trigger = received.ReadReplayTrigger();
                Require(before <= trigger && trigger <= after && previous < trigger && request.ReplayTriggerQpc == 0,
                    "Save did not capture a fresh client dispatch time.");
                var admission = f.Cache.TrySave(f.Id, trigger, f.Destination);
                var saved = await Finish(admission);
                Require(saved.Succeeded, saved.Error);
                await WorkerProtocol.WriteAsync(server, WorkerReply.FromAdmission(admission, new WorkerStatus()), deadline.Token);
                var reply = await call;
                Require(reply.ReplayRequestedQpc == trigger && reply.ReplayRequestEnd == f.Source.SaveCutoffAt(trigger) &&
                    saved.Request.RequestedQpc == trigger, "Worker delay moved the accepted or published interval.");
                previous = trigger;
            }
            foreach (long invalid in new[] { 0L, long.MinValue, long.MaxValue, Stopwatch.GetTimestamp() - 6 * Stopwatch.Frequency })
            {
                try { new WorkerRequest { ReplayTriggerQpc = invalid }.ReadReplayTrigger(); }
                catch (InvalidDataException) { continue; }
                throw new InvalidOperationException("The worker accepted an invalid Save timestamp.");
            }
            Require(!f.Cache.TrySave(f.Id, f.Source.Epoch - 1, f.Destination).Accepted,
                "A request from before the session was admitted.");
        });

        await Check("request-identity-through-publication-and-failure", async path =>
        {
            using var f = new Fixture(path);
            var first = f.Save();
            var published = await Finish(first);
            Require(published.Succeeded && first.Request != null && published.Request == first.Request
                && first.Request.RequestId != Guid.Empty && first.Request.SessionId == f.Id.Value
                && first.Request.RequestedQpc == f.Source.Trigger(3) && first.Request.End == 3
                && first.Request.Destination == f.Destination, "Published result lost its accepted request.");
            f.Files.FailPublish = true;
            var second = f.Save();
            var failed = await Finish(second);
            Require(!failed.Succeeded && failed.Request == second.Request && second.Request != null
                && second.Request.RequestId != first.Request.RequestId && File.Exists(published.File),
                "Publication failure lost its request or changed the earlier file.");
            var queue = new Queue<Action>();
            var owner = new RecorderDispatch(queue.Enqueue);
            var events = new List<WorkerEvent>();
            var oldGeneration = owner.NextGeneration();
            oldGeneration(() => throw new InvalidOperationException("A stale notice survived generation replacement."));
            owner.PostAcceptedOutcome(() => events.Add(WorkerEvent.Saved(published.File, published.Succeeded, published.Request)));
            owner.NextGeneration();
            owner.PostAcceptedOutcome(() => events.Add(WorkerEvent.Saved(failed.Error, failed.Succeeded, failed.Request)));
            while (queue.TryDequeue(out var callback))
            {
                callback();
            }
            using var wire = new MemoryStream();
            await WorkerProtocol.WriteAsync(wire, WorkerReply.FromAdmission(second,
                new WorkerStatus { Events = events.ToArray() }), CancellationToken.None);
            wire.Position = 0;
            var read = await WorkerProtocol.ReadAsync<WorkerReply>(wire, CancellationToken.None);
            Require(read.ReplayRequestId == second.Request.RequestId && read.ReplaySessionId == second.Request.SessionId
                && read.ReplayRequestedQpc == second.Request.RequestedQpc && read.Status.Events.Length == 2
                && read.Status.Events[0].ReplayRequestId == first.Request.RequestId && read.Status.Events[0].Success
                && read.Status.Events[1].ReplayRequestId == read.ReplayRequestId && !read.Status.Events[1].Success,
                "Worker protocol changed the admission or completion identity.");
        });

        await Check("worker-event-pages-keep-outcome-identity", async path =>
        {
            string destination = @"C:\" + string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat(new string('録', 250), 92));
            string longPath = @"C:\" + string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat(new string('録', 250), 120));
            var accepted = new SaveSubmission(null, Task.FromResult<ReplaySaveResult>(null)) {
                Request = new ReplayRequestInfo(Guid.NewGuid(), Guid.NewGuid(), 1000, 30, longPath) };
            using (var ack = new MemoryStream())
            {
                await WorkerProtocol.WriteAsync(ack, WorkerReply.FromAdmission(accepted, new WorkerStatus {
                    Config = new Settings { OutputDirectory = longPath, ScreenshotDirectory = longPath,
                        ReplayCacheDirectory = longPath, WindowExecutable = longPath }, LastScreenshot = longPath }), CancellationToken.None);
                ack.Position = 0;
                var reply = await WorkerProtocol.ReadAsync<WorkerReply>(ack, CancellationToken.None);
                Require(reply.ReplayRequestId == accepted.Request.RequestId && reply.Status.Config.OutputDirectory == longPath,
                    "A valid long-path profile lost admission or its configured destination.");
            }
            var events = Enumerable.Range(1, 16).Select(n =>
            {
                var request = new ReplayRequestInfo(Guid.NewGuid(), Guid.NewGuid(), n, n, destination);
                var item = WorkerEvent.Saved(Path.Combine(destination, n + ".mp4"), true, request);
                item.Sequence = n;
                return item;
            }).ToArray();
            int delivered = 0;
            while (delivered < events.Length)
            {
                using var wire = new MemoryStream();
                await WorkerProtocol.WriteAsync(wire, new WorkerReply { Status = new WorkerStatus {
                    Config = new Settings { OutputDirectory = destination }, Events = events[delivered..] } }, CancellationToken.None);
                Require(wire.Length <= WorkerProtocol.MaxBytes + 4, "Worker page exceeded its wire budget.");
                wire.Position = 0;
                var page = (await WorkerProtocol.ReadAsync<WorkerReply>(wire, CancellationToken.None)).Status.Events;
                Require(page.Length > 0 && (delivered != 0 || page.Length < events.Length), "Oversized history was not paged.");
                foreach (var item in page)
                {
                    var expected = events[delivered++];
                    Require(item.Sequence == expected.Sequence && item.ReplayRequestId == expected.ReplayRequestId
                        && item.Message == expected.Message, "Event pagination changed an outcome.");
                }
            }
        });

        await Check("fifo-two-waiters-survive-predecessor-failure-and-pruning", async path =>
        {
            var ledger = new ReplayVolumeReservations(Path.Combine(path, "authority"));
            using var f = new Fixture(path, reservations: ledger);
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            Require(first.Accepted, first.Rejection);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var contents = new List<string>();
            f.Source.ExportAction = () =>
            {
                contents.Add(f.Source.Contents);
                if (contents.Count == 1)
                {
                    throw new IOException("controlled predecessor failure");
                }
            };
            var second = f.Save(2);
            var third = f.Save(3);
            Require(second.Queued && third.Queued, second.Rejection ?? third.Rejection ?? "Waiting requests were not queued.");
            Require(!f.Save(3).Accepted && f.Cache.GetRequests().Select(x => x.RequestId).SequenceEqual(
                new[] { first.Request.RequestId, second.Request.RequestId, third.Request.RequestId }), "Fourth press changed FIFO ownership.");
            using (var held = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(path, "authority", "replay-volume-reservations.json"))))
                Require(held.RootElement.GetProperty("Owners").GetArrayLength() == 3, "Each accepted job needs its own ledger owner.");
            f.Source.Segments(80, 2);
            f.Cache.Maintain(f.Id);
            Require(File.Exists(f.Source.Chunk(0)), "Pruning removed an input belonging to a waiter.");
            var retired = f.Cache.RetireSessionAsync(f.Id);
            Require(!retired.IsCompleted, "Retirement overtook accepted work.");
            f.Source.ExportRelease.SetResult();
            var outcomes = await Task.WhenAll(first.Completion, second.Completion, third.Completion).WaitAsync(s_deadline);
            Require(!outcomes[0].Succeeded && outcomes[1].Succeeded && outcomes[2].Succeeded,
                string.Join(" / ", outcomes.Select(x => x.Error ?? "Saved")));
            Require(contents.SequenceEqual(new[] { "picture-0", "picture-0|picture-1", "picture-0|picture-1|picture-2" })
                && outcomes.Skip(1).All(r => r.Timing.QueueMilliseconds > 0 && File.Exists(r.File)), "FIFO footage, timing or publication changed.");
            await retired.WaitAsync(s_deadline);
            using var closed = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(path, "authority", "replay-volume-reservations.json")));
            Require(closed.RootElement.GetProperty("Owners").GetArrayLength() == 0, "Completed requests leaked a reservation.");
        });

        await Check("fifo-waiter-reserves-exact-fit-or-rejects", async path =>
        {
            var ledger = new ReplayVolumeReservations(Path.Combine(path, "authority"));
            using var f = new Fixture(path, reservations: ledger);
            var volume = f.Files.ObserveCapacity(f.Destination);
            long free = volume.AllocationUnit * 100;
            f.Files.CapacityObservation = _ => volume with { AvailableBytes = free };
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            long activeGrowth = free - ledger.ObserveUnreserved(f.Destination, f.Files).Bytes;
            Require(f.Cache.ReadSnapshot(f.Id, false).HasCapacity, "A waiting slot should be available before storage changes.");
            // Two one-unit copies, one concat and the eight-unit output.
            free = activeGrowth + 11 * volume.AllocationUnit - 1;
            var shortByOne = f.Save(2);
            Require(!shortByOne.Accepted && f.Cache.GetRequests().Length == 1, "One-byte-short waiter took a slot.");
            free++;
            var exact = f.Save(2);
            Require(exact.Queued && ledger.ObserveUnreserved(f.Destination, f.Files).Bytes == 0,
                exact.Rejection ?? "Exact-fit waiter failed to reserve its full peak.");
            free = volume.AllocationUnit * 100;
            f.Source.ExportRelease.SetResult();
            Require((await Finish(first)).Succeeded && (await Finish(exact)).Succeeded, "Exact-fit jobs did not close.");
        });
        await Check("fifo-new-footage-after-predecessor-export-failure", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var waiting = f.NewFootage(2);
            Require(waiting.Queued, waiting.Rejection);
            f.Source.Segments(80, 2);
            f.Cache.Maintain(f.Id);
            f.Source.ExportAction = () =>
            {
                f.Source.ExportAction = null;
                throw new IOException("Controlled failure before publication.");
            };
            f.Source.ExportRelease.SetResult();
            Require(!(await Finish(first)).Succeeded, "Predecessor unexpectedly published.");
            var saved = await Finish(waiting);
            Require(saved.Succeeded && saved.Request == waiting.Request && saved.Interval.Start == 0 &&
                saved.Interval.End == 2 && f.Source.Contents == "picture-0|picture-1" && File.Exists(saved.File),
                saved.Error ?? "Queued new-footage export lost the failed predecessor's interval.");
        });
        await Check("fifo-publication-checkpoint-and-skipped-waiter", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var first = f.Save(1.5);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var skip = f.NewFootage(2);
            var next = f.NewFootage(3);
            Require(skip.Queued && next.Queued, "Could not queue the two new-footage requests.");
            f.Source.ExportRelease.SetResult();
            var saved = await Finish(first);
            var skipped = await Finish(skip);
            var advanced = await Finish(next);
            Require(saved.Succeeded && skipped.State == "Skipped" && skipped.Request == skip.Request && skipped.File == null
                && advanced.Succeeded && advanced.Interval.Start == 1.5 && advanced.Interval.End == 3,
                $"Wrong checkpoint or skipped outcome: {saved.Error} / {skipped.Error} / {advanced.Error}");
            Require(!f.NewFootage(3).Accepted && File.Exists(saved.File) && File.Exists(advanced.File),
                "Subsecond request changed the checkpoint or a completed file.");
            Require(f.Source.ExportCount == 2, "Skipped request launched an exporter.");
            var terminal = WorkerEvent.Saved(skipped.Error, skipped.Succeeded, skipped.Request, skipped.State);
            Require(terminal.ReplayOutcome == "Skipped" && terminal.ReplayRequestedQpc == skip.Request.RequestedQpc
                && terminal.ReplayRequestedUtc == skip.Request.RequestedUtc, "Skipped outcome lost its original press time.");
        });
        await Check("fifo-session-replacement-keeps-original-checkpoint-and-destination", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var old = f.NewFootage(3);
            Require(old.Queued, old.Rejection);
            var retired = f.Cache.RetireSessionAsync(f.Id);
            var detached = f.Cache.ReadSnapshot(null, true);
            Require(detached is { BufferedSeconds: 0, EligibleSeconds: 0, Saving: true, HasCapacity: true }
                && detached.Requests.Select(r => r.RequestId).SequenceEqual([first.Request.RequestId, old.Request.RequestId]),
                "Detached session hid its accepted requests.");
            var replacement = new Source(Path.Combine(path, "buffer", "session-next"), "h264_nvenc", false);
            replacement.OutputEstimate = f.Source.OutputEstimate;
            replacement.Segments(0, 2, labels: ["replacement-0", "replacement-1"]);
            var nextId = f.Cache.RegisterSession(replacement);
            string folder = Path.Combine(path, "next-clips");
            Directory.CreateDirectory(folder);
            var fresh = f.Cache.TrySave(nextId, replacement.Trigger(2), folder, true);
            Require(fresh.Queued && fresh.Request.SessionId == nextId.Value, fresh.Rejection);
            var mixed = f.Cache.ReadSnapshot(nextId, true);
            Require(mixed is { BufferedSeconds: 2, EligibleSeconds: 2, Saving: true, HasCapacity: false }
                && mixed.Requests.Select(r => r.SessionId).SequenceEqual([f.Id.Value, f.Id.Value, nextId.Value]),
                "Replacement mixed old durations with new requests.");
            f.Source.ExportRelease.SetResult();
            var results = await Task.WhenAll(first.Completion, old.Completion, fresh.Completion).WaitAsync(s_deadline);
            await retired.WaitAsync(s_deadline);
            Require(results.All(r => r.Succeeded) && results[1].Interval.Start == 1 && results[2].Interval.Start == 0
                && Path.GetDirectoryName(results[1].File) == f.Destination && Path.GetDirectoryName(results[2].File) == folder
                && replacement.Contents == "replacement-0|replacement-1", "Source replacement mixed checkpoints, destination or footage.");
        });
        await Check("fifo-cancel-worker-fault-keeps-following-request-and-source", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var second = f.NewFootage(3);
            Require(second.Queued, "Missing waiter during worker failure.");
            f.Source.ExportAction = () =>
            {
                f.Source.ExportAction = null;
                Require(f.Cache.Cancel(first.Request.RequestId) == null, "Active cancel signal rejected.");
                throw new IOException("Controlled worker export failure after acknowledgment.");
            };
            f.Source.ExportRelease.SetResult();
            var failed = await Finish(first);
            var saved = await Finish(second);
            Require(failed.State == "Failed" && failed.Error.Contains("Controlled worker export failure")
                && saved.Succeeded && saved.Interval.Start == 0 && !f.Source.Stopped && !f.Source.Disposed,
                "Cancellation masked a worker fault or disrupted another replay.");
            f.Source.Segments(0, 4);
            f.Cache.Maintain(f.Id);
            var later = await Finish(f.NewFootage(4));
            Require(later.Succeeded && later.Interval.Start == 3 && later.Interval.End == 4,
                "Source could not advance after cancellation and worker failure.");
        });
        await Check("fifo-cancel-failed-cleanup-retains-evidence", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var job = f.Save(2);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            f.Source.ValidationAction = () =>
            {
                f.Files.FailCleanup = true;
                Require(f.Cache.Cancel(job.Request.RequestId) == null, "Cancellation during validation failed.");
            };
            f.Source.ExportRelease.SetResult();
            var result = await Finish(job);
            f.Files.FailCleanup = false;
            Require(result.State == "Failed" && !result.Succeeded && result.Error.Contains("unconfirmed")
                && result.File == null && Directory.Exists(Path.Combine(f.Source.ReplayInfo.Directory, $"save-{job.Request.RequestId:N}")),
                "Unconfirmed cleanup was presented as a completed cancellation.");
        });
        await Check("fifo-cancel-before-rename-and-reject-before-admission", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            Require(f.Cache.Cancel(Guid.Empty) != null && f.Cache.Cancel(Guid.NewGuid()) != null, "Unknown request canceled.");
            f.Source.ExportRelease = Signal();
            var job = f.Save(2);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var next = f.NewFootage(3);
            string response = "no callback";
            f.Files.BeforeRename = () =>
            {
                f.Files.BeforeRename = null;
                response = f.Cache.Cancel(job.Request.RequestId);
            };
            f.Source.ExportRelease.SetResult();
            var aborted = await Finish(job);
            var saved = await Finish(next);
            Require(response == null && aborted.State == "Canceled" && aborted.File == null && saved.Succeeded
                && saved.Interval.Start == 0 && File.Exists(saved.File), "Pre-rename cancellation advanced coverage.");
        });
        await Check("fifo-cancel-at-committed-publication", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var job = f.Save(2);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            string response = null;
            f.Files.Published = () => response = f.Cache.Cancel(job.Request.RequestId);
            f.Source.ExportRelease.SetResult();
            var saved = await Finish(job);
            Require(response != null && saved.Succeeded && File.Exists(saved.File) && !f.NewFootage(2).Accepted,
                "A late cancellation reversed a published replay or its checkpoint.");
        });
        await Check("fifo-target-cancel-keeps-other-requests", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var discarded = f.Save(2);
            var kept = f.NewFootage(3);
            Require(discarded.Queued && kept.Queued && f.Cache.Cancel(discarded.Request.RequestId) == null,
                "Failed to cancel the selected waiter.");
            var canceled = await Finish(discarded);
            Require(canceled.State == "Canceled" && canceled.File == null && f.Cache.Cancel(first.Request.RequestId) == null,
                "Failed to target the active request.");
            var canceling = f.Cache.ReadSnapshot(f.Id, false);
            Require(canceling is { Saving: true, HasCapacity: true, Requests.Length: 2 }
                && canceling.Requests[0].RequestId == first.Request.RequestId && canceling.Requests[0].State == "Canceling"
                && canceling.Requests[1].RequestId == kept.Request.RequestId && !first.Completion.IsCompleted,
                "Cancellation acknowledgement prematurely released the active slot.");
            ReplaySnapshot cleanup = null;
            f.Files.DeletedDirectory = _ =>
            {
                cleanup = f.Cache.ReadSnapshot(f.Id, false);
                f.Files.DeletedDirectory = null;
            };
            f.Source.ExportRelease.SetResult();
            var stopped = await Finish(first);
            Require(cleanup is { Saving: true, Requests.Length: 2 } && cleanup.Requests.SequenceEqual(canceling.Requests),
                "The canceling export lost its slot before cleanup finished.");
            var saved = await Finish(kept);
            Require(stopped.State == "Canceled" && saved.Succeeded && saved.Interval.Start == 0 && File.Exists(saved.File),
                $"Cancellation changed another replay or advanced its checkpoint: {stopped.State} / {stopped.Error} / {saved.Error}");
            Require(f.Cache.Cancel(kept.Request.RequestId) != null && File.Exists(saved.File), "Late cancel removed published output.");
        });
        await Check("fifo-cancel-during-cleanup-and-notification-cannot-reverse-success", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var job = f.Save(2);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            string cleanup = null, notification = null;
            f.Files.DeletedFile = _ => cleanup = f.Cache.Cancel(job.Request.RequestId);
            var notices = new ReplaySaveNotifications();
            int seen = 0;
            var delivered = notices.Observe(job.Completion, null, null, result =>
            {
                notification = f.Cache.Cancel(job.Request.RequestId);
                seen++;
                throw new IOException("Controlled notification disconnect.");
            });
            f.Source.ExportRelease.SetResult();
            var saved = await Finish(job);
            await delivered.WaitAsync(s_deadline);
            Require(cleanup != null && notification != null && seen == 1 && saved.Succeeded
                && File.Exists(saved.File) && !f.NewFootage(2).Accepted, "Late cancellation or notification changed publication.");
        });
        await Check("fifo-worker-death-releases-only-confirmed-waiter", ReplayProducerRecoveryChecks.WaitingWorkerDeath);
        await Check("fifo-open-tail-replacement-fails-closed", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.Source.Segments(0, 2);
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var second = f.Save(3);
            Require(second.Queued, second.Rejection);
            f.Source.Segments(2, 1);
            f.Cache.Maintain(f.Id);
            string tail = f.Source.Chunk(2);
            File.Move(tail, tail + ".original");
            File.WriteAllText(tail, "substitute tail");
            f.Source.ExportRelease.SetResult();
            var predecessor = await Finish(first);
            var replaced = await Finish(second);
            Require(predecessor.Succeeded && !replaced.Succeeded && replaced.Error.Contains("replaced") && replaced.File == null,
                "A replaced queued tail was accepted or the prior file was lost.");
        });
        await Check("fifo-native-hardlink-aliases-retire", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Files.RealHardLinks = true;
            f.Source.ExportRelease = Signal();
            var first = f.Save(2);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var next = f.Save(3);
            Require(next.Queued, next.Rejection);
            bool nativeRetired = false;
            f.Source.ExportAction = () =>
            {
                if (nativeRetired)
                {
                    return;
                }
                string directory = f.Source.ReplayInfo.Directory, original = f.Source.Chunk(0);
                using var native = new ReplayRootedFiles();
                native.Root(directory);
                native.Admit(original, ReplayStorage.Observe(original), false);
                string snapshot = Path.Combine(directory, "save-native-alias");
                native.CreateDirectory(snapshot);
                Require(native.TryHardLink(Path.Combine(snapshot, "alias.ts"), original), "Native relative hard-link creation failed.");
                native.DeleteDirectory(snapshot);
                nativeRetired = !Directory.Exists(snapshot);
            };
            f.Source.ExportRelease.SetResult();
            var results = await Task.WhenAll(first.Completion, next.Completion).WaitAsync(s_deadline);
            Require(nativeRetired && results.All(r => r.Succeeded && File.Exists(r.File)) && f.Files.Copies == 0 && f.Files.LinkAttempts >= 5
                && !Directory.EnumerateDirectories(f.Source.ReplayInfo.Directory, "save-*").Any(),
                $"Overlapping hard-link snapshots failed to retire: copies={f.Files.Copies}, links={f.Files.LinkAttempts}.");
            await f.Cache.RetireSessionAsync(f.Id).WaitAsync(s_deadline);
            Require(!Directory.Exists(f.Source.ReplayInfo.Directory) && results.All(r => File.Exists(r.File)),
                "Session retirement lost a published output or retained a source unexpectedly.");
        });
        await Check("fifo-poll-and-cancel-during-promotion", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var second = f.Save(2);
            var third = f.NewFootage(3);
            Require(second.Queued && third.Queued, "Missing promotion candidates.");
            var (full, fullDiagnostics) = f.Cache.ReadWorkerStatus(f.Id, false);
            static ReplayRequestStatus Row(ReplayRequestInfo request, string state) =>
                new(request.RequestId, request.SessionId, request.RequestedQpc, request.End, state)
                {
                    RequestedUtc = request.RequestedUtc
                };
            ReplayRequestStatus[] original =
                [Row(first.Request, "Exporting"), Row(second.Request, "Queued"), Row(third.Request, "Queued")];
            Require(full is { Saving: true, HasCapacity: false } && full.Requests.SequenceEqual(original)
                && f.Cache.GetRequests().SequenceEqual(original),
                "Full queue snapshot disagreed with independent request inspection.");

            // Hold the second request's storage recheck after the first publishes.
            // Both callers must wait through promotion, even though the old export has finished.
            var releaseFirst = f.Source.ExportRelease;
            var promoting = Signal();
            f.Files.Published = () =>
            {
                f.Files.Published = null;
                f.Source.ExportRelease = Signal();
            };
            var estimate = f.Source.OutputEstimate;
            Thread pollThread = null, cancelThread = null;
            async Task<T> AtPromotionAsync<T>(Action<Thread> register, Func<T> operation)
            {
                await promoting.Task.WaitAsync(s_deadline);
                register(Thread.CurrentThread);
                return operation();
            }

            var poll = AtPromotionAsync(thread => Volatile.Write(ref pollThread, thread),
                () => f.Cache.ReadWorkerStatus(f.Id, false));
            var cancel = AtPromotionAsync(thread => Volatile.Write(ref cancelThread, thread),
                () => f.Cache.Cancel(second.Request.RequestId));
            bool overlapped = false;
            f.Source.OutputEstimate = selection =>
            {
                if (selection.End == 2 && first.Completion.IsCompleted)
                {
                    f.Source.OutputEstimate = estimate;
                    promoting.SetResult();
                    static bool Waiting(Thread thread) =>
                        thread != null && (thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0;
                    overlapped = SpinWait.SpinUntil(() => poll.IsCompleted || cancel.IsCompleted ||
                        Waiting(Volatile.Read(ref pollThread)) && Waiting(Volatile.Read(ref cancelThread)), s_deadline)
                        && !poll.IsCompleted && !cancel.IsCompleted;
                }
                return estimate(selection);
            };
            releaseFirst.SetResult();
            await Task.WhenAll(first.Completion, poll, cancel).WaitAsync(s_deadline + s_deadline);
            Require((await first.Completion).Succeeded, "First request never published.");
            Require(overlapped && await cancel == null, "Promotion lost the concurrent cancellation.");
            var (polled, diagnostics) = await poll;
            Require(diagnostics.LastSave?.Request.RequestId is { } completed &&
                polled.Requests.All(row => row.RequestId != completed), "Completed request still outstanding.");
            Require(polled is { Saving: true, HasCapacity: true } &&
                (polled.Requests.SequenceEqual([Row(third.Request, "Exporting")]) ||
                 polled.Requests.SequenceEqual([Row(second.Request, "Exporting"), original[2]]) ||
                 polled.Requests.SequenceEqual([Row(second.Request, "Canceling"), original[2]])),
                "Status exposed a partially promoted queue.");
            f.Source.ExportRelease.TrySetResult();
            var canceled = await Finish(second);
            var saved = await Finish(third);
            Require(canceled.State == "Canceled" && canceled.File == null && saved.Succeeded && saved.Interval.Start == 1,
                "Cancellation during promotion changed the wrong publication or checkpoint.");
            Require(f.Cache.ReadSnapshot(f.Id, false) is { Saving: false, HasCapacity: true, Requests.Length: 0 }
                && full.Saving && !full.HasCapacity && full.Requests.SequenceEqual(original),
                "Completion changed a previously returned snapshot.");
            Require(fullDiagnostics.LastSave == null, "A later completion appeared in the earlier full queue.");
        });
        await Check("fifo-accepted-promotion-waits-for-brief-writer", async path =>
        {
            var ledger = new ReplayVolumeReservations(Path.Combine(path, "authority"));
            using var f = new Fixture(path, reservations: ledger);
            f.EnableQueueDemand();
            var estimate = f.Source.OutputEstimate;
            var peer = ledger.CreatePeer();
            var acquired = Signal();
            Task writer = Task.CompletedTask;
            peer.AfterUpdatePersistForChecks = () => { acquired.TrySetResult(); Thread.Sleep(50); };
            bool published = false, contended = false;
            f.Files.Published = () => published = true;
            f.Source.OutputEstimate = selection =>
            {
                if (published && selection.End == 2 && !contended)
                {
                    contended = true;
                    writer = Task.Run(() => peer.Update(Guid.NewGuid().ToString("N"), [], f.Files));
                    acquired.Task.WaitAsync(s_deadline).GetAwaiter().GetResult();
                }
                return estimate(selection);
            };
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var second = f.Save(2);
            Require(second.Queued, second.Rejection);
            f.Source.ExportRelease.SetResult();
            var results = await Task.WhenAll(first.Completion, second.Completion).WaitAsync(s_deadline);
            await writer.WaitAsync(s_deadline);
            Require(contended && results.All(r => r.Succeeded), results.Last().Error ?? "Promotion did not exercise lock contention.");
        });
        await Check("fifo-promotion-failure-retains-session", async path =>
        {
            using var f = new Fixture(path, reservations: new ReplayVolumeReservations(Path.Combine(path, "authority")));
            f.EnableQueueDemand();
            var estimate = f.Source.OutputEstimate;
            bool withdraw = false;
            f.Source.OutputEstimate = s => withdraw && s.End == 2 ? ReplayOutputDemand.Unmeasured("controlled withdrawal") : estimate(s);
            f.Source.ExportRelease = Signal();
            var first = f.Save(1);
            await f.Source.ExportEntered.Task.WaitAsync(s_deadline);
            var second = f.Save(2);
            Require(second.Queued, second.Rejection);
            withdraw = true;
            var retirement = f.Cache.RetireSessionAsync(f.Id);
            f.Source.ExportRelease.SetResult();
            Require((await Finish(first)).Succeeded && !(await Finish(second)).Succeeded, "Withdrawal did not fail only the waiter.");
            await retirement.WaitAsync(s_deadline);
            Require(File.Exists(f.Source.Chunk(0)) && File.Exists(f.Source.Chunk(1)), "Retirement deleted protected evidence on a failed promotion.");
        });

        await Check("consecutive-save-notification-order", async path =>
        {
            using var f = new Fixture(path);
            var notifications = new ReplaySaveNotifications();
            var events = new ConcurrentQueue<string>();
            var firstDelivery = Signal(); var releaseFirst = Signal(); var secondStarted = Signal();
            var notices = new RecorderNotifications(item => events.Enqueue(item.Title));
            var first = f.Save();
            // Hold A's result delivery after its export has released admission.
            var delayedFirst = new TaskCompletionSource<ReplaySaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstObserved = notifications.Observe(delayedFirst.Task, notices.SaveStarted, (message, success) =>
            {
                firstDelivery.SetResult(); releaseFirst.Task.WaitAsync(s_deadline).GetAwaiter().GetResult();
                notices.SaveFinished(message, success);
            });
            var firstResult = await Finish(first);
            try
            {
                delayedFirst.SetResult(firstResult);
                await firstDelivery.Task.WaitAsync(s_deadline);
                f.Source.ExportRelease = Signal();
                var second = f.Save(); Require(second.Accepted, second.Rejection);
                var secondObserved = notifications.Observe(second.Completion,
                    () => { notices.SaveStarted(); secondStarted.SetResult(); }, notices.SaveFinished);
                Require(f.Cache.Status.Saving, "A notification handler blocked save admission or changed busy state.");
                releaseFirst.SetResult(); await firstObserved.WaitAsync(s_deadline); await secondStarted.Task.WaitAsync(s_deadline);
                Require(events.Last() == "Saving replay…", "A delayed completion replaced the newer save's active notice.");
                f.Source.ExportRelease.SetResult(); Require((await Finish(second)).Succeeded, "Second save failed.");
                await secondObserved.WaitAsync(s_deadline);
                Require(events.SequenceEqual(new[] { "Saving replay…", "Replay saved", "Saving replay…", "Replay saved" }), "Save notices were reordered or duplicated.");
            }
            finally { releaseFirst.TrySetResult(); }
        });

        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new
        {
            result = failed == 0 ? "passed" : "failed", checks = results,
            effects = new { ui = false, capture = false, gpu = false, engineLaunch = false, startupWrites = false },
            limits = "Controlled manifests, files and export outcomes; no playable media, live capture, A/V or hardware acceptance."
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Replay ownership: {results.Count - failed}/{results.Count} passed. {root}");
        return failed == 0 ? 0 : 1;
    }
}
