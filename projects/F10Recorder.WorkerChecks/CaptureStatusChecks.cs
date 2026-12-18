using System.Text.Json;

namespace F10Recorder;

// The production status and owner-dispatch seams, with controlled process liveness.
// This route never constructs a recorder, CaptureSession, window or encoder.
internal static class CaptureStatusChecks
{
    static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    internal static int Run(string root)
    {
        Directory.CreateDirectory(root);
        var checks = new List<object>();
        int failed = 0;
        void Check(string name, Action body)
        {
            try { body(); checks.Add(new { name, result = "passed" }); }
            catch (Exception ex) { failed++; checks.Add(new { name, result = "failed", error = ex.ToString() }); }
        }
        Check("window-diagnostics-redact-source-handles", () =>
        {
            const string error = "gfxcapture=hwnd=123456:fps=30 failed (HWND = 0xffc)";
            Require(WindowCaptureTarget.RedactHandle(error) == "gfxcapture=hwnd=[redacted]:fps=30 failed (hwnd=[redacted])",
                "Capture diagnostics disclosed a window handle or lost the surrounding message.");
        });
        Check("selected-window-lifetime-across-recovery", () =>
        {
            static WindowTargetSnapshot Source(long handle = 9, int pid = 5, long birth = 100, long generation = 1) =>
                new() { Phase = CapturePhase.Starting, Handle = handle, ProcessId = pid,
                    ProcessStartedUtcTicks = birth, Generation = generation, ApplicationName = "same" };
            var binding = new WindowReplayBinding();
            Require(!binding.Verify(null).Available && !binding.Verify(Source(pid: 0)).Available &&
                !binding.Verify(Source(birth: 0)).Available && !binding.Verify(Source(generation: 0)).Available,
                "Incomplete acquisition identity was admitted.");
            var initial = Source();
            Require(binding.Verify(initial).Available, "Valid selection rejected.");
            var lost = new WindowTargetSnapshot { Phase = CapturePhase.TargetMinimized, Generation = 2 };
            Require(binding.Verify(lost) == lost, "Loss phase was replaced.");
            foreach (var other in new[] { Source(handle: 10), Source(pid: 6), Source(birth: 101), Source(handle: 10, generation: 2) })
            {
                Require(!ScreenshotCapture.SameTarget(initial, other), "Replacement passed launch admission.");
                var rejected = binding.Verify(other);
                Require(rejected.Phase == CapturePhase.TargetClosed && rejected.Handle == 0,
                    "Replacement reached acquisition after loss.");
            }
            var restored = Source(generation: 2);
            Require(!ScreenshotCapture.SameTarget(initial, restored) && binding.Verify(restored).Available,
                "Restoration must permit a fresh session only.");
            Require(new WindowReplayBinding().Verify(Source(handle: 10)).Available, "New selection inherited old binding.");
        });
        Check("encoder-backoff-does-not-block-window-loss", () =>
        {
            var binding = new WindowReplayBinding();
            foreach (int failures in new[] { 1, 2, 3, 4, 5, 25 })
            {
                const long start = 1_000_000;
                long deadline = start + Math.Min(30, 1 << Math.Min(5, failures)) * 1000;
                binding.DelayEncoderRetry(start, failures);
                Require(binding.RetryWaitMilliseconds(start, true, false) == 100 &&
                    binding.RetryWaitMilliseconds(deadline - 1, true, false) == 1 &&
                    binding.RetryWaitMilliseconds(deadline, true, false) == 0,
                    "Healthy target lost the encoder retry deadline.");
                binding.DelayEncoderRetry(start, failures);
                Require(binding.RetryWaitMilliseconds(start + 100, false, false) == 0 &&
                    binding.RetryWaitMilliseconds(start + 200, true, false) == 0,
                    "Source loss or the original's return waited for the old encoder retry.");
                binding.DelayEncoderRetry(start, failures);
                Require(binding.RetryWaitMilliseconds(start + 100, true, true) == 0,
                    "Pause or restart did not supersede the retry.");
            }
        });
        Check("window-launch-loss-survives-recovery-cleanup", () =>
        {
            var original = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 9,
                ProcessId = 5, ProcessStartedUtcTicks = 100, Generation = 1, ApplicationName = "same" };
            var binding = new WindowReplayBinding();
            binding.Verify(original);
            var restored = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 9,
                ProcessId = 5, ProcessStartedUtcTicks = 100, Generation = 2, ApplicationName = "same" };
            var replacement = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 10,
                ProcessId = 5, ProcessStartedUtcTicks = 100, Generation = 1, ApplicationName = "same" };
            var minimized = new WindowTargetSnapshot { Phase = CapturePhase.TargetMinimized, Reason = "Minimized" };
            void Lose(WindowTargetSnapshot observed, CapturePhase phase, string command = "")
            {
                var capture = new CaptureLifecycle(false, _ => { });
                Require(capture.TryBeginAttempt("Starting", out var attempt), "Attempt refused.");
                Require(binding.CheckLaunch(original, original, capture, attempt), "Original window rejected.");
                try
                {
                    binding.CheckLaunch(original, observed, capture, attempt);
                    throw new InvalidOperationException("Launch admitted a changed window.");
                }
                catch (WindowLaunchInterruptedException loss)
                {
                    Require(capture.IsCurrent(attempt), "Loss was published before ReportLoss.");
                    if (command == "close")
                    {
                        capture.Close();
                    }
                    if (command == "pause")
                    {
                        capture.Pause(true);
                    }
                    if (command == "restart")
                    {
                        capture.Restart();
                    }
                    if (command == "replace")
                    {
                        Require(capture.TryBeginAttempt("New", out _), "New attempt refused.");
                    }
                    loss.ReportLoss();
                    Require(!capture.IsCurrent(attempt), "Launch loss left the attempt live.");
                    capture.Publish(attempt, CapturePhase.Recovering, "Retry", false);
                    capture.EndAttempt(attempt);
                    var status = capture.ReadCaptureStatus();
                    Require(status.Phase == phase && !status.Ready, "Launch cleanup overwrote loss or a newer command.");
                    if (command == "replace")
                    {
                        Require(status.Message == "New", "Stale loss replaced the next attempt.");
                    }
                    if (command == "" && observed == minimized)
                    {
                        Require(status.Message == "Minimized", "Loss reason changed.");
                    }
                }
            }
            Lose(minimized, CapturePhase.TargetMinimized);
            Lose(replacement, CapturePhase.TargetClosed);
            Lose(restored, CapturePhase.WaitingForTarget);
            Lose(new WindowTargetSnapshot { Phase = CapturePhase.WaitingForTarget, Reason = "Ambiguous" }, CapturePhase.WaitingForTarget);
            Lose(minimized, CapturePhase.Stopped, "close");
            Lose(minimized, CapturePhase.Paused, "pause");
            Lose(minimized, CapturePhase.Starting, "restart");
            Lose(minimized, CapturePhase.Starting, "replace");
            Require(binding.Verify(restored).Available, "A fresh attempt cannot resume the original window.");
        });
        Check("delayed-ready-after-pause", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            var queue = new Queue<Action>();
            var owner = new RecorderDispatch(queue.Enqueue);
            var dispatch = owner.NextGeneration();
            CaptureStatus delivered = null;
            capture.CaptureStatusChanged += () => dispatch(() => delivered = capture.ReadCaptureStatus());
            Require(capture.TryBeginAttempt("Starting", out var attempt), "Capture did not start.");
            capture.AttachProcess(attempt, () => true);
            capture.Publish(attempt, CapturePhase.Buffering, "Ready", true);
            capture.Pause(true);
            queue.Dequeue()();
            Require(delivered.Phase == CapturePhase.Paused && !delivered.Ready, "A queued update revived readiness after pause.");
        });
        Check("read-rejects-exited-process-but-cannot-restore-readiness", () =>
        {
            bool alive = true;
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out var attempt);
            capture.AttachProcess(attempt, () => alive);
            capture.Publish(attempt, CapturePhase.Buffering, "Advancing", true);
            Require(capture.ReadCaptureStatus().Ready, "Supervisor did not establish readiness.");
            alive = false;
            Require(!capture.ReadCaptureStatus().Ready, "Read advertised readiness after process exit.");
            alive = true;
            Require(!capture.ReadCaptureStatus().Ready, "Process liveness restored readiness without supervisor evidence.");
            capture.Publish(attempt, CapturePhase.Buffering, "Fresh advancing evidence", true);
            Require(capture.ReadCaptureStatus().Ready, "Fresh supervisor evidence was rejected.");
        });
        Check("retired-attempt-cannot-publish-after-restart", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out var old);
            capture.AttachProcess(old, () => true);
            capture.Publish(old, CapturePhase.Buffering, "Old ready", true);
            capture.Restart();
            Require(!capture.ReadCaptureStatus().Ready, "Restart did not immediately clear readiness.");
            capture.TryBeginAttempt("New attempt", out var current);
            capture.AttachProcess(current, () => true);
            capture.Publish(current, CapturePhase.Buffering, "Current ready", true);
            capture.Publish(old, CapturePhase.Recovering, "Old error", false);
            capture.Publish(old, CapturePhase.Buffering, "Old ready", true);
            Require(capture.ReadCaptureStatus().Message == "Current ready", "Retired attempt replaced current status.");
        });
        Check("source-loss-rebind-and-shutdown-reject-late-publication", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out var old);
            capture.AttachProcess(old, () => true);
            capture.Publish(old, CapturePhase.Buffering, "Ready", true);
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            capture.Publish(old, CapturePhase.Buffering, "Retained process must not revive capture", true);
            Require(capture.ReadCaptureStatus().Phase == CapturePhase.TargetMinimized, "Retained source revived capture.");
            Require(capture.AllowsReplaySave && !capture.IsCurrent(old), "Minimizing blocked retained footage.");
            capture.TryBeginAttempt("Rebinding", out var rebound);
            Require(capture.AllowsReplaySave, "Fresh session remained blocked.");
            capture.AttachProcess(rebound, () => true);
            capture.Publish(rebound, CapturePhase.Buffering, "Rebound", true);
            Require(capture.ReadCaptureStatus().Ready, "Fresh rebound was rejected.");
            capture.Close();
            capture.Publish(rebound, CapturePhase.Recovering, "Late error", false);
            Require(capture.ReadCaptureStatus().Phase == CapturePhase.Stopped && !capture.ReadCaptureStatus().Ready, "Shutdown accepted a late update.");
            Require(!capture.TryBeginAttempt("Too late", out _), "Shutdown admitted a new attempt.");
            Require(!capture.AllowsReplaySave, "Shutdown admitted retained footage.");
        });
        Check("pause-resume-blocks-the-retained-timeline-until-reset", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out _);
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            capture.Pause(true);
            Require(!capture.AllowsReplaySave, "Pause admitted retained footage.");
            capture.Pause(false);
            Require(!capture.AllowsReplaySave, "Resume admitted the previous timeline before reset.");
            capture.TryBeginAttempt("Rebinding", out _);
            Require(capture.AllowsReplaySave, "Fresh session remained blocked after Resume.");
        });
        Check("transition-history-survives-delayed-delivery-without-progress-spam", () =>
        {
            var log = new List<string>();
            var capture = new CaptureLifecycle(false, log.Add);
            capture.TryBeginAttempt("Starting", out var attempt);
            capture.AttachProcess(attempt, () => true);
            capture.Publish(attempt, CapturePhase.Buffering, "1 second", true);
            Require(log.Count > 0, "Capture transitions were not logged.");
            int before = log.Count;
            for (int i = 2; i < 20; i++) capture.Publish(attempt, CapturePhase.Buffering, i + " seconds", true);
            Require(log.Count == before, "Buffer duration updates flooded transition history.");
            capture.Publish(attempt, CapturePhase.Recovering, "Temporary failure", false);
            capture.Publish(attempt, CapturePhase.Buffering, "Recovered", true);
            Require(log.Count == before + 2, "Brief recovery history was lost.");
        });
        Check("reset-with-unavailable-source-and-newer-command", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.Restart(); var request = capture.ResetRequest;
            capture.CompleteReset(request);
            capture.SourceUnavailable(CapturePhase.WaitingForTarget, "No window");
            Require(capture.ReadCaptureStatus().Phase == CapturePhase.WaitingForTarget, "Completed reset hid source loss.");
            capture.Restart(); request = capture.ResetRequest;
            capture.Pause(true);
            capture.CompleteReset(request);
            Require(capture.RestartPending && capture.ReadCaptureStatus().Phase == CapturePhase.Paused, "Old cleanup acknowledged a newer command.");
        });
        Check("queued-loss-belongs-to-selected-window", () =>
        {
            var original = Guid.NewGuid();
            var replacement = Guid.NewGuid();
            var loss = new WorkerEvent { Kind = "notification", TargetSelection = original };
            var saved = new WorkerEvent { Kind = "saved" };
            Require(loss.AppliesTo(original) && !loss.AppliesTo(replacement) && saved.AppliesTo(replacement),
                "A queued loss followed another selection or a Save result disappeared.");
            var events = Enumerable.Range(1, 16).Select(i => new WorkerEvent
            {
                Sequence = i, Kind = "notification", TargetSelection = original
            }).ToList();
            saved.Sequence = 17;
            events.Add(saved);
            Require(RecorderWorker.ReadEvents(events, 0, original).Length == 16 &&
                RecorderWorker.ReadEvents(events, 0, replacement).SequenceEqual(new[] { saved }) &&
                RecorderWorker.ReadEvents(events, saved.Sequence, replacement).Length == 0 &&
                RecorderWorker.ReadEvents(events, -1, replacement).Length == 0,
                "Old losses blocked pagination, replayed at attach or duplicated a Save.");
            string wire = JsonSerializer.Serialize(loss, WorkerProtocol.Json);
            Require(!wire.Contains(nameof(WorkerEvent.TargetSelection), StringComparison.Ordinal),
                "A server-only queue tag escaped into the event payload.");
        });
        Check("automatic-window-return-keeps-first-confirmation-only", () =>
        {
            var titles = new List<string>();
            var notices = new RecorderNotifications((title, _, _, _) => titles.Add(title));
            var settings = new Settings { CaptureMode = "window" };
            void Observe(CapturePhase phase) =>
                notices.CaptureChanged(phase, "state", phase == CapturePhase.Buffering, false, settings, true);
            Observe(CapturePhase.Buffering);
            for (int i = 0; i < 2; i++)
            {
                if (i == 1)
                {
                    Observe(CapturePhase.Starting); // A display change preceded the second minimize.
                }
                Observe(CapturePhase.TargetMinimized);
                Observe(CapturePhase.Starting);
                Observe(CapturePhase.Buffering);
            }
            notices.CaptureChanged(CapturePhase.Starting, "Returning", false, false, settings, true, true);
            Observe(CapturePhase.Buffering);
            Observe(CapturePhase.Recovering);
            Observe(CapturePhase.Buffering);
            notices.SaveFinished("clip.mp4", true);
            Require(titles.SequenceEqual(new[] { "Replay recording active", "Selected window minimized",
                "Selected window minimized", "Selected window was unavailable", "Recording is recovering",
                "Replay recording recovered", "Replay saved" }),
                "Automatic return repeated confirmation or suppressed a warning or Save.");
            titles.Clear();
            Observe(CapturePhase.TargetMinimized);
            notices.ResetConfirmation();
            Observe(CapturePhase.Starting);
            Observe(CapturePhase.Buffering);
            notices.PauseChanged(true);
            notices.PauseChanged(false);
            Observe(CapturePhase.Buffering);
            Require(titles.SequenceEqual(new[] { "Selected window minimized", "Replay recording active", "Replay recording paused",
                "Starting replay recording", "Replay recording active" }), "Explicit recording confirmation missing.");
        });
        Check("typed-recovery-notification-does-not-parse-message", () =>
        {
            var titles = new List<string>();
            var notices = new RecorderNotifications((title, _, _, _) => titles.Add(title));
            notices.CaptureChanged(CapturePhase.Recovering, "Encoder exited", false, false, new Settings(), true);
            notices.CaptureChanged(CapturePhase.Buffering, "Advancing", true, false, new Settings(), true);
            Require(titles.SequenceEqual(new[] { "Recording is recovering", "Replay recording recovered" }), "Typed recovery lost its notices.");
            titles.Clear();
            notices = new RecorderNotifications((title, _, _, _) => titles.Add(title));
            notices.CaptureChanged(CapturePhase.Starting, "Recovering: arbitrary display text", false, false, new Settings(), true);
            Require(titles.Count == 0, "English display text changed the notification phase.");
        });
        void Delayed(string name, Action<CaptureLifecycle> invalidate, CapturePhase expected)
        {
            Check(name, () =>
            {
                var capture = new CaptureLifecycle(false, _ => { });
                var queue = new Queue<Action>();
                var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
                CaptureStatus delivered = null;
                capture.CaptureStatusChanged += () => dispatch(() => delivered = capture.ReadCaptureStatus());
                capture.TryBeginAttempt("Starting", out var attempt); capture.AttachProcess(attempt, () => true);
                queue.Clear();
                capture.Publish(attempt, CapturePhase.Buffering, "Ready", true);
                invalidate(capture);
                queue.Dequeue()(); // Deliver the notification queued by Ready itself.
                Require(delivered.Phase == expected && !delivered.Ready, "Delayed Ready replaced the current state.");
                capture.Publish(attempt, CapturePhase.Starting, "Late starting", false);
                capture.Publish(attempt, CapturePhase.Buffering, "Late ready", true);
                while (queue.TryDequeue(out var next)) next();
                Require(delivered.Phase == expected && !delivered.Ready, "Late publication replaced current status.");
            });
        }
        Delayed("delayed-ready-after-pause-resume", c => { c.Pause(true); c.Pause(false); }, CapturePhase.Starting);
        Delayed("delayed-ready-after-restart", c => c.Restart(), CapturePhase.Starting);
        Delayed("delayed-ready-after-source-loss", c => c.SourceUnavailable(CapturePhase.TargetClosed, "Closed"), CapturePhase.TargetClosed);
        Delayed("delayed-ready-after-shutdown", c => c.Close(), CapturePhase.Stopped);
        Check("short-window-loss-before-owner-dispatch", () =>
        {
            var queue = new Queue<Action>();
            var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
            var capture = new CaptureLifecycle(false, _ => { });
            var warnings = new List<string>();
            var notices = new RecorderNotifications((title, _, kind, _) =>
            {
                if (kind == NotificationKind.TargetWarning)
                {
                    warnings.Add(title);
                }
            });
            capture.TryBeginAttempt("Original", out _);
            capture.CaptureStatusChanged += () => dispatch(() =>
            {
                var current = capture.TakePresentation();
                Require(current.Phase == CapturePhase.Starting && current.Message == "Restoring",
                    "An ended outage replaced the latest status.");
                notices.CaptureChanged(current.Phase, current.Message, current.Ready, false, new Settings(), true, current.NewTargetLoss);
            });
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Still minimized");
            capture.TryBeginAttempt("Restoring", out _);
            Require(!capture.ReadCaptureStatus().Ready, "A query revived readiness.");
            while (queue.TryDequeue(out var next))
            {
                next();
            }
            Require(warnings.SequenceEqual(new[] { "Selected window was unavailable" }),
                "The owner lost, duplicated or misrepresented a brief window interruption.");
        });
        Check("owner-window-loss-delivery-is-once-only", () =>
        {
            foreach (var phase in new[] { CapturePhase.TargetMinimized, CapturePhase.TargetClosed, CapturePhase.WaitingForTarget })
            {
                var capture = new CaptureLifecycle(false, _ => { });
                capture.SourceUnavailable(phase, "Unavailable");
                var live = capture.TakePresentation();
                Require(live.Phase == phase && live.NewTargetLoss, "A fresh loss did not accompany its current status.");
                capture.SourceUnavailable(phase, "Still unavailable");
                capture.TryBeginAttempt("Retry", out var attempt);
                Require(!capture.TakePresentation().NewTargetLoss, "An already delivered loss was repeated on return.");

                capture.SourceUnavailable(phase, "Unavailable again", attempt);
                capture.TryBeginAttempt("Return", out var rebound);
                capture.AttachProcess(rebound, () => true);
                capture.Publish(rebound, CapturePhase.Buffering, "Fresh video", true);
                Require(capture.ReadCaptureStatus().Ready && !capture.ReadCaptureStatus().NewTargetLoss,
                    "An ordinary status query consumed a presentation event.");
                Require(capture.TakePresentation() is { Ready: true, Phase: CapturePhase.Buffering, NewTargetLoss: true } &&
                    !capture.TakePresentation().NewTargetLoss, "Brief loss was lost, repeated or changed fresh readiness.");
                capture.SourceUnavailable(phase, "Stale", attempt);
                Require(!capture.TakePresentation().NewTargetLoss, "A retired attempt queued another interruption.");
            }
        });
        Check("two-minimizations-with-rebound-between-polls", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            var titles = new List<string>();
            var notices = new RecorderNotifications((title, _, _, _) => titles.Add(title));
            void Poll()
            {
                var current = capture.TakePresentation();
                notices.CaptureChanged(current.Phase, current.Message, current.Ready, false, new Settings(), true, current.NewTargetLoss);
            }
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            Poll();
            capture.TryBeginAttempt("Restoring", out _);
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            Poll();
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            Poll();
            Require(titles.SequenceEqual(new[] { "Selected window minimized", "Selected window minimized" }),
                "A new minimize was suppressed or a persistent loss produced duplicate warnings.");
        });
        Check("owner-window-loss-respects-newer-commands", () =>
        {
            foreach (var command in new Action<CaptureLifecycle>[]
            {
                c => { c.Pause(true); c.Pause(false); }, c => c.Restart(), c => c.Close()
            })
            {
                var capture = new CaptureLifecycle(false, _ => { });
                capture.SourceUnavailable(CapturePhase.TargetMinimized, "Unavailable");
                command(capture);
                Require(!capture.TakePresentation().NewTargetLoss, "A newer command replayed an old loss.");
            }
            var changed = new CaptureLifecycle(false, _ => { });
            changed.SourceUnavailable(CapturePhase.TargetMinimized, "Unavailable");
            changed.Restart(environmentChange: true);
            Require(changed.TakePresentation().NewTargetLoss, "A display change swallowed the loss.");
        });
        Check("old-engine-and-disposed-owner-do-not-even-read-status", () =>
        {
            var queue = new Queue<Action>(); var owner = new RecorderDispatch(queue.Enqueue);
            int reads = 0;
            var old = owner.NextGeneration(); old(() => reads += 100);
            var current = owner.NextGeneration(); current(() => reads++);
            while (queue.TryDequeue(out var next)) next();
            Require(reads == 1, "An old engine callback was consumed.");
            current(() => reads++); owner.Dispose();
            while (queue.TryDequeue(out var next)) next();
            Require(reads == 1, "A disposed owner consumed a callback.");
        });
        Check("late-initialization-and-cleanup-cannot-touch-replacement", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Old initialization", out var old);
            capture.Restart();
            Require(!capture.AttachProcess(old, () => true), "Retired initialization attached its process.");
            capture.TryBeginAttempt("New initialization", out var current);
            capture.AttachProcess(current, () => true);
            Require(!capture.ReadCaptureStatus().Ready, "Liveness established readiness before supervisor evidence.");
            capture.Publish(current, CapturePhase.Buffering, "Current", true);
            capture.EndAttempt(old);
            capture.Publish(old, CapturePhase.Recovering, "Old initialization failed", false);
            Require(capture.ReadCaptureStatus().Ready && capture.ReadCaptureStatus().Message == "Current", "Old attempt altered replacement status.");
        });
        Check("process-exit-at-delivery-logs-once-and-probe-failure-is-nonready", () =>
        {
            var log = new List<string>(); bool alive = true;
            var capture = new CaptureLifecycle(false, log.Add);
            var queue = new Queue<Action>(); var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
            CaptureStatus delivered = null;
            capture.CaptureStatusChanged += () => dispatch(() => delivered = capture.ReadCaptureStatus());
            capture.TryBeginAttempt("Starting", out var attempt); capture.AttachProcess(attempt, () => alive);
            queue.Clear(); capture.Publish(attempt, CapturePhase.Buffering, "Ready", true);
            int before = log.Count; alive = false;
            while (queue.TryDequeue(out var next)) next();
            for (int i = 0; i < 10; i++) Require(!capture.ReadCaptureStatus().Ready, "Read revived readiness.");
            Require(!delivered.Ready && log.Count == before + 1, "Exit was missed or logged repeatedly.");
            capture.TryBeginAttempt("Retry", out attempt);
            capture.AttachProcess(attempt, () => throw new System.ComponentModel.Win32Exception("Unavailable process"));
            capture.Publish(attempt, CapturePhase.Buffering, "Cannot verify", true);
            Require(!capture.ReadCaptureStatus().Ready, "Probe failure advertised readiness.");
        });
        Check("latest-status-skips-ended-recovery-but-retains-history", () =>
        {
            var titles = new List<string>(); var log = new List<string>(); var queue = new Queue<Action>();
            var capture = new CaptureLifecycle(false, log.Add);
            var notices = new RecorderNotifications((title, _, _, _) => titles.Add(title));
            var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
            capture.CaptureStatusChanged += () => dispatch(() =>
            {
                var status = capture.ReadCaptureStatus();
                notices.CaptureChanged(status.Phase, status.Message, status.Ready, false, new Settings(), true);
            });
            capture.TryBeginAttempt("Starting", out var attempt); capture.AttachProcess(attempt, () => true);
            capture.Publish(attempt, CapturePhase.Recovering, "Brief error", false);
            capture.Publish(attempt, CapturePhase.Buffering, "Advancing", true);
            while (queue.TryDequeue(out var next)) next();
            Require(titles.SequenceEqual(new[] { "Replay recording active" }), "Ended recovery appeared after queue catch-up or readiness notice repeated.");
            Require(log.Any(line => line.Contains("phase=Recovering")), "Skipped recovery disappeared from history.");
        });
        Check("pause-confirmations-and-ordered-save-results-remain-events", () =>
        {
            var queue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
            var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
            var titles = new List<string>(); var notices = new RecorderNotifications((title, _, _, _) => titles.Add(title));
            var capture = new CaptureLifecycle(false, _ => { });
            capture.CaptureStatusChanged += () => dispatch(() => capture.ReadCaptureStatus());
            var saves = new ReplaySaveNotifications();
            var completed = new ReplaySaveResult(true, "saved.mp4", null, 2000, 1);
            var a = saves.Observe(Task.FromResult(completed), () => dispatch(notices.SaveStarted), (m, ok) => dispatch(() => notices.SaveFinished(m, ok)));
            var b = saves.Observe(Task.FromResult(completed), () => dispatch(notices.SaveStarted), (m, ok) => dispatch(() => notices.SaveFinished(m, ok)));
            capture.Pause(true); dispatch(() => notices.PauseChanged(true));
            capture.Pause(false); dispatch(() => notices.PauseChanged(false));
            Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            while (queue.TryDequeue(out var next)) next();
            Require(titles.Where(t => t == "Saving replay…" || t == "Replay saved").SequenceEqual(new[] { "Saving replay…", "Replay saved", "Saving replay…", "Replay saved" }), "Save events were coalesced or reordered.");
            Require(titles.Contains("Replay recording paused") && titles.Contains("Starting replay recording"), "Pause confirmations were coalesced.");
        });
        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new
        {
            result = failed == 0 ? "passed" : "failed", checks,
            effects = new { ui = false, capture = false, gpu = false, engineLaunch = false, startupWrites = false }
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Capture status: {checks.Count - failed}/{checks.Count} passed. {root}");
        return failed == 0 ? 0 : 1;
    }
}
