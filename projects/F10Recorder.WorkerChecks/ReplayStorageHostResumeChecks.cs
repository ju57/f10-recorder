using System.Collections.Concurrent;
using System.Text.Json;

namespace F10Recorder;

// A paused profile never launches a producer. The second fixture can
// supply only a closed nonmedia session and a private in-memory model.
internal static class ReplayStorageHostResumeChecks
{
    internal static int Run(string root)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Fresh host Resume evidence root required.");
        }
        Directory.CreateDirectory(root);
        var checks = new List<string>(); Exception failure = null; int startupWrites = 0;
        string authority = ProfileOwnership.RootDirectory;
        string media = MediaDependency.RootDirectory;
        string log = Log.DirectoryPath;
        try
        {
            ProfileOwnership.RootDirectory = Path.Combine(root, "authority");
            MediaDependency.RootDirectory = Path.Combine(root, "empty-media");
            var settings = new Settings { OutputDirectory = Path.Combine(root, "output"), ScreenshotDirectory = Path.Combine(root, "pictures"),
                SaveKey = 118, OverlayKey = 119, ScreenshotKey = 120, SaveModifiers = 7, OverlayModifiers = 7, ScreenshotModifiers = 7 };
            settings.Save(Path.Combine(root, "settings.json"));
            using var host = new RecorderHost(root, action => action(), true, "F10Recorder.HostResume." + Guid.NewGuid().ToString("N"),
                syntheticSource: true, setStartup: _ => startupWrites++);
            var held = new RecorderMetrics { ReplayStorageSafetyHeld = true, ReplayStorageSafetyReason = "Previous producer's durable guard awaits replacement." };
            int problemDuration = -1;
            host.Notification += item =>
            {
                if (item.Title == "Replay recording paused for storage" && item.Kind == NotificationKind.Warning)
                {
                    problemDuration = item.DurationMilliseconds;
                }
            };
            host.PresentCaptureStatus(new(CapturePhase.Starting, false, "Explicit Resume pending"), held, true, false);
            Require(!host.Paused && !host.Ready, "A prior durable guard overwrote the explicitly resumed capture intent.");
            checks.Add("pending-explicit-resume-keeps-running-intent-without-readiness");
            CheckDelayedLoss(host);
            checks.Add("delayed-display-loss-keeps-current-status-and-reports-interruption");
            checks.Add("worker-recovery-before-delivery-suppresses-only-the-same-interruption");
            var warningId = Guid.NewGuid();
            host.PresentCaptureStatus(new(CapturePhase.Recovering, false, "Recovery") { RecoveryWarningId = warningId },
                new(), false, false);
            Require(host.RecoveryWarningId == warningId, "The owner lost the recovery warning identity.");
            host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Fresh supervisor evidence"), new(), false, false);
            Require(!host.Paused && host.Ready, "Safely resumed acquisition is still presented as paused.");
            Require(host.RecoveryWarningId == null, "A healthy producer inherited a recovery warning.");
            checks.Add("fresh-resumed-buffering-is-not-paused");
            int changes = 0; host.Changed += () => changes++;
            host.Pause(true);
            Require(host.Paused && changes > 0, "Pause after Resume was incorrectly treated as an already-satisfied command.");
            checks.Add("pause-after-resume-is-an-effective-owner-command");
            host.PresentCaptureStatus(new(CapturePhase.Paused, false, "New storage stop"), held, true, true);
            Require(host.Paused && !host.Ready && !host.CanSave, "A new real storage stop lost its paused state.");
            checks.Add("new-storage-stop-remains-paused-and-not-ready");
            Require(problemDuration == 0, "Recording-blocking storage problem must persist until individually dismissed.");
            checks.Add("storage-stop-problem-does-not-auto-expire");
            Require(host.CaptureProcessId == 0 && startupWrites == 0, "Nonmedia host checks started capture or wrote startup state.");
            CheckClosedHost(root, checks, ClosedCase.Paused);
            CheckClosedHost(root, checks, ClosedCase.Repair);
            CheckClosedHost(root, checks, ClosedCase.DelayedOutcome);
            CheckClosedHost(root, checks, ClosedCase.ExitBeforeCommands);
            CheckClosedHost(root, checks, ClosedCase.ExitDuringStartup);
            CheckClosedHost(root, checks, ClosedCase.ExitDuringRetry);
            CheckClosedHost(root, checks, ClosedCase.WindowRepair);
            CheckClosedHost(root, checks, ClosedCase.DisplayRepair);
            CheckClosedHost(root, checks, ClosedCase.InterruptionRepair);
            CheckInactiveSaves(root, checks, () => startupWrites++);
            CheckPrivateWindowResume(root, checks, () => startupWrites++);
            CheckScreenshotLoss(root, checks, () => startupWrites++);
            CheckMonitorScreenshot(root, checks, () => startupWrites++);
            if (MediaDependency.SupportsDelayedDesktop)
            {
                // Use a private copy of the bundled engine for verification only.
                MediaDependency.RootDirectory = Path.Combine(root, "verified-repair");
                CheckClosedHost(root, checks, ClosedCase.EngineRetry);
            }
            Require(startupWrites == 0, "A Save rejection changed startup settings.");
        }
        catch (Exception error) { failure = error; }
        finally
        {
            ProfileOwnership.RootDirectory = authority;
            MediaDependency.RootDirectory = media;
            Log.DirectoryPath = log;
        }
        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { result = failure == null ? "passed" : "failed",
            error = failure?.ToString(), checks, startupWrites,
            effects = "Private hosts, hidden shortcuts and a closed nonmedia source. No producer, media, audio, visible UI, account model or startup write." }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Host storage Resume checks: " + (failure == null ? "passed" : "failed")); return failure == null ? 0 : 1;
    }
    static void CheckPrivateWindowResume(string root, List<string> checks, Action startupWrite)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "window-profile")).FullName;
        string directory = Path.Combine(root, "private-window");
        TrustedStorage.CreatePrivateDirectory(directory);
        var settings = new Settings
        {
            CaptureMode = "window", WindowExecutable = Path.Combine(profile, "fixture.exe"), WindowClass = "fixture",
            ReplayMinutes = 1, SystemAudio = true, PlaybackEndpointId = "controlled",
            OutputDirectory = Directory.CreateDirectory(Path.Combine(profile, "output")).FullName,
            ScreenshotDirectory = Path.Combine(profile, "pictures"),
            SaveKey = 115, OverlayKey = 116, ScreenshotKey = 117, SaveModifiers = 7, OverlayModifiers = 7, ScreenshotModifiers = 7
        };
        RecordingProfile.Load(profile).Commit(settings, true, false, false);
        var pin = new WindowReceiptBinding(directory, settings.ReplayMinutes, new string('A', 64));
        using var host = new RecorderHost(profile, action => action(), true, "F10Recorder.PrivateWindow." + Guid.NewGuid().ToString("N"),
            setStartup: _ => startupWrite(), qualification: pin);
        foreach (string state in new[] { "absent", "invalid", "withdrawn" })
        {
            string file = Path.Combine(directory, "window-1m-v1.json");
            if (state == "invalid")
            {
                File.WriteAllText(file, "{");
            }
            if (state == "withdrawn")
            {
                File.Move(file, file + ".withdrawn");
            }
            string error = null;
            try
            {
                host.Pause(false);
            }
            catch (IOException refusal)
            {
                error = refusal.Message;
            }
            Require(error?.Contains("private window calibration") == true && host.Paused && !host.Ready && !host.CanSave
                && host.CaptureProcessId == 0 && RecordingProfile.Load(profile).State.Paused,
                $"Expected refusal from the private window calibration ({state}). Observed {error}");
            checks.Add("window-private-resume-" + state);
        }
    }

    static void CheckMonitorScreenshot(string root, List<string> checks, Action startupWrite)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "image-monitor")).FullName;
        var settings = new Settings
        {
            SystemAudio = false,
            OutputDirectory = Path.Combine(profile, "output"),
            ScreenshotDirectory = Path.Combine(profile, "pictures")
        };
        RecordingProfile.Load(profile).Commit(settings, true, false, false);
        using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(profile),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory));
        var original = new PrimaryMonitor(1, 23, "original");
        var primary = original;
        var closed = new ClosedReplayCheck(storage, () => null, (_, _, _) => { }) { ReadPrimary = () => primary };
        int reads = 0;
        int output = -1;
        using var host = new RecorderHost(profile, action => action(), true,
            "F10Recorder.ImageMonitor." + Guid.NewGuid().ToString("N"), setStartup: _ => startupWrite(), closed: closed,
            screenshotSource: (index, _) =>
            {
                reads++;
                output = index;
                throw new IOException("Controlled reader. No desktop access.");
            });
        using var finished = new ManualResetEventSlim();
        host.Changed += () =>
        {
            if (!host.ScreenshotInProgress)
            {
                finished.Set();
            }
        };
        void Request(PrimaryMonitor afterPreparation)
        {
            primary = original;
            finished.Reset();
            host.PrepareRemoteScreenshot = _ =>
            {
                primary = afterPreparation;
                return Task.CompletedTask;
            };
            host.TakeScreenshot();
            Require(finished.Wait(3000) && host.LastScreenshot == null && host.Paused && host.CaptureProcessId == 0,
                "A monitor screenshot changed the paused replay or failed to finish.");
        }

        Request(original with { Identity = "replacement" });
        Require(reads == 0, "A different primary reached the reader at the original output index.");
        Request(original with { Output = 0 });
        Require(reads == 0, "A moved primary left a stale output index in the reader.");
        checks.Add("paused-screenshot-preserves-display-across-preparation");
        Request(original);
        Require(reads == 1 && output == original.Output, "The original paused monitor was not passed to the reader.");
        checks.Add("paused-screenshot-passes-verified-primary-output");
    }

    static void CheckScreenshotLoss(string root, List<string> checks, Action startupWrite)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "image-loss")).FullName;
        var settings = new Settings
        {
            SystemAudio = false,
            OutputDirectory = Path.Combine(profile, "output"),
            ScreenshotDirectory = Path.Combine(profile, "pictures")
        };
        RecordingProfile.Load(profile).Commit(settings, true, false, false);
        using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(profile),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory));
        var closed = new ClosedReplayCheck(storage, () => null, (_, _, _) => { });
        using var reading = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        int reads = 0;
        bool delayReader = false;
        using var host = new RecorderHost(profile, action => action(), true, "F10Recorder.ImageLoss." +
            Guid.NewGuid().ToString("N"), setStartup: _ => startupWrite(), closed: closed, screenshotSource: (_, _) =>
            {
                Interlocked.Increment(ref reads);
                if (delayReader)
                {
                    reading.Set();
                    Require(finish.Wait(4000), "Controlled reader was never released.");
                }
                throw new IOException("Image sources are disabled.");
            });
        Require(!host.ProfileStatus.ActivationRequired && host.CaptureProcessId == 0,
            "The closed host must be able to prepare an image without starting a producer.");
        // This is the worker's existing acknowledgement boundary. Never open
        // an image source. A late reply cannot admit a cancelled screenshot.
        foreach (bool recovered in new[] { false, true })
        {
            host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Ready"), new(), false, false);
            var preparation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool cancelled = false;
            void Observe(RecorderNotice item)
            {
                if (item.Title == "Screenshot not saved")
                {
                    cancelled = item.Message.Contains("interrupted", StringComparison.OrdinalIgnoreCase);
                }
            }
            void Changed()
            {
                if (cancelled && !host.ScreenshotInProgress)
                {
                    completed.TrySetResult();
                }
            }

            host.Notification += Observe;
            host.Changed += Changed;
            host.PrepareRemoteScreenshot = _ => preparation.Task;
            try
            {
                host.TakeScreenshot();
                Require(host.ScreenshotInProgress, "Missing screenshot exclusion during preparation.");
                host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Updated"), new(), false, false);
                Require(host.ScreenshotInProgress, "An ordinary status update interrupted a healthy screenshot.");
                var reported = recovered
                    ? new CaptureStatus(CapturePhase.Starting, false, "Retry") { EarlierLoss = new SourceInterruption(Guid.NewGuid(), WindowLoss: false) }
                    : new CaptureStatus(CapturePhase.WaitingForTarget, false, "Video stopped.");
                host.PresentCaptureStatus(reported, new(), false, false);
                bool released = !host.ScreenshotInProgress;
                preparation.SetResult();
                Require(completed.Task.Wait(2000) && released && host.LastScreenshot == null &&
                    Volatile.Read(ref reads) == 0,
                    "An interrupted screenshot delayed the loss notice or admitted a late read.");
                checks.Add(recovered ? "earlier-loss-cancels-pending-screenshot" : "loss-cancels-pending-screenshot");
            }
            finally
            {
                preparation.TrySetResult();
                host.PrepareRemoteScreenshot = null;
                host.Notification -= Observe;
                host.Changed -= Changed;
            }
        }

        // Source loss can precede the first poll. No client will hide the
        // warning or acknowledge a preparation that is already cancelled.
        host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Ready"), new(), false, false);
        var acknowledgement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledBeforePoll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool interrupted = false;
        void ObserveCancellation(RecorderNotice item)
        {
            if (item.Title == "Screenshot not saved")
            {
                interrupted = item.Message.Contains("interrupted", StringComparison.OrdinalIgnoreCase);
            }
        }
        void Finished()
        {
            if (interrupted && !host.ScreenshotInProgress)
            {
                cancelledBeforePoll.TrySetResult();
            }
        }
        host.Notification += ObserveCancellation;
        host.Changed += Finished;
        host.PrepareRemoteScreenshot = token => RecorderWorker.WaitForScreenshotAsync(acknowledgement.Task, "current", token);
        try
        {
            host.TakeScreenshot();
            Require(host.ScreenshotInProgress, "Missing pending preparation.");
            host.PresentCaptureStatus(new(CapturePhase.WaitingForTarget, false, "Lost"), new(), false, false);
            Require(cancelledBeforePoll.Task.Wait(2000) && !acknowledgement.Task.IsCompleted &&
                Volatile.Read(ref reads) == 0 && host.LastScreenshot == null,
                "Pre-poll loss reported a host failure, waited for the UI or allowed a read.");
            checks.Add("pre-poll-loss-retires-tagged-screenshot-without-reading");
        }
        finally
        {
            acknowledgement.TrySetResult();
            host.PrepareRemoteScreenshot = null;
            host.Notification -= ObserveCancellation;
            host.Changed -= Finished;
        }

        // Cancellation cannot expose a notice to an outstanding image read.
        delayReader = true;
        host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Ready"), new(), false, false);
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Changed += () =>
        {
            if (finish.IsSet && !host.ScreenshotInProgress)
            {
                joined.TrySetResult();
            }
        };
        host.TakeScreenshot();
        try
        {
            Require(reading.Wait(2000), "The controlled reader did not begin.");
            host.PresentCaptureStatus(new(CapturePhase.Recovering, false, "Lost display"), new(), false, false);
            Require(host.ScreenshotInProgress, "Exclusion ended before the reader closed.");
        }
        finally
        {
            finish.Set();
        }
        Require(joined.Task.Wait(2000) && host.LastScreenshot == null && Volatile.Read(ref reads) == 1,
            "The controlled reader failed to release exclusion after closing.");
        checks.Add("source-loss-keeps-exclusion-through-reader-closure");
        CheckScreenshotAcrossRetry(host, checks);
        CheckScreenshotAfterWarning(host, checks);
        Require(Volatile.Read(ref reads) == 1 && host.CaptureProcessId == 0,
            "An additional screenshot reached the image reader or started a producer.");
    }

    static void CheckScreenshotAcrossRetry(RecorderHost host, List<string> checks)
    {
        int warnings = 0, rejected = 0, requests = 0;
        var preparation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(RecorderNotice item)
        {
            if (item.Kind == NotificationKind.TargetWarning)
            {
                warnings++;
            }
            if (item.Title == "Screenshot not saved")
            {
                rejected++;
            }
        }
        void Changed()
        {
            if (rejected > 0 && !host.ScreenshotInProgress)
            {
                finished.TrySetResult();
            }
        }

        // The image fixture starts paused. Model explicit Resume pending guard
        // replacement, then healthy capture, without starting a producer.
        var held = new RecorderMetrics { ReplayStorageSafetyHeld = true, ReplayStorageSafetyReason = "Test guard" };
        host.PresentCaptureStatus(new(CapturePhase.Starting, false, "Explicit Resume pending"), held, true, false);
        host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Ready"), new(), false, false);
        var first = new CaptureStatus(CapturePhase.Recovering, false, "Lost") { RecoveryWarningId = Guid.NewGuid() };
        var second = first with { RecoveryWarningId = Guid.NewGuid() };
        host.Notification += Observe;
        host.Changed += Changed;
        host.PrepareRemoteScreenshot = _ => ++requests == 1
            ? preparation.Task : Task.FromException(new IOException("No image reader in this check."));
        try
        {
            host.PresentCaptureStatus(first, new(), false, false);
            Require(!host.Paused && warnings == 1, "Missing first warning on the running host.");
            Thread.Sleep(2050);
            // Advance only the reminder clock. The screenshot guard uses QPC.
            const System.Reflection.BindingFlags Fields = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic;
            var notices = typeof(RecorderHost).GetField("_notices", Fields).GetValue(host);
            var reminder = typeof(RecorderNotifications).GetField("_lastRecovery", Fields);
            reminder.SetValue(notices, DateTime.UtcNow.AddMinutes(-3));
            host.PresentCaptureStatus(first, new(), false, false);
            Require(warnings == 2, "The periodic reminder was not delivered.");
            host.TakeScreenshot();
            Require(requests == 1 && host.ScreenshotInProgress, "The reminder renewed screenshot exclusion.");
            host.PresentCaptureStatus(first, new(), false, false);
            Require(requests == 1 && host.ScreenshotInProgress, "The same warning blocked a later preparation.");
            host.PresentCaptureStatus(second, new(), false, false);
            bool released = !host.ScreenshotInProgress;
            preparation.SetResult();
            Require(finished.Task.Wait(2000), "Pending screenshot never finished.");
            host.TakeScreenshot();
            Require(released && requests == 1 && warnings == 3 && rejected == 2 && !host.ScreenshotInProgress,
                $"Repeated recovery. Released={released}, warnings={warnings}, preparations={requests}, rejected={rejected}.");
            checks.Add("new-recovery-cancels-preparation-and-protects-the-next-warning");
        }
        finally
        {
            preparation.TrySetResult();
            host.Notification -= Observe;
            host.Changed -= Changed;
            host.PrepareRemoteScreenshot = null;
        }
    }

    static void CheckScreenshotAfterWarning(RecorderHost host, List<string> checks)
    {
        int warnings = 0, rejected = 0, preparations = 0, remote = 0;
        host.Notification += item =>
        {
            if (item.Kind == NotificationKind.TargetWarning)
            {
                warnings++;
            }
            if (item.Title == "Screenshot not saved" && item.Message.Contains("interrupted", StringComparison.OrdinalIgnoreCase))
            {
                rejected++;
            }
        };
        host.PreparingScreenshot += () => preparations++;
        host.PrepareRemoteScreenshot = _ =>
        {
            remote++;
            return Task.FromException(new IOException("No image reader in this check."));
        };
        var held = new RecorderMetrics { ReplayStorageSafetyHeld = true, ReplayStorageSafetyReason = "Test guard" };
        host.PresentCaptureStatus(new(CapturePhase.Starting, false, "Explicit Resume pending"), held, true, false);
        host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Ready"), new(), false, false);
        var stopped = new CaptureStatus(CapturePhase.WaitingForTarget, false, "Video stopped.");
        host.PresentCaptureStatus(stopped, new(), false, false);
        host.TakeScreenshot();
        Require(warnings == 1 && rejected == 1 && preparations == 0 && remote == 0 && !host.ScreenshotInProgress,
            "A screenshot requested after loss hid the pending source warning.");
        checks.Add("loss-before-screenshot-keeps-warning-visible");

        Thread.Sleep(2050);
        host.PresentCaptureStatus(stopped, new(), false, false);
        host.TakeScreenshot();
        Require(warnings == 1 && preparations == 1 && remote == 1 && !host.ScreenshotInProgress,
            "A repeated status extended the warning guard or prevented a later screenshot.");
        checks.Add("unchanged-status-allows-later-screenshot");

        host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Ready") { EarlierLoss = new SourceInterruption(Guid.NewGuid(), WindowLoss: false) },
            new(), false, false);
        host.TakeScreenshot();
        Require(warnings == 2 && rejected == 2 && preparations == 1 && remote == 1 && !host.ScreenshotInProgress,
            "A screenshot hid an interruption coalesced with recovery.");
        checks.Add("coalesced-loss-before-screenshot-keeps-warning-visible");

        host.Pause(true);
        host.TakeScreenshot();
        Require(host.Paused && preparations == 2 && remote == 2 && !host.ScreenshotInProgress,
            "A voluntary pause unnecessarily blocked independent screenshot preparation.");
        checks.Add("paused-screenshot-remains-independent");

        // Model the resumed supervisor without starting a producer.
        host.PresentCaptureStatus(new(CapturePhase.Starting, false, "Explicit Resume pending"), held, true, false);
        host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Ready"), new(), false, false);
        int guidance = 0;
        host.Notification += item =>
        {
            if (item.Title == "Screenshot not saved" && item.Message.Contains("Reopen F10", StringComparison.Ordinal))
            {
                guidance++;
            }
        };
        host.PrepareRemoteScreenshot = _ => RecorderWorker.WaitForScreenshotAsync(Task.FromException(new TimeoutException()));
        host.TakeScreenshot();
        host.TakeScreenshot();
        Require(!host.Paused && !host.ScreenshotInProgress && preparations == 4 && guidance == 2,
            "A retired warning blocked preparation or the failure gave no action.");
        checks.Add("resumed-screenshots-require-confirmed-exit-and-explain-recovery");

        // A storage pause can happen without the explicit Pause command.
        // Leave the warning queued until the owner has already resumed.
        host.PresentCaptureStatus(stopped, new(), false, false);
        var pending = new WorkerEvent { Kind = "notification", Sequence = 1, WarningScope = host.WarningScope };
        Require(warnings == 3 && RecorderWorker.ReadEvents([pending], 0, host.WarningScope).Length == 1,
            "Missing warning before the automatic storage pause.");
        var paused = new CaptureStatus(CapturePhase.Paused, false, "Storage stopped");
        host.PresentCaptureStatus(paused, held, true, true);
        var scope = host.WarningScope;
        host.PresentCaptureStatus(paused, held, true, true);
        host.PresentCaptureStatus(new(CapturePhase.Starting, false, "Explicit Resume pending"), held, true, false);
        host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Ready"), new(), false, false);
        host.TakeScreenshot();
        int remaining = RecorderWorker.ReadEvents([pending], 0, host.WarningScope).Length;
        Require(!host.Paused && scope == host.WarningScope && remaining == 0 &&
            preparations == 5 && guidance == 3 && !host.ScreenshotInProgress,
            $"Storage pause retained old advice. Pending={remaining}, preparations={preparations}, guidance={guidance}.");
        checks.Add("storage-pause-retires-queued-warning-and-screenshot-guard");
    }

    static void CheckDelayedLoss(RecorderHost host)
    {
        var queue = new Queue<Action>();
        var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
        var capture = new CaptureLifecycle(false, _ => { });
        int interruptions = 0;
        host.Notification += item =>
        {
            if (item.Kind == NotificationKind.TargetWarning)
            {
                interruptions++;
            }
        };
        capture.CaptureStatusChanged += () => dispatch(() =>
            host.PresentCaptureStatus(capture.ReadCaptureStatus(presenting: true), new(), false, false));
        capture.TryBeginAttempt("Starting", out _);
        capture.SourceUnavailable(CapturePhase.Recovering, "Display unavailable.");
        capture.TryBeginAttempt("Retry", out _);
        Require(capture.ReadCaptureStatus().Phase == CapturePhase.Starting, "Retry was not current.");
        while (queue.TryDequeue(out var callback))
        {
            callback();
        }
        Require(host.Phase == CapturePhase.Starting && !host.Ready && interruptions == 1,
            "A delayed host dropped the interruption or revived obsolete capture status.");

        // A worker status read can present a failed probe before the
        // corresponding owner callback runs. Only the next ID is new.
        var observed = Guid.NewGuid();
        capture.SourceUnavailable(CapturePhase.Recovering, "Probe failed.", recoveryWarningId: observed);
        host.PresentCaptureStatus(capture.ReadCaptureStatus(), new(), false, false);
        Require(interruptions == 2 && host.RecoveryWarningId == observed, "Worker missed the probe failure.");
        capture.TryBeginAttempt("Retry", out _);
        while (queue.TryDequeue(out var delayed))
        {
            delayed();
        }
        Require(interruptions == 2 && host.Phase == CapturePhase.Starting,
            "The delayed callback repeated the worker warning.");
        capture.SourceUnavailable(CapturePhase.Recovering, "Probe failed.", recoveryWarningId: Guid.NewGuid());
        capture.TryBeginAttempt("Another retry", out _);
        while (queue.TryDequeue(out var next))
        {
            next();
        }
        Require(interruptions == 3 && host.Phase == CapturePhase.Starting, "The new probe failure disappeared.");
    }

    static void CheckWorkerExit(RecorderHost host, ConcurrentQueue<Action> callbacks, ClosedCase scenario)
    {
        const System.Reflection.BindingFlags Fields = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        var engine = (ReplayEngine)typeof(RecorderHost).GetField("_engine", Fields).GetValue(host);
        host.ReadReplayStatus();
        Require(engine.ReadCaptureStatus().Phase == CapturePhase.Starting, "Missing PID alone triggered recovery.");
        bool publishReady = scenario != ClosedCase.ExitDuringStartup;
        var exit = ReplayRetirementChecks.AttachTestProcess(engine, publishReady);
        Guid? previous = null;
        if (scenario == ClosedCase.ExitDuringRetry)
        {
            // The new attempt has started, but its presentation is still queued.
            previous = Guid.NewGuid();
            host.PresentCaptureStatus(new(CapturePhase.Recovering, false, "Earlier interruption")
                { RecoveryWarningId = previous }, new RecorderMetrics(), false, false);
            Require(!host.Ready && host.CanSave && callbacks.Count > 0 && host.RecoveryWarningId == previous,
                "The old presentation did not overlap an eligible new attempt.");
        }
        else
        {
            while (callbacks.TryDequeue(out var callback))
            {
                callback();
            }
            var attached = host.ReadReplayStatus();
            Require(host.Ready == publishReady && attached.CanSave && host.CanSave &&
                host.Phase == (publishReady ? CapturePhase.Buffering : CapturePhase.Starting),
                "An attached live producer lost its state or its completed history.");
        }
        exit();
        var sample = host.ReadReplayStatus();
        Require(sample.Metrics.CaptureProcessId == 0 && !host.Ready && !sample.CanSave && !host.CanSave &&
            host.Phase == CapturePhase.Recovering && host.RecoveryWarningId.HasValue && host.RecoveryWarningId != previous,
            $"Exit on {scenario}. Reply Save={sample.CanSave}, host Save={host.CanSave}, old warning={host.RecoveryWarningId == previous}.");
        var warning = host.RecoveryWarningId;
        Require(callbacks.TryDequeue(out var delivery), "The poll consumed the queued warning.");
        delivery();
        Require(host.RecoveryWarningId == warning, "Delayed delivery repeated the same interruption.");
        bool blocked = false;
        try
        {
            host.RepairMediaAsync().GetAwaiter().GetResult();
        }
        catch (InvalidOperationException)
        {
            blocked = true;
        }
        Require(blocked, "Repair was allowed to retire history before the stop was confirmed.");
        host.Pause(true);
        Require(SpinWait.SpinUntil(() => host.CanSave, 4000) && host.Paused, "Paused history was discarded.");
        var save = host.SubmitReplay(System.Diagnostics.Stopwatch.GetTimestamp());
        Require(save.Accepted && save.Request.AfterSourceLoss == ReplaySourceLoss.Interruption,
            "Pause omitted the observed interruption.");
        var outcome = save.Completion.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
        Require(outcome.Succeeded && outcome.Interval is { Start: 0, End: 2 } && File.Exists(outcome.File),
            "The first paused Save lost its completed interval.");
    }

    enum ClosedCase
    {
        Paused,
        Repair,
        DelayedOutcome,
        ExitBeforeCommands,
        ExitDuringStartup,
        ExitDuringRetry,
        WindowRepair,
        DisplayRepair,
        InterruptionRepair,
        EngineRetry
    }

    static void CheckClosedHost(string root, List<string> checks, ClosedCase scenario)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, scenario.ToString())).FullName;
        var callbacks = new ConcurrentQueue<Action>();
        bool delayed = scenario == ClosedCase.DelayedOutcome;
        ReplaySourceLoss? loss = scenario switch
        {
            ClosedCase.WindowRepair or ClosedCase.EngineRetry => ReplaySourceLoss.Window,
            ClosedCase.InterruptionRepair => ReplaySourceLoss.Interruption,
            ClosedCase.DisplayRepair or ClosedCase.DelayedOutcome => ReplaySourceLoss.Display,
            _ => null
        };
        Guid original = default;
        using var prepared = new ManualResetEventSlim();
        var settings = new Settings
        {
            ReplayMinutes = 1, SystemAudio = false,
            OutputDirectory = Directory.CreateDirectory(Path.Combine(profile, "output")).FullName,
            ScreenshotDirectory = Path.Combine(profile, "pictures"),
            SaveKey = 115, OverlayKey = 116, ScreenshotKey = 117,
            SaveModifiers = 7, OverlayModifiers = 7, ScreenshotModifiers = 7
        };
        RecordingProfile.Load(profile).Commit(settings, false, false, false);
        var source = ReplayRetirementChecks.ClosedHistory(profile);
        var volume = ReplayStorage.ObserveCapacity(root);
        string scope = ReplayReferenceModel.Hash(new { volume.Volume, Closed = true });
        var headroom = new ReplayCaptureHeadroom(scope, volume.Volume, volume.AllocationUnit, 65536, 32768,
            ReplayCapacityPolicy.CoverageMilliseconds);
        var model = new ReplayReferenceModel("closed-only", scope, volume.Volume, volume.AllocationUnit,
            0, 0, [], headroom, 1)
        {
            Training = new(root, ReplayPlaybackKey.From(settings), scope)
        };
        var latch = new ReplayStorageStopLatch(profile);
        int allowedReads = int.MaxValue;
        using var storage = new ReplayStorageCoordinator(latch,
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes),
            catalog: () => Interlocked.Decrement(ref allowedReads) >= 0
                ? new(model, null)
                : new(null, "Measurement withdrawn at repair."),
            applicable: (_, path) => ReplayStorage.ObserveCapacity(path).Volume == volume.Volume);
        int starts = 0, repairs = 0, attemptedCommits = 0;
        var closed = new ClosedReplayCheck(storage, () => Interlocked.Increment(ref starts) switch
        {
            1 => source,
            2 when scenario != ClosedCase.Paused => ReplayRetirementChecks.ClosedHistory(profile),
            _ => null
        },
            (cache, id, stopping) =>
        {
            if (loss.HasValue && starts == 1)
            {
                original = id.Value;
                long cutoffQpc = System.Diagnostics.Stopwatch.GetTimestamp();
                cache.StopSourceAcquisitionAsync(id, cutoffQpc, loss.Value).GetAwaiter().GetResult();
                Require(cache.ConfirmStoppedHistory(id) == ReplayHistoryConfirmation.Available,
                    "The first interrupted session did not confirm stopped history.");
            }
            prepared.Set();
            SpinWait.SpinUntil(stopping, 15000);
        });
        bool observedExit = scenario is ClosedCase.ExitBeforeCommands or ClosedCase.ExitDuringStartup or ClosedCase.ExitDuringRetry;
        bool deferEvents = delayed || observedExit;
        using var host = new RecorderHost(profile, deferEvents ? callbacks.Enqueue : action => action(), false,
            "F10Recorder.Closed." + Guid.NewGuid(),
            syntheticSource: true, setStartup: _ =>
            {
                if (++attemptedCommits == 1)
                {
                    throw new IOException("Controlled commit failure.");
                }
            },
            repairEngine: () =>
            {
                if (scenario == ClosedCase.Repair)
                {
                    Interlocked.Exchange(ref allowedReads, 0);
                }
                repairs++;
                if (scenario == ClosedCase.EngineRetry && repairs == 2)
                {
                    string bin = Path.GetDirectoryName(MediaDependency.ExecutablePath);
                    TrustedStorage.CreatePrivateDirectory(MediaDependency.RootDirectory);
                    TrustedStorage.CreatePrivateDirectory(Path.GetDirectoryName(bin));
                    TrustedStorage.CreatePrivateDirectory(bin);
                    File.Copy(Path.Combine(AppContext.BaseDirectory, "engine", "ffmpeg-queue.exe"),
                        MediaDependency.ExecutablePath);
                    return 0;
                }
                return repairs;
            }, closed: closed);
        Require(prepared.Wait(4000) && SpinWait.SpinUntil(() => host.CanSave, 4000),
            "The host did not expose closed history.");
        if (observedExit)
        {
            CheckWorkerExit(host, callbacks, scenario);
            Require(starts == 1 && repairs == 0, "A repair ran or replaced the interrupted producer.");
            checks.Add(scenario switch
            {
                ClosedCase.ExitDuringStartup => "worker-poll-before-first-ready-protects-history-and-gap",
                ClosedCase.ExitDuringRetry => "worker-exit-replaces-old-warning-before-pending-ready",
                _ => "worker-poll-before-supervision-protects-history-and-gap"
            });
            return;
        }
        if (delayed)
        {
            CheckDeferredOutcome(host, checks, callbacks, prepared);
            return;
        }
        if (loss.HasValue)
        {
            FailRepair(host);
            Require(repairs == 1 && starts == 1 && !host.Paused && !host.Applying && host.CanSave &&
                host.Metrics.BufferedSeconds == 2 && host.CaptureProcessId == 0,
                $"Repair after {loss} lost the original replay. Sources={starts}, seconds={host.Metrics.BufferedSeconds}.");
            if (scenario == ClosedCase.EngineRetry)
            {
                string beforeRepair = host.EngineCapabilityContext;
                host.RepairMediaAsync().GetAwaiter().GetResult();
                Require(repairs == 2 && starts == 1 && host.CanSave && !host.Ready && !host.Paused &&
                    !host.Applying && host.EngineCapabilityContext != beforeRepair && host.CaptureProcessId == 0,
                    "A verified engine retry replaced the source or announced a healthy producer.");
            }
            var save = host.SubmitReplay(System.Diagnostics.Stopwatch.GetTimestamp());
            Require(save.Accepted && save.Request.SessionId == original && save.Request.AfterSourceLoss == loss,
                "The first Save after repair did not use the interrupted session and cutoff.");
            var result = save.Completion.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
            Require(result.Succeeded && result.Interval is { Start: 0, End: 2 } && File.Exists(result.File),
                "The retained replay could not be saved after the simulated repair failure. " + result.Error);
            checks.Add(scenario == ClosedCase.EngineRetry
                ? "verified-repair-retry-keeps-original-window-replay"
                : $"repair-before-first-save-keeps-{loss}-history");
            return;
        }
        if (scenario == ClosedCase.Repair)
        {
            CheckRepairAdmission(host, checks, count => Interlocked.Exchange(ref allowedReads, count),
                () => Volatile.Read(ref starts));
            return;
        }
        host.Pause(true);
        Require(SpinWait.SpinUntil(() => host.CanSave, 4000) && host.Paused, "Paused history was unavailable.");
        void MustKeepHistory(Func<Task> action)
        {
            try
            {
                action().GetAwaiter().GetResult();
            }
            catch (InvalidOperationException error) when (error.Message.Contains("paused replay", StringComparison.Ordinal))
            {
                Require(host.CanSave && host.Metrics.BufferedSeconds == 2 && repairs == 0,
                    "A refused operation lost paused history or started repair.");
                return;
            }
            throw new IOException("A destructive action was accepted during pause.");
        }
        MustKeepHistory(host.RepairMediaAsync);
        checks.Add("pause-protects-history-before-repair");
        var draft = RecordingProfile.Load(profile).Settings;
        draft.ReplayMinutes = 5;
        MustKeepHistory(() => host.ApplyAsync(draft, WindowsStartup.Enabled));
        checks.Add("pause-protects-history-before-replacement");
        draft = RecordingProfile.Load(profile).Settings;
        draft.SaveKey = 121;
        try
        {
            host.ApplyAsync(draft, WindowsStartup.Enabled).GetAwaiter().GetResult();
            throw new IOException("The controlled startup failure was hidden.");
        }
        catch (IOException error) when (error.Message == "Controlled commit failure.")
        {
            Require(host.Config.SaveKey == 115 && RecordingProfile.Load(profile).Settings.SaveKey == 115 &&
                host.CanSave && host.Metrics.BufferedSeconds == 2, "Failed Apply lost paused history or settings.");
        }
        checks.Add("pause-preserves-history-through-apply-rollback");
        host.ApplyAsync(draft, WindowsStartup.Enabled).GetAwaiter().GetResult();
        Require(attemptedCommits == 2 && host.Config.SaveKey == 121 && host.CanSave && host.Paused && !host.Ready &&
            host.CaptureProcessId == 0 && starts == 1, "Shortcut Apply reset the paused source.");
        checks.Add("pause-preserves-history-through-shortcut-change");
        Require(latch.Stop("Controlled hold after Pause.", producerNeverLaunched: true).Durable && !host.CanSave,
            "The controlled hold did not block a new save.");
        string detail = null;
        host.Notification += item =>
        {
            if (item.Title == "Replay not saved")
            {
                detail = item.Message;
            }
        };
        // Same host action as the shortcut. No physical input is generated.
        host.SaveReplay();
        Require(detail == ReplayRejections.StorageHold && host.Metrics.BufferedSeconds == 2 &&
            host.Paused && host.CaptureProcessId == 0 && starts == 1, "Incorrect shortcut rejection. " + detail);
        checks.Add("pause-shortcut-reports-hold-with-history");
    }

    static void CheckDeferredOutcome(RecorderHost host, List<string> checks, ConcurrentQueue<Action> callbacks,
        ManualResetEventSlim prepared)
    {
        var events = new List<WorkerEvent>();
        host.ReplayOutcome += (message, success, request, state) =>
            events.Add(WorkerEvent.Saved(message, success, request, state));
        host.Notification += item => events.Add(WorkerEvent.Notice(item));
        string initialEngine = host.EngineCapabilityContext;
        var submission = host.SubmitReplay(System.Diagnostics.Stopwatch.GetTimestamp());
        Require(submission.Accepted, submission.Rejection ?? "Save was not accepted.");
        var result = submission.Completion.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
        Require(result.Succeeded && result.Request.AfterSourceLoss == ReplaySourceLoss.Display &&
            result.Interval is { Start: 0, End: 2 } && File.Exists(result.File) && !host.Saving,
            "The controlled display-loss Save did not finish. " + result.Error);

        // A stopped source now survives repair. Explicitly restart into a
        // fresh source first, so this still exercises a complete replacement
        // while the first Save's callbacks are queued.
        prepared.Reset();
        host.Restart();
        Require(prepared.Wait(4000) && SpinWait.SpinUntil(() => host.CanSave, 4000),
            "No new source was attached before the deferred outcome test.");
        FailRepair(host);
        Require(host.EngineCapabilityContext != initialEngine && events.Count == 0,
            "The host did not change generation before observer dispatch.");
        Require(SpinWait.SpinUntil(() =>
        {
            while (callbacks.TryDequeue(out var callback))
            {
                callback();
            }
            return events.Any(item => item.Kind == "saved");
        }, 4000), "Accepted outcome lost during replacement.");
        for (int i = 0; i < events.Count; i++)
        {
            events[i].Sequence = i + 1;
        }
        var status = new WorkerStatus { Instance = "test", Sequence = events.Count, Events = events.ToArray() };
        using var wire = new MemoryStream();
        WorkerProtocol.WriteAsync(wire, WorkerReply.FromAdmission(submission, status), CancellationToken.None)
            .GetAwaiter().GetResult();
        wire.Position = 0;
        var read = WorkerProtocol.ReadAsync<WorkerReply>(wire, CancellationToken.None).GetAwaiter().GetResult();
        using var client = new WorkerRecorder(new WorkerStatus { Instance = status.Instance },
            _ => throw new IOException("Unexpected action."), host.DataDirectory);
        var notices = new List<string>();
        var paths = new List<string>();
        SavedReplay publication = null;
        client.Notification += item =>
        {
            if (item.Kind is NotificationKind.ReplaySaved or NotificationKind.ReplaySaving)
            {
                notices.Add(item.Message);
                publication = item.Saved;
            }
        };
        client.Saved += (path, success) => paths.Add(success ? path : null);
        client.Update(read.Status);
        client.Update(read.Status);
        var saved = read.Status.Events.Single(item => item.Kind == "saved");
        Require(saved.ReplayRequestId == submission.Request.RequestId &&
            publication == new SavedReplay(result.File, submission.Request.RequestId) &&
            paths.SequenceEqual([result.File]) && notices.Count == 1 &&
            notices[0].StartsWith("No footage after display loss. Saved 2 s", StringComparison.Ordinal),
            $"Wrong outcome after replacement. Paths={paths.Count}, notices={string.Join(" | ", notices)}.");
        checks.Add("delayed-save-retains-gap-duration-and-identity-once");
    }

    static void FailRepair(RecorderHost host)
    {
        try
        {
            host.RepairMediaAsync().GetAwaiter().GetResult();
            throw new IOException("Controlled repair unexpectedly succeeded.");
        }
        catch (IOException error) when (
            error.Message.StartsWith("Recording engine repair failed", StringComparison.Ordinal))
        {
            // Exercise the real restart after an unsuccessful repair without loading installed media.
        }
    }

    static void CheckRepairAdmission(RecorderHost host, List<string> checks, Action<int> allowReads,
        Func<int> sourceCount)
    {
        const string Missing = "Measurement withdrawn at repair.";
        string shortcut = null;
        int resumes = 0;
        host.Notification += item =>
        {
            if (item.Title == "Replay not saved")
            {
                shortcut = item.Message;
            }
            if (item.Kind == NotificationKind.ReplayResuming)
            {
                resumes++;
            }
        };
        FailRepair(host);
        Require(host.State.Contains(Missing, StringComparison.Ordinal) && host.Paused &&
            host.Metrics.ReplayStorageSafetyHeld && !host.CanSave && sourceCount() == 1,
            "Failed replacement lost the admission refusal.");
        string heldContext = host.EngineCapabilityContext;
        var reply = WorkerReply.FromAdmission(host.SubmitReplay(System.Diagnostics.Stopwatch.GetTimestamp()),
            new WorkerStatus());
        host.SaveReplay();
        Require(reply.ReplayAccepted == false && reply.ReplayRejection == ReplayRejections.StorageHold &&
            shortcut == reply.ReplayRejection && !host.Saving,
            $"Replacement hold reported shortcut={shortcut}, reply={reply.ReplayRejection}.");
        checks.Add("replacement-refusal-keeps-hold-visible-to-both-save-paths");

        // Permit the preflight and Resume checks but withdraw the model again before engine creation.
        allowReads(2);
        try
        {
            host.Pause(false);
            throw new IOException("An unsuccessful recheck acknowledged Resume.");
        }
        catch (IOException error) when (error.Message.Contains(Missing, StringComparison.Ordinal))
        {
            Require(host.Paused && host.Metrics.ReplayStorageSafetyHeld && resumes == 0 && sourceCount() == 1,
                "An unsuccessful recheck announced Resume or opened another source.");
        }
        checks.Add("resume-readmission-failure-keeps-pause");
        allowReads(int.MaxValue);
        Require(!host.CanSave && host.Paused && sourceCount() == 1, "Model restoration implicitly resumed.");
        host.Pause(false);
        Require(SpinWait.SpinUntil(() => sourceCount() == 2, 4000) && resumes == 1 &&
            host.EngineCapabilityContext != heldContext && host.CaptureProcessId == 0 && !host.Paused &&
            !host.CanSave && host.Metrics.ReplayStorageSafetyHeld,
            "Resume reused a closed engine or cleared the hold before a replacement could arm.");
        checks.Add("explicit-resume-creates-new-owner-and-preserves-guard");
    }

    static void CheckInactiveSaves(string root, List<string> checks, Action startupWrite)
    {
        var failures = new List<string>();
        foreach (string scenario in new[] { "existing-hold", "missing-measurement", "paused-empty", "activation" })
        {
            string profile = Directory.CreateDirectory(Path.Combine(root, scenario)).FullName;
            bool paused = scenario == "paused-empty";
            bool activation = scenario == "activation";
            bool held = !paused && !activation;
            var settings = new Settings
            {
                ReplayMinutes = 1, SystemAudio = false,
                OutputDirectory = Directory.CreateDirectory(Path.Combine(profile, "output")).FullName,
                ScreenshotDirectory = Path.Combine(profile, "pictures")
            };
            RecordingProfile.Load(profile).Commit(settings, paused, false, activation);
            var latch = new ReplayStorageStopLatch(profile);
            if (scenario == "existing-hold")
            {
                Require(latch.Stop("Controlled previous stop.", producerNeverLaunched: true).Durable,
                    "The initial storage stop was not durable.");
            }
            int lookups = 0, starts = 0;
            using var storage = new ReplayStorageCoordinator(latch,
                new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes),
                catalog: () =>
                {
                    lookups++;
                    return new(null, "No test measurement.");
                });
            var closed = new ClosedReplayCheck(storage, () =>
            {
                starts++;
                throw new IOException("Unexpected source.");
            }, (_, _, _) => throw new IOException("Unexpected export."));
            using var host = new RecorderHost(profile, action => action(), false,
                "F10Recorder.NoEngine." + Guid.NewGuid(),
                syntheticSource: true, setStartup: _ => startupWrite(), closed: closed);
            Require(host.ProfileStatus.ActivationRequired == activation && host.Paused && !host.Ready &&
                !host.CanSave && host.Metrics.ReplayStorageSafetyHeld == held && host.Metrics.BufferedSeconds == 0 &&
                lookups == (scenario == "missing-measurement" ? 1 : 0), "Invalid inactive host. " + scenario);
            string expected = activation ? host.ProfileStatus.Message
                : paused ? "Replay paused. No confirmed footage is available to save."
                : ReplayRejections.StorageHold;
            var reply = WorkerReply.FromAdmission(host.SubmitReplay(System.Diagnostics.Stopwatch.GetTimestamp()),
                new WorkerStatus());
            string shortcut = null;
            host.Notification += item =>
            {
                if (item.Title == "Replay not saved" && item.Kind == NotificationKind.Warning)
                {
                    shortcut = item.Message;
                }
            };
            try
            {
                host.SaveReplay();
            }
            catch (InvalidOperationException error) when (activation)
            {
                shortcut = error.Message;
            }
            catch (InvalidOperationException error)
            {
                failures.Add(scenario + " shortcut threw " + error.Message);
            }
            Require(reply.ReplayAccepted == false && reply.ReplayRequestId == null && !host.Saving &&
                host.CaptureProcessId == 0 && starts == 0 && host.ReplayRequests.Length == 0 &&
                storage.Hold.Held == held, "An inactive Save changed ownership or the hold.");
            if (shortcut != expected || reply.ReplayRejection != expected)
            {
                failures.Add($"{scenario} shortcut={shortcut}, reply={reply.ReplayRejection}");
            }
            else
            {
                checks.Add("save-rejection-without-engine-" + scenario);
            }
        }
        Require(failures.Count == 0, string.Join(" / ", failures));
    }

    static void Require(bool condition, string reason) { if (!condition)
    {
        throw new IOException(reason);
    }
    }
}
