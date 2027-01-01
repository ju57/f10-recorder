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
    internal static Action<string> BeforeBackgroundStatusWrite { get; set; }
    internal IWindowsRecorder Recorder;
    internal SettingsWindow SettingsWindow;
    internal NoticeWindow Notice;
    StorageNoticeStack _noticeStack;
    TrayIcon _tray;
    DesktopStatusWriter _statusWriter;
    DispatcherTimer _timer;
    IClassicDesktopStyleApplicationLifetime _desktop;
    NativeMenuItem _statusItem, _pauseItem;
    bool _exiting, _quitting;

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
        _desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime;
        _desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DataDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F10Recorder");
        string directory = DataDirectory;
        var beforeWrite = RecorderFactory == null ? null : BeforeBackgroundStatusWrite;
        _statusWriter = new DesktopStatusWriter(json =>
        {
            beforeWrite?.Invoke(json);
            DesktopStatusWriter.Replace(directory, json);
        });
        Action<Action> dispatch = action => Dispatcher.UIThread.Post(() =>
            {
                if (!_exiting)
                {
                    action();
                }
            });
        // Production always uses the independent worker; verification supplies its direct host here.
        Recorder = RecorderFactory?.Invoke(DataDirectory, dispatch, Arguments.Contains("--paused"), ControlTitle) ?? new WorkerRecorder(DataDirectory, dispatch, Arguments.Contains("--paused"), ControlTitle);
        CaptureVisibility.Configure(Recorder.Config, Recorder.CaptureModeKnown);
        SettingsWindow = new SettingsWindow(Recorder);
        _noticeStack = new StorageNoticeStack();
        Notice = _noticeStack.Transient;
        SettingsWindow.Panel.Notices.Attach(_noticeStack);
        SettingsWindow.Overlay.Notices.Attach(_noticeStack);
        Recorder.Changed += Update;
        Recorder.OpenSettingsRequested += OpenSettings;
        Recorder.OverlayRequested += ToggleOverlay;
        Recorder.QuitRequested += Quit;
        if (Recorder is WorkerRecorder worker)
        {
            worker.DevelopmentQuitRequested += Quit;
        }
        Recorder.Notification += PresentNotice;
        _noticeStack.AttachRecorder(Recorder);
        Recorder.PreparingScreenshot += () =>
        {
            SettingsWindow.DismissOverlayForScreenshot();
            _noticeStack.HideForScreenshot();
        };
        SettingsWindow.VisibilityChanged += () =>
        {
            _noticeStack.Reposition(SettingsWindow);
            Update();
        };
        var menu = new NativeMenu();
        _statusItem = new NativeMenuItem(Recorder.Paused ? "Paused" : "Starting replay buffer…") { IsEnabled = false };
        menu.Items.Add(_statusItem);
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
        _pauseItem = new NativeMenuItem("Pause recording");
        _pauseItem.Click += (_, _) => Recorder.Pause(!Recorder.Paused);
        menu.Items.Add(_pauseItem);
        Item("Restart buffer", Recorder.Restart);
        Item("Repair recording engine", async () =>
            {
                try
                {
                    await Recorder.RepairMediaAsync();
                    PresentNotice(new(
                        "Recording engine ready",
                        "The approved recording engine is available.",
                        NotificationKind.Success,
                        4000));
                }
                catch (Exception ex)
                {
                    PresentNotice(new("Recording engine repair failed", ex.Message, NotificationKind.Warning, 6000));
                }
            });
        menu.Items.Add(new NativeMenuItemSeparator());
        Item("Quit", Quit);
        _tray = new TrayIcon
        {
            Icon = Ui.TrayIcon(false),
            Menu = menu,
            ToolTipText = "F10 Recorder",
            IsVisible = true,
            Command = new ActionCommand(OpenSettings)
        };
        TrayIcon.SetIcons(this, new TrayIcons { _tray });
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) =>
        {
            Recorder.SampleForeground();
            WriteStatus();
        };
        _timer.Start();
        _desktop.Exit += (_, _) =>
        {
            if (!_exiting)
            {
                DisposeRecorder();
            }
        };
        // The private verification host deliberately registers no global shortcuts.
        if (Arguments.Contains("--settings") || beforeWrite == null
            && (!Recorder.SaveRegistered || !Recorder.OverlayRegistered || !Recorder.ScreenshotRegistered))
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
    void PresentNotice(RecorderNotice notice)
    {
        _noticeStack.PresentFromRecorder(Recorder, notice, SettingsWindow);
        Update();
    }
    internal void Update()
    {
        CaptureVisibility.Configure(Recorder.Config, Recorder.CaptureModeKnown);
        var metrics = Recorder.Metrics;
        _noticeStack.ObserveSource(Recorder, SettingsWindow);
        _noticeStack.Observe(metrics?.ReplayStorageSafetyHeld == true, Recorder.ScreenshotInProgress, SettingsWindow,
            metrics?.ReplayStorageSafetyReason, metrics?.ReplayStorageSafetyHoldId);
        var status = Ui.DescribeReplay(Recorder);
        SettingsWindow.UpdateState();
        _statusItem.Header = status.Heading;
        _pauseItem.Header = Recorder.Paused ? "Resume recording" : "Pause recording";
        _tray.ToolTipText = "F10 Recorder · " + status.Heading;
        _tray.Icon = Ui.TrayIcon(status.Healthy && Recorder.SaveRegistered);
        WriteStatus();
    }
    internal Task CompleteStatusAsync() => _statusWriter?.CompleteAsync() ?? Task.CompletedTask;

    void WriteStatus()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_exiting)
        {
            return;
        }
        // Freeze mutable capture metrics and native window state before handing off to the writer.
        var metrics = Recorder.Metrics;
        var notice = _noticeStack.FirstVisible;
        string json = new JavaScriptSerializer().Serialize(new
        {
            Ui = "Avalonia",
            Development = RecorderHost.Development,
            DevelopmentLaunchId = RecorderHost.DevelopmentLaunchId,
            StartupControlEnabled = SettingsWindow.Panel.StartupControlEnabled,
            UiProcessId = Environment.ProcessId,
            DesktopBuild = BuildIdentity.Current,
            WorkerBuild = (Recorder as WorkerRecorder)?.Build,
            WorkerProcessId = metrics?.WorkerProcessId ?? 0,
            CaptureProcessId = Recorder.CaptureProcessId,
            CaptureMetrics = metrics,
            ControlTitle = ControlTitle,
            Paused = Recorder.Paused,
            CaptureState = Recorder.State,
            CaptureReady = Recorder.Ready,
            CapturePhase = Recorder.Phase.ToString(),
            RecordingEnabled = !Recorder.Paused,
            CanSaveReplay = Recorder.CanSave && !Recorder.Applying,
            SavingReplay = Recorder.Saving,
            SettingsVisible = SettingsWindow.IsVisible,
            SettingsWindow = SettingsWindow.TryGetPlatformHandle()?.Handle.ToInt64() ?? 0,
            OverlayVisible = SettingsWindow.OverlayVisible,
            OverlayWindow = SettingsWindow.OverlaySurface?.TryGetPlatformHandle()?.Handle.ToInt64() ?? 0,
            OverlayShortcutRegistered = Recorder.OverlayRegistered,
            OverlayShortcut = Recorder.Config.OverlayHotkeyText,
            NotificationVisible = notice != null,
            NotificationTitle = notice?.Heading ?? "",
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
            PresentNotice(new("Folder could not open", ex.Message, NotificationKind.Warning, 6000));
        }
    }
    internal void Quit() => Quit(null);

    private async void Quit(DevelopmentExit exit)
    {
        if (_exiting || _quitting || Recorder.Applying)
        {
            return;
        }
        _quitting = true;
        try
        {
            if (exit != null)
            {
                await ((WorkerRecorder)Recorder).StopAsync(exit);
            }
            else
            {
                await Recorder.StopAsync();
            }
        }
        catch (Exception ex)
        {
            _quitting = false;
            Log.Write(ex.ToString());
            PresentNotice(new("Recorder could not stop", ex.Message, NotificationKind.Warning, 6000));
            return;
        }
        if (_exiting)
        {
            return;
        }
        _timer.Stop();
        // Keep quit responsive on a stalled disk. Program retains the lease for any late write.
        await Task.WhenAny(CompleteStatusAsync(), Task.Delay(TimeSpan.FromSeconds(1)));
        if (!_exiting)
        {
            DisposeRecorder();
            _desktop.Shutdown();
        }
    }
    void DisposeRecorder()
    {
        _exiting = true;
        _timer?.Stop();
        _ = CompleteStatusAsync();
        _tray?.Dispose();
        _noticeStack?.Dispose();
        SettingsWindow?.PrepareExit();
        Recorder?.Dispose();
    }
}
