using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using System.Windows.Input;
using System.Web.Script.Serialization;

namespace F10Recorder;

internal sealed class ActionCommand(Action action) : ICommand
{
    public event EventHandler CanExecuteChanged
    {
        add
        {
        }
        remove
        {
        }
    }
    public bool CanExecute(object parameter) => true;
    public void Execute(object parameter) => action();
}

public sealed class App : Application
{
    internal static string DataDirectory, ControlTitle = HotkeyWindow.ControlTitle;
    internal static string[] Arguments = [];
    internal static Func<string, Action<Action>, bool, string, IWindowsRecorder> RecorderFactory;
    internal static Action<App> Started;
    internal IWindowsRecorder Recorder;
    internal SettingsWindow SettingsWindow;
    internal NoticeWindow Notice;
    StorageNoticeStack noticeStack;
    TrayIcon tray;
    DesktopStatusWriter _statusWriter;
    DispatcherTimer timer;
    IClassicDesktopStyleApplicationLifetime desktop;
    NativeMenuItem statusItem, pauseItem;
    bool exiting, quitting;

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
        Resources["SystemAccentColor"] = Color.Parse("#53C58B");
        Resources["SystemControlHighlightAccentBrush"] = new SolidColorBrush(Color.Parse("#53C58B"));
        Ui.AddStyles(Styles);
    }
    public override void OnFrameworkInitializationCompleted()
    {
        desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime;
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DataDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F10Recorder");
        string directory = DataDirectory;
        _statusWriter = new DesktopStatusWriter(json => DesktopStatusWriter.Replace(directory, json));
        Action<Action> dispatch = action => Dispatcher.UIThread.Post(() =>
            {
                if (!exiting)
                {
                    action();
                }
            });
        // Production always uses the independent worker; verification supplies its direct host here.
        Recorder = RecorderFactory?.Invoke(DataDirectory, dispatch, Arguments.Contains("--paused"), ControlTitle) ?? new WorkerRecorder(DataDirectory, dispatch, Arguments.Contains("--paused"), ControlTitle);
        CaptureVisibility.Configure(Recorder.Config, Recorder.CaptureModeKnown);
        SettingsWindow = new SettingsWindow(Recorder);
        noticeStack = new StorageNoticeStack();
        Notice = noticeStack.Transient;
        SettingsWindow.Panel.Notices.Attach(noticeStack);
        SettingsWindow.Overlay.Notices.Attach(noticeStack);
        Recorder.Changed += Update;
        Recorder.OpenSettingsRequested += OpenSettings;
        Recorder.OverlayRequested += ToggleOverlay;
        Recorder.QuitRequested += Quit;
        Recorder.Notification += PresentNotice;
        Recorder.PreparingScreenshot += () =>
        {
            SettingsWindow.DismissOverlayForScreenshot();
            noticeStack.HideForScreenshot();
        };
        SettingsWindow.VisibilityChanged += () =>
        {
            noticeStack.Reposition(SettingsWindow);
            Update();
        };
        var menu = new NativeMenu();
        statusItem = new NativeMenuItem(Recorder.Paused ? "Paused" : "Starting replay buffer…") { IsEnabled = false };
        menu.Items.Add(statusItem);
        void Item(string name, Action action)
        {
            var item = new NativeMenuItem(name);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Item("Save replay", Recorder.SaveReplay);
        Item("Take screenshot", Recorder.TakeScreenshot);
        Item("Open screenshots", () => OpenFolder(Recorder.Config.ScreenshotDirectory));
        Item("Open clips", () => OpenFolder(Recorder.Config.OutputDirectory));
        Item("Settings…", OpenSettings);
        Item("Open overlay", ToggleOverlay);
        pauseItem = new NativeMenuItem("Pause recording");
        pauseItem.Click += (_, _) => Recorder.Pause(!Recorder.Paused);
        menu.Items.Add(pauseItem);
        Item("Restart buffer", Recorder.Restart);
        Item("Repair recording engine", async () =>
            {
                try
                {
                    await Recorder.RepairMediaAsync();
                    PresentNotice(
                        "Recording engine ready",
                        "The approved recording engine is available.",
                        NotificationKind.Success,
                        4000);
                }
                catch (Exception ex)
                {
                    PresentNotice("Recording engine repair failed", ex.Message, NotificationKind.Warning, 6000);
                }
            });
        menu.Items.Add(new NativeMenuItemSeparator());
        Item("Quit", Quit);
        tray = new TrayIcon
        {
            Icon = Ui.TrayIcon(false),
            Menu = menu,
            ToolTipText = "F10 Recorder",
            IsVisible = true,
            Command = new ActionCommand(OpenSettings)
        };
        TrayIcon.SetIcons(this, new TrayIcons { tray });
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            Recorder.SampleForeground();
            WriteStatus();
        };
        timer.Start();
        desktop.Exit += (_, _) =>
        {
            if (!exiting)
            {
                DisposeRecorder();
            }
        };
        if (Arguments.Contains("--settings") || !Recorder.SaveRegistered || !Recorder.OverlayRegistered || !Recorder.ScreenshotRegistered)
        {
            OpenSettings();
        }
        if (Arguments.Contains("--overlay"))
        {
            ToggleOverlay();
        }
        if (Arguments.Contains("--screenshot"))
        {
            Recorder.TakeScreenshot();
        }
        Update();
        base.OnFrameworkInitializationCompleted();
        Started?.Invoke(this);
    }
    internal void OpenSettings()
    {
        Recorder.SampleForeground();
        SettingsWindow.ShowSettings();
        Update();
    }
    internal void ToggleOverlay()
    {
        Recorder.SampleForeground();
        SettingsWindow.ToggleOverlay();
        Update();
    }
    void PresentNotice(string title, string message, NotificationKind kind, int duration)
    {
        // A worker batch may already include recovery. Use the current snapshot
        // for target warnings, including on attach when old events are skipped.
        if (kind == NotificationKind.TargetWarning)
        {
            noticeStack.ObserveTarget(
                Recorder.Phase,
                Recorder.State,
                Recorder.Paused,
                Recorder.ScreenshotInProgress,
                SettingsWindow,
                true);
        }
        else
        {
            noticeStack.Present(title, message, kind, duration, SettingsWindow);
        }
        Update();
    }
    internal void Update()
    {
        CaptureVisibility.Configure(Recorder.Config, Recorder.CaptureModeKnown);
        var metrics = Recorder.Metrics;
        noticeStack.ObserveTarget(
            Recorder.Phase,
            Recorder.State,
            Recorder.Paused,
            Recorder.ScreenshotInProgress,
            SettingsWindow);
        noticeStack.Observe(metrics?.ReplayStorageSafetyHeld == true, Recorder.ScreenshotInProgress, SettingsWindow,
            metrics?.ReplayStorageSafetyReason, metrics?.ReplayStorageSafetyHoldId);
        var status = ReplayPresentation.Describe(
            Recorder.Phase,
            Recorder.State,
            Recorder.Paused,
            Recorder.Ready,
            Recorder.CanSave,
            Recorder.Applying,
            Recorder.Saving,
            Recorder.SaveRegistered,
            Recorder.Metrics?.BufferedSeconds ?? 0,
            Recorder.CanQueueReplay);
        SettingsWindow.UpdateState();
        statusItem.Header = status.Heading;
        pauseItem.Header = Recorder.Paused ? "Resume recording" : "Pause recording";
        tray.ToolTipText = "F10 Recorder · " + status.Heading;
        tray.Icon = Ui.TrayIcon(status.Healthy && Recorder.SaveRegistered);
        WriteStatus();
    }
    internal Task CompleteStatusAsync() => _statusWriter?.CompleteAsync() ?? Task.CompletedTask;

    void WriteStatus()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (exiting)
        {
            return;
        }
        // Freeze mutable capture metrics and native window state before handing off to the writer.
        var metrics = Recorder.Metrics;
        string json = new JavaScriptSerializer().Serialize(new
        {
            Ui = "Avalonia",
            UiProcessId = Environment.ProcessId,
            WorkerProcessId = metrics?.WorkerProcessId ?? 0,
            CaptureProcessId = Recorder.CaptureProcessId,
            CaptureMetrics = metrics,
            ControlTitle = ControlTitle,
            Paused = Recorder.Paused,
            CaptureState = Recorder.State,
            CaptureReady = Recorder.Ready,
            CapturePhase = Recorder.Phase.ToString(),
            RecordingEnabled = !Recorder.Paused,
            CanSaveReplay = Recorder.CanSave && !Recorder.Applying && (!Recorder.Saving || Recorder.CanQueueReplay),
            SavingReplay = Recorder.Saving,
            SettingsVisible = SettingsWindow.IsVisible,
            SettingsWindow = SettingsWindow.TryGetPlatformHandle()?.Handle.ToInt64() ?? 0,
            OverlayVisible = SettingsWindow.OverlayVisible,
            OverlayWindow = SettingsWindow.OverlaySurface?.TryGetPlatformHandle()?.Handle.ToInt64() ?? 0,
            OverlayShortcutRegistered = Recorder.OverlayRegistered,
            OverlayShortcut = Recorder.Config.OverlayHotkeyText,
            NotificationVisible = noticeStack.Target.IsVisible || Notice.IsVisible || noticeStack.Problem.IsVisible,
            NotificationTitle = noticeStack.Target.IsVisible ? noticeStack.Target.Heading :
                noticeStack.Problem.IsVisible ? noticeStack.Problem.Heading : Notice.Heading,
            ScreenshotShortcutRegistered = Recorder.ScreenshotRegistered,
            ScreenshotShortcut = Recorder.Config.ScreenshotHotkeyText,
            ScreenshotInProgress = Recorder.ScreenshotInProgress,
            LastScreenshot = Recorder.LastScreenshot,
            CurrentApplication = Recorder.ApplicationName,
            ApplicationFolder = ApplicationFolders.FolderName(Recorder.ApplicationName)
        });
        _statusWriter.Publish(json);
    }
    void OpenFolder(string path)
    {
        try
        {
            RecorderHost.OpenFolder(path);
        }
        catch (Exception ex)
        {
            PresentNotice("Folder could not open", ex.Message, NotificationKind.Warning, 6000);
        }
    }
    internal async void Quit()
    {
        if (exiting || quitting || Recorder.Applying)
        {
            return;
        }
        quitting = true;
        try
        {
            await Recorder.StopAsync();
        }
        catch (Exception ex)
        {
            quitting = false;
            Log.Write(ex.ToString());
            PresentNotice("Recorder could not stop", ex.Message, NotificationKind.Warning, 6000);
            return;
        }
        if (exiting)
        {
            return;
        }
        timer.Stop();
        // Keep quit responsive on a stalled disk. Program retains the lease for any late write.
        await Task.WhenAny(CompleteStatusAsync(), Task.Delay(TimeSpan.FromSeconds(1)));
        if (!exiting)
        {
            DisposeRecorder();
            desktop.Shutdown();
        }
    }
    void DisposeRecorder()
    {
        exiting = true;
        timer?.Stop();
        _ = CompleteStatusAsync();
        tray?.Dispose();
        noticeStack?.Dispose();
        SettingsWindow?.PrepareExit();
        Recorder?.Dispose();
    }
}
