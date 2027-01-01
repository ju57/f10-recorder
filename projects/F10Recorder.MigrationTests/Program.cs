using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Forms = System.Windows.Forms;

namespace F10Recorder;

internal static class MigrationChecks
{
    static string s_data;
    static readonly Dictionary<string, object> s_report = new();
    static bool s_failStartup;
    static int s_shortcutModifiers = 7;
    [STAThread]
    static int Main(string[] args)
    {
        if (NoticeFixture.IsMeasurementCommand(args))
        {
            return NoticeFixture.RunMeasurement(args);
        }
        if (args.Any(a => a.StartsWith("--target-notice-ui", StringComparison.OrdinalIgnoreCase)))
        {
            return args.Length == 2 && args[1] == "--target-notice-ui" ? StorageNoticeChecks.Run(Path.GetFullPath(args[0]), true) : 2;
        }
        if (args.Any(a => a.StartsWith("--notice-", StringComparison.OrdinalIgnoreCase)))
        {
            return NoticeFixture.Run(args);
        }
        if (args.Any(a => a.StartsWith("--microphone-controller", StringComparison.OrdinalIgnoreCase)))
        {
            try { return ReplayCalibrationRun.MicrophoneController(args, MicrophonePanelDriver.Change); }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args.Any(a => a.StartsWith("--microphone-rehears", StringComparison.OrdinalIgnoreCase)))
        {
            return MicrophoneRehearsal.Command(args);
        }
        s_data = args[0];
        if (args.Length == 2 && args[1] == "--microphone-worker")
        {
            return MicrophoneWorkerChecks.Run(Path.GetFullPath(s_data));
        }
        if (args.Length == 2 && args[1] == "--microphone-ui")
        {
            return MicrophoneChecks.Run(Path.GetFullPath(s_data));
        }
        if (args.Length == 2 && args[1] == "--playback-ui")
        {
            return PlaybackChecks.Run(Path.GetFullPath(s_data));
        }
        if (args.Length == 2 && args[1] == "--replay-action-checks")
        {
            return ReplayActionChecks.Run(Path.GetFullPath(s_data));
        }
        if (args.Any(a => a.StartsWith("--replay-notice-ui", StringComparison.OrdinalIgnoreCase)))
        {
            return args.Length == 2 && args[1] == "--replay-notice-ui" ? ReplayNoticeChecks.Run(Path.GetFullPath(s_data)) : 2;
        }
        if (args.Any(a => a.StartsWith("--storage-notice-ui", StringComparison.OrdinalIgnoreCase)))
        {
            return args.Length == 2 && args[1] == "--storage-notice-ui" ? StorageNoticeChecks.Run(Path.GetFullPath(s_data)) : 2;
        }
        Directory.CreateDirectory(s_data);
        if (args.Length == 2 && args[1] == "--storage-controls-ui")
        {
            return StorageControlsChecks.Run(Path.GetFullPath(s_data));
        }
        if (args.Length == 4 && args[1] == "--storage-controls-ui")
        {
            return StorageControlsChecks.Run(Path.GetFullPath(s_data), Path.GetFullPath(args[2]), Path.GetFullPath(args[3]));
        }
        if (args.Contains("--profile-entry-ui"))
        {
            return ProfileEntryChecks.Run(Path.GetFullPath(s_data), args.Contains("--sensitivity-control"));
        }
        if (args.Contains("--profile-migration-ui"))
        {
            return ProfileDesktopChecks.Run(Path.GetFullPath(s_data), Path.GetFullPath(args[2]));
        }
        if (args.Contains("--engine-trust-ui"))
        {
            return EngineTrustChecks.Run(Path.GetFullPath(s_data), Path.GetFullPath(args[2]), Path.GetFullPath(args[3]));
        }
        if (args.Contains("--fixture")) { Fixture(); return 0; }
        int modifiersIndex = Array.IndexOf(args, "--shortcut-modifiers");
        if (modifiersIndex >= 0)
        {
            s_shortcutModifiers = int.Parse(args[modifiersIndex + 1]);
            if (s_shortcutModifiers < 1 || s_shortcutModifiers > 7)
            {
                throw new ArgumentOutOfRangeException("shortcutModifiers");
            }
        }
        s_report["testShortcutModifiers"] = s_shortcutModifiers;
        RecorderHost.Initialize(s_data);
        int engineRootIndex = Array.IndexOf(args, "--engine-root");
        if (engineRootIndex >= 0)
        {
            MediaDependency.RootDirectory = Path.GetFullPath(args[engineRootIndex + 1]);
        }
        s_report["mediaEngine"] = MediaDependency.ResolveExecutable();
        var config = new Settings { ReplayMinutes = 1, FramesPerSecond = 30, BitrateMbps = 5, OutputDirectory = Path.Combine(s_data, "clips"), ScreenshotDirectory = Path.Combine(s_data, "screenshots"), SaveKey = 114, SaveModifiers = s_shortcutModifiers, OverlayKey = 117, OverlayModifiers = s_shortcutModifiers, ScreenshotKey = 118, ScreenshotModifiers = s_shortcutModifiers };
        if (args.Contains("--presentation-only"))
        {
            config.CaptureMode = "window";
        }
        config.Save(Path.Combine(s_data, "settings.json"));
        App.DataDirectory = s_data; App.Arguments = ["--paused", "--settings"]; App.ControlTitle = "F10Recorder.MigrationCheck." + Guid.NewGuid();
        App.RecorderFactory = (root, post, paused, title) => new RecorderHost(root, post, paused, title, true, enabled => { if (s_failStartup) { s_failStartup = false; throw new IOException("Controlled startup-write failure."); } s_report["startupChoiceSubmitted"] = enabled; });
        App.Started = app => _ = args.Contains("--security-ui") ? CheckSecurityUiAsync(app) : args.Contains("--presentation-only") ? CheckPresentationAsync(app, args.Contains("--render-only")) : args.Contains("--focus-only") ? CheckFocusAsync(app) : CheckAsync(app);
        try { Program.BuildAvaloniaApp().StartWithClassicDesktopLifetime([]); }
        catch (Exception ex) { s_report["result"] = "failed"; s_report["error"] = ex.ToString(); File.WriteAllText(Path.Combine(s_data, "verification.json"), JsonSerializer.Serialize(s_report)); }
        return s_report.TryGetValue("result", out var result) && (string)result == "passed" ? 0 : 1;
    }
    static void Require(bool condition, string error)
    {
        if (!condition)
        {
            throw new Exception(error);
        }
    }
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    // Explicitly coordinated native UI check: paused, fake startup writer, no
    // recording/screenshots/input injection. Exclusion can affect NVIDIA replay.
    static async Task CheckSecurityUiAsync(App app)
    {
        try
        {
            await Until(() => app.SettingsWindow.Panel.CodecCheckFinished, "Codec probing did not finish.");
            void Affinity(uint expected)
            {
                Require(GetWindowDisplayAffinity(app.SettingsWindow.TryGetPlatformHandle().Handle, out uint actual) && actual == expected, "Settings capture affinity was " + actual + ", expected " + expected);
            }
            Settings Next(string mode) => new()
            {
                CaptureMode = mode, WindowExecutable = Environment.ProcessPath, WindowClass = "ControlledSecurityFixture",
                OutputDirectory = app.Recorder.Config.OutputDirectory, ScreenshotDirectory = app.Recorder.Config.ScreenshotDirectory,
                SaveKey = 114, SaveModifiers = s_shortcutModifiers, OverlayKey = 117, OverlayModifiers = s_shortcutModifiers, ScreenshotKey = 118, ScreenshotModifiers = s_shortcutModifiers
            };
            Affinity(0x11);
            s_failStartup = true;
            var change = app.Recorder.ApplyAsync(Next("window"), WindowsStartup.Enabled);
            Affinity(0x11);
            try { await change; throw new Exception("Controlled rejection did not occur."); } catch (IOException) { }
            Require(app.Recorder.Config.CaptureMode == "monitor", "Rejected transition changed capture mode."); Affinity(0x11);
            change = app.Recorder.ApplyAsync(Next("window"), WindowsStartup.Enabled); Affinity(0x11); await change; Affinity(0);
            change = app.Recorder.ApplyAsync(Next("monitor"), WindowsStartup.Enabled); Affinity(0x11); await change; Affinity(0x11);
            Require(app.Recorder.Paused && app.Recorder.CaptureProcessId == 0, "Security UI check started recording.");
            s_report["pendingRejectedAndSuccessfulNativeCaptureExclusion"] = true;
            s_report["captureStarted"] = false; s_report["result"] = "passed";
        }
        catch (Exception ex) { s_report["result"] = "failed"; s_report["error"] = ex.ToString(); }
        finally { File.WriteAllText(Path.Combine(s_data, "verification.json"), JsonSerializer.Serialize(s_report, new JsonSerializerOptions { WriteIndented = true })); app.Quit(); }
    }
    // No recording, screenshot, settings Apply, startup write or input injection.
    static async Task CheckPresentationAsync(App app, bool renderOnly)
    {
        Window other = null;
        try
        {
            var panel = app.SettingsWindow.Panel;
            await Until(() => panel.CodecCheckFinished, "GPU codec check did not finish.");
            Require(app.Recorder.Paused && app.Recorder.CaptureProcessId == 0, "Presentation check started capture.");
            Require(GetWindowDisplayAffinity(app.SettingsWindow.TryGetPlatformHandle().Handle, out uint settingsAffinity) && settingsAffinity == 0, "Window-mode Settings requested capture exclusion.");
            Require(!Control<NumericUpDown>(panel, "DisplayIndex").IsEnabled && Control<TextBlock>(panel, "NativeResolutionPolicy").Text.Contains("fit on resize"), "Window-mode resolution/display policy is misleading.");
            Require(!Control<Button>(panel, "QuickSaveReplay").IsEnabled, "Paused Settings advertised Save as available.");
            for (int i = 0; i < 4; i++) { panel.SelectPage(i); await Task.Delay(100); Render(app.SettingsWindow, "settings-" + i); }
            panel.SelectPage(0); Control<ComboBox>(panel, "CaptureMode").SelectedIndex = 0;
            Require(Control<NumericUpDown>(panel, "DisplayIndex").IsEnabled && app.Recorder.Config.CaptureMode == "window", "Pending monitor selection changed the applied source.");
            Control<ComboBox>(panel, "CaptureMode").SelectedIndex = 1;
            app.ToggleOverlay(); await Task.Delay(150);
            Require(app.SettingsWindow.OverlayVisible && !app.SettingsWindow.Overlay.SaveAction.IsEnabled, "Paused sidebar actions were misleading.");
            Require(GetWindowDisplayAffinity(app.SettingsWindow.OverlaySurface.TryGetPlatformHandle().Handle, out uint renderedAffinity) && renderedAffinity == 0, "Window-mode sidebar requested capture exclusion.");
            Render(app.SettingsWindow.OverlaySurface, "sidebar-paused"); app.SettingsWindow.Dismiss();
            s_report["renderedAllPagesAndPausedSidebar"] = true;
            if (renderOnly)
            {
                s_report["captureStarted"] = false; s_report["result"] = "incomplete";
                s_report["reason"] = "Rendering checks passed; focus acceptance not run after the earlier Windows foreground denial.";
                return;
            }
            other = new Window { Title = "F10 window-mode focus target", Width = 480, Height = 240 };
            other.Show(); other.Activate();
            Native.ShowWindow(other.TryGetPlatformHandle().Handle, 9);
            s_report["foregroundRequestAccepted"] = Native.SetForegroundWindow(other.TryGetPlatformHandle().Handle);
            await Until(() => Native.GetForegroundWindow() == other.TryGetPlatformHandle().Handle, "Windows did not grant foreground activation to the owned focus fixture.");
            app.ToggleOverlay(); await Task.Delay(150);
            Require(app.SettingsWindow.OverlayVisible && !app.SettingsWindow.Overlay.SaveAction.IsEnabled, "Paused sidebar actions were misleading.");
            Require(GetWindowDisplayAffinity(app.SettingsWindow.OverlaySurface.TryGetPlatformHandle().Handle, out uint overlayAffinity) && overlayAffinity == 0, "Window-mode sidebar requested capture exclusion.");
            Require(GetWindowDisplayAffinity(app.SettingsWindow.OverlayBackdrop.TryGetPlatformHandle().Handle, out uint backdropAffinity) && backdropAffinity == 0, "Window-mode backdrop requested capture exclusion.");
            Render(app.SettingsWindow.OverlaySurface, "sidebar-paused"); app.SettingsWindow.Dismiss();
            Require(Native.GetForegroundWindow() == other.TryGetPlatformHandle().Handle, "Dismissal failed to restore the previous task-owned window.");
            Require(app.Recorder.Paused && app.Recorder.CaptureProcessId == 0, "Presentation or focus checks changed recording intent.");
            s_report["ordinaryWindowModeSurfacesAndFocus"] = true; s_report["pendingSourceDoesNotApply"] = true; s_report["disabledPausedSaveActions"] = true;
            s_report["captureStarted"] = false; s_report["result"] = "passed";
        }
        catch (Exception ex) { s_report["result"] = "failed"; s_report["error"] = ex.ToString(); }
        finally { other?.Close(); File.WriteAllText(Path.Combine(s_data, "verification.json"), JsonSerializer.Serialize(s_report, new JsonSerializerOptions { WriteIndented = true })); app.Quit(); }
    }
    static async Task Until(Func<bool> condition, string error, int milliseconds = 15000)
    {
        var timer = Stopwatch.StartNew(); while (!condition() && timer.ElapsedMilliseconds < milliseconds)
        {
            await Task.Delay(50);
        }
        Require(condition(), error);
    }
    // Focus regression only: paused, no capture/screenshot/settings submission or input injection.
    static async Task CheckFocusAsync(App app)
    {
        Window other = null;
        try
        {
            await Until(() => app.SettingsWindow.Panel.CodecCheckFinished, "GPU codec check did not complete.");
            other = new Window { Title = "F10 focus verification target", Width = 480, Height = 240 };
            other.Show(); other.Activate();
            await Until(() => Native.GetForegroundWindow() == other.TryGetPlatformHandle().Handle, "Focus target could not activate.");
            app.OpenSettings(); app.ToggleOverlay();
            other.Activate();
            await Until(() => Native.GetForegroundWindow() == other.TryGetPlatformHandle().Handle, "Focus target could not regain focus.");
            app.SettingsWindow.Dismiss(); await Task.Delay(200);
            Require(app.SettingsWindow.IsVisible && Native.GetForegroundWindow() == other.TryGetPlatformHandle().Handle, "Restoring Settings stole focus after switching away.");
            Require(app.SettingsWindow.ShowActivated, "Temporary nonactivating restore changed future Settings behavior.");
            s_report["restoredSettingsDoesNotStealFocus"] = true;
            app.OpenSettings();
            await Until(() => Native.GetForegroundWindow() == app.SettingsWindow.TryGetPlatformHandle().Handle, "Explicit Settings open no longer activates.");
            app.ToggleOverlay(); app.SettingsWindow.Dismiss(); await Task.Delay(200);
            Require(app.SettingsWindow.IsVisible && Native.GetForegroundWindow() == app.SettingsWindow.TryGetPlatformHandle().Handle, "Dismissal did not restore previously focused Settings.");
            Require(app.Recorder.Paused && app.Recorder.CaptureProcessId == 0, "Focus-only check started recording.");
            s_report["explicitSettingsActivationAndOwnedFocusRestoration"] = true;
            s_report["captureStarted"] = false; s_report["result"] = "passed";
        }
        catch (Exception ex) { s_report["result"] = "failed"; s_report["error"] = ex.ToString(); Environment.ExitCode = 1; }
        finally
        {
            other?.Close();
            File.WriteAllText(Path.Combine(s_data, "verification.json"), JsonSerializer.Serialize(s_report, new JsonSerializerOptions { WriteIndented = true })); app.Quit();
        }
    }
    static T Control<T>(SettingsPanel panel, string name) where T : Avalonia.Controls.Control => panel.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);
    static void Render(Avalonia.Controls.Control control, string name)
    {
        using var bitmap = new RenderTargetBitmap(new Avalonia.PixelSize((int)control.Bounds.Width, (int)control.Bounds.Height), new Avalonia.Vector(96, 96)); bitmap.Render(control); bitmap.Save(Path.Combine(s_data, name + ".png"), PngBitmapEncoderOptions.Default);
    }
    static async Task CheckAsync(App app)
    {
        Process fixture = null;
        try
        {
            await Until(() => app.SettingsWindow.Panel.CodecCheckFinished, "GPU codec check did not complete.");
            var panel = app.SettingsWindow.Panel; var recorder = app.Recorder;
            s_report["theme"] = app.SettingsWindow.ActualThemeVariant.ToString();
            Require(Native.IsWindowVisible(app.SettingsWindow.TryGetPlatformHandle().Handle), "Hidden startup left Settings invisible.");
            Require(recorder.CaptureProcessId == 0 && recorder.Paused, "Paused launch started capture."); s_report["hiddenSettingsAndPausedLaunch"] = true;
            var available = Control<ComboBox>(panel, "VideoCodec").Items.Cast<EncoderOption>().ToArray(); Require(available.Length > 0, "No usable GPU encoders."); s_report["availableCodecs"] = available.Select(c => c.Codec).ToArray();
            foreach (int page in Enumerable.Range(0, 4)) { panel.SelectPage(page); await Task.Delay(100); Render(panel, "settings-" + new[] { "capture", "audio", "controls", "storage" }[page]); }
            app.SettingsWindow.WindowState = WindowState.Minimized; app.OpenSettings(); await Task.Delay(100); Require(app.SettingsWindow.WindowState == WindowState.Normal && Native.IsWindowVisible(app.SettingsWindow.TryGetPlatformHandle().Handle), "Minimized Settings was not restored.");
            app.SettingsWindow.Width = 780; app.SettingsWindow.Height = 620; panel.SelectPage(0); await Task.Delay(100); Render(panel, "settings-minimum");
            var apply = Control<Button>(panel, "ApplySettings"); Require(apply.TranslatePoint(new Avalonia.Point(0, apply.Bounds.Height), panel)?.Y <= panel.Bounds.Height, "Apply footer is outside the minimum window.");
            app.SettingsWindow.Width = 900; app.SettingsWindow.Height = 820;
            Control<NumericUpDown>(panel, "ReplayMinutes").Value = 7; Control<NumericUpDown>(panel, "BitrateMbps").Value = 31; Control<ComboBox>(panel, "FramesPerSecond").SelectedItem = 120;
            Control<ComboBox>(panel, "VideoCodec").SelectedItem = available.Last();
            panel.SelectPage(1); Control<CheckBox>(panel, "SystemAudio").IsChecked = false;
            Require(Control<TextBlock>(panel, "AudioFormat").Text.Contains("no audio track") && Control<TextBlock>(panel, "PlaybackDevicePolicy").Text.Contains("Not used") && Control<TextBlock>(panel, "RollingCacheEstimate").Text.Contains("1666"), "Disabled audio still claims an audio track or consumes estimated cache.");
            Control<CheckBox>(panel, "SystemAudio").IsChecked = true;
            Require(Control<TextBlock>(panel, "AudioFormat").Text.Contains("AAC") && Control<TextBlock>(panel, "RollingCacheEstimate").Text.Contains("1677"), "Audio summary/estimate did not update before Apply.");
            Control<CheckBox>(panel, "SystemAudio").IsChecked = false; s_report["pendingAudioSummaryAndEstimate"] = true;
            panel.SelectPage(2); Control<CheckBox>(panel, "StartWithWindows").IsChecked = false;
            Control<ComboBox>(panel, "SaveKey").SelectedIndex = 3; Control<ComboBox>(panel, "OverlayKey").SelectedIndex = 3;
            Require(!await panel.ApplyAsync() && panel.Error.Contains("different shortcuts"), "Duplicate shortcuts were accepted.");
            Control<ComboBox>(panel, "OverlayKey").SelectedIndex = 4; Control<ComboBox>(panel, "ScreenshotKey").SelectedIndex = 7;
            panel.SelectPage(3); Control<TextBox>(panel, "ScreenshotDirectory").Text = Path.Combine(s_data, "custom screenshots");
            // Dismissing and reopening the overlay must preserve pending edits and pause.
            var editorSize = new Avalonia.Size(app.SettingsWindow.Width, app.SettingsWindow.Height);
            app.ToggleOverlay(); await Task.Delay(100); Require(app.SettingsWindow.OverlayVisible, "Overlay did not open.");
            Require(app.SettingsWindow.OverlaySurface.Content is OverlayPanel && !app.SettingsWindow.Overlay.SaveAction.IsEnabled, "Paused overlay did not show honest quick actions.");
            Render(app.SettingsWindow.OverlaySurface, "quick-overlay-paused"); app.ToggleOverlay(); await Task.Delay(100);
            Require(Math.Abs(app.SettingsWindow.Width - editorSize.Width) < 1 && Math.Abs(app.SettingsWindow.Height - editorSize.Height) < 1, "Overlay changed the editor's size."); s_report["overlayPreservesEditorGeometry"] = true;
            panel.SelectPage(0); Require(Control<NumericUpDown>(panel, "ReplayMinutes").Value == 7 && recorder.Paused, "Overlay lost edits or changed pause."); s_report["overlayPreservesEditsAndPause"] = true;
            s_failStartup = true; Require(!await panel.ApplyAsync() && recorder.Config.ReplayMinutes == 1 && Settings.Load(Path.Combine(s_data, "settings.json")).ReplayMinutes == 1 && recorder.Paused, "A failed startup update changed live or persisted capture configuration."); s_report["failedApplyRollback"] = true;
            Require(await panel.ApplyAsync(), "Settings submission failed: " + panel.Error);
            Require(recorder.Config.ReplayMinutes == 7 && recorder.Config.FramesPerSecond == 120 && recorder.Config.BitrateMbps == 31 && !recorder.Config.SystemAudio && recorder.Config.ScreenshotDirectory.EndsWith("custom screenshots") && recorder.Paused, "An edited value was lost.");
            Require(recorder.Config.SaveKey == 115 && recorder.Config.OverlayKey == 116 && recorder.Config.ScreenshotKey == 119, "Shortcut edits were lost.");
            Require(Settings.Load(Path.Combine(s_data, "settings.json")).VideoCodec == available.Last().Codec, "Modern JSON reload lost the codec.");
            s_report["settingsSubmissionAndLegacySchema"] = true;
            fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath, CaptureSession.Quote(s_data) + " --fixture") { UseShellExecute = false, CreateNoWindow = true });
            await Until(() => fixture.MainWindowHandle != IntPtr.Zero, "External fixture window did not appear."); ActivateFixture(fixture);
            recorder.SampleForeground(); string expectedApplication = recorder.ApplicationName;
            s_report["captureExclusion"] = await CaptureExclusionChecks.Run(app, s_data, () => ActivateFixture(fixture));
            SendKey(116, s_shortcutModifiers); await Until(() => app.SettingsWindow.OverlayVisible, "Registered overlay shortcut failed.");
            SendKey(27, 0); await Until(() => !app.SettingsWindow.OverlayVisible, "Escape did not dismiss the overlay.");
            Require(Native.GetForegroundWindow() == fixture.MainWindowHandle, "Overlay did not return focus."); s_report["globalOverlayShortcutAndFocus"] = true;
            app.Notice.Present("Migration check", "Passive notification", NotificationKind.Success, 1200, app.SettingsWindow); await Task.Delay(150);
            Require(Native.GetForegroundWindow() == fixture.MainWindowHandle, "Notification stole focus.");
            long styles = WindowStyles.Get(app.Notice.TryGetPlatformHandle().Handle, -20).ToInt64(); Require((styles & 0x08080020) == 0x08080020, "Passive notification styles are missing.");
            var point = new Point { X = app.Notice.Position.X + 60, Y = app.Notice.Position.Y + 50 };
            Require(WindowFromPoint(point) == fixture.MainWindowHandle, "Notification intercepts mouse hit testing.");
            Render(app.Notice, "notification"); await Until(() => !app.Notice.IsVisible, "Notification did not dismiss.", 3000); s_report["passiveNotificationAndDismissal"] = true;
            app.Notice.Present("Short notice", "Replaced by saving", NotificationKind.Info, 120, app.SettingsWindow); await Task.Delay(50);
            app.Notice.Present("Saving replay…", "Recording continues.", NotificationKind.Info, 0, app.SettingsWindow); await Task.Delay(400);
            Require(app.Notice.IsVisible && app.Notice.Heading == "Saving replay…", "An old timeout hid persistent saving.");
            app.Notice.Present("Replay saved", "Replacement gets its own dwell.", NotificationKind.Success, 500, app.SettingsWindow); await Task.Delay(250);
            Require(app.Notice.IsVisible, "Replacement inherited the previous notice timeout.");
            await Until(() => !app.Notice.IsVisible, "Replacement notice never dismissed.", 2500); s_report["notificationReplacementLifetime"] = true;
            SendKey(119, s_shortcutModifiers); await Until(() => recorder.LastScreenshot != null, "Screenshot shortcut did not save.", 20000);
            using (var image = System.Drawing.Image.FromFile(recorder.LastScreenshot)) Require(image.Width == Forms.Screen.PrimaryScreen.Bounds.Width && image.Height == Forms.Screen.PrimaryScreen.Bounds.Height, "Screenshot lost native resolution.");
            Require(recorder.Paused && recorder.LastScreenshot.StartsWith(recorder.Config.ScreenshotDirectory), "Screenshot destination or paused state changed."); s_report["pausedScreenshotShortcut"] = recorder.LastScreenshot;
            string firstScreenshot = recorder.LastScreenshot; app.ToggleOverlay(); app.SettingsWindow.Overlay.ScreenshotAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => recorder.LastScreenshot != firstScreenshot, "Overlay screenshot action failed.", 20000);
            Require(!app.SettingsWindow.OverlayVisible && File.Exists(firstScreenshot), "Screenshot lost the previous image or left the overlay open."); s_report["overlayScreenshot"] = recorder.LastScreenshot;
            // Replay action shares the production engine and native save shortcut.
            Control<ToggleSwitch>(panel, "RecordingEnabled").IsChecked = true; await Until(() => recorder.Ready, "Replay switch did not resume capture.", 25000); await Task.Delay(5500);
            string saved = null; bool? success = null; recorder.Saved += (file, ok) => { saved = file; success = ok; };
            ActivateFixture(fixture); recorder.SampleForeground(); expectedApplication = recorder.ApplicationName; SendKey(115, s_shortcutModifiers);
            await Until(() => success != null, "Replay shortcut did not finish saving.", 20000); Require(success == true, "Replay failed: " + saved);
            Require(Path.GetFileName(Path.GetDirectoryName(saved)) == ApplicationFolders.FolderName(expectedApplication), "Save lost the foreground application folder.");
            s_report["hotkeyReplayClip"] = saved; s_report["applicationName"] = expectedApplication; int capture = recorder.CaptureProcessId; await Task.Delay(1000); Require(capture != 0 && recorder.CaptureProcessId == capture, "Capture did not continue after save.");
            success = null; ActivateFixture(fixture); app.ToggleOverlay();
            Require(app.SettingsWindow.Overlay.SaveAction.IsEnabled, "Ready overlay Save action stayed disabled.");
            Render(app.SettingsWindow.OverlaySurface, "quick-overlay-ready"); app.SettingsWindow.Overlay.SaveAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); app.ToggleOverlay();
            await Until(() => success != null, "Overlay Save replay did not finish.", 20000);
            Require(success == true && Path.GetFileName(Path.GetDirectoryName(saved)) == ApplicationFolders.FolderName(expectedApplication), "Overlay save lost the foreground application."); s_report["overlayReplayClip"] = saved;
            // Recovery must replace only this test recorder's encoder.
            Control<ToggleSwitch>(panel, "RecordingEnabled").IsChecked = false; await Until(() => recorder.CaptureProcessId == 0 && recorder.Paused, "Replay switch did not pause capture."); recorder.Pause(false); await Until(() => recorder.Ready, "Resume did not become ready.", 25000);
            capture = recorder.CaptureProcessId; using (var encoder = Process.GetProcessById(capture)) encoder.Kill();
            await Until(() => recorder.CaptureProcessId != 0 && recorder.CaptureProcessId != capture && recorder.Ready, "Modern supervisor did not recover after encoder failure.", 30000); s_report["encoderRecovery"] = true;
            capture = recorder.CaptureProcessId; Native.PostMessage(Native.FindWindow(null, App.ControlTitle), 0x007E, IntPtr.Zero, IntPtr.Zero);
            await Until(() => recorder.CaptureProcessId != 0 && recorder.CaptureProcessId != capture && recorder.Ready, "Native display-change notification did not rebuild capture.", 25000); s_report["displayChangeRouting"] = true;
            recorder.Pause(true); await Until(() => recorder.CaptureProcessId == 0, "Final pause did not stop capture.");
            var media = await Task.Run(() => VerifyMedia(s_data)); s_report["media"] = media;
            s_report["result"] = "passed";
        }
        catch (Exception ex) { s_report["result"] = "failed"; s_report["error"] = ex.ToString(); Environment.ExitCode = 1; }
        finally
        {
            if (fixture != null)
            {
                if (!fixture.HasExited)
                {
                    fixture.CloseMainWindow();
                    if (!fixture.WaitForExit(2000))
                    {
                        fixture.Kill();
                    }
                }
                fixture.Dispose();
            }
            File.WriteAllText(Path.Combine(s_data, "verification.json"), JsonSerializer.Serialize(s_report, new JsonSerializerOptions { WriteIndented = true })); app.Quit();
        }
    }
    static List<string> VerifyMedia(string root)
    {
        var files = new List<string>(); var choices = EncoderCapabilities.Probe(MediaDependency.ResolveExecutable());
        foreach (var choice in choices)
        {
            var config = new Settings { ReplayMinutes = 1, FramesPerSecond = choice.Codec == "h264_nvenc" ? 24 : 60, BitrateMbps = 5, VideoCodec = choice.Codec };
            using var replays = new ReplayCache();
            var session = new CaptureSession(config, Path.Combine(root, "codec-cache"), true);
            var sessionId = replays.RegisterSession(session);
            for (int i = 0; i < 14; i++) { Thread.Sleep(500); replays.Maintain(sessionId); Require(!session.HasExited, session.ErrorTail); }
            var save = replays.TrySave(sessionId, Stopwatch.GetTimestamp(), Path.Combine(root, "codec-clips", choice.Codec));
            Require(save.Accepted, save.Rejection); var result = save.Completion.GetAwaiter().GetResult();
            Require(result.Succeeded, result.Error); files.Add(result.File);
        }
        // Exercise .NET 10's COM/WASAPI interop with real display + system audio.
        var actual = new Settings { ReplayMinutes = 1, FramesPerSecond = 30, BitrateMbps = 5, SystemAudio = true };
        using (var replays = new ReplayCache())
        {
            var session = new CaptureSession(actual, Path.Combine(root, "desktop-cache"), false);
            var sessionId = replays.RegisterSession(session);
            for (int i = 0; i < 22; i++) { Thread.Sleep(500); replays.Maintain(sessionId); Require(!session.HasExited, session.ErrorTail); }
            var save = replays.TrySave(sessionId, Stopwatch.GetTimestamp(), Path.Combine(root, "desktop-clip"));
            Require(save.Accepted, save.Rejection); var result = save.Completion.GetAwaiter().GetResult();
            Require(result.Succeeded, result.Error); files.Add(result.File);
        }
        return files;
    }
    static void Fixture()
    {
        Forms.Application.EnableVisualStyles(); using var form = new Forms.Form { Text = "F10 migration fullscreen fixture", FormBorderStyle = Forms.FormBorderStyle.None, StartPosition = Forms.FormStartPosition.Manual, Bounds = Forms.Screen.PrimaryScreen.Bounds, BackColor = System.Drawing.Color.FromArgb(32, 72, 52) };
        form.Controls.Add(new Forms.Label { Text = "F10 Recorder · migration verification", AutoSize = true, ForeColor = System.Drawing.Color.White, Font = new System.Drawing.Font("Segoe UI", 28), Location = new System.Drawing.Point(80, 120) }); Forms.Application.Run(form);
    }
    static void ActivateFixture(Process fixture)
    {
        fixture.Refresh(); var handle = fixture.MainWindowHandle; Native.SetForegroundWindow(handle);
        if (Native.GetForegroundWindow() != handle)
        {
            var point = new Point { X = Forms.Screen.PrimaryScreen.Bounds.Left + 15, Y = Forms.Screen.PrimaryScreen.Bounds.Top + 150 };
            Require(WindowFromPoint(point) == handle, "Controlled fixture is not at the activation point."); SetCursorPos(point.X, point.Y); SendMouse(); Native.SetForegroundWindow(handle);
        }
        Require(Native.GetForegroundWindow() == handle, "Controlled fixture could not become foreground.");
    }
    static void SendKey(ushort key, int modifiers)
    {
        ushort[] keys = [(ushort)((modifiers & 2) != 0 ? 0x11 : 0), (ushort)((modifiers & 1) != 0 ? 0x12 : 0), (ushort)((modifiers & 4) != 0 ? 0x10 : 0)];
        var inputs = keys.Where(k => k != 0).Select(k => Keyboard(k, false)).ToList(); inputs.Add(Keyboard(key, false)); inputs.Add(Keyboard(key, true)); inputs.AddRange(keys.Where(k => k != 0).Reverse().Select(k => Keyboard(k, true))); Require(SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>()) == inputs.Count, "Keyboard stimulus failed.");
    }
    static Input Keyboard(ushort key, bool up) => new() { Type = 1, Data = new InputUnion { Keyboard = new KeyboardInput { Key = key, Flags = up ? 2u : 0u } } };
    static void SendMouse() { var inputs = new[] { new Input { Type = 0, Data = new InputUnion { Mouse = new MouseInput { Flags = 2 } } }, new Input { Type = 0, Data = new InputUnion { Mouse = new MouseInput { Flags = 4 } } } }; Require(SendInput(2, inputs, Marshal.SizeOf<Input>()) == 2, "Fixture activation click failed."); }
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputUnion Data; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyboardInput Keyboard; }
    [StructLayout(LayoutKind.Sequential)] struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
}
