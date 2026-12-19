using System.Text.Json;

namespace F10Recorder;

// A paused profile never launches a producer. The second fixture can
// supply only a closed nonmedia session and a private in-memory model.
internal static class ReplayStorageHostResumeChecks
{
    internal static int Run(string root)
    {
        if (Directory.Exists(root)) throw new IOException("Fresh host Resume evidence root required.");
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
            host.Notification += (title, _, kind, duration) => { if (title == "Replay recording paused for storage" && kind == NotificationKind.Warning) problemDuration = duration; };
            host.PresentCaptureStatus(new(CapturePhase.Starting, false, "Explicit Resume pending"), held, true, false);
            Require(!host.Paused && !host.Ready, "A prior durable guard overwrote the explicitly resumed capture intent.");
            checks.Add("pending-explicit-resume-keeps-running-intent-without-readiness");
            CheckDelayedLoss(host);
            checks.Add("delayed-display-loss-keeps-current-status-and-reports-interruption");
            host.PresentCaptureStatus(new(CapturePhase.Buffering, true, "Fresh supervisor evidence"), new(), false, false);
            Require(!host.Paused && host.Ready, "Safely resumed acquisition is still presented as paused.");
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
            CheckPausedActions(root, checks);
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
    static void CheckDelayedLoss(RecorderHost host)
    {
        var queue = new Queue<Action>();
        var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
        var capture = new CaptureLifecycle(false, _ => { });
        int interruptions = 0;
        host.Notification += (_, _, kind, _) =>
        {
            if (kind == NotificationKind.TargetWarning)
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
    }

    static void CheckPausedActions(string root, List<string> checks)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "closed")).FullName;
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
        using var storage = new ReplayStorageCoordinator(latch,
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes),
            catalog: () => new(model, null),
            applicable: (_, path) => ReplayStorage.ObserveCapacity(path).Volume == volume.Volume);
        int starts = 0, repairs = 0, attemptedCommits = 0;
        var closed = new ClosedReplayCheck(storage, () => Interlocked.Increment(ref starts) == 1 ? source : null,
            (_, _, stopping) => SpinWait.SpinUntil(stopping, 10000));
        using var host = new RecorderHost(profile, action => action(), false, "F10Recorder.Closed." + Guid.NewGuid(),
            syntheticSource: true, setStartup: _ =>
            {
                if (++attemptedCommits == 1)
                {
                    throw new IOException("Controlled commit failure.");
                }
            },
            repairEngine: () => ++repairs, closed: closed);
        Require(SpinWait.SpinUntil(() => host.CanSave, 4000), "The host did not expose closed history.");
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
        host.Notification += (title, message, _, _) =>
        {
            if (title == "Replay not saved")
            {
                detail = message;
            }
        };
        // Same host action as the shortcut. No physical input is generated.
        host.SaveReplay();
        Require(detail == ReplayPresentation.StorageHoldDetail && host.Metrics.BufferedSeconds == 2 &&
            host.Paused && host.CaptureProcessId == 0 && starts == 1, "Incorrect shortcut rejection. " + detail);
        checks.Add("pause-shortcut-reports-hold-with-history");
    }

    static void Require(bool condition, string reason) { if (!condition) throw new IOException(reason); }
}
