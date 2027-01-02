using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Layout;

namespace F10Recorder;

internal sealed class NoticeWindow : Window
{
    readonly TextBlock _title = Ui.Label("", 14, null, FontWeight.SemiBold), _detail = Ui.Label("", 12, Ui.Muted);
    readonly TextBlock _symbol = Ui.Label("", 24, Ui.Accent, FontWeight.SemiBold);
    readonly Border _frame;
    readonly DispatcherTimer _dismiss = new();
    internal event Action PresentationChanged;
    internal event Action Dismissed;
    int _presentation;
    readonly HashSet<Control> _interacting = [];
    TimeSpan _remaining;
    long _started;
    internal SavedReplay Publication { get; private set; }
    internal bool KeepInActions
    {
        get; set;
    }
    internal bool HasNotice
    {
        get; private set;
    }
    internal bool RequiresDismissal => HasNotice && _remaining == TimeSpan.Zero;
    public string Heading => _title.Text;
    internal string Detail => _detail.Text;
    public NoticeWindow()
    {
        // Register before changing decorations. Avalonia recalculates both styles
        // during Show, so a one-time native style write can be overwritten.
        Win32Properties.AddWindowStylesCallback(this, WindowStyles.Passive);
        IsHitTestVisible = false;
        Title = "F10 Recorder Notification";
        Width = 360;
        Height = 112;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowDecorations = WindowDecorations.None;
        Background = Ui.Background;
        Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(160),
                Easing = new CubicEaseOut()
            }
        };
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("44,*"),
            ColumnSpacing = 14,
            Margin = new Thickness(16, 15, 20, 15)
        };
        _symbol.VerticalAlignment = VerticalAlignment.Center;
        _symbol.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(_symbol);
        var text = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        _title.MaxLines = 2;
        _detail.MaxLines = 2;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _detail.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(_title);
        text.Children.Add(_detail);
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        _frame = new Border
        {
            Background = Ui.Background,
            BorderBrush = Ui.Accent,
            BorderThickness = new Thickness(5, 0, 0, 0),
            Child = content
        };
        Content = _frame;
        if (!WindowStyles.InitializeNotice(TryGetPlatformHandle()?.Handle ?? 0))
        {
            Log.Write("Could not initialize the passive notification layer.");
        }
        CaptureVisibility.Exclude(this);
        _dismiss.Tick += (_, _) => Expire();
    }
    internal void Prepare(string heading, string message, NotificationKind kind, int durationMilliseconds,
        SavedReplay saved = null)
    {
        ++_presentation;
        _dismiss.Stop();
        _interacting.Clear();
        Publication = saved;
        _remaining = TimeSpan.FromMilliseconds(durationMilliseconds);
        SetContent(heading, message, kind);
    }

    internal void MarkInterrupted()
    {
        KeepInActions = false;
        SetContent(RecorderNotifications.WindowInterruptionTitle, RecorderNotifications.InterruptionDetail, NotificationKind.Warning);
    }

    void SetContent(string heading, string message, NotificationKind kind)
    {
        _title.Text = heading;
        _detail.Text = message;
        _frame.BorderBrush = kind == NotificationKind.Warning ? Ui.Warning : Ui.Accent;
        bool expanded = message.Length > 90 || heading.Length > 45;
        Height = expanded ? 144 : 112;
        _detail.MaxLines = expanded ? 4 : 2;
        _symbol.Text = kind == NotificationKind.Warning ? "!" : kind == NotificationKind.Success ? "✓" : "↻";
        _symbol.Foreground = _frame.BorderBrush;
        AutomationProperties.SetName(this, heading + ". " + message);
        HasNotice = true;
        PresentationChanged?.Invoke();
    }
    public void Present(
        string heading,
        string message,
        NotificationKind kind,
        int duration,
        SettingsWindow settings,
        double offset = 0)
    {
        Prepare(heading, message, kind, duration);
        var area = NotificationBounds(settings?.NotificationDisplayName);
        double scale = DisplayScale(area.X, area.Y);
        Width = Math.Max(160, Math.Min(360, area.Width / scale));
        Position = new PixelPoint(area.Right - (int)(Width * scale),
            area.Y + (int)(StackY(area.Height / scale, Height + offset, offset) * scale));
        ShowPrepared();
    }

    internal PixelRect NotificationBounds(string displayName)
    {
        if (!string.IsNullOrEmpty(displayName))
        {
            foreach (var screen in Screens.All)
            {
                var bounds = screen.Bounds;
                string name = Native.DisplayNameAt(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                if (string.Equals(name, displayName, StringComparison.OrdinalIgnoreCase))
                {
                    return bounds;
                }
            }
        }
        // The source display may have disappeared while its loss was being reported.
        return Screens.Primary?.Bounds ?? Screens.All.FirstOrDefault()?.Bounds ?? new PixelRect(0, 0, 360, 144);
    }

    internal double DisplayScale(int left, int top) =>
        Screens.ScreenFromPoint(new PixelPoint(left, top))?.Scaling ?? 1;

    // Clamp the shared margin, never the individual cards.
    internal static double StackY(double available, double total, double offset) =>
        Math.Clamp(available - total, 0, 105) + offset;

    internal void ShowPrepared()
    {
        if (!HasNotice)
        {
            return;
        }
        // Present readable content immediately, including after screenshot preparation.
        Opacity = 1;
        if (!IsVisible)
        {
            Show();
        }
        StartTimer();
    }

    void StartTimer()
    {
        if (_remaining > TimeSpan.Zero && _interacting.Count == 0 && IsVisible && !_dismiss.IsEnabled)
        {
            _started = System.Diagnostics.Stopwatch.GetTimestamp();
            _dismiss.Interval = _remaining;
            _dismiss.Start();
        }
    }

    // Desktop and overlay can both refer to the same passive card.
    // Leaving one surface must not expire it while another still has focus.
    internal void Interact(Control surface, bool active)
    {
        if (!active)
        {
            if (_interacting.Remove(surface))
            {
                StartTimer();
            }
            return;
        }
        if (!HasNotice || Publication == null || !_interacting.Add(surface) || _interacting.Count != 1)
        {
            return;
        }
        PauseTimer();
        // A pointer can arrive during the short fade.
        if (IsVisible)
        {
            ++_presentation;
            Opacity = 1;
        }
    }

    void PauseTimer()
    {
        if (!_dismiss.IsEnabled)
        {
            return;
        }
        _dismiss.Stop();
        _remaining -= System.Diagnostics.Stopwatch.GetElapsedTime(_started);
        if (_remaining <= TimeSpan.Zero)
        {
            // Zero is reserved for persistent problems.
            _remaining = TimeSpan.FromMilliseconds(1);
        }
    }

    void Expire()
    {
        _dismiss.Stop();
        if (_interacting.Count != 0)
        {
            return;
        }
        // A screenshot or interaction can interrupt the fade.
        _remaining = TimeSpan.FromMilliseconds(160);
        int current = ++_presentation;
        Opacity = 0;
        DispatcherTimer.RunOnce(() =>
            {
                if (_presentation != current)
                {
                    return;
                }
                if (KeepInActions)
                {
                    Hide();
                }
                else
                {
                    Dismiss();
                }
            }, TimeSpan.FromMilliseconds(160));
    }
    // Hide synchronously, including during a fade. Keep a pending result
    // through screenshot preparation until it can be shown again.
    internal void Suspend()
    {
        ++_presentation;
        PauseTimer();
        Hide();
    }

    public void Dismiss()
    {
        Suspend();
        HasNotice = false;
        Publication = null;
        _interacting.Clear();
        PresentationChanged?.Invoke();
        Dismissed?.Invoke();
    }
}
