using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace F10Recorder;

internal static class StorageNoticeChecks
{
    internal static int Run(string root, bool targetOnly = false)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("A fresh notice evidence directory is required.");
        }
        Directory.CreateDirectory(root);
        bool passed = false; string failure = null; StorageNoticeStack stack = null;
        AppBuilder.Configure<Application>().UsePlatformDetect()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] }).SetupWithoutStarting();
        Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
        Application.Current.Styles.Add(new FluentTheme()); Ui.AddStyles(Application.Current.Styles);
        CaptureVisibility.Configure(new Settings { CaptureMode = "window" });
        using var done = new CancellationTokenSource(TimeSpan.FromSeconds(targetOnly ? 8 : 20));
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                stack = new StorageNoticeStack(); var notice = stack.Problem;
                if (targetOnly)
                {
                    await CheckTargetAsync(stack);
                    await CheckTargetRestoreAsync(stack, root, replace: false);
                    await CheckTargetRestoreAsync(stack, root, replace: true);
                    passed = true;
                    return;
                }
                using var client = new WorkerRecorder(new WorkerStatus(), _ => throw new IOException("Unexpected action."), root);
                var actions = new NoticeActions(client);
                actions.Attach(stack);
                const string reason = "Storage is unavailable. Check storage, then resume recording explicitly.";
                stack.Observe(true, false, null, reason, "first-hold");
                Require(notice.IsVisible, "Attaching to an already-held worker must reconstruct its persistent problem from current state.");
                Require(AutomationProperties.GetName(notice).Contains(reason), "Reconstructed notice lost the current hold reason.");
                await Task.Delay(6500);
                Require(notice.IsVisible, "Storage-stop problem auto-expired.");
                var button = actions.GetLogicalDescendants().OfType<Button>().Single(b =>
                    AutomationProperties.GetName(b) == "Dismiss Replay recording paused for storage");
                Require(actions.IsVisible && button.IsVisible && button.IsEnabled, "Missing interactive dismissal.");
                CheckPassive(notice);
                stack.Present("Replay saved", "An already accepted save finished while storage remains held.", NotificationKind.Success, 150, null);
                Require(notice.IsVisible && stack.Transient.IsVisible && notice.Heading == "Replay recording paused for storage"
                    && stack.Transient.Position.Y > notice.Position.Y, "Accepted result replaced or covered the blocking problem.");
                CheckPassive(stack.Transient);
                await Task.Delay(450);
                Require(notice.IsVisible && !stack.Transient.IsVisible, "Transient expiry dismissed the independent storage problem.");
                stack.HideForScreenshot(); stack.Observe(true, true, null);
                stack.Present("Replay recording paused for storage", reason, NotificationKind.Warning, 0, null);
                Require(!notice.IsVisible, "Screenshot preparation left the problem visible.");
                stack.Observe(true, false, null);
                await Task.Delay(250);
                Require(notice.IsVisible && notice.Opacity == 1 && notice.Heading == "Replay recording paused for storage",
                    "Screenshot preparation permanently dismissed or hid the storage problem.");
                using (var image = new RenderTargetBitmap(new PixelSize((int)notice.Bounds.Width, (int)notice.Bounds.Height), new Vector(96, 96)))
                { image.Render(notice); image.Save(Path.Combine(root, "storage-problem.png"), PngBitmapEncoderOptions.Default); }
                stack.Present("Replay saved", "Saved-success notice keeps its finite lifetime.", NotificationKind.Success, 150, null);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!notice.IsVisible && stack.Transient.IsVisible, "Individual problem dismissal changed an unrelated accepted result.");
                stack.Observe(true, false, null, "Updated reason for the same hold.", "first-hold");
                stack.Present("Replay recording paused for storage", reason, NotificationKind.Warning, 0, null);
                Require(!notice.IsVisible, "Polling or a duplicate event resurrected a dismissed hold.");
                await Task.Delay(450);
                Require(!stack.Transient.IsVisible, "The dismissed persistent problem made a later saved result permanent.");
                stack.Observe(true, false, null, reason, "second-hold");
                Require(notice.IsVisible, "A different hold was suppressed by the previous hold's dismissal.");
                stack.HideForScreenshot(); stack.Observe(false, true, null);
                stack.Observe(false, false, null);
                Require(!notice.IsVisible, "Screenshot restoration resurrected a resolved hold.");
                stack.Observe(true, true, null, reason, "third-hold");
                Require(!notice.IsVisible, "Attaching during screenshot preparation exposed the problem window.");
                stack.Observe(true, false, null, reason, "third-hold");
                Require(notice.IsVisible, "Current hold did not appear after screenshot preparation.");
                await CheckInteractiveLifetimeAsync(stack, client, actions, root);
                stack.Observe(false, false, null);
                await CheckAudioWarningAsync(stack, root);
                passed = true;
            }
            catch (Exception error) { failure = error.ToString(); }
            finally { stack?.Dispose(); done.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        if (!passed && failure == null)
        {
            failure = "Bounded native notice test deadline elapsed.";
        }
        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { result = passed ? "passed" : "failed", error = failure,
            targetOnly, effects = targetOnly ? "Two passive test cards and JSON only. No capture." : "Only task-owned passive notification windows, software rendering and their own PNG/report. No recorder/worker, engine, desktop/audio capture, model, settings/startup write or installation." }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Storage notice native checks: " + (passed ? "passed" : "failed"));
        return passed ? 0 : 1;
    }
    [DllImport("user32.dll")]
    static extern bool GetLayeredWindowAttributes(nint handle, out uint key, out byte alpha, out uint flags);

    static async Task CheckAudioWarningAsync(StorageNoticeStack stack, string root)
    {
        var status = PlaybackChecks.PlaybackLoss();
        using var client = new WorkerRecorder(status, _ => throw new IOException("Unexpected action."), root);
        stack.ObserveSource(client, null, warning: s_untaggedWarning);
        Require(stack.Audio.HasNotice && stack.Target.HasNotice && stack.FirstVisible == null,
            "Audio or recording interruption appeared during a screenshot.");
        status.ScreenshotInProgress = false;
        stack.Observe(false, false, null);
        await Task.Delay(250);
        Require(stack.Target.IsVisible && stack.Audio.IsVisible &&
            stack.Audio.Position.Y >= stack.Target.Position.Y + stack.Target.Height * stack.Target.RenderScaling,
            "The audio warning obscured a recording interruption.");
        CheckPassive(stack.Audio);
        using var image = new RenderTargetBitmap(
            new PixelSize((int)stack.Audio.Bounds.Width, (int)stack.Audio.Bounds.Height), new Vector(96, 96));
        image.Render(stack.Audio);
        image.Save(Path.Combine(root, "audio-problem.png"), PngBitmapEncoderOptions.Default);
        stack.HideForScreenshot();
        Require(stack.FirstVisible == null, "A recording notice escaped screenshot preparation.");
        status.Metrics.PlaybackUnavailable = false;
        stack.ObserveSource(client, null);
        stack.Observe(false, false, null);
        Require(!stack.Audio.HasNotice && !stack.Audio.IsVisible, "A resolved warning returned after a screenshot.");
    }

    static async Task CheckInteractiveLifetimeAsync(StorageNoticeStack stack, WorkerRecorder client,
        NoticeActions desktop, string root)
    {
        var overlay = new NoticeActions(client, () => { });
        overlay.Attach(stack);
        var publication = new SavedReplay(Path.Combine(root, "fixture.mp4"), Guid.NewGuid());
        stack.PresentFromRecorder(client,
            new("Replay saved", "Saved 2 s.", NotificationKind.ReplaySaved, 200, publication), null);
        var result = stack.Results.Single();
        Require(result.IsVisible && result.Publication == publication, "The visible result lost its request or file.");
        CheckPassive(result);
        var first = Dismiss(desktop, result.Heading);
        var second = Dismiss(overlay, result.Heading);
        // Exercise the common timer boundary without activating a window or
        // injecting pointer and keyboard input into the live desktop.
        result.Interact(first, true);
        result.Interact(second, true);
        result.Interact(first, false);
        await Task.Delay(450);
        Require(result.IsVisible && result.HasNotice, "Leaving one surface dismissed the other surface's result.");
        result.Interact(second, false);
        await Task.Delay(600);
        Require(!result.IsVisible && !result.HasNotice && result.Publication == null && stack.Problem.IsVisible,
            "The released result kept actions, failed to expire or hid the independent storage hold.");
        // A screenshot hides the stack. It cannot grant each queued
        // result another full lifetime or consume time while hidden.
        stack.PresentFromRecorder(client,
            new("Replay saved", "Saved 2 s.", NotificationKind.ReplaySaved, 1200, publication), null);
        for (int i = 0; i < 2; i++)
        {
            await Task.Delay(400);
            stack.HideForScreenshot();
            await Task.Delay(300);
            Require(!result.IsVisible && result.HasNotice, "Hidden time consumed the saved result.");
            stack.Observe(true, false, null, "Still held", "third-hold");
            Require(result.IsVisible && result.HasNotice && stack.Problem.IsVisible,
                "A suspended result or storage hold did not return.");
        }
        await Task.Delay(800);
        Require(!result.HasNotice && !result.IsVisible && stack.Problem.IsVisible,
            "Repeated screenshot preparation reset the entire saved lifetime.");
        stack.PresentFromRecorder(client,
            new("Replay not saved", "Controlled failure.", NotificationKind.ReplayFailed, 150), null);
        await Task.Delay(450);
        Require(result.IsVisible && result.HasNotice && result.Publication == null,
            "A failed outcome expired or inherited another outcome's path.");
        Dismiss(overlay, result.Heading).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!result.IsVisible && !result.HasNotice && stack.Problem.IsVisible,
            "A failure or the separate hold ignored its dismissal policy.");
    }

    internal static void CheckPassive(NoticeWindow notice)
    {
        nint handle = notice.TryGetPlatformHandle().Handle;
        const long required = 0x080800A0;
        Require((WindowStyles.Get(handle, -20).ToInt64() & required) == required &&
            !notice.ShowActivated && !notice.IsHitTestVisible && notice.Topmost &&
            !notice.GetLogicalDescendants().OfType<Button>().Any(), "Notice can take activation or input.");
        Require(GetLayeredWindowAttributes(handle, out _, out byte opacity, out uint flags) &&
            (flags & 2) != 0 && opacity == 255, "Layered notice has no visible native alpha.");
    }

    static async Task CheckTargetAsync(StorageNoticeStack stack)
    {
        var foreground = Native.GetForegroundWindow();
        Require(foreground != 0, "No foreground window for focus check.");
        const string reason = "Test only · Restore the selected window to resume.";
        void Observe(bool screenshot)
        {
            stack.ObserveTarget(CapturePhase.TargetMinimized, reason, false, screenshot, null);
            stack.Observe(false, screenshot, null);
        }
        Observe(true);
        stack.Present("Screenshot not saved", "Test only · No screenshot was taken.", NotificationKind.Warning, 6000, null);
        Require(!stack.Target.IsVisible && !stack.Transient.IsVisible, "A notice escaped screenshot preparation.");
        Observe(false);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 4600)
        {
            await Task.Delay(50);
            Require(Native.GetForegroundWindow() == foreground, "Foreground changed during the notice check.");
            Observe(false);
            if (clock.ElapsedMilliseconds < 3900)
            {
                Require(stack.Target.IsVisible && stack.Target.Opacity == 1 && stack.Transient.IsVisible &&
                    stack.Transient.Position.Y >= stack.Target.Position.Y + stack.Target.Height * stack.Target.RenderScaling, "Loss and result did not remain visible together.");
            }
            CheckPassive(stack.Target);
        }
        Require(!stack.Target.IsVisible && stack.Target.HasNotice && stack.Transient.IsVisible,
            "The passive warning did not expire independently of the problem and result.");
        Observe(true);
        Observe(false);
        Require(!stack.Target.IsVisible, "Screenshot restoration revived an expired card.");
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, false, null);
        Require(!stack.Target.HasNotice, "Recovery left a stale action.");
        stack.Present("Replay saved", "Test only · Saved.", NotificationKind.Success, 4000, null);
        stack.ObserveTarget(CapturePhase.TargetMinimized, reason, false, false, null, warning: s_untaggedWarning);
        Require(stack.Target.IsVisible, "A new minimize lost its warning.");
        int dismissals = 0;
        stack.Target.Dismissed += () => dismissals++;
        stack.ObserveTarget(CapturePhase.Starting, "Restoring", false, false, null);
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, false, null);
        Require(dismissals == 0 && stack.Target.IsVisible && !stack.Target.KeepInActions &&
            stack.Target.Heading == "Selected window was unavailable" &&
            stack.Transient.IsVisible && stack.Transient.Heading == "Replay saved",
            "Fast restore hid a warning, left stale instructions or displaced the Save result.");
        stack.Target.Dismiss();
        // A command reply can show a minimize before a single poll brings
        // both its event and the subsequent probe error after recovery.
        var minimize = Guid.NewGuid();
        stack.ObserveTarget(CapturePhase.TargetMinimized, reason, false, false, null,
            recoveryWarningId: minimize);
        int updates = 0;
        void CountChange() => updates++;
        stack.Target.PresentationChanged += CountChange;
        stack.ObserveTarget(CapturePhase.Starting, "Restoring", false, false, null,
            s_untaggedWarning with { WindowLoss = true, WarningId = minimize });
        stack.ObserveTarget(CapturePhase.Starting, "Restoring", false, false, null, s_untaggedWarning);
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, false, null);
        stack.Target.PresentationChanged -= CountChange;
        Require(stack.Target.IsVisible && stack.IsWindowWarning && !stack.Target.KeepInActions && updates == 1 &&
            stack.Target.Heading == "Selected window was unavailable" &&
            stack.Transient.IsVisible && stack.Transient.Heading == "Replay saved",
            "A delayed minimize followed by a generic retry displaced an open window warning or Save.");
        stack.Target.Dismiss();
        await CheckSuspendedRestoreAsync(stack, reason);
        var id = Guid.NewGuid();
        stack.ObserveTarget(CapturePhase.WaitingForTarget, "Test only · Video stopped.", false, true, null,
            recoveryWarningId: id);
        stack.ObserveTarget(CapturePhase.Starting, "Restarting.", false, true, null,
            s_untaggedWarning with { WindowLoss = true, WarningId = id });
        Require(!stack.Target.IsVisible, "A waiting warning escaped screenshot preparation.");
        stack.Observe(false, false, null);
        Require(stack.Target.IsVisible && stack.IsWindowWarning && !stack.Target.KeepInActions &&
            stack.Target.Heading == "Selected window was unavailable" && Native.GetForegroundWindow() == foreground,
            "The confirmed window warning was lost during screenshot restoration.");
    }

    static async Task CheckSuspendedRestoreAsync(StorageNoticeStack stack, string reason)
    {
        stack.ObserveTarget(CapturePhase.TargetMinimized, reason, false, true, null,
            recoveryWarningId: Guid.NewGuid());
        // Fit a second expiry inside the native check. The first card above
        // exercises the full production duration.
        stack.Target.Prepare(stack.Target.Heading, reason, NotificationKind.Warning, 1200);
        stack.Observe(false, false, null);
        await Task.Delay(750);
        Require(stack.Target.IsVisible, "The minimized warning expired before the screenshot.");
        stack.HideForScreenshot();
        stack.ObserveTarget(CapturePhase.Starting, "Restoring", false, true, null);
        Require(!stack.Target.IsVisible && stack.IsWindowWarning && !stack.Target.KeepInActions &&
            stack.Target.Heading == "Selected window was unavailable",
            "A quick restore during a screenshot exposed a warning or left obsolete advice.");
        stack.Observe(false, false, null);
        Require(stack.Target.IsVisible, "A screenshot lost the interrupted window warning.");
        await Task.Delay(950);
        Require(!stack.Target.IsVisible && !stack.Target.HasNotice,
            "A quick restore during a screenshot restarted the warning timer.");
    }

    static async Task CheckTargetRestoreAsync(StorageNoticeStack stack, string root, bool replace)
    {
        var foreground = Native.GetForegroundWindow();
        var selection = Guid.NewGuid();
        var scope = Guid.NewGuid();
        var posted = new Queue<Action>();
        string operation = null;
        WorkerStatus Snapshot(int revision, bool screenshot) => new()
        {
            Instance = "restore-after-apply",
            Config = new Settings { CaptureMode = "window" },
            Phase = CapturePhase.TargetMinimized,
            State = "Test only · Restore the selected window to resume.",
            Revision = revision,
            TargetSelection = selection,
            WarningScope = scope,
            ScreenshotInProgress = screenshot
        };
        const string LostReply = "Controlled Apply failure.";
        WorkerRecorder receiver = null;
        using var client = new WorkerRecorder(Snapshot(1, true), request =>
        {
            operation = request.OperationId;
            receiver.Reconnect(() => new WorkerReply { Status = Snapshot(3, false) });
            throw new IOException(LostReply);
        }, root, posted.Enqueue);
        receiver = client;
        client.Changed += () =>
        {
            stack.ObserveSource(client, null);
            stack.Observe(false, client.ScreenshotInProgress, null);
        };
        client.Update(Snapshot(2, true));
        stack.Present("Replay saved", "Test only · Saved.", NotificationKind.Success, 4000, null);
        Require(stack.Target.HasNotice && !stack.Target.IsVisible && !stack.Transient.IsVisible,
            "The screenshot did not defer both notices.");
        try
        {
            await client.ApplyAsync(new Settings { CaptureMode = "window", SaveKey = 119 }, false);
            throw new IOException("An unconfirmed change appeared successful.");
        }
        catch (IOException error) when (error.Message == LostReply)
        {
            posted.Dequeue()();
        }
        Require(!stack.Target.IsVisible && stack.Transient.IsVisible && !client.CaptureModeKnown,
            "Ending a screenshot restored unverified advice or hid an unrelated Save.");
        client.Update(Snapshot(4, true));
        client.Update(Snapshot(5, false));
        Require(!stack.Target.IsVisible && stack.Transient.IsVisible, "A second screenshot bypassed confirmation.");
        if (replace)
        {
            scope = Guid.NewGuid();
        }
        var fresh = Snapshot(6, false);
        if (replace)
        {
            fresh.Phase = CapturePhase.Buffering;
            fresh.State = "Buffering";
        }
        client.Update(fresh, operation);
        Require(stack.Target.IsVisible == !replace && stack.Target.HasNotice == !replace &&
            stack.Transient.IsVisible && !client.CaptureModeKnown, "The confirmed source did not own its warning.");
        stack.Target.Dismiss();
        client.Update(fresh, operation);
        Require(!stack.Target.HasNotice && Native.GetForegroundWindow() == foreground,
            "Confirmation revived a dismissed warning or changed focus.");
    }

    static void CheckIndexedDisplay()
    {
        int lookups = 0;
        var foreground = Native.GetForegroundWindow();
        var monitor = Native.WindowMonitor(foreground);
        string expected = System.Windows.Forms.Screen.FromHandle(foreground).DeviceName;
        var display = new IndexedNotificationDisplay(index =>
        {
            Require(index == (lookups < 4 ? 3 : 1), "The selected output changed during retry.");
            lookups++;
            return lookups switch
            {
                1 => IntPtr.Zero,
                2 => new IntPtr(-1),
                _ => monitor
            };
        });
        Require(display.Read(3, 1000) == null && display.Read(3, 1499) == null && lookups == 1,
            "A missing output was guessed or enumerated on every poll.");
        Require(display.Read(3, 1500) == null && display.Read(3, 1999) == null && lookups == 2,
            "An unusable monitor handle prevented a bounded retry.");
        Require(display.Read(3, 2000) == expected && display.Read(3, 3000) == expected && lookups == 3,
            "The original output did not recover without another display event.");
        display.Invalidate();
        Require(display.Read(3, 3001) == expected && lookups == 4, "A new topology reused the previous binding.");
        Require(display.Read(1, 3002) == expected && lookups == 5, "A new index reused the previous binding.");
    }

    static void CheckNotificationDisplay(string root)
    {
        static string DeviceName(PixelRect bounds) => System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)).DeviceName;

        using var notices = new StorageNoticeStack();
        var foreground = Native.DisplayBounds(Native.GetForegroundWindow());
        var screens = notices.Transient.Screens;
        var primary = screens.Primary ?? screens.All.First();
        var source = screens.All.FirstOrDefault(screen =>
            screen.Bounds.X != foreground.Left || screen.Bounds.Y != foreground.Top) ?? primary;
        var bounds = source.Bounds;
        var wire = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Config = new Settings { CaptureMode = "window" },
            Phase = CapturePhase.Buffering,
            Ready = true,
            NotificationDisplayName = DeviceName(bounds)
        }, WorkerProtocol.Json);
        var status = JsonSerializer.Deserialize<WorkerStatus>(wire, WorkerProtocol.Json);
        using var client = new WorkerRecorder(status.ForClient(), _ => throw new IOException("Unexpected action."), root);
        notices.ObserveSource(client, null);
        notices.Reposition(null, notices.Transient);
        var card = notices.Transient;
        Require(!card.IsVisible && card.Position.X == bounds.Right - (int)(card.Width * source.Scaling) &&
            card.Position.Y >= bounds.Y && card.Position.Y < bounds.Bottom,
            "A notification followed keyboard focus instead of the capture display.");

        // Deliver an outcome before Changed, keep all surfaces hidden, then lay them
        // out as a set as the recorder moves. No notice should require a new event.
        status.Ready = false;
        status.Phase = CapturePhase.TargetMinimized;
        status.State = "Restore the selected window.";
        status.ScreenshotInProgress = true;
        var saved = new SavedReplay(Path.Combine(root, "notice-display.mp4"), Guid.NewGuid());
        client.Update(status.ForClient());
        notices.PresentFromRecorder(client, new("Replay saved", "Saved.", NotificationKind.ReplaySaved, 5000, saved), null);
        notices.ObserveSource(client, null);
        notices.Observe(true, true, null, "Storage unavailable.");
        notices.Present("Information", "Check display.", NotificationKind.Info, 3000, null);

        void CheckStack(Avalonia.Platform.Screen expected)
        {
            Require(notices.FullscreenDisplay == FullscreenNotice.DisplayId(status.NotificationDisplayName),
                "A pending fullscreen warning retained the previous display.");
            notices.Reposition(null, restoring: true);
            foreach (var notice in new[] { notices.Problem, notices.Target, notices.Transient, notices.Results.Single() })
            {
                Require(notice.HasNotice && !notice.IsVisible &&
                    notice.Position.X >= expected.Bounds.X && notice.Position.X < expected.Bounds.Right &&
                    notice.Position.Y >= expected.Bounds.Y && notice.Position.Y < expected.Bounds.Bottom,
                    "Hidden notice stack was split across displays.");
            }
        }

        CheckStack(source);
        foreach (var screen in screens.All)
        {
            status.Revision++;
            status.NotificationDisplayName = DeviceName(screen.Bounds);
            client.Update(status.ForClient());
            notices.ObserveSource(client, null);
            CheckStack(screen);
        }
        // The layout stays on the primary display when the destination
        // becomes unknown. A pending passive copy must lose its destination.
        status.Revision++;
        status.NotificationDisplayName = DeviceName(primary.Bounds);
        client.Update(status.ForClient());
        notices.ObserveSource(client, null);
        CheckStack(primary);
        Require(notices.FullscreenDisplay.HasValue, "No display identity for the primary screen.");
        status.Revision++;
        status.NotificationDisplayName = "unplugged display";
        client.Update(status.ForClient());
        notices.ObserveSource(client, null);
        CheckStack(primary);
        status.Revision++;
        status.TargetSelection = Guid.NewGuid();
        status.Phase = CapturePhase.Buffering;
        status.Ready = true;
        client.Update(status.ForClient());
        notices.ObserveSource(client, null);
        Require(!notices.Target.HasNotice && notices.Results.Single().Publication == saved,
            "A new selection inherited a warning or lost the earlier Save.");
        status.Revision++;
        status.Ready = false;
        status.NotificationDisplayName = null;
        status.Config.CaptureMode = "monitor";
        status.Paused = true;
        status.Phase = CapturePhase.Paused;
        client.Update(status.ForClient());
        notices.PresentFromRecorder(client,
            new("Recording paused", "Paused.", NotificationKind.ReplayPaused, 5000), null);
        notices.Reposition(null, restoring: true);
        Require(notices.RecordingChange.HasNotice && !notices.RecordingChange.IsVisible &&
            primary.Bounds.Contains(notices.RecordingChange.Position), "Missing display must leave a reachable pause notice.");
    }

    internal static async Task CheckHiddenAsync(string root)
    {
        CheckIndexedDisplay();
        CheckNotificationDisplay(root);
        CaptureVisibility.Configure(new Settings { CaptureMode = "window" });
        double first = NoticeWindow.StackY(720 / 2, 300, 0);
        double second = NoticeWindow.StackY(720 / 2, 300, 156);
        Require(first == 60 && second == first + 144 + 12 && second + 144 == 360 &&
            NoticeWindow.StackY(1080, 300, 0) == 105, "High-DPI stack overlapped or clipped a card.");
        using var stack = new StorageNoticeStack();
        foreach (var notice in new[] { stack.Problem, stack.Target, stack.Transient })
        {
            Require(!notice.IsVisible, "Offline check requires hidden windows.");
            CheckPassive(notice);
            notice.CanResize = true;
            notice.CanResize = false;
            CheckPassive(notice);
            Require((WindowStyles.Get(notice.TryGetPlatformHandle().Handle, -16).ToInt64() & 0x10000000) == 0,
                "Style recalculation made the hidden window visible.");
        }
        var problem = stack.Problem;
        using var client = new WorkerRecorder(new WorkerStatus { Config = new Settings(), ProfileStatus = new ProfileStatus { ExistingProfile = true }, Metrics = new RecorderMetrics() }, _ => throw new IOException("Unexpected action."), root);
        var desktop = new SettingsPanel(client);
        var overlay = new OverlayPanel(client, () => { }, () => { });
        desktop.Notices.Attach(stack);
        overlay.Notices.Attach(stack);
        stack.HideForScreenshot();
        stack.Observe(true, true, null, "Storage is unavailable. Check storage, then resume recording explicitly.", "hold");
        stack.Present("Replay saved", "A replay finished during screenshot preparation.", NotificationKind.Success, 4000, null);
        Require(!problem.IsVisible && !stack.Transient.IsVisible, "A notice escaped screenshot preparation.");
        var content = (Control)problem.Content;
        var size = new Size(problem.Width, problem.Height);
        content.Measure(size);
        content.Arrange(new Rect(size));
        using var image = new RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height));
        image.Render(content);
        image.Save(Path.Combine(root, "passive-notice.png"), PngBitmapEncoderOptions.Default);
        Require(!problem.IsVisible, "Offscreen render exposed the notification.");
        Require(desktop.Notices.IsVisible && overlay.Notices.IsVisible, "Missing desktop or overlay notice actions.");
        var host = new Window { Content = overlay, ShowInTaskbar = false };
        try
        {
            void Prepare(Control control)
            {
                control.ApplyStyling();
                control.ApplyTemplate();
                if (control is Avalonia.Controls.Presenters.ContentPresenter presenter)
                {
                    presenter.UpdateChild();
                }
                foreach (var child in control.GetVisualChildren().OfType<Control>())
                {
                    Prepare(child);
                }
            }
            Prepare(host);
            overlay.Measure(new Size(440, 900));
            overlay.Arrange(new Rect(0, 0, 440, 900));
            var button = Dismiss(overlay.Notices, "Replay recording paused for storage");
            var icon = (Control)button.Content;
            var center = icon.TranslatePoint(new Point(icon.Bounds.Width / 2, icon.Bounds.Height / 2), button);
            Require(button.Bounds.Width == 36 && icon.Bounds.Width > 0 && center.HasValue &&
                Math.Abs(center.Value.X - button.Bounds.Width / 2) < 0.5 &&
                Math.Abs(center.Value.Y - button.Bounds.Height / 2) < 0.5, "Overlay dismiss icon not centered.");
            using var controls = new RenderTargetBitmap(new PixelSize(440, 900));
            controls.Render(overlay);
            controls.Save(Path.Combine(root, "notice-actions.png"), PngBitmapEncoderOptions.Default);
            Require(!host.IsVisible, "Overlay test became visible.");
        }
        finally
        {
            host.Content = null;
            host.Close();
        }
        Dismiss(overlay.Notices, "Replay recording paused for storage").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        stack.Observe(true, true, null, "Still held", "hold");
        Require(!problem.HasNotice && stack.Transient.HasNotice, "Dismissal cleared a save or resurrected a dismissed hold.");
        Dismiss(desktop.Notices, "Replay saved").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!desktop.Notices.IsVisible && !overlay.Notices.IsVisible, "Desktop dismissal left stale actions.");
        stack.Observe(true, true, null, "New hold", "different");
        Require(problem.HasNotice && !problem.IsVisible, "New hold was lost or shown during screenshot preparation.");
        const string loss = "Application unavailable. Restore the selected window to resume.";
        stack.ObserveTarget(CapturePhase.TargetMinimized, loss, false, true, null);
        stack.Present("Screenshot not saved", "The window changed.", NotificationKind.Warning, 6000, null);
        Require(stack.Target.HasNotice && stack.Target.Heading == "Selected window minimized" &&
            stack.Transient.Heading == "Screenshot not saved" && problem.HasNotice &&
            !stack.Target.IsVisible && !stack.Transient.IsVisible && !problem.IsVisible,
            "Screenshot result replaced a loss or exposed a card during preparation.");
        Dismiss(desktop.Notices, "Selected window minimized").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        stack.ObserveTarget(CapturePhase.TargetMinimized, loss, false, true, null);
        Require(!stack.Target.HasNotice && problem.HasNotice && stack.Transient.HasNotice,
            "Polling undid target dismissal or cleared another notice.");
        stack.ObserveTarget(CapturePhase.TargetMinimized, loss, false, true, null, warning: s_untaggedWarning);
        Require(stack.Target.HasNotice && !stack.Target.IsVisible && stack.Target.KeepInActions,
            "Another minimize between polls was suppressed or appeared during screenshot preparation.");
        int refreshed = 0;
        stack.Target.PresentationChanged += () => refreshed++;
        stack.ObserveTarget(CapturePhase.TargetMinimized, loss, false, true, null, warning: s_untaggedWarning);
        stack.ObserveTarget(CapturePhase.TargetMinimized, loss, false, true, null);
        Require(refreshed == 1 && !stack.Target.IsVisible, "A new minimize did not refresh the pending card exactly once.");
        stack.ObserveTarget(CapturePhase.WaitingForTarget, "Multiple matches", false, true, null);
        stack.Target.Dismiss();
        stack.ObserveTarget(CapturePhase.WaitingForTarget, "Video stopped", false, true, null);
        Require(stack.Target.HasNotice, "A new waiting reason was suppressed.");
        stack.ObserveTarget(CapturePhase.WaitingForTarget, "Video stopped", true, true, null);
        Require(!stack.Target.HasNotice, "Paused capture left a stale warning.");
        stack.ObserveTarget(CapturePhase.TargetClosed, "Select another window.", false, true, null);
        Require(stack.Target.HasNotice && !stack.Target.IsVisible, "Attach missed an unavailable target.");
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, true, null);
        Require(stack.Target.Heading == "Selected window was unavailable" && !stack.Target.KeepInActions,
            "Recovery left stale instructions or lost a brief interruption.");
        stack.Target.Dismiss();
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, true, null, s_untaggedWarning);
        Require(stack.Target.HasNotice && !stack.Target.IsVisible && !stack.Target.KeepInActions &&
            stack.Target.Heading == "Recording was interrupted",
            "A loss and recovery in one worker batch was dropped or falsely attributed to the window.");
        await CheckDisplayBatchAsync(stack, root, desktop.Notices);
        CheckEndedWindowLoss(root);
        CheckReadyBeforeLoss(stack, root);
        CheckPairedNotices(root, resume: true, dismissSave: true);
        CheckPairedNotices(root, resume: true, dismissSave: false);
        CheckPairedNotices(root, resume: false, dismissSave: true);
        CheckPairedNotices(root, resume: false, dismissSave: false);
        CheckFixtureNotices(root);
        CheckResultBurst(root);
        CheckPersistentFailures(root);
        CheckQueuedNotice(root);
        var failures = new List<string>();
        CheckWrappedCards(root, failures);
        await CheckWindowApplyAsync(root, failures, replaceEngine: true);
        await CheckWindowApplyAsync(root, failures, replaceEngine: false);
        foreach (bool reattach in new[] { false, true })
        {
            foreach (bool pollFailedFirst in new[] { true, false })
            {
                await CheckReconnectDuringApplyAsync(root, failures, replaceEngine: false, pollFailedFirst, reattach);
                await CheckReconnectDuringApplyAsync(root, failures, replaceEngine: true, pollFailedFirst, reattach);
            }
        }
        CheckDeferredWindowLoss(root, failures);
        CheckLossOrder(root, CapturePhase.Starting, failures);
        CheckLossOrder(root, CapturePhase.Buffering, failures);
        CheckLossOrder(root, CapturePhase.TargetMinimized, failures);
        CheckLossOrder(root, CapturePhase.WaitingForTarget, failures);
        CheckLossOrder(root, CapturePhase.TargetClosed, failures);
        CheckLossOrder(root, CapturePhase.Recovering, failures);
        CheckRepeatedLoss(root, CapturePhase.Recovering, failures);
        CheckRepeatedLoss(root, CapturePhase.TargetMinimized, failures);
        CheckSavedActions(root, failures);
        await CheckWaitingForVideoAsync(root, failures);
        CheckStalledVideoFeedback(root);
        Require(failures.Count == 0, string.Join(" ", failures));
    }

    static void CheckFixtureNotices(string root)
    {
        using var stack = new StorageNoticeStack();
        stack.HideForScreenshot();
        var result = ReplayNoticeChecks.PresentWarmup(stack, root);
        NoticeFixture.PresentStart(stack, root, _ => { });
        Require(result.HasNotice && !result.IsVisible && result.Detail.Contains("1.25 s of 1800 s") &&
            result.GetLogicalDescendants().OfType<TextBlock>().Any(label => label.Text == "✓"),
            "The warm-up fixture did not use the success card or lost the available interval.");
        Require(stack.RecordingChange.HasNotice && !stack.RecordingChange.IsVisible &&
            stack.RecordingChange.Heading == "Starting replay recording" && !stack.Transient.HasNotice,
            "The start fixture missed its recording change card or overwrote the result.");
    }

    static Button Dismiss(NoticeActions actions, string title) => actions.GetLogicalDescendants().OfType<Button>()
        .Single(button => button.Parent is Grid { IsVisible: true } &&
            AutomationProperties.GetName(button) == "Dismiss " + title);

    static RecorderNotifications RecordNotices(List<WorkerEvent> events) =>
        new(item =>
        {
            var notice = WorkerEvent.Notice(item);
            notice.Sequence = events.Count + 1;
            events.Add(notice);
        });

    static WorkerRecorder CreateNoticeClient(string instance, Settings config, string root, StorageNoticeStack stack)
    {
        var client = new WorkerRecorder(new WorkerStatus { Instance = instance, Config = config },
            _ => throw new IOException("Unexpected action."), root);
        client.Notification += item => stack.PresentFromRecorder(client, item, null);
        return client;
    }

    static WorkerRecorder ObserveNoticeClient(string instance, Settings config, string root, StorageNoticeStack stack)
    {
        var client = CreateNoticeClient(instance, config, root, stack);
        client.Changed += () => stack.ObserveSource(client, null);
        return client;
    }

    static void CheckEndedWindowLoss(string root)
    {
        const string Instance = "ended-window-loss";
        var config = new Settings { CaptureMode = "window" };
        using var stack = new StorageNoticeStack();
        using var client = ObserveNoticeClient(Instance, config, root, stack);
        var events = new List<WorkerEvent>();
        var notices = RecordNotices(events);
        Guid selection = Guid.NewGuid();
        void Return(int revision) => client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = revision, Config = config, Phase = CapturePhase.Buffering,
            State = "Buffering", Ready = true, ScreenshotInProgress = true, TargetSelection = selection,
            Events = events.ToArray()
        }.ForClient());

        notices.CaptureChanged(CapturePhase.TargetMinimized, "Restore", false, false, config, true);
        Return(1);
        Require(stack.IsWindowWarning && stack.Target.HasNotice &&
            stack.Target.Heading == "Selected window was unavailable" &&
            !stack.Target.KeepInActions && !stack.Target.IsVisible,
            "A confirmed earlier window loss lost its source or escaped screenshot exclusion.");
        selection = Guid.NewGuid();
        Return(2);
        Require(!stack.IsWindowWarning && !stack.Target.HasNotice, "An earlier selection retained a fullscreen request.");
        notices.CaptureChanged(CapturePhase.Recovering, "Encoder", false, false, config, true);
        Return(3);
        Require(!stack.IsWindowWarning && stack.Target.HasNotice && stack.Target.Heading == "Recording was interrupted",
            "A generic failure claimed window loss.");
    }

    static readonly RecorderNotice s_untaggedWarning =
        new("Recording was interrupted", "Interrupted", NotificationKind.TargetWarning, 4000);

    static void CheckWrappedCards(string root, List<string> failures)
    {
        using var stack = new StorageNoticeStack();
        stack.HideForScreenshot();
        stack.ObserveTarget(CapturePhase.WaitingForTarget, "Lost", false, true, null);
        stack.Present("Information", "Info", NotificationKind.Info, 3000, null);
        using var client = CreateNoticeClient("wrap", new Settings(), root, stack);
        for (int i = 0; i < 3; i++)
        {
            stack.PresentFromRecorder(client, new("Replay saved", "Saved.", NotificationKind.ReplaySaved, 5000,
                new SavedReplay(Path.Combine(root, $"saved-{i}.mp4"), Guid.NewGuid())), null);
        }
        Require(stack.Results.Count == 3 && stack.Transient.HasNotice && stack.Target.HasNotice,
            "The wrapped notice fixture lost an outcome.");
        var area = new Avalonia.PixelRect(0, 0, 1600, 900);
        stack.PlaceCards(area, 1, null, restoring: true);
        Require(stack.HasRoomForFullscreenNotice && stack.Results[^1].Position.X == stack.Target.Position.X,
            "The ordinary column lost space for the passive notice.");
        stack.PlaceCards(area, 2, null, restoring: true);
        if (stack.HasRoomForFullscreenNotice || stack.Results[^1].Position.X >= stack.Target.Position.X)
        {
            failures.Add("The fullscreen copy could cover a wrapped Save result.");
        }
        stack.PlaceCards(area, 1, null, restoring: true);
        Require(stack.HasRoomForFullscreenNotice && stack.FirstVisible == null, "Reflow changed visibility.");
    }

    static async Task CheckWindowApplyAsync(string root, List<string> failures, bool replaceEngine)
    {
        const string Instance = "apply-window";
        var firstLoss = Guid.NewGuid();
        var config = new Settings { CaptureMode = "window" };
        var selection = Guid.NewGuid();
        var scope = Guid.NewGuid();
        var saved = new SavedReplay(Path.Combine(root, "completed.mp4"), Guid.NewGuid());
        using var stack = new StorageNoticeStack();
        WorkerRecorder receiver = null;
        WorkerStatus State(int revision) => new()
        {
            Instance = Instance, Revision = revision, Config = config, Phase = CapturePhase.Starting,
            State = "Starting", TargetSelection = selection, WarningScope = scope, ScreenshotInProgress = true
        };
        using var client = new WorkerRecorder(State(1), request =>
        {
            var poll = State(2);
            var events = new List<WorkerEvent>();
            var notices = RecordNotices(events);
            notices.ReportInterruption(new SourceInterruption(firstLoss, WindowLoss: true));
            notices.ReportInterruption();
            poll.Events = events.ToArray();
            receiver.Update(poll);
            Require(receiver.Applying && !stack.Target.HasNotice, "A pending warning escaped Apply.");
            if (replaceEngine)
            {
                scope = Guid.NewGuid();
            }
            var done = State(3);
            done.Config = request.Settings;
            done.CompletedApply = request.OperationId;
            return Task.FromResult(new WorkerReply { Status = done });
        }, root);
        receiver = client;
        client.Changed += () => stack.ObserveSource(client, null);
        client.Notification += item => stack.PresentFromRecorder(client, item, null);
        stack.PresentFromRecorder(client, new("Replay saved", "Saved.", NotificationKind.ReplaySaved, 5000, saved), null);
        var draft = new Settings { CaptureMode = "window" };
        if (replaceEngine)
        {
            draft.FramesPerSecond = 30;
        }
        else
        {
            var prior = State(1);
            prior.Phase = CapturePhase.TargetMinimized;
            prior.RecoveryWarningId = firstLoss;
            client.Update(prior);
            Require(stack.Target.HasNotice, "Missing status-only minimize before Apply.");
            stack.Target.Dismiss();
            draft.SaveKey = 119;
        }
        await client.ApplyAsync(draft, false);
        if (client.Applying || stack.Results.Single().Publication != saved)
        {
            failures.Add("Apply failed to complete or lost a Save.");
        }
        if (replaceEngine && stack.Target.HasNotice)
        {
            failures.Add("A same-window engine replacement kept retired advice.");
        }
        if (!replaceEngine && (!stack.Target.HasNotice || stack.Target.Heading != "Recording was interrupted"))
        {
            failures.Add("A delayed duplicate hid a new interruption through a shortcut change.");
        }
    }

    static async Task CheckReconnectDuringApplyAsync(string root, List<string> failures,
        bool replaceEngine, bool pollFailedFirst, bool reattach)
    {
        var posted = new Queue<Action>();
        const string Instance = "reconnect-during-apply";
        string operation = null;
        const string Disconnected = "Connection lost during Apply.";
        var selection = Guid.NewGuid();
        var scope = Guid.NewGuid();
        var config = new Settings { CaptureMode = "window" };
        using var stack = new StorageNoticeStack();
        WorkerStatus State(int revision, CapturePhase phase) => new()
        {
            Instance = Instance, Config = config, Phase = phase, State = phase.ToString(), Revision = revision,
            TargetSelection = selection, WarningScope = scope, ScreenshotInProgress = true
        };
        WorkerRecorder receiver = null;
        using var client = new WorkerRecorder(State(1, CapturePhase.Buffering), request =>
        {
            var pending = State(2, CapturePhase.Buffering);
            var events = new List<WorkerEvent>();
            RecordNotices(events).ReportInterruption(new SourceInterruption(Guid.NewGuid(), WindowLoss: true));
            pending.Events = events.ToArray();
            receiver.Update(pending);
            operation = request.OperationId;
            Require(receiver.Applying && !stack.Target.HasNotice, "A notice escaped an unconfirmed Apply.");
            if (pollFailedFirst)
            {
                receiver.Update(State(3, CapturePhase.Reconnecting));
            }
            if (reattach)
            {
                receiver.Reconnect(() => new WorkerReply { Status = State(4, CapturePhase.Buffering) });
            }
            throw new IOException(Disconnected);
        }, root, posted.Enqueue);
        receiver = client;
        client.Changed += () => stack.ObserveSource(client, null);
        client.Notification += item => stack.PresentFromRecorder(client, item, null);
        try
        {
            await client.ApplyAsync(new Settings { CaptureMode = "window", SaveKey = 119 }, false);
            throw new IOException("An unconfirmed change appeared successful.");
        }
        catch (IOException error) when (error.Message == Disconnected)
        {
            Require(!stack.Target.HasNotice, "A disconnected reply presented unverified advice.");
        }
        // An older poll or command reply can be queued behind the failure.
        if (reattach)
        {
            posted.Dequeue()();
        }
        else
        {
            client.Update(State(4, CapturePhase.Buffering));
        }
        client.Update(State(4, CapturePhase.Buffering), operation);
        Require(!stack.Target.HasNotice, "An old worker status released an unverified warning.");
        if (replaceEngine)
        {
            scope = Guid.NewGuid();
        }
        if (reattach)
        {
            client.Update(State(5, CapturePhase.Reconnecting));
            client.Reconnect(() => new WorkerReply { Status = State(6, CapturePhase.Buffering) });
            posted.Dequeue()();
        }
        else
        {
            client.Update(State(5, CapturePhase.Buffering), operation);
        }
        Require(!client.CaptureModeKnown, "A poll acknowledged a missing Apply completion.");
        if (replaceEngine ? stack.Target.HasNotice : !stack.Target.HasNotice || !stack.IsWindowWarning)
        {
            failures.Add($"Lost or misattributed Apply warning. Reattach={reattach}, poll first={pollFailedFirst}, replaced={replaceEngine}.");
        }
    }

    static void CheckDeferredWindowLoss(string root, List<string> failures)
    {
        const string Instance = "deferred-window-loss";
        var config = new Settings { CaptureMode = "window" };
        using var stack = new StorageNoticeStack();
        using var client = ObserveNoticeClient(Instance, config, root, stack);
        var scope = Guid.NewGuid();
        var selection = Guid.NewGuid();
        var id = Guid.NewGuid();
        var loss = WorkerEvent.Notice(new("Lost", "Video stopped.", NotificationKind.TargetWarning, 4000,
            WindowLoss: true, WarningId: id));
        loss.Sequence = 1;
        void Poll(int revision, CapturePhase phase, Guid? recoveryId, params WorkerEvent[] events) =>
            client.Update(new WorkerStatus
            {
                Instance = Instance, Revision = revision, Config = config, Phase = phase,
                State = "Unavailable.", ScreenshotInProgress = true, TargetSelection = selection,
                WarningScope = scope, RecoveryWarningId = recoveryId, Events = events
            }.ForClient());

        Poll(1, CapturePhase.WaitingForTarget, id);
        Poll(2, CapturePhase.Starting, null, loss);
        if (!stack.IsWindowWarning || stack.Target.Heading != "Selected window was unavailable")
        {
            failures.Add("The delayed duplicate turned the hidden window warning into generic advice.");
        }
        selection = Guid.NewGuid();
        loss.Sequence = 2;
        Poll(3, CapturePhase.Recovering, Guid.NewGuid(), loss);
        Poll(4, CapturePhase.Buffering, null);
        if (!stack.IsWindowWarning || stack.Target.Heading != "Selected window was unavailable" ||
            stack.Target.KeepInActions || stack.FirstVisible != null)
        {
            failures.Add("Returning from an unsuccessful probe lost the deferred window warning.");
        }
        // A confirmed but still hidden interruption can precede both
        // the probe error and the delayed event for that interruption.
        selection = Guid.NewGuid();
        id = Guid.NewGuid();
        Poll(5, CapturePhase.WaitingForTarget, id);
        loss.WarningId = id;
        loss.Sequence = 3;
        var retry = Guid.NewGuid();
        Poll(6, CapturePhase.Recovering, retry, loss);
        Poll(7, CapturePhase.Recovering, retry);
        if (!stack.IsWindowWarning || stack.Target.Heading != "Selected window was unavailable" ||
            stack.Target.Detail != "Unavailable.")
        {
            failures.Add("Probe advice overwrote a hidden confirmed stall.");
        }
        Poll(8, CapturePhase.Starting, null);
        if (!stack.IsWindowWarning || stack.Target.Heading != "Selected window was unavailable" ||
            stack.Target.KeepInActions || stack.FirstVisible != null)
        {
            failures.Add("A stalled window lost its attribution during a deferred retry.");
        }
        selection = Guid.NewGuid();
        Poll(9, CapturePhase.WaitingForTarget, Guid.NewGuid());
        Require(stack.Target.HasNotice && stack.IsWindowWarning, "The new warning was not deferred.");
        scope = Guid.NewGuid();
        Poll(10, CapturePhase.Starting, null);
        if (stack.Target.HasNotice || stack.IsWindowWarning)
        {
            failures.Add("Manual restart exposed a warning from the old attempt.");
        }
    }

    static void CheckLossOrder(string root, CapturePhase phase, List<string> failures)
    {
        const string Instance = "loss-order";
        const string Reason = "Unavailable.";
        var config = new Settings { CaptureMode = "window" };
        using var stack = new StorageNoticeStack();
        using var client = ObserveNoticeClient(Instance, config, root, stack);
        var selection = Guid.NewGuid();
        var id = Guid.NewGuid();
        int revision = 0;
        var notices = new List<WorkerEvent>();
        void Event(Guid warning, bool windowLoss = true)
        {
            var item = WorkerEvent.Notice(new("Lost", Reason, NotificationKind.TargetWarning, 4000,
                WindowLoss: windowLoss, WarningId: warning));
            item.Sequence = notices.Count + 1;
            notices.Add(item);
        }
        void Poll() => client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = ++revision, Config = config, Phase = phase,
            State = Reason, ScreenshotInProgress = true, TargetSelection = selection,
            RecoveryWarningId = id, Events = notices.ToArray()
        }.ForClient());

        if (phase is CapturePhase.Starting or CapturePhase.Buffering)
        {
            // The loss and a later recovery error can both end before one poll.
            Event(Guid.NewGuid());
            Event(id, windowLoss: false);
            Poll();
            if (!stack.IsWindowWarning || stack.Target.Heading != "Selected window was unavailable" ||
                stack.Target.KeepInActions || stack.FirstVisible != null)
            {
                failures.Add("A generic event displaced the window loss at " + phase + ".");
            }
            return;
        }

        // A command reply can show the phase before the event poll.
        Poll();
        Require(stack.Target.HasNotice, "Missing status-only target warning.");
        // A transport timeout on this same instance does not change the
        // source, replace its outage or alter a user dismissal.
        void Reconnect()
        {
            var activePhase = phase;
            phase = CapturePhase.Reconnecting;
            Poll();
            phase = activePhase;
            Poll();
        }
        Reconnect();
        Require(stack.Target.HasNotice, "Reconnect lost an active warning.");
        stack.Target.Dismiss();
        Reconnect();
        if (stack.Target.HasNotice)
        {
            failures.Add("Reconnecting revived a dismissed " + phase + " warning.");
        }
        id = Guid.NewGuid();
        Poll();
        Require(stack.Target.HasNotice, "Reconnect suppressed a new outage.");
        if (phase == CapturePhase.Recovering)
        {
            Event(Guid.NewGuid());
            Poll();
            if (!stack.IsWindowWarning || stack.Target.Detail != Reason)
            {
                failures.Add("Recovery advice lost a confirmed earlier window failure.");
            }
            stack.Target.Dismiss();
            Event(id, windowLoss: false);
            phase = CapturePhase.Buffering;
            Poll();
            if (stack.Target.HasNotice)
            {
                failures.Add("The pending event revived a dismissed recovery notice.");
            }
            Event(Guid.NewGuid(), windowLoss: false);
            Poll();
            if (!stack.Target.HasNotice || stack.IsWindowWarning || stack.Target.Heading != "Recording was interrupted")
            {
                failures.Add("A distinct generic interruption was lost after a dismissal.");
            }
            return;
        }
        stack.Target.Dismiss();
        Event(id);
        Poll();
        if (stack.Target.HasNotice)
        {
            failures.Add("The delayed event reopened the same " + phase + " warning.");
        }
        // A new attempt can fail before Buffering, even without an event in this reply.
        id = Guid.NewGuid();
        Poll();
        if (!stack.Target.HasNotice || stack.FirstVisible != null)
        {
            failures.Add("The new " + phase + " warning was missed without a sampled return.");
        }
        stack.Target.Dismiss();
        Event(id);
        Poll();
        if (stack.Target.HasNotice)
        {
            failures.Add("The second " + phase + " warning appeared twice.");
        }

        // A dismissed window loss cannot supply the cause for a later,
        // unrelated recovery that ends between polls on the same selection.
        var dismissed = phase;
        phase = CapturePhase.Starting;
        Event(Guid.NewGuid(), windowLoss: false);
        Poll();
        if (stack.IsWindowWarning || stack.Target.Heading != "Recording was interrupted" ||
            stack.Target.KeepInActions || stack.FirstVisible != null)
        {
            failures.Add("Dismissed " + dismissed + " was attributed to an unrelated failure.");
        }
        Event(Guid.NewGuid());
        phase = CapturePhase.Buffering;
        Poll();
        if (!stack.IsWindowWarning || stack.Target.Heading != "Selected window was unavailable")
        {
            failures.Add("Dismissal suppressed a new confirmed window loss after " + dismissed + ".");
        }
        // Two status updates can precede both queued events. Remember the
        // earlier dismissal when the UI catches up after the second update.
        phase = dismissed;
        id = Guid.NewGuid();
        Poll();
        stack.Target.Dismiss();
        var prior = id;
        id = Guid.NewGuid();
        phase = CapturePhase.Recovering;
        Poll();
        stack.Target.Dismiss();
        Event(prior);
        Event(id, windowLoss: false);
        phase = CapturePhase.Buffering;
        Poll();
        if (stack.Target.HasNotice)
        {
            failures.Add("Catching up after two dismissals revived " + dismissed + " or a later retry.");
        }
    }

    static void CheckRepeatedLoss(string root, CapturePhase phase, List<string> failures)
    {
        const string Instance = "repeated-loss";
        const string Reason = "Waiting for the selected window.";
        var config = new Settings { CaptureMode = "window" };
        using var stack = new StorageNoticeStack();
        using var client = ObserveNoticeClient(Instance, config, root, stack);
        var events = new List<WorkerEvent>();
        var notices = RecordNotices(events);
        void Poll(int revision) => client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = revision, Config = config, Phase = phase,
            State = Reason, ScreenshotInProgress = true, Events = events.ToArray()
        });

        notices.CaptureChanged(phase, Reason, false, false, config, true);
        Poll(1);
        Require(stack.Target.HasNotice, "Missing first warning.");
        stack.Target.Dismiss();
        Poll(2);
        Require(!stack.Target.HasNotice, "A poll undid dismissal for one outage.");
        notices.CaptureChanged(CapturePhase.Buffering, "Buffering", true, false, config, true);
        notices.CaptureChanged(phase, Reason, false, false, config, true);
        Poll(3);
        if (!stack.Target.HasNotice || stack.Transient.HasNotice || stack.FirstVisible != null)
        {
            failures.Add("Lost the new " + phase + " warning after recovery within one poll.");
        }
        stack.Target.Dismiss();
        Poll(4);
        Require(!stack.Target.HasNotice, "The same second warning appeared twice.");
    }

    static void CheckSavedActions(string root, List<string> failures)
    {
        const string Instance = "saved-pair";
        var config = new Settings();
        using var stack = new StorageNoticeStack();
        using var client = CreateNoticeClient(Instance, config, root, stack);
        var surfaces = new[] { new NoticeActions(client), new NoticeActions(client, () => { }) };
        foreach (var surface in surfaces)
        {
            surface.Attach(stack);
        }
        var events = new List<WorkerEvent>();
        var notices = RecordNotices(events);
        foreach (var name in new[] { "earlier.mp4", "later.mp4" })
        {
            string path = Path.Combine(root, name);
            notices.SaveFinished(path, true, new RecorderMetrics
            {
                LastSaveAfterSourceLoss = ReplaySourceLoss.Window, LastSaveAvailableSeconds = 2
            });
            var published = WorkerEvent.Saved(path, true, null);
            published.Sequence = events.Count + 1;
            events.Add(published);
        }
        notices.SaveFinished("Failed export", false, new RecorderMetrics { ReplaySaveState = "Failed" });
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 1, Config = config, Phase = CapturePhase.Paused,
            Paused = true, ScreenshotInProgress = true, Events = events.ToArray()
        });
        Require(stack.FirstVisible == null && stack.Results.Count == 3, "Missing hidden outcomes.");
        Require(events[0].Duration == 5000 && events[2].Duration == 5000, "Saved lifetime changed.");
        foreach (var surface in surfaces)
        {
            var rows = surface.Children.OfType<Grid>().Where(row => row.IsVisible &&
                row.GetLogicalDescendants().OfType<TextBlock>().Any(label =>
                    label.Text?.Contains("No footage after window loss.") == true)).ToArray();
            Require(rows.Length == 2, "A gap was lost.");
            bool HasFile(Grid row, string name) =>
                row.GetLogicalDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains(name) == true) &&
                new[] { "Open file", "Open folder" }.All(text =>
                    row.GetLogicalDescendants().OfType<Button>().Any(button => Equals(button.Content, text)));
            if (!HasFile(rows[0], "earlier.mp4") || !HasFile(rows[1], "later.mp4"))
            {
                failures.Add("Each Saved result must offer both actions on its own file.");
            }
        }
        if (events[^1].Duration != 0)
        {
            failures.Add("A failed export would expire before dismissal.");
        }

        // A notification can be the last item in a worker batch. Its paired
        // saved event can arrive later, after a result slot has been recycled.
        string queuedPath = Path.Combine(root, "waiting.mp4");
        var id = Guid.NewGuid();
        notices.SaveFinished(queuedPath, true, null, id);
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 2, Config = config, Phase = CapturePhase.Paused,
            Paused = true, ScreenshotInProgress = true, Events = [events[^1]]
        });
        stack.Results[0].Dismiss();
        Require(stack.Results[0].Publication == new SavedReplay(queuedPath, id) &&
            stack.Results[1].Publication?.Path == Path.Combine(root, "later.mp4") &&
            stack.Results[2].Publication == null, "A waiting outcome inherited a path or lost its own request.");
        var confirmation = WorkerEvent.Saved(queuedPath, true, null);
        confirmation.Sequence = events.Count + 1;
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 3, Config = config, Phase = CapturePhase.Paused,
            Paused = true, ScreenshotInProgress = true, Events = [confirmation]
        });
        Require(stack.Results[0].Publication?.RequestId == id && stack.FirstVisible == null,
            "The separate publication callback displaced its result.");
    }

    static async Task CheckWaitingForVideoAsync(string root, List<string> failures)
    {
        const string Instance = "first-frame";
        const string Heading = "Waiting for video";
        using var stack = new StorageNoticeStack();
        using var client = new WorkerRecorder(new WorkerStatus { Instance = Instance },
            _ => throw new IOException("Unexpected action."), root);
        client.Changed += () => stack.ObserveSource(client, null);
        var config = new Settings();
        var actions = new NoticeActions(client);
        actions.Attach(stack);
        var metrics = new RecorderMetrics { BufferedSeconds = 2 };
        var status = new WorkerStatus
        {
            Instance = Instance, Config = config, Phase = CapturePhase.Starting, State = "Starting",
            Metrics = metrics, CanSave = true, ScreenshotInProgress = true
        };
        async Task PollAsync()
        {
            status.Revision++;
            using var wire = new MemoryStream();
            var update = new WorkerReply { Status = status.ForClient() };
            await WorkerProtocol.WriteAsync(wire, update, CancellationToken.None);
            wire.Position = 0;
            var reply = await WorkerProtocol.ReadAsync<WorkerReply>(wire, CancellationToken.None);
            client.Update(reply.Status);
            Require(stack.FirstVisible == null, "A notice escaped screenshot preparation.");
        }
        await PollAsync();
        Require(!stack.RecordingChange.HasNotice, "Normal startup reported a delay.");
        metrics.PendingVideoStartQpc = 100;
        await PollAsync();
        Require(client.Metrics.PendingVideoStartQpc == 100, "The worker message lost the pending launch.");
        Require(stack.RecordingChange.HasNotice && stack.RecordingChange.Heading == Heading &&
            !stack.Target.HasNotice && client.CanSave && !client.Ready,
            "The worker reported no confirmed video but the desktop hid the delay or lost the prior replay.");
        CheckPassive(stack.RecordingChange);
        Dismiss(actions, Heading).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PollAsync();
        Require(!stack.RecordingChange.HasNotice, "A poll undid dismissal for the same attempt.");
        status.Applying = true;
        await PollAsync();
        status.Applying = false;
        await PollAsync();
        if (stack.RecordingChange.HasNotice)
        {
            failures.Add("Applying a shortcut undid dismissal for the same attempt.");
            stack.RecordingChange.Dismiss();
        }
        metrics.PendingVideoStartQpc = 200;
        await PollAsync();
        Require(stack.RecordingChange.HasNotice, "A different producer inherited the old dismissal.");
        metrics.PendingVideoStartQpc = null;
        metrics.EncodedFrames = 1;
        await PollAsync();
        Require(!stack.RecordingChange.HasNotice && !stack.Target.HasNotice && !client.Ready,
            "First progress implied a lost interval or premature readiness.");
        metrics.EncodedFrames = 0;
        metrics.PendingVideoStartQpc = 300;
        await PollAsync();
        status.Phase = CapturePhase.Recovering;
        status.State = "Display unavailable.";
        await PollAsync();
        Require(stack.Target.HasNotice && !stack.RecordingChange.HasNotice,
            "The provisional warning displaced a real loss.");
        stack.Target.Dismiss();
        status.RecoveryWarningId = Guid.NewGuid();
        await PollAsync();
        Require(stack.Target.HasNotice, "The first identified failure with the same wording was hidden.");
        stack.Target.Dismiss();
        status.State = "Translated";
        await PollAsync();
        Require(!stack.Target.HasNotice, "New wording undid dismissal of the same recovery warning.");
        status.RecoveryWarningId = Guid.NewGuid();
        await PollAsync();
        Require(stack.Target.HasNotice, "An independent failure with identical wording was suppressed.");
        stack.Target.Dismiss();
        await PollAsync();
        Require(!stack.Target.HasNotice, "The second failure appeared twice.");
        status.RecoveryWarningId = null;
        await PollAsync();
        Require(stack.Target.HasNotice, "The expired repair advice hid the next unlabelled interruption.");
        status.Paused = true;
        status.Phase = CapturePhase.Paused;
        await PollAsync();
        Require(!stack.RecordingChange.HasNotice && !stack.Target.HasNotice, "Pause kept stale video warnings.");
        status.Paused = false;
        status.Phase = CapturePhase.Starting;
        metrics.ReplayStorageSafetyHeld = true;
        await PollAsync();
        Require(!stack.RecordingChange.HasNotice && !client.CanSave, "A hold looked like ordinary delayed video.");
    }

    sealed class VideoNoticeClock : TimeProvider
    {
        long _milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _milliseconds;
        internal void Advance(int milliseconds) => _milliseconds += milliseconds;
    }

    static void CheckStalledVideoFeedback(string root)
    {
        const string Instance = "stalled-video";
        const string Heading = "Video updates delayed";
        var config = new Settings { CaptureMode = "window" };
        var clock = new VideoNoticeClock();
        using var stack = new StorageNoticeStack(clock);
        using var client = CreateNoticeClient(Instance, config, root, stack);
        var actions = new NoticeActions(client);
        actions.Attach(stack);
        client.Changed += () => stack.ObserveSource(client, null);
        var clockOffset = TimeSpan.Zero;
        int revision = 0;
        void Poll(long frames, int pid = 7, bool applying = false, CapturePhase phase = CapturePhase.Buffering)
        {
            client.Update(new WorkerStatus
            {
                Instance = Instance,
                Revision = ++revision,
                Config = config,
                Phase = phase,
                State = phase == CapturePhase.Buffering ? "Buffering" : "Video stopped.",
                Ready = phase == CapturePhase.Buffering,
                CanSave = true,
                Applying = applying,
                ScreenshotInProgress = true,
                Metrics = new RecorderMetrics
                {
                    WorkerProcessId = 3,
                    CaptureProcessId = pid,
                    EncodedFrames = frames,
                    CaptureProgressSeconds = revision * .25,
                    SampledUtc = (DateTime.UnixEpoch.AddMilliseconds(revision * 250) + clockOffset).ToString("O")
                }
            });
            Require(stack.FirstVisible == null, "Progress feedback escaped screenshot preparation.");
        }

        Poll(249);
        Poll(251);
        clock.Advance(810);
        stack.ObserveSource(client, null);
        Require(!stack.RecordingChange.HasNotice, "Redisplaying one status looked like missing video.");
        Poll(251);
        Poll(251);
        Poll(251);
        Require(!stack.RecordingChange.HasNotice, "One delayed reply and a queued batch triggered feedback.");
        clock.Advance(250);
        Poll(251);
        clock.Advance(249);
        Poll(251);
        Require(!stack.RecordingChange.HasNotice, "Feedback was early.");
        clock.Advance(1);
        Poll(251);
        Require(stack.RecordingChange.HasNotice && stack.RecordingChange.Heading == Heading &&
            !stack.Target.HasNotice && client.Ready && client.CanSave,
            "Repeated encoder counts while buffering need a warning before the worker confirms loss.");
        CheckPassive(stack.RecordingChange);
        Poll(251, applying: true);
        Require(stack.RecordingChange.HasNotice, "Pending Apply cleared feedback before confirmation.");
        Poll(251);
        Require(stack.RecordingChange.HasNotice, "Confirmation reset the same producer.");
        Dismiss(actions, Heading).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Poll(251, applying: true);
        Poll(251);
        clock.Advance(810);
        Poll(251);
        Poll(251);
        Poll(251);
        Require(!stack.RecordingChange.HasNotice, "Apply undid dismissal for the same producer.");

        Poll(252);
        clock.Advance(810);
        Poll(252, pid: 8);
        Require(!stack.RecordingChange.HasNotice, "A new producer inherited the old count.");
        Poll(252, pid: 8);
        Poll(252, pid: 8);
        clock.Advance(749);
        Poll(252, pid: 8);
        Require(!stack.RecordingChange.HasNotice, "Queued updates defeated the monotonic delay.");
        clock.Advance(1);
        stack.ObserveSource(client, null);
        Require(!stack.RecordingChange.HasNotice, "Repainting the same status triggered a warning.");
        clock.Advance(249);
        Poll(252, pid: 8);
        clock.Advance(250);
        Poll(252, pid: 8);
        Require(stack.RecordingChange.Heading == Heading && stack.RecordingChange.HasNotice,
            "A distinct delay inherited the previous dismissal.");
        Poll(253, pid: 8);
        Require(!stack.RecordingChange.HasNotice && !stack.Target.HasNotice, "Progress reported a gap.");

        clockOffset = TimeSpan.FromMinutes(-1);
        for (int i = 0; i < 3; i++)
        {
            clock.Advance(250);
            Poll(253, pid: 8);
        }
        Require(stack.RecordingChange.HasNotice, "Moving the civil clock backwards prevented the feedback.");
        Poll(253, pid: 8, phase: CapturePhase.WaitingForTarget);
        Require(stack.Target.HasNotice && !stack.RecordingChange.HasNotice,
            "Provisional feedback obscured the confirmed interruption.");
    }

    static void CheckQueuedNotice(string root)
    {
        const string Instance = "queued-notice";
        var config = new Settings();
        using var stack = new StorageNoticeStack();
        using var client = ObserveNoticeClient(Instance, config, root, stack);
        var events = new List<WorkerEvent>();
        var notices = RecordNotices(events);
        var session = Guid.NewGuid();
        var next = new ReplayRequestStatus(Guid.NewGuid(), session, 2, 2, "Queued");
        notices.SaveStarted();
        notices.SaveQueued();
        notices.SaveFinished("first.mp4", true);
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 1, Config = config, ScreenshotInProgress = true, Saving = true,
            ReplayRequests = [new(Guid.NewGuid(), session, 1, 1, "Saving"), next], Events = events.ToArray()
        });
        Require(stack.Transient.HasNotice && stack.Transient.Heading == "Replay queued" &&
            stack.Results.Single().Detail == "first.mp4", "A different result hid the current queue.");
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 2, Config = config, ScreenshotInProgress = true, Saving = true,
            ReplayRequests = [next with { State = "Saving" }]
        });
        Require(!stack.Transient.HasNotice || stack.Transient.Heading != "Replay queued",
            "A promoted request still promised to wait for an earlier Save.");
        stack.Present("Unrelated", "Keep this message", NotificationKind.Info, 3000, null);
        notices.SaveFinished("Canceled", false, new RecorderMetrics { ReplaySaveState = "Canceled" });
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 3, Config = config, ScreenshotInProgress = true, Events = events.ToArray()
        });
        Require(stack.Transient.HasNotice && stack.Transient.Heading == "Unrelated" &&
            stack.Results.Any(card => card.Heading == "Replay canceled") && stack.FirstVisible == null,
            "Clearing replay progress hid an unrelated notice, lost cancellation or exposed a window.");
    }

    static void CheckPairedNotices(string root, bool resume, bool dismissSave)
    {
        const string Instance = "paired-notices";
        const string Skipped = "No new footage · requested at 10:11:12.345";
        var config = new Settings();
        using var stack = new StorageNoticeStack();
        using var client = CreateNoticeClient(Instance, config, root, stack);
        var actions = new NoticeActions(client);
        actions.Attach(stack);
        stack.Observe(true, true, null, "Still held", "hold");
        client.Changed += () => stack.ObserveSource(client, null);
        var events = new List<WorkerEvent>();
        var notices = RecordNotices(events);
        notices.SaveStarted();
        if (!resume)
        {
            notices.SaveQueued();
        }
        notices.SaveFinished("kept.mp4", true, new RecorderMetrics
        {
            LastSaveAfterSourceLoss = ReplaySourceLoss.Display, LastSaveAvailableSeconds = 2,
            LastSaveLimitedHistory = true, LastSaveRequestedSeconds = 60
        });
        if (resume)
        {
            notices.PauseChanged(false);
        }
        else
        {
            notices.SaveFinished(Skipped, false, new RecorderMetrics { ReplaySaveState = "Skipped" });
        }
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 1, Config = config,
            Phase = resume ? CapturePhase.Starting : CapturePhase.Paused,
            State = resume ? "Starting" : "Paused", Paused = !resume, ScreenshotInProgress = true,
            Events = events.ToArray()
        });

        const string Saved = "Replay saved";
        string second = resume ? "Starting replay recording" : "Replay skipped";
        bool Pending(string heading) => actions.GetLogicalDescendants().OfType<Button>().Any(button =>
            button.Parent is Grid { IsVisible: true } && AutomationProperties.GetName(button) == "Dismiss " + heading);
        Require(stack.FirstVisible == null && Pending(Saved) && Pending(second) && !Pending("Saving replay…"),
            $"Lost simultaneous notices. Saved={Pending(Saved)}, {second}={Pending(second)}.");
        Require(!Pending("Replay queued"), "An empty queue still promised to save after the earlier request.");
        var saved = stack.Results.Single(card => card.Heading == Saved);
        var other = resume ? stack.RecordingChange : stack.Results.Single(card => card.Heading == second);
        const string Gap = "No footage after display loss. Saved 2 s of 60 s.";
        Require(saved.HasNotice && other.HasNotice &&
            AutomationProperties.GetName(saved).Contains(Gap) && (resume || other.Detail == Skipped) &&
            actions.GetLogicalDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains(Gap) == true),
            "The two outcomes lost a duration, gap or request time.");
        CheckPassive(saved);
        CheckPassive(other);
        string first = dismissSave ? Saved : second;
        string remaining = dismissSave ? second : Saved;
        Dismiss(actions, first).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!Pending(first) && Pending(remaining) && stack.Problem.HasNotice && stack.FirstVisible == null &&
            saved.HasNotice != dismissSave && other.HasNotice == dismissSave,
            "Dismissing " + first + " removed another notice or exposed a hidden window.");
        Dismiss(actions, remaining).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!Pending(remaining) && stack.Problem.HasNotice && stack.FirstVisible == null &&
            !saved.HasNotice && !other.HasNotice,
            "An independent notice dismissal did not take effect.");
    }

    static void CheckPersistentFailures(string root)
    {
        using var stack = new StorageNoticeStack();
        using var client = new WorkerRecorder(new WorkerStatus
        {
            Config = new Settings(), Phase = CapturePhase.Paused, Paused = true, ScreenshotInProgress = true
        }, _ => throw new IOException("Unexpected action."), root);
        stack.Observe(true, true, null, "Still held", "hold");
        var actions = new NoticeActions(client);
        actions.Attach(stack);
        var notices = new RecorderNotifications(item => stack.PresentFromRecorder(client, item, null));
        void Failure(string name) =>
            notices.SaveFinished(name, false, new RecorderMetrics { ReplaySaveState = "Failed" });
        var loss = new RecorderMetrics { LastSaveAfterSourceLoss = ReplaySourceLoss.Window, LastSaveAvailableSeconds = 2 };
        foreach (var name in new[] { "One", "Two", "Three" })
        {
            Failure(name);
        }
        var id = Guid.NewGuid();
        notices.SaveFinished("kept.mp4", true, loss, id);
        Require(stack.Results.Count == 4 && stack.Results.Take(3).Select(card => card.Detail)
            .SequenceEqual(new[] { "One", "Two", "Three" }) &&
            stack.Results[3].Publication == new SavedReplay("kept.mp4", id) &&
            stack.Results[3].Detail == "No footage after window loss. Saved 2 s." &&
            stack.Problem.HasNotice && stack.FirstVisible == null,
            "Three persistent errors hid a saved interval or its gap.");
        Failure("Four");
        notices.SaveFinished("next.mp4", true, loss);
        Dismiss(actions, "Replay saved").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(stack.Results.Count == 4 && stack.Results[3].Publication?.Path == "next.mp4" &&
            stack.Results.Take(3).All(card => card.Heading == "Replay not saved"),
            "A waiting failure blocked later file actions or displaced a visible problem.");
        stack.Results[0].Dismiss();
        stack.Results[3].Dismiss();
        Require(stack.Results.Single(card => card.Detail == "Four").HasNotice &&
            stack.Results.Count(card => card.HasNotice) == 3 && stack.Problem.HasNotice && stack.FirstVisible == null,
            "A queued failure expired or was lost.");
    }

    static void CheckResultBurst(string root)
    {
        using var stack = new StorageNoticeStack();
        using var client = new WorkerRecorder(new WorkerStatus
        {
            Config = new Settings(), Phase = CapturePhase.Paused, Paused = true, ScreenshotInProgress = true
        }, _ => throw new IOException("Unexpected action."), root);
        stack.Observe(true, true, null, "Still held", "hold");
        var notices = new RecorderNotifications(item => stack.PresentFromRecorder(client, item, null));
        notices.SaveStarted();
        notices.SaveFinished("kept.mp4", true);
        notices.SaveFinished("One", false, new RecorderMetrics { ReplaySaveState = "Skipped" });
        notices.SaveFinished("Two", false, new RecorderMetrics { ReplaySaveState = "Canceled" });
        notices.SaveFinished("Three", false, new RecorderMetrics { ReplaySaveState = "Failed" });
        notices.SaveFinished("four.mp4", true);
        notices.SaveFinished("Rejected before admission", false);
        var actions = new NoticeActions(client);
        actions.Attach(stack);
        Require(stack.Results.Count == 3 && stack.Results.Select(card => card.Detail)
            .SequenceEqual(new[] { "kept.mp4", "One", "Two" }) && stack.FirstVisible == null,
            "The first three accepted outcomes did not survive the next poll and a rejection.");
        Dismiss(actions, "Replay skipped").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(stack.Results[1].Heading == "Replay not saved" && stack.Results[1].Detail == "Three",
            "The failed export did not get the first free notice.");
        Dismiss(actions, "Replay canceled").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(stack.Results.Count == 3 && stack.Results[2].Detail == "four.mp4" &&
            stack.Results[0].Detail == "kept.mp4" && stack.Results.All(card => card.HasNotice) &&
            stack.Transient.Detail == "Rejected before admission" && stack.Problem.HasNotice &&
            stack.FirstVisible == null, "Another result, rejection or hold was lost.");
        for (int i = 0; i < 64; i++)
        {
            notices.SaveFinished("extra-" + i + ".mp4", true);
        }
        Require(stack.Transient.Detail == "Rejected before admission", "The waiting results were capped too early.");
        notices.SaveFinished("beyond-history.mp4", true);
        Require(stack.Transient.Heading == "More replay results" && stack.Results.Count == 3 &&
            stack.Results[0].Detail == "kept.mp4" && stack.Problem.HasNotice && stack.FirstVisible == null,
            "The waiting notices grew beyond a worker history or replaced a visible result.");
        stack.Results[1].Dismiss();
        Require(stack.Results[1].Detail == "extra-0.mp4", "An overflow silently displaced a waiting result.");
    }

    static async Task CheckDisplayBatchAsync(StorageNoticeStack stack, string root, NoticeActions actions)
    {
        // Keep the windows hidden with the existing screenshot-preparation
        // control. No capture request or physical input is involved.
        NoticeWindow Saved() => stack.Results.Single(card => card.HasNotice);
        const string Instance = "display-batch";
        const string Reason = "Display unavailable. Waiting for video.";
        var config = new Settings { CaptureMode = "monitor" };
        using var client = CreateNoticeClient(Instance, config, root, stack);
        var events = new List<WorkerEvent>();
        var notices = RecordNotices(events);
        notices.CaptureChanged(CapturePhase.Recovering, Reason, false, false, config, true);
        notices.SaveFinished("controlled.mp4", true);
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 1, Config = config, Phase = CapturePhase.Recovering,
            State = Reason, ScreenshotInProgress = true, Events = events.ToArray()
        });
        Require(stack.Target.Heading == "Recording is recovering" && Saved().Heading == "Replay saved" &&
            stack.Problem.HasNotice && stack.Target.KeepInActions && !stack.Target.IsVisible &&
            !Saved().IsVisible && !stack.Problem.IsVisible,
            "The same batch hid recovery, a completed save or the independent storage hold.");
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, true, null);
        Require(stack.Target.Heading == "Recording was interrupted" && !stack.Target.KeepInActions,
            "A display outage was described as a missing window.");
        stack.Target.Dismiss();
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, true, null, warning: s_untaggedWarning, monitor: true);
        Require(stack.Target.Heading == "Recording was interrupted" && !stack.Target.IsVisible,
            "Brief monitor loss was dropped or mislabeled.");

        Saved().Dismiss();
        // The entire next outage may be over before the next worker poll.
        notices.CaptureChanged(CapturePhase.Buffering, "Buffering", true, false, config, true);
        notices.CaptureChanged(CapturePhase.Recovering, Reason, false, false, config, true);
        notices.SaveFinished("controlled.mp4", true, new RecorderMetrics
        {
            LastSaveAfterSourceLoss = ReplaySourceLoss.Display,
            LastSaveAvailableSeconds = 2
        });
        notices.CaptureChanged(CapturePhase.Buffering, "Buffering", true, false, config, true);
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 2, Config = config, Phase = CapturePhase.Buffering,
            State = "Buffering", Ready = true, ScreenshotInProgress = true, Events = events.ToArray()
        });
        Require(stack.Target.Heading == "Recording was interrupted" && Saved().Heading == "Replay saved" &&
            AutomationProperties.GetName(Saved()).Contains("No footage after display loss. Saved 2 s.") &&
            stack.Problem.HasNotice && !stack.Target.IsVisible && !Saved().IsVisible && !stack.Problem.IsVisible,
            "Recovery in the same batch erased the Save outcome or the missing interval.");

        notices.CaptureChanged(CapturePhase.Recovering, Reason, false, false, config, true);
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 3, Config = config, Phase = CapturePhase.Recovering,
            State = Reason, ScreenshotInProgress = true, Events = events.ToArray()
        });
        stack.Target.Dismiss();
        Saved().Dismiss();
        notices.SaveFinished("after-dismissal.mp4", true, new RecorderMetrics
        {
            LastSaveAfterSourceLoss = ReplaySourceLoss.Display,
            LastSaveAvailableSeconds = 3
        });
        notices.CaptureChanged(CapturePhase.Buffering, "Buffering", true, false, config, true);
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 4, Config = config, Phase = CapturePhase.Buffering,
            State = "Buffering", Ready = true, ScreenshotInProgress = true, Events = events.ToArray()
        });
        bool outcome = !stack.Target.HasNotice && Saved().Heading == "Replay saved" &&
            AutomationProperties.GetName(Saved()).Contains("No footage after display loss. Saved 3 s.");
        Saved().Dismiss();
        notices.SaveFinished("no-source-evidence.mp4", true, new RecorderMetrics
        {
            LastSaveAfterSourceLoss = ReplaySourceLoss.Interruption,
            LastSaveAvailableSeconds = 2
        });
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 5, Config = config, Phase = CapturePhase.Buffering,
            State = "Buffering", Ready = true, ScreenshotInProgress = true, Events = events.ToArray()
        });
        Require(AutomationProperties.GetName(Saved()).Contains(
            "No footage after recording was interrupted. Saved 2 s.") &&
            !Saved().IsVisible, "A producer interruption was attributed to the display.");
        client.Changed += () => stack.ObserveSource(client, null);
        Saved().Dismiss();
        notices.SaveFinished("paused.mp4", true, new RecorderMetrics
        {
            LastSaveAfterSourceLoss = ReplaySourceLoss.Window,
            LastSaveAvailableSeconds = 2
        });
        notices.PauseChanged(false);
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 6, Config = config, Phase = CapturePhase.Starting,
            State = "Starting", ScreenshotInProgress = true, Events = events.ToArray()
        });
        Require(Saved().Heading == "Replay saved" &&
            AutomationProperties.GetName(Saved()).Contains("No footage after window loss. Saved 2 s.") &&
            !Saved().IsVisible, "Resume replaced the saved interval. Got " + Saved().Heading);
        Require(stack.RecordingChange.HasNotice && stack.RecordingChange.Heading == "Starting replay recording" &&
            !stack.RecordingChange.IsVisible, "Resume confirmation was lost or appeared during preparation.");
        notices.PauseChanged(true);
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 7, Config = config, Phase = CapturePhase.Paused, Paused = true,
            State = "Paused", ScreenshotInProgress = true, Events = events.ToArray()
        });
        Require(stack.RecordingChange.Heading == "Replay recording paused" && !stack.RecordingChange.IsVisible &&
            Saved().Heading == "Replay saved", "Pause lost a separate Save outcome.");
        Dismiss(actions, "Replay recording paused").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!stack.RecordingChange.HasNotice && Saved().HasNotice && stack.Problem.HasNotice,
            "Dismissing a confirmation dismissed a saved replay or the storage problem.");
        notices.PauseChanged(false);
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 8, Config = config, Phase = CapturePhase.Starting,
            State = "Starting", ScreenshotInProgress = true, Events = events.ToArray()
        });
        Require(stack.RecordingChange.HasNotice, "A new Resume did not get a confirmation.");
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 9, Config = config, Phase = CapturePhase.Buffering,
            State = "Buffering", Ready = true, ScreenshotInProgress = true, Events = events.ToArray()
        });
        Require(!stack.RecordingChange.HasNotice && Saved().Heading == "Replay saved" &&
            Saved().HasNotice && stack.FirstVisible == null,
            "Readiness left a stale startup message, lost a result or exposed a notice during preparation.");
        Saved().Dismiss();
        var (kept, delivered) = await CheckApplyingAsync(stack, root);
        Require(outcome && kept && delivered,
            $"Lost notice during recovery. Save after dismissal={outcome}, before Apply={kept}, during Apply={delivered}.");
    }

    static void CheckReadyBeforeLoss(StorageNoticeStack stack, string root)
    {
        const string Instance = "ready-before-loss";
        var config = new Settings { CaptureMode = "window" };
        using var client = ObserveNoticeClient(Instance, config, root, stack);
        WorkerEvent Ready(long sequence) => new()
        {
            Sequence = sequence, Kind = "notification", Title = "Replay recording active",
            Message = "Ready.", NotificationKind = (int)NotificationKind.RecordingReady, Duration = 4000
        };
        WorkerStatus Loss(int revision) => new()
        {
            Instance = Instance, Revision = revision, Config = config, Phase = CapturePhase.Recovering,
            State = "Waiting for video.", ScreenshotInProgress = true
        };
        stack.Transient.Dismiss();
        var batch = Loss(1);
        batch.Events = [Ready(1), new WorkerEvent
        {
            Sequence = 2, Kind = "notification", NotificationKind = (int)NotificationKind.TargetWarning
        }];
        client.Update(batch);
        bool staleBatch = stack.Transient.HasNotice || !stack.Target.HasNotice;
        stack.Transient.Dismiss();
        stack.Target.Dismiss();
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 2, Config = config, Phase = CapturePhase.Buffering,
            State = "Buffering", Ready = true, ScreenshotInProgress = true, Events = [Ready(3)]
        });
        Require(stack.Transient.HasNotice && stack.Transient.Heading == "Replay recording active",
            "A current ready message disappeared.");
        client.Update(Loss(3));
        bool stalePoll = stack.Transient.HasNotice || !stack.Target.HasNotice;
        stack.Present("Replay saved", "Saved 3 s.", NotificationKind.Success, 4000, null);
        client.Update(Loss(4));
        Require(!staleBatch && !stalePoll && stack.Problem.HasNotice && stack.Transient.HasNotice &&
            stack.Transient.Heading == "Replay saved" && !stack.Transient.IsVisible && !stack.Target.IsVisible,
            $"Incorrect notices after loss. Stale in one batch={staleBatch}, across polls={stalePoll}.");
        client.Update(new WorkerStatus
        {
            Instance = Instance, Revision = 5, Config = config, Phase = CapturePhase.Buffering,
            State = "Buffering · 2s · F10 to save", Ready = true, CanSave = true,
            Metrics = new RecorderMetrics { ReplayStorageSafetyHeld = true, BufferedSeconds = 2 },
            ScreenshotInProgress = true, Events = [Ready(4)]
        }.ForClient());
        var held = Ui.DescribeReplay(client);
        Require(!client.Paused && !held.Healthy && !held.CanSave && held.Heading == "Storage safety hold" &&
            held.Detail.Contains("New replay saves are blocked") && !held.Detail.Contains("F10") &&
            stack.Transient.Heading == "Replay saved" && !stack.Transient.IsVisible,
            "The storage hold left a stale Save instruction, replaced a result or changed Pause intent.");
    }

    static async Task<(bool Kept, bool Delivered)> CheckApplyingAsync(StorageNoticeStack stack, string root)
    {
        const string Instance = "apply-during-loss";
        var config = new Settings { CaptureMode = "monitor" };
        bool kept = false;
        WorkerRecorder receiver = null;
        WorkerStatus State(int revision) => new()
        {
            Instance = Instance, Revision = revision, Config = config, Phase = CapturePhase.Buffering,
            State = "Buffering", Ready = true, ScreenshotInProgress = true
        };
        using var client = new WorkerRecorder(State(1), request =>
        {
            // Deliver an independent poll after Apply began and before
            // its reply. No native command or screenshot is sent.
            kept = receiver.Applying && stack.Target.HasNotice;
            stack.Target.Dismiss();
            var poll = State(2);
            poll.Events = [new WorkerEvent
            {
                Sequence = 1, Kind = "notification", NotificationKind = (int)NotificationKind.TargetWarning
            }];
            receiver.Update(poll);
            var done = State(3);
            done.Config = request.Settings;
            done.CompletedApply = request.OperationId;
            return Task.FromResult(new WorkerReply { Status = done });
        }, root);
        receiver = client;
        client.Changed += () => stack.ObserveSource(client, null);
        client.Notification += item => stack.PresentFromRecorder(client, item, null);
        stack.ObserveSource(client, null, warning: s_untaggedWarning);
        await client.ApplyAsync(new Settings { CaptureMode = "monitor", SaveKey = 119 }, false);
        bool delivered = !client.Applying && client.CaptureModeKnown && stack.Target.HasNotice &&
            stack.Target.Heading == "Recording was interrupted" && !stack.Target.IsVisible;
        stack.Target.Dismiss();
        stack.ObserveSource(client, null);
        Require(!stack.Target.HasNotice, "Apply resurrected a dismissed source reminder.");
        return (kept, delivered);
    }

    static void Require(bool value, string reason)
    {
        if (!value)
        {
            throw new IOException(reason);
        }
    }
}
