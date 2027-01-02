using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace F10Recorder;

// Exercise the real control channel while paused. The separate video
// observation uses CaptureSession, never a fabricated worker storage catalog.
internal static class WindowPrivacyChecks
{
    [DllImport("user32.dll", EntryPoint = "RemovePropW", CharSet = CharSet.Unicode)]
    static extern IntPtr RemoveProp(IntPtr hwnd, string name);

    internal const string Plan = """
        Private functional checks only. Standalone samples do not qualify worker recording or Save.
        For just one silent sample on minimize, preview --window-minimize-plan <fresh-root> separately.
        Run via dotnet F10Recorder.WorkerChecks.dll with a fresh artifacts child.
        --window-identity-checks: owned visible moving window and same-title duplicate,
        focus, minimize, restore, close, temporary private window properties, paused
        worker with isolated profile, temporary shortcuts and startup writer stub.
        Identity-only mode checks 1920x1080 and Native 1600x900 clients and an unsupported resize.
        On multiple displays it also moves the owned window to check notification placement.
        --window-screenshot-checks adds owned-window PNGs to the identity checks.
        --window-privacy-checks includes those PNGs and additionally takes two bounded
        video-only NVENC samples (up to 8 s each). These modes have no audio.
        --window-av-checks alone uses default system audio and a borderless 1920x1080
        fixture at 60 FPS and 20 Mbps, two NVENC samples with up to 8 s per segment
        wait plus initialization, loss observation and shutdown. No screenshots.
        No desktop capture, startup writes, install, game or vendor changes. Visible windows
        may affect other capture software. 90 s controller deadline plus shutdown.
        Output 512 MiB, stop by 384 MiB. Sibling scratch 64 MiB with 32 MiB for
        shutdown. Keep 100 GiB free. Retain all results including failed trials.
        """;

    static void Check(bool ok, string error)
    {
        if (!ok)
        {
            throw new IOException(error);
        }
    }

    internal static string MinimizePreview(string root)
    {
        var trial = FunctionalCapture.Privacy(root, "--window-minimize-checks");
        var footprint = trial.Footprint;
        return JsonSerializer.Serialize(new
        {
            verification = trial.Verification, footprint, captureStarted = false,
            sharedVolumeCommitment = footprint.OutputBudget + footprint.ScratchBudget,
            effects = "One visible owned window may take focus. NVENC H.264 video only at 30 FPS, 5 Mbps. " +
                "Wait for two closed segments, minimize and stop. No audio, screenshots, worker, Save or catalog activation. " +
                "Keep all outputs. Check each volume and allow for shutdown. No automatic retry."
        });
    }

    internal static int Run(string root, string selector)
    {
        var trial = FunctionalCapture.Privacy(root, selector);
        bool minimizeOnly = trial.IsMinimizeOnly;
        bool systemAudio = trial.UsesSystemAudio;
        bool screenshots = trial.TakesScreenshots;
        bool live = trial.RecordsVideo;
        string host = Environment.ProcessPath;
        Check(Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase),
            "Use dotnet and the WorkerChecks DLL so the fixture is a distinct application.");
        Check(!Path.Exists(root), "Use a fresh trial directory.");
        var footprint = trial.Footprint;
        long budget = footprint.OutputBudget, stop = budget - footprint.OutputShutdown, floor = footprint.MinimumFree;
        using var disk = footprint.Begin(root, budget, stop, floor, budget);
        TrustedStorage.CreatePrivateDirectory(root);
        trial.RecordScope();
        RecorderHost.Initialize(root);
        var clock = Stopwatch.StartNew();
        using var watch = FunctionalWatchdog.Start(trial.ControllerLimit, clock);
        var report = new List<string>();
        string data = Path.Combine(root, "profile"), command = Path.Combine(root, "fixture-command.txt");
        string fixtureExe = Path.Combine(AppContext.BaseDirectory, "F10Recorder.WorkerChecks.exe");
        Process fixture = null, worker = null;
        using var children = new Native.ProcessJob();
        WindowSelection proof = null;
        void Note(string message)
        {
            Console.WriteLine(message);
            report.Add($"{clock.ElapsedMilliseconds} ms  {message}");
        }
        void Guard()
        {
            disk.PollOutput();
            watch.Poll();
        }
        void Until(Func<bool> done, string reason, int seconds = 5)
        {
            watch.Until(done, seconds, reason, Guard);
        }
        Process Start(string path, params string[] args)
        {
            var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in args)
            {
                info.ArgumentList.Add(arg);
            }
            return Process.Start(info);
        }
        WorkerReply Call(WorkerRequest request)
        {
            var reply = WorkerProtocol.CallAsync(data, request).GetAwaiter().GetResult();
            Check(reply.Status?.WorkerProcessId == worker.Id && reply.Status.Paused, "Unexpected worker identity or pause state.");
            return reply;
        }
        void Send(string action)
        {
            Guard();
            File.WriteAllText(command + ".tmp", action);
            File.Move(command + ".tmp", command);
        }
        void Shot(bool allow)
        {
            if (!screenshots)
            {
                return;
            }
            var prior = Call(new()).Status;
            Check(Call(new() { Command = "screenshot" }).Error == null, "Screenshot command failed.");
            WorkerStatus status = null;
            Until(() => !(status = Call(new() { AfterEvent = prior.Sequence }).Status).ScreenshotInProgress, "Screenshot timeout.", 20);
            bool saved = status.LastScreenshot != prior.LastScreenshot && File.Exists(status.LastScreenshot);
            Check(saved == allow && status.Events.Any(e => e.Title == (allow ? "Screenshot saved" : "Screenshot not saved")),
                "Incorrect screenshot result. " + string.Join(" ", status.Events.Select(e => e.Message)));
            Note(allow ? "Selected window PNG saved." : "Unavailable window PNG rejected.");
        }
        try
        {
            MediaDependency.RootDirectory = Path.Combine(root, "media");
            TrustedStorage.CreatePrivateDirectory(MediaDependency.RootDirectory);
            TrustedStorage.CreatePrivateDirectory(Path.Combine(root, "authority"));
            TrustedStorage.CreatePrivateDirectory(data);
            Directory.CreateDirectory(Path.GetDirectoryName(MediaDependency.ExecutablePath));
            using (var input = TrialCopies.OpenFixture(Path.Combine(AppContext.BaseDirectory, "engine", "ffmpeg-queue.exe"), MediaDependency.ExecutableSha256))
            using (var copy = File.Open(MediaDependency.ExecutablePath, FileMode.CreateNew, FileAccess.Write))
                input.CopyTo(copy);
            MediaDependency.ResolveExecutable();
            Guard();
            fixture = !screenshots ? Start(fixtureExe, "--window-fixture", root, "--borderless")
                : Start(fixtureExe, "--window-fixture", root);
            children.Add(fixture);
            WindowCaptureChoice first = null;
            Until(() =>
            {
                fixture.Refresh();
                first = WindowCaptureTarget.Inspect(fixture.MainWindowHandle);
                return first?.ProcessId == fixture.Id;
            }, "Owned window did not appear.");
            var config = new Settings { CaptureMode = "window", WindowExecutable = first.Executable, WindowClass = first.ClassName,
                SystemAudio = false, FramesPerSecond = 30, BitrateMbps = 5, ReplayMinutes = 1,
                OutputDirectory = Path.Combine(root, "clips"), ScreenshotDirectory = Path.Combine(root, "pictures"),
                SaveKey = 115, SaveModifiers = 7, OverlayKey = 116, OverlayModifiers = 7, ScreenshotKey = 117, ScreenshotModifiers = 7 };
            string firstScope = null;
            if (minimizeOnly)
            {
                using var picker = new WindowPickerItem(first);
                using var owned = new WindowCaptureTarget(config, picker.Selection);
                Observe(owned, "minimize", CapturePhase.TargetMinimized);
                Send("close");
                Check(fixture.WaitForExit(5000) && fixture.ExitCode == 0, "Fixture failed to exit.");
                Guard();
                trial.CheckCounts();
                disk.Completed = true;
                return 0;
            }
            RecordingProfile.Load(data).Commit(config, true, false, false);
            worker = Start(host, typeof(WindowPrivacyChecks).Assembly.Location, "--profile-correction-worker", data,
                "--engine-root", MediaDependency.RootDirectory, "--ownership-root", Path.Combine(root, "authority"));
            children.Add(worker);
            var connected = Call(new());
            Check(connected.Error == null, "Cannot connect to paused worker.");
            Check(connected.Status.NotificationDisplayName == null, "Unbound profile supplied a window display.");
            using (var unbound = new WindowCaptureTarget(config))
                Check(!unbound.Read().Available && !unbound.ReadForScreenshot().Available, "Profile silently selected a window.");
            Note("No automatic selection on worker startup.");
            Shot(false);
            WorkerReply Apply(WindowSelection selected) => Call(new() { Command = "apply", OperationId = Guid.NewGuid().ToString("N"),
                Settings = config, WindowSelection = selected, Value = WindowsStartup.Enabled });
            using var row = new WindowPickerItem(first);
            using var staleRow = new WindowPickerItem(first);
            proof = row.Selection;
            // Hold the exact handle, process, title and class constant. Only
            // remove our disposable test tracker's marker, as destruction would.
            using (var probe = new WindowCaptureTarget(config, proof))
            {
                Check(probe.Read().Available && RemoveProp(new IntPtr(first.Handle), probe.MarkerProperty) == new IntPtr(1),
                    "Could not remove the test marker.");
                Check(!probe.Read().Available && !probe.ReadForScreenshot().Available && WindowCaptureTarget.Present(proof),
                    "The same window remained available without its own lifetime marker.");
                Note("Missing marker rejected with every other identifier unchanged.");
            }
            using var target = new WindowCaptureTarget(config, proof);
            var applied = Apply(proof);
            Check(applied.Error == null, "Window Apply failed. " + applied.Error);
            var selection = applied.Status.TargetSelection;
            Check(selection != Guid.Empty && selection != proof.Marker, "Selection tag missing or exposed the window marker.");
            static bool SameDisplay(WorkerReply reply, System.Windows.Forms.Screen expected) =>
                string.Equals(reply.Status.NotificationDisplayName, expected.DeviceName, StringComparison.OrdinalIgnoreCase);

            var display = System.Windows.Forms.Screen.FromHandle((nint)first.Handle);
            Check(SameDisplay(applied, display), "Apply did not identify the selected window's display.");
            row.Dispose();
            Check(Apply(proof).Error != null, "Expired UI proof accepted.");
            Check(!File.ReadAllText(Path.Combine(data, "settings.json")).Contains(proof.Marker.ToString()), "Transient identity persisted.");
            var initial = target.Read();
            Check(initial.Available && initial.ProcessId == fixture.Id, "Initial window lost on picker disposal.");
            Note("Picker detached. Stale Apply rejected.");
            if (!screenshots && !live)
            {
                Send("reference");
                Until(() => WindowReplayProfile.ReferenceSize(target.Read()), "Reference client size was not observed.");
                WindowReplayProfile.RequireSize(target.Read());
                var profile = WindowReplayProfile.FromContext(CaptureSession.WindowReferenceRecipe(new ReplayPlaybackKey(1, true, "fixture")));
                string admitted = profile.Scope(1);
                Check(profile.MatchesLaunch(target.Read(), 1, admitted), "Reference geometry did not match the prepared scope.");
                Send("resize");
                Until(() => !WindowReplayProfile.ReferenceSize(target.Read()), "Unsupported resize was not observed.");
                bool rejected = false;
                try { WindowReplayProfile.RequireSize(target.Read()); }
                catch (IOException error) { rejected = error.Message == WindowReplayProfile.SizeMessage; }
                Check(rejected && target.Read().Generation == initial.Generation, "Unsupported client size changed the selection or was admitted.");
                var resized = target.Read();
                Check(!profile.MatchesLaunch(resized, 1, admitted), "The same window changed size during admission.");
                Check(WindowReplayProfile.ForSession(resized, initial.Generation).Available
                    && WindowReplayProfile.ForSession(resized, null).Phase == CapturePhase.WaitingForTarget
                    && WindowReplayProfile.ForSession(resized, initial.Generation - 1).Phase == CapturePhase.WaitingForTarget,
                    "Resize must preserve a running session and keep a fresh or restored one waiting.");
                var previous = new Settings { CaptureMode = "window", WindowExecutable = first.Executable, WindowClass = first.ClassName };
                var shortcut = new Settings
                {
                    CaptureMode = "window", WindowExecutable = first.Executable, WindowClass = first.ClassName,
                    SaveKey = previous.SaveKey == 115 ? 116 : 115
                };
                bool keepSession = RecorderHost.KeepsSession(previous, shortcut);
                Check(keepSession, "A shortcut edit should keep the selected session.");
                RecorderHost.CheckWindowApply(resized, keepSession);
                shortcut.FramesPerSecond = previous.FramesPerSecond == 60 ? 30 : 60;
                rejected = false;
                try
                {
                    RecorderHost.CheckWindowApply(resized, RecorderHost.KeepsSession(previous, shortcut));
                }
                catch (IOException error)
                {
                    rejected = error.Message == WindowReplayProfile.SizeMessage;
                }
                Check(rejected, "Changing the capture profile skipped launch geometry after resize.");
                Note("The same selected window passed at 1920x1080 and failed launch geometry after resize.");
                Note("A shortcut-only edit kept the running canvas. A new session still required a measured size.");
                Send("native900");
                Until(() => File.Exists(Path.Combine(root, "native900.txt")), "Native fixture did not resize.");
                var smaller = target.Read();
                Check(smaller.Available && smaller.Generation == initial.Generation &&
                    !WindowReplayProfile.ReferenceSize(smaller) && !profile.MatchesLaunch(smaller, 1, admitted),
                    "A 1600x900 client inherited the 1080p scope or lost its identity.");
                Check(WindowReplayProfile.ForSession(smaller, null).Available,
                    "Native 1600x900 did not reach independent measurement admission.");
                RecorderHost.CheckWindowApply(smaller, false);
                var nativeKey = new ReplayPlaybackKey(1, true, "fixture") { Canvas = WindowCanvas.Native900 };
                var native = WindowReplayProfile.FromContext(CaptureSession.WindowReferenceRecipe(nativeKey));
                Check(native != null && native.MatchesLaunch(smaller, 1, native.Scope(1))
                    && !native.MatchesLaunch(smaller, 1, admitted), "Native did not bind its own launch scope.");
                Send("reference");
                Until(() => WindowReplayProfile.ReferenceSize(target.Read()), "Return to full HD failed.");
                Check(!native.MatchesLaunch(target.Read(), 1, native.Scope(1)) && profile.MatchesLaunch(target.Read(), 1, admitted),
                    "A prelaunch resize escaped the final geometry check.");
                Note("Native 1600x900 and 1920x1080 required different scopes on the same live HWND.");
            }
            // Exercise the private startup writer after commit. A failed
            // adoption must dispose only the proposed tracker.
            Send("duplicate");
            WindowCaptureChoice proposed = null;
            Until(() =>
            {
                proposed = WindowCaptureTarget.List(first.Executable, first.ClassName)
                    .SingleOrDefault(w => w.ProcessId == fixture.Id && w.Handle != first.Handle);
                return proposed != null;
            }, "No alternative for the rollback test.");
            using var proposedRow = new WindowPickerItem(proposed);
            var proposal = proposedRow.Selection;
            string reject = Path.Combine(data, "fixture-reject-startup.txt");
            File.WriteAllText(reject, "fail");
            try
            {
                Check(Apply(proposal).Error?.Contains("Controlled fixture startup failure") == true,
                    "Expected the controlled post-commit failure.");
            }
            finally { File.Delete(reject); }
            Send("removeDuplicate");
            Until(() => target.Read().Available && !WindowCaptureTarget.Present(proposal), "Proposed window did not close.");
            config.FramesPerSecond = 24;
            var edited = Apply(null);
            Check(edited.Error == null && edited.Status.Config.FramesPerSecond == 24, "Unrelated Apply failed. " + edited.Error);
            config.FramesPerSecond = 30; // Keep standalone video at its declared rate.
            Check(edited.Status.TargetSelection == selection, "An unrelated edit replaced the notice selection.");
            Note("Rejected a different window after commit and applied an unrelated setting.");
            Shot(true);
            if (systemAudio)
            {
                Send("reference");
                Until(() => WindowReplayProfile.ReferenceSize(target.Read()), "No reference-sized client.");
                config.SystemAudio = true;
                config.FramesPerSecond = 60;
                config.BitrateMbps = 20;
            }
            void VerifyBeforeLaunch(CaptureSession source)
            {
                Guard();
                watch.Arm(source.StopCapture);
                if (!systemAudio)
                {
                    return;
                }
                Check(source.WindowProfile != null && source.ReferenceScope == source.WindowProfile.Scope(1),
                    "Prepared window or system mix is outside the reference recipe.");
                firstScope ??= source.ReferenceScope;
                Check(firstScope == source.ReferenceScope, "Window recipe changed after restore.");
                Note("Prepared selected-window and stereo 48 kHz reference arguments verified.");
            }
            void Observe(WindowCaptureTarget target, string transition, CapturePhase expected)
            {
                var current = target.Read();
                Check(current.Available && current.ProcessId == fixture.Id, "Not the owned window.");
                if (live)
                {
                    Guard();
                    trial.BeginCapture();
                }
                using var session = live ? new CaptureSession(config, root, false, () => { Guard(); return false; }, current,
                    () => ScreenshotCapture.SameTarget(current, target.Read()), beforeLaunch: VerifyBeforeLaunch) : null;
                if (live)
                {
                    Until(() =>
                    {
                        Check(session.Healthy, "Window encoder or audio stopped. " + session.ErrorTail);
                        Check(ScreenshotCapture.SameTarget(current, target.Read()), "Window changed during observation.");
                        var segments = ((IReplaySessionSource)session).ReadSegments();
                        session.CheckCaptureHealth(segments.Count == 0 ? 0 : segments[^1].End);
                        return segments.Count >= 2;
                    }, "No completed window segments.", trial.SegmentWaitSeconds);
                }
                var at = clock.Elapsed;
                watch.Until(() => target.Read().Phase == expected, 2, "No loss on " + transition,
                    Guard, () => Send(transition));
                session?.StopCapture();
                if (live)
                {
                    Note($"Closed {Path.GetFileName(session.DirectoryPath)} after {transition}, encoder exit {session.CaptureExitCode}.");
                }
                if (live)
                {
                    Check(session.HasExited && session.CaptureProducerAbsent && ((IReplaySessionSource)session).ReadSegments().Count >= 2,
                    "Capture closure or completed footage missing.");
                }
                Note(transition + (live ? " observed, test stopped standalone capture in " : " observed without capture in ") +
                    (clock.Elapsed - at).TotalMilliseconds.ToString("F1") + " ms.");
                if (!live && !screenshots)
                {
                    CheckRejectedLaunch(target, current, expected);
                }
                // A forced stop also releases the producer and can leave valid
                // segments. Check the exit before restoring the window.
                if (live)
                {
                    Check(session.CaptureExitCode == 0,
                    $"Encoder did not shut down cleanly after {transition} (exit {session.CaptureExitCode}).");
                }
                if (live)
                {
                    trial.ConfirmStopped(session.CaptureProducerAbsent && session.HasExited, expected,
                        target.Read().Phase);
                    watch.Arm(null);
                }
            }
            void CheckRejectedLaunch(WindowCaptureTarget target, WindowTargetSnapshot original, CapturePhase expected)
            {
                Check(selector == "--window-identity-checks" && !config.SystemAudio && !live && !screenshots,
                    "Prelaunch check requires identity-only mode.");
                var binding = new WindowReplayBinding();
                var capture = new CaptureLifecycle(false, _ => { });
                Check(binding.Verify(original).Available && !target.Read().Available, "Expected a lost original window.");
                Check(capture.TryBeginAttempt("Starting", out var attempt), "Launch attempt refused.");
                try
                {
                    // Independent vetoes prevent acquisition even if source validation regresses.
                    using var unexpected = new CaptureSession(config, root, false, () => true, original,
                        () => binding.CheckLaunch(original, target.Read(), capture, attempt),
                        beforeLaunch: _ => throw new IOException("Lost window reached launch admission."));
                    throw new IOException("Lost window reached capture.");
                }
                catch (WindowLaunchInterruptedException)
                {
                    var status = capture.ReadCaptureStatus();
                    Check(!capture.IsCurrent(attempt) && !status.Ready && status.Phase == expected,
                        "Capture startup did not publish the observed source loss.");
                    Note($"Launch rejected before encoder admission with {status.Phase}.");
                }
            }
            void FollowSecondDisplay(System.Windows.Forms.Screen expected)
            {
                Send("secondDisplay");
                Until(() => System.Windows.Forms.Screen.FromHandle((nint)first.Handle).Bounds == expected.Bounds &&
                    SameDisplay(Call(new()), expected), "Notifications did not follow the original window.");
                Note("Paused worker followed the selected window to the second screen.");
            }
            var second = !screenshots && !live
                ? System.Windows.Forms.Screen.AllScreens.FirstOrDefault(screen => !screen.Primary)
                : null;
            if (second != null)
            {
                FollowSecondDisplay(second);
            }
            display = System.Windows.Forms.Screen.FromHandle((nint)first.Handle);
            Observe(target, "minimize", CapturePhase.TargetMinimized);
            Check(SameDisplay(Call(new()), display), "Minimization moved the notification to another display.");
            Shot(false);
            Send("restore");
            Until(() => target.Read().Available, "Original failed to restore.");
            Check(target.Read().Generation != initial.Generation, "Restore reused stale generation.");
            if (second != null)
            {
                Send("moveAndMinimize");
                Until(() => target.Read().Phase == CapturePhase.TargetMinimized, "Moved window did not minimize.");
                var moved = System.Windows.Forms.Screen.FromHandle((nint)first.Handle);
                Check(moved.DeviceName != display.DeviceName && SameDisplay(Call(new()), moved),
                    "Immediate minimization lost the new display.");
                Send("restore");
                Until(() => target.Read().Available, "Moved window failed to restore.");
                var restored = System.Windows.Forms.Screen.FromHandle((nint)first.Handle);
                Check(moved.DeviceName == restored.DeviceName && SameDisplay(Call(new()), restored),
                    "Restoration changed the selected display.");
                FollowSecondDisplay(second);
                Check(!display.Primary && SameDisplay(Call(new()), display),
                    "Replacement must be checked against the original non-primary display.");
            }
            Note("Original restored with a fresh generation.");
            Observe(target, "duplicate", CapturePhase.WaitingForTarget);
            Send("removeDuplicate");
            Until(() => target.Read().Available, "Closing extra window lost original.");
            Send("duplicate");
            Until(() => target.Read().Phase == CapturePhase.WaitingForTarget, "Ambiguous target accepted.");
            Send("replace");
            Until(() => target.Read().Phase == CapturePhase.TargetClosed, "Replacement silently selected.");
            Check(!target.ReadForScreenshot().Available, "Screenshot followed replacement.");
            Check(SameDisplay(Call(new()), display), "A replacement window moved the original notification.");
            try { _ = staleRow.Selection; throw new InvalidOperationException("Stale picker row survived replacement."); }
            catch (IOException) { Note("Stale picker row rejected."); }
            Shot(false);
            var next = WindowCaptureTarget.List(first.Executable, first.ClassName).Single();
            Check(next.ProcessId == fixture.Id && next.Title == first.Title && next.Handle != first.Handle, "Wrong replacement fixture.");
            proof = WindowCaptureTarget.Select(next);
            var selected = Apply(proof);
            Check(selected.Error == null, "Explicit replacement failed. " + selected.Error);
            Check(selected.Status.TargetSelection != Guid.Empty && selected.Status.TargetSelection != selection,
                "Same-title replacement inherited the previous notice selection.");
            Check(SameDisplay(selected, System.Windows.Forms.Screen.FromHandle((nint)next.Handle)),
                "The explicitly selected replacement did not own the notice display.");
            using var replacement = new WindowCaptureTarget(config, proof);
            WindowCaptureTarget.Release(proof);
            Check(replacement.Read().Available && !target.Read().Available, "Selection crossed window lifetimes.");
            Note("Same-title, same-process replacement required explicit selection.");
            Shot(true);
            Check(Call(new() { Command = "quit" }).Error == null && worker.WaitForExit(5000) && worker.ExitCode == 0, "Worker failed to exit.");
            Send("close");
            Check(fixture.WaitForExit(5000) && fixture.ExitCode == 0, "Fixture failed to exit.");
            Guard();
            Note("Owned worker and fixture closed.");
            trial.CheckCounts();
            disk.Completed = true;
            return 0;
        }
        catch (Exception ex) { Note(ex.ToString()); return 1; }
        finally
        {
            WindowCaptureTarget.Release(proof);
            if (worker is { HasExited: false }) { try { Call(new() { Command = "quit" }); } catch (Exception e) { Note(e.Message); } }
            if (fixture is { HasExited: false })
            {
                File.WriteAllText(command, "close");
            }
            foreach (var process in new[] { worker, fixture })
            {
                if (process == null)
                {
                    continue;
                }
                if (!process.WaitForExit(5000)) { process.Kill(true); process.WaitForExit(5000); }
                process.Dispose();
            }
            File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { live, screenshots, systemAudio, report, disk.Completed }));
        }
    }
}
