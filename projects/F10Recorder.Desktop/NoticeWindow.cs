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
    readonly TextBlock title = Ui.Label("", 14, null, FontWeight.SemiBold), detail = Ui.Label("", 12, Ui.Muted);
    readonly TextBlock symbol = Ui.Label("", 24, Ui.Accent, FontWeight.SemiBold);
    readonly Border frame;
    readonly DispatcherTimer dismiss = new();
    internal event Action PresentationChanged;
    internal event Action Dismissed;
    int presentation;
    int _durationMilliseconds;
    internal bool KeepInActions
    {
        get; set;
    }
    internal bool HasNotice
    {
        get; private set;
    }
    public string Heading => title.Text;
    internal string Detail => detail.Text;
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
        symbol.VerticalAlignment = VerticalAlignment.Center;
        symbol.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(symbol);
        var text = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        title.MaxLines = 2;
        detail.MaxLines = 2;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(title);
        text.Children.Add(detail);
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        frame = new Border
        {
            Background = Ui.Background,
            BorderBrush = Ui.Accent,
            BorderThickness = new Thickness(5, 0, 0, 0),
            Child = content
        };
        Content = frame;
        if (!WindowStyles.InitializeNotice(TryGetPlatformHandle()?.Handle ?? 0))
        {
            Log.Write("Could not initialize the passive notification layer.");
        }
        CaptureVisibility.Exclude(this);
        dismiss.Tick += (_, _) => Expire();
    }
    internal void Prepare(string heading, string message, NotificationKind kind, int durationMilliseconds)
    {
        ++presentation;
        dismiss.Stop();
        _durationMilliseconds = durationMilliseconds;
        title.Text = heading;
        detail.Text = message;
        frame.BorderBrush = kind == NotificationKind.Warning ? Ui.Warning : Ui.Accent;
        bool expanded = message.Length > 90 || heading.Length > 45;
        Height = expanded ? 144 : 112;
        detail.MaxLines = expanded ? 4 : 2;
        symbol.Text = kind == NotificationKind.Warning ? "!" : kind == NotificationKind.Success ? "✓" : "↻";
        symbol.Foreground = frame.BorderBrush;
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
        var area = Native.DisplayBounds(Native.GetForegroundWindow());
        double scale = DisplayScale(area.Left, area.Top);
        Width = Math.Max(160, Math.Min(360, area.Width / scale));
        Position = new PixelPoint(area.Right - (int)(Width * scale),
            area.Top + (int)(StackY(area.Height / scale, Height + offset, offset) * scale));
        ShowPrepared();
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
        if (_durationMilliseconds > 0)
        {
            dismiss.Interval = TimeSpan.FromMilliseconds(_durationMilliseconds);
            dismiss.Start();
        }
    }
    void Expire()
    {
        dismiss.Stop();
        int current = ++presentation;
        Opacity = 0;
        DispatcherTimer.RunOnce(() =>
            {
                if (presentation != current)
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
        ++presentation;
        dismiss.Stop();
        Hide();
    }

    public void Dismiss()
    {
        Suspend();
        HasNotice = false;
        PresentationChanged?.Invoke();
        Dismissed?.Invoke();
    }
}
