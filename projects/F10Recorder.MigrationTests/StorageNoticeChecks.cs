using System;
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
        if (Directory.Exists(root)) throw new IOException("A fresh notice evidence directory is required.");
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
                passed = true;
            }
            catch (Exception error) { failure = error.ToString(); }
            finally { stack?.Dispose(); done.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        if (!passed && failure == null) failure = "Bounded native notice test deadline elapsed.";
        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { result = passed ? "passed" : "failed", error = failure,
            targetOnly, effects = targetOnly ? "Two passive test cards and JSON only. No capture." : "Only a task-owned non-activating notification window, software rendering and its own PNG/report. No recorder/worker, engine, desktop/audio capture, model, settings/startup write or installation." }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Storage notice native checks: " + (passed ? "passed" : "failed"));
        return passed ? 0 : 1;
    }
    [DllImport("user32.dll")]
    static extern bool GetLayeredWindowAttributes(nint handle, out uint key, out byte alpha, out uint flags);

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
        var active = Native.DisplayBounds(foreground);
        var screens = stack.Target.Screens.All;
        var other = screens.FirstOrDefault(screen => screen.Bounds.X != active.Left || screen.Bounds.Y != active.Top);
        var bounds = (other ?? screens.First()).Bounds;
        Console.WriteLine($"Notification placement across displays: {other != null}.");
        var location = Native.DisplayAt(bounds.Center.X, bounds.Center.Y);
        var initial = new WorkerStatus { Config = new Settings { CaptureMode = "window" }, TargetDisplay = location };
        var wire = JsonSerializer.SerializeToUtf8Bytes(initial.ForClient(), WorkerProtocol.Json);
        var received = JsonSerializer.Deserialize<WorkerStatus>(wire, WorkerProtocol.Json);
        using var client = new WorkerRecorder(received, _ => throw new IOException("Unexpected action."));
        Require(location != null && client.TargetDisplay == location, "Worker status lost the selected display.");
        stack.AttachRecorder(client);
        var primary = screens.Single(screen => screen.IsPrimary).Bounds;
        var fallback = stack.NoticeBounds("disconnected-test-display");
        Require(fallback.Left == primary.X && fallback.Top == primary.Y, "Missing display did not fall back to primary.");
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
                Require(stack.Target.IsVisible && stack.Target.Opacity == 1 && stack.Transient.IsVisible &&
                    stack.Transient.Position.Y >= stack.Target.Position.Y + stack.Target.Height * stack.Target.RenderScaling, "Loss and result did not remain visible together.");
            Require(bounds.Contains(stack.Transient.Position) && bounds.Contains(stack.Target.Position),
                "A notification followed foreground focus away from the selected display.");
            CheckPassive(stack.Target);
        }
        Require(!stack.Target.IsVisible && stack.Target.HasNotice && stack.Transient.IsVisible,
            "The passive warning did not expire independently of the problem and result.");
        Observe(true);
        Observe(false);
        Require(!stack.Target.IsVisible, "Screenshot restoration revived an expired card.");
        received.TargetDisplay = Native.DisplayAt(active.Left, active.Top);
        stack.Present("Replay saved", "Test only · The selected window moved.", NotificationKind.Success, 4000, null);
        Require(stack.Transient.Position.X >= active.Left && stack.Transient.Position.X < active.Right &&
            stack.Transient.Position.Y >= active.Top && stack.Transient.Position.Y < active.Bottom,
            "The next result did not follow the updated display.");
        stack.ObserveTarget(CapturePhase.Starting, "Restoring", false, false, null);
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, false, null);
        Require(!stack.Target.HasNotice && stack.Transient.IsVisible && stack.Transient.Heading == "Replay saved",
            "Automatic restore added a second warning or removed the Save result.");
        stack.ObserveTarget(CapturePhase.TargetMinimized, reason, false, false, null, lossEvent: true);
        Require(stack.Target.IsVisible, "A new minimize lost its warning.");
        int dismissals = 0;
        stack.Target.Dismissed += () => dismissals++;
        stack.ObserveTarget(CapturePhase.Starting, "Restoring", false, false, null);
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, false, null);
        Require(dismissals == 0 && stack.Target.IsVisible && !stack.Target.KeepInActions &&
            stack.Target.Heading == RecorderNotifications.InterruptionTitle &&
            stack.Transient.IsVisible && stack.Transient.Heading == "Replay saved",
            "Fast restore hid a warning, left stale instructions or displaced the Save result.");
        received.TargetSelection = Guid.NewGuid();
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, false, null);
        Require(dismissals == 1 && !stack.Target.HasNotice && stack.Transient.IsVisible,
            "Changing selected windows kept the old warning or suppressed a Save.");
        received.Config.CaptureMode = "monitor";
        Require(client.TargetDisplay == null, "Monitor mode retained the last window location.");
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, false, null);
        Require(!stack.Target.HasNotice, "Recovery left a stale action.");
    }

    internal static void CheckHidden(string root)
    {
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
        static Button Dismiss(NoticeActions actions, string title) => actions.GetLogicalDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Dismiss " + title);
        Require(desktop.Notices.IsVisible && overlay.Notices.IsVisible, "Missing desktop or overlay notice actions.");
        var host = new Window { Content = overlay, ShowInTaskbar = false };
        try
        {
            void Prepare(Control control)
            {
                control.ApplyStyling();
                control.ApplyTemplate();
                if (control is Avalonia.Controls.Presenters.ContentPresenter presenter) presenter.UpdateChild();
                foreach (var child in control.GetVisualChildren().OfType<Control>()) Prepare(child);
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
        stack.ObserveTarget(CapturePhase.TargetMinimized, loss, false, true, null, lossEvent: true);
        Require(stack.Target.HasNotice && !stack.Target.IsVisible && stack.Target.KeepInActions,
            "A distinct minimize between polls was suppressed or appeared during screenshot preparation.");
        int refreshed = 0;
        stack.Target.PresentationChanged += () => refreshed++;
        stack.ObserveTarget(CapturePhase.TargetMinimized, loss, false, true, null, lossEvent: true);
        stack.ObserveTarget(CapturePhase.TargetMinimized, loss, false, true, null);
        Require(refreshed == 1 && !stack.Target.IsVisible,
            "A distinct loss did not refresh the pending card exactly once.");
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
        stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, true, null, true);
        Require(stack.Target.HasNotice && !stack.Target.IsVisible && !stack.Target.KeepInActions,
            "A loss and recovery in one worker batch went unreported.");
    }

    static void Require(bool value, string reason) { if (!value) throw new IOException(reason); }
}
