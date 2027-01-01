using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace F10Recorder;

internal sealed class SettingsWindow : Window
{
    readonly IWindowsRecorder _recorder;
    internal string NotificationDisplayName => _recorder.NotificationDisplayName;
    internal SettingsPanel Panel
    {
        get;
    }
    internal OverlayPanel Overlay
    {
        get;
    }
    internal bool OverlayVisible => _overlay?.IsVisible == true;
    internal Window OverlaySurface => _overlay;
    internal Window OverlayBackdrop => _backdrop;
    internal event Action VisibilityChanged;
    Window _backdrop, _overlay;
    bool _wasVisible, _exiting, _dismissingOverlay;
    IntPtr _previousWindow;
    public SettingsWindow(IWindowsRecorder recorder)
    {
        _recorder = recorder;
        Title = RecorderHost.Development ? "F10 (Development)" : "F10 Recorder";
        Width = 900;
        Height = 820;
        MinWidth = 780;
        MinHeight = 420;
        Background = Ui.Background;
        Icon = Ui.TrayIcon(true);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Panel = new SettingsPanel(recorder);
        Panel.CloseRequested = Dismiss;
        Content = Panel;
        Overlay = new OverlayPanel(recorder, Dismiss, () =>
            {
                Dismiss();
                ShowSettings();
            });
        CaptureVisibility.Exclude(this);
        Closing += (_, e) =>
        {
            if (!_exiting)
            {
                e.Cancel = true;
                Dismiss();
            }
        };
    }
    internal void ShowSettings()
    {
        if (OverlayVisible)
        {
            Dismiss();
        }
        Content = Panel;
        if (!IsVisible)
        {
            Show();
        }
        BringForward(this);
        UpdateState();
        VisibilityChanged?.Invoke();
    }
    internal void UpdateState()
    {
        Panel.UpdateState();
        Overlay.UpdateState();
    }
    static void BringForward(Window window)
    {
        window.WindowState = WindowState.Normal;
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle != IntPtr.Zero)
        {
            Native.ShowWindow(handle, 9);
            Native.SetForegroundWindow(handle);
        }
        window.Activate();
    }
    internal void ToggleOverlay()
    {
        if (OverlayVisible)
        {
            Dismiss();
            return;
        }
        _previousWindow = Native.GetForegroundWindow();
        _wasVisible = IsVisible;
        var area = Native.DisplayBounds(_previousWindow);
        double scale = Screens.ScreenFromPoint(new PixelPoint(area.Left, area.Top))?.Scaling ?? 1;
        Hide();
        _overlay = new Window
        {
            Title = "F10 Recorder Replay Controls",
            WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false,
            Topmost = true,
            CanResize = false,
            Background = Ui.Background,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Width = Math.Min(440, area.Width / scale),
            Height = area.Height / scale,
            Position = new PixelPoint(area.Left, area.Top),
            Content = Overlay
        };
        _overlay.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Dismiss();
            }
        };
        _overlay.Closing += (_, e) =>
        {
            if (!_dismissingOverlay)
            {
                e.Cancel = true;
                Dismiss();
            }
        };
        UpdateState();
        _backdrop = new Window
        {
            Title = "F10 Recorder Overlay Backdrop",
            WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false,
            Topmost = true,
            ShowActivated = false,
            Background = Brushes.Black,
            Opacity = 0.16,
            Width = area.Width / scale,
            Height = area.Height / scale,
            Position = new PixelPoint(area.Left, area.Top),
            CanResize = false
        };
        _backdrop.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(_backdrop).Properties.IsLeftButtonPressed)
            {
                Dismiss();
            }
        };
        CaptureVisibility.Exclude(_backdrop);
        CaptureVisibility.Exclude(_overlay);
        _backdrop.Show();
        _overlay.Show();
        BringForward(_overlay);
        Overlay.FocusInitial();
        VisibilityChanged?.Invoke();
    }
    internal void Dismiss()
    {
        if (!OverlayVisible)
        {
            Panel.ClearWindowChoice();
            Hide();
            VisibilityChanged?.Invoke();
            return;
        }
        var current = Native.GetForegroundWindow();
        var handle = _overlay.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        bool restoreFocus = current == handle || current == _backdrop?.TryGetPlatformHandle()?.Handle;
        var closing = _overlay;
        _overlay = null;
        closing.Content = null;
        _dismissingOverlay = true;
        try
        {
            closing.Close();
        }
        finally
        {
            _dismissingOverlay = false;
        }
        _backdrop?.Close();
        _backdrop = null;
        if (_wasVisible)
        {
            // Restoring the editor must not activate it after the user switches away.
            // The previous foreground window is restored explicitly below when owned.
            bool activate = ShowActivated;
            ShowActivated = false;
            try
            {
                Show();
            }
            finally
            {
                ShowActivated = activate;
            }
        }
        if (restoreFocus && Native.IsWindow(_previousWindow))
        {
            Native.SetForegroundWindow(_previousWindow);
        }
        VisibilityChanged?.Invoke();
    }
    internal void DismissOverlayForScreenshot()
    {
        if (OverlayVisible)
        {
            Dismiss();
        }
        // A previously visible Settings window is also excluded from the screenshot.
        if (IsVisible)
        {
            Panel.ClearWindowChoice();
            Hide();
        }
        VisibilityChanged?.Invoke();
    }
    internal void PrepareExit()
    {
        _exiting = true;
        _wasVisible = false;
        Panel.ClearWindowChoice();
        Dismiss();
    }
}
