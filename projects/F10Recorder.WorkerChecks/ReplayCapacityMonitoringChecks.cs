using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal static class ReplayCapacityMonitoringChecks
{
    const string Volume = @"\\?\Volume{00000000-0000-0000-0000-000000000001}\";
    static readonly string s_scope = new('A', 64);
    static ReplayCalibrationAvailability Qualification()
    {
        var headroom = new ReplayCaptureHeadroom(s_scope, Volume, 4096, 65536, 32768, ReplayCapacityPolicy.CoverageMilliseconds);
        return new(new("controlled-two-second-evidence", s_scope, Volume, 4096, 0, 0, [], headroom), null);
    }
    sealed class Files : ReplayFiles
    {
        internal long Free = 9_000_000_000;
        internal int Calls;
        internal Action BeforeCapacity;
        internal override ReplayVolumeCapacity ObserveCapacity(string path)
        { Interlocked.Increment(ref Calls); BeforeCapacity?.Invoke(); return new(Volume, 4096, Interlocked.Read(ref Free)); }
    }
    static void Require(bool value, string reason) { if (!value)
    {
        throw new IOException(reason);
    }
    }
    static void Wait(Func<bool> condition, int milliseconds, string reason)
    { Require(SpinWait.SpinUntil(condition, milliseconds), reason); }
    enum ShutdownCase { Healthy, MissingProof, LateFault, PriorStop, ActiveFault }

    static void CheckShutdown(string directory, ShutdownCase scenario)
    {
        const string Fault = "Controlled capacity failure.";
        const string Prior = "Earlier storage failure.";
        var files = new Files();
        string security = Path.Combine(directory, "security");
        var store = new ReplayVolumeReservations(security);
        var latch = new ReplayStorageStopLatch(directory, security);
        using var coordinator = new ReplayStorageCoordinator(latch, store, files, Qualification, (_, _) => true);
        int stops = 0, releases = 0;
        coordinator.BeginCapture(s_scope, directory, directory, () => Interlocked.Increment(ref stops));
        store.BeforeReleaseForChecks = () => Interlocked.Increment(ref releases);
        string owner = latch.Read().HoldId;
        var probe = new Files();
        void RequireGrowth()
        {
            Require(coordinator.CapturePending && releases == 0 &&
                store.ObserveUnreserved(directory, probe).Bytes < probe.Free &&
                store.ObserveUnreserved(directory, probe, owner).Bytes == probe.Free,
                "The original generation must still own its growth.");
        }

        // Read the real shutdown barrier and freshness clock without adding product hooks.
        T Read<T>(string name) => (T)typeof(ReplayStorageCoordinator)
            .GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .GetValue(coordinator);
        var finish = Read<ManualResetEventSlim>("_finish");
        var query = Read<ReplayCapacityObservation<ReplayStorageAssessment>>("_observation");
        long fresh = Read<long>("_lastFresh");
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        bool fault = scenario is ShutdownCase.LateFault or ShutdownCase.PriorStop or ShutdownCase.ActiveFault;
        var failure = new IOException(Fault);
        files.BeforeCapacity = () =>
        {
            entered.Set();
            Require(resume.Wait(5000), "Capacity query was never released.");
            if (fault)
            {
                throw failure;
            }
        };
        bool absent = scenario != ShutdownCase.MissingProof;
        Task close = null;
        Task pending;
        try
        {
            Require(!coordinator.Poll() && entered.Wait(1000), "Capacity query did not park.");
            pending = (Task)query.GetType()
                .GetField("_pending", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(query);
            if (scenario == ShutdownCase.PriorStop)
            {
                coordinator.StopForStorageFailure(Prior);
            }
            if (scenario == ShutdownCase.ActiveFault)
            {
                resume.Set();
                Require(query.WaitForClosure(1000) && coordinator.Poll() && coordinator.Stopped &&
                    coordinator.Hold.Reason == Fault, "Active poll lost the query failure.");
                RequireGrowth();
                coordinator.CompleteCapture(true);
            }
            else
            {
                close = Task.Run(() => coordinator.CompleteCapture(absent));
                Require(finish.Wait(1000) && query.Running, "Shutdown did not overlap the pending query.");
                RequireGrowth();
                Require(!close.IsCompleted, "Closer skipped the drain.");
            }
        }
        finally
        {
            resume.Set();
            close?.GetAwaiter().GetResult();
            Require(query.WaitForClosure(1000), "Capacity query failed to return.");
        }
        Require(fault ? pending.Exception?.InnerException == failure : pending.IsCompletedSuccessfully,
            "The pending task did not deliver the intended result.");
        Require(Read<long>("_lastFresh") == fresh, "Shutdown or query failure refreshed capacity.");
        if (!absent)
        {
            RequireGrowth();
            Require(coordinator.Hold.Held && coordinator.Hold.Reason.Contains("producer absence"),
                "Missing producer proof must stop and retain capture.");
            coordinator.CompleteCapture(true);
        }
        Require(!query.TryComplete(out _), "Closed query was never consumed.");
        coordinator.CompleteCapture(true);
        Require(!coordinator.CapturePending && releases == 1 &&
            store.ObserveUnreserved(directory, probe).Bytes == probe.Free, "Expected exactly one growth release.");
        var held = latch.Read();
        bool stopped = scenario is ShutdownCase.MissingProof or ShutdownCase.ActiveFault or ShutdownCase.PriorStop;
        Require(stops == (stopped ? 1 : 0) && coordinator.Stopped == stopped && held.Held == stopped,
            "Unexpected stop count or durable hold.");
        if (stopped)
        {
            Require(held.Durable && held.HoldId == owner && held.Reason == coordinator.Hold.Reason &&
                (scenario == ShutdownCase.MissingProof ? held.Reason.Contains("producer absence") :
                    held.Reason == (scenario == ShutdownCase.PriorStop ? Prior : Fault)),
                "Closure replaced the original stop or its generation.");
        }
    }

    static void CheckGuardPublication(string directory, bool resume)
    {
        const string Failure = "Controlled storage stop.";
        string security = Path.Combine(directory, "security");
        var latch = new ReplayStorageStopLatch(directory, security);
        var previous = resume ? latch.Stop(Failure, producerNeverLaunched: true) : null;
        using var coordinator = new ReplayStorageCoordinator(latch, new(security), new Files(),
            Qualification, (_, _) => true);
        if (resume)
        {
            Require(previous.Durable && previous.Held && coordinator.Hold == previous,
                "A previous storage stop must be visible before explicit Resume.");
            coordinator.RequireResume(directory, directory);
        }

        // A worker status poll saw no producer. Start the next capture before
        // the poll reads the durable record, as on return from window loss.
        int stops = 0;
        coordinator.AfterHoldSampleForChecks = () =>
        {
            coordinator.AfterHoldSampleForChecks = null;
            coordinator.BeginCapture(s_scope, directory, directory, () => stops++, explicitResume: resume);
        };
        var metrics = new RecorderMetrics();
        coordinator.WriteMetrics(metrics);
        var armed = latch.Read();
        Require(armed.Held && armed.Durable && armed.HoldId != null && armed.HoldId != previous?.HoldId &&
            coordinator.CapturePending && !coordinator.Stopped && stops == 0, "Expected a new durable capture guard.");
        Require(!metrics.ReplayStorageSafetyHeld && metrics.ReplayStorageSafetyHoldId == null &&
            !coordinator.Hold.Held,
            "An overlapping status poll reported its own new capture guard as an abandoned producer.");

        coordinator.StopForStorageFailure(Failure);
        coordinator.WriteMetrics(metrics);
        Require(stops == 1 && metrics.ReplayStorageSafetyHeld && metrics.ReplayStorageSafetyHoldId == armed.HoldId &&
            metrics.ReplayStorageSafetyReason == Failure, "A real stop must still block Saves for the same guard.");
        coordinator.CompleteCapture(true);
        Require(latch.Read() is { Held: true, Durable: true, Reason: Failure } stopped &&
            stopped.HoldId == armed.HoldId,
            "Confirmed closure cannot clear a real storage stop.");
    }

    static void CheckSameWorkerResume(string directory)
    {
        const string Failure = "Storage stopped before Resume.";
        string security = Path.Combine(directory, "security");
        var latch = new ReplayStorageStopLatch(directory, security);
        using var coordinator = new ReplayStorageCoordinator(latch, new(security), new Files(),
            Qualification, (_, _) => true);
        int stops = 0;
        coordinator.BeginCapture(s_scope, directory, directory, () => stops++);
        coordinator.StopForStorageFailure(Failure);
        coordinator.CompleteCapture(true);
        var previous = latch.Read();
        Require(previous is { Held: true, Durable: true, Reason: Failure, HoldId: not null } &&
            coordinator.Hold == previous && stops == 1, "The original stop must be visible after closure.");
        coordinator.RequireResume(directory, directory);

        // A poll samples the stopped state just before this same worker replaces the guard.
        coordinator.AfterHoldSampleForChecks = () =>
        {
            coordinator.AfterHoldSampleForChecks = null;
            coordinator.BeginCapture(s_scope, directory, directory, () => stops++, explicitResume: true);
        };
        var metrics = new RecorderMetrics();
        coordinator.WriteMetrics(metrics);
        var active = latch.Read();
        Require(active is { Held: true, Durable: true, HoldId: not null } && active.HoldId != previous.HoldId &&
            coordinator.CapturePending && !coordinator.Stopped && stops == 1, "Resume must arm a new guard.");
        Require(metrics.ReplayStorageSafetyHeld && metrics.ReplayStorageSafetyHoldId == previous.HoldId &&
            metrics.ReplayStorageSafetyReason == Failure, "The delayed poll attributed an old stop to a new guard.");
        coordinator.WriteMetrics(metrics);
        Require(!metrics.ReplayStorageSafetyHeld && metrics.ReplayStorageSafetyHoldId == null && !coordinator.Hold.Held,
            "The next poll must see the resumed capture.");
        coordinator.CompleteCapture(true);
        Require(!latch.Read().Held && !coordinator.CapturePending && stops == 1,
            "Normal closure of the resumed capture must clear only its own guard.");
    }

    internal static int Run(string root)
    {
        Require(!Directory.Exists(root) && !File.Exists(root), "Monitoring checks need a fresh private root.");
        Directory.CreateDirectory(root);
        var rows = new List<object>(); int failures = 0;
        void Check(string name, Action<string> body)
        {
            string directory = Path.Combine(root, name); Directory.CreateDirectory(directory);
            try { body(directory); rows.Add(new { name, passed = true }); }
            catch (Exception error) { failures++; rows.Add(new { name, passed = false, error = error.ToString() }); }
        }
        foreach (var scenario in Enum.GetValues<ShutdownCase>())
        {
            Check($"shutdown-{scenario}", directory => CheckShutdown(directory, scenario));
        }
        Check("guard-during-start", directory => CheckGuardPublication(directory, resume: false));
        Check("guard-during-explicit-resume", directory => CheckGuardPublication(directory, resume: true));
        Check("guard-during-same-worker-resume", CheckSameWorkerResume);
        Check("609ms-capacity-delay-with-qualified-cover", directory =>
        {
            var files = new Files(); string security = Path.Combine(directory, "security");
            var latch = new ReplayStorageStopLatch(directory, security);
            using var coordinator = new ReplayStorageCoordinator(latch, new(security), files, Qualification, (_, _) => true);
            bool stopped = false; coordinator.BeginCapture(s_scope, directory, directory, () => stopped = true);
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            files.BeforeCapacity = () => { entered.Set(); Require(release.Wait(3000), "Delayed capacity query was not released."); };
            int before = files.Calls;
            coordinator.Poll(); Require(entered.Wait(1000), "Capacity query never entered.");
            var delay = Stopwatch.StartNew();
            try
            {
                while (delay.ElapsedMilliseconds < 609) { coordinator.Poll(); Thread.Sleep(5); }
                Require(!stopped && files.Calls == before + 1, "One609ms query with cover must not stop or accumulate queries.");
            }
            finally { files.BeforeCapacity = null; release.Set(); }
            Wait(coordinator.Poll, 1000, "Delayed completion was not consumed.");
            Require(!stopped, "A covered delayed successful observation must remain healthy.");
            coordinator.CompleteCapture(true);
            Require(!latch.Read().Held, "Confirmed healthy closure must release its guard.");
        });
        foreach (bool blockLatch in new[] { false, true })
        {
        Check(blockLatch ? "blocked-latch-stop-and-closure" : "blocked-capacity-stop-and-closure", directory =>
        {
            var files = new Files(); string security = Path.Combine(directory, "security");
            var store = new ReplayVolumeReservations(security); var latch = new ReplayStorageStopLatch(directory, security);
            using var coordinator = new ReplayStorageCoordinator(latch, store, files, Qualification, (_, _) => true);
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); using var exited = new ManualResetEventSlim();
            bool stopped = false; coordinator.BeginCapture(s_scope, directory, directory, () => stopped = true);
            Action block = () => { entered.Set(); try { Require(release.Wait(5000), "Blocked observation was not released."); } finally { exited.Set(); } };
            if (blockLatch)
            {
                latch.BeforeReadForChecks = block;
            }
            else
            {
                files.BeforeCapacity = block;
            }
            coordinator.StartSupervision(); Require(entered.Wait(1000), "Controlled observer did not enter.");
            try
            {
                Wait(() => coordinator.Stopped && Volatile.Read(ref stopped), 3000, "Monitoring outage did not deliver bounded controlled stop.");
                var close = Stopwatch.StartNew(); coordinator.CompleteCapture(true);
                Require(close.ElapsedMilliseconds < 1500 && coordinator.CapturePending, "Pending observer closure must return within its bounded drain and retain ownership.");
                string ledger = File.ReadAllText(Path.Combine(security, "replay-volume-reservations.json"));
                Require(ledger.Contains("capture-growth-", StringComparison.Ordinal), "Producer absence alone must not release an active observer's claim.");
                bool rejected = false;
                try { coordinator.BeginCapture(s_scope, directory, directory, () => { }, explicitResume: true); } catch (IOException) { rejected = true; }
                Require(rejected, "An unjoined observer cannot be replaced by a new capture.");
            }
            finally { latch.BeforeReadForChecks = null; files.BeforeCapacity = null; release.Set(); Require(exited.Wait(1000), "Controlled observer did not leave."); }
            // A task's actual return follows the final fixture signal; retry
            // closure, never observations or new capture, until that return.
            Wait(() => { coordinator.CompleteCapture(true); return !coordinator.CapturePending; }, 1000, "Released observer did not close.");
            Require(store.ObserveUnreserved(directory, files).Bytes == files.Free && latch.Read().Held,
                "Only joined observer plus producer absence releases growth; stop remains explicit-Resume held.");
        });
        }
        Check("low-space-before-and-after-acceptance", directory =>
        {
            var files = new Files { Free = 2_000_000_000 }; string security = Path.Combine(directory, "security");
            var latch = new ReplayStorageStopLatch(directory, security);
            using var coordinator = new ReplayStorageCoordinator(latch, new(security), files, Qualification, (_, _) => true);
            bool rejected = false;
            try { coordinator.RequireAdmission(directory, directory); } catch (IOException) { rejected = true; }
            Require(rejected, "Low space must reject before acquisition.");
            files.Free = 9_000_000_000; bool stopped = false;
            coordinator.BeginCapture(s_scope, directory, directory, () => stopped = true);
            files.Free = 2_000_000_000;
            Wait(coordinator.Poll, 1000, "Lost capacity observation did not complete.");
            Require(stopped && coordinator.Hold.Held, "Sudden loss after acceptance must request stop and retain its hold.");
            coordinator.CompleteCapture(true);
        });
        Check("blocked-capture-seal-does-not-own-stop-lock", directory =>
        {
            var files = new Files(); string security = Path.Combine(directory, "security");
            var store = new ReplayVolumeReservations(security); var latch = new ReplayStorageStopLatch(directory, security);
            using var coordinator = new ReplayStorageCoordinator(latch, store, files, Qualification, (_, _) => true);
            using var job = new Native.ProcessJob(recoverable: true); // Empty; no source or child process.
            var proof = ReplayProducerProof.Current(job.Name, false);
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            bool stopped = false;
            coordinator.BeginCapture(s_scope, directory, directory, () => stopped = true, producerProof: proof);
            store.BeforeSetProducerForChecks = () => { entered.Set(); Require(release.Wait(5000), "Controlled capture seal was not released."); };
            var seal = Task.Run(() => coordinator.SealProducer(proof with { Sealed = true }));
            try
            {
                Require(entered.Wait(1000), "Capture producer seal did not enter.");
                var timer = Stopwatch.StartNew(); coordinator.StopForStorageFailure("Controlled stop during producer sealing.");
                Require(timer.ElapsedMilliseconds < 500 && stopped, "Blocked seal must not delay the stop request.");
                coordinator.CompleteCapture(true);
                Require(coordinator.CapturePending, "Producer absence cannot release a pending sealing operation.");
            }
            finally
            {
                store.BeforeSetProducerForChecks = null; release.Set();
                try { Require(seal.Wait(1000), "Capture seal did not close."); }
                catch (AggregateException error) when (error.InnerException is IOException) { }
            }
            coordinator.CompleteCapture(true);
            Require(!coordinator.CapturePending && latch.Read().Held, "Joined seal/producer closes only growth and preserves explicit Resume hold.");
        });
        Check("one-closer-owns-the-capture-generation", directory =>
        {
            var files = new Files(); string security = Path.Combine(directory, "security");
            var latch = new ReplayStorageStopLatch(directory, security);
            using var coordinator = new ReplayStorageCoordinator(latch, new(security), files, Qualification, (_, _) => true);
            coordinator.BeginCapture(s_scope, directory, directory, () => { });
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); int closers = 0;
            coordinator.BeforeClosureForChecks = () =>
            {
                if (Interlocked.Increment(ref closers) == 1) { entered.Set(); Require(release.Wait(2000), "Generation closer was not released."); }
            };
            var first = Task.Run(() => coordinator.CompleteCapture(true));
            try
            {
                Require(entered.Wait(1000), "First closer did not reach its outside-lock boundary.");
                var second = Task.Run(() => coordinator.CompleteCapture(true));
                Require(second.Wait(500) && coordinator.CapturePending && closers == 1,
                    "A competing closer must not inherit the first owner's absence/release operation.");
                bool rejected = false;
                try { coordinator.BeginCapture(s_scope, directory, directory, () => { }); } catch (IOException) { rejected = true; }
                Require(rejected, "A pending closer must prevent a replacement generation.");
            }
            finally { release.Set(); Require(first.Wait(1000), "First generation closer did not finish."); coordinator.BeforeClosureForChecks = null; }
            coordinator.BeginCapture(s_scope, directory, directory, () => { });
            Require(coordinator.CapturePending && !coordinator.Hold.Held, "A new generation must retain its own guard after old closers finish.");
            coordinator.CompleteCapture(true);
        });
        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { failures, checks = rows }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Capacity monitoring: {rows.Count - failures}/{rows.Count} passed.");
        return failures == 0 ? 0 : 1;
    }
}
