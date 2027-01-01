#nullable enable
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Diagnostics;

namespace F10Recorder;

// Only the intentionally interactive desktop and overlay host these controls.
internal sealed class NoticeActions : StackPanel
{
    readonly Grid _problem, _target, _transient;
    readonly Grid _recordingChange = Row();
    readonly Grid _audio = Row();
    readonly FileActions _latest;
    readonly Action? _closeOverlay;
    StorageNoticeStack? _stack;

    internal NoticeActions(IWindowsRecorder recorder, Action? closeOverlay = null)
    {
        _closeOverlay = closeOverlay;
        Spacing = 6;
        IsVisible = false;
        _problem = Row();
        _target = Row();
        _transient = Row();
        _latest = new FileActions(closeOverlay);
        Children.Add(_problem);
        Children.Add(_target);
        Children.Add(_audio);
        Children.Add(_transient);
        Children.Add(_recordingChange);
        Children.Add(_latest);
        recorder.Saved += Published;
    }

    internal void Attach(StorageNoticeStack stack)
    {
        _stack = stack;
        Bind(_problem, stack.Problem);
        Bind(_target, stack.Target);
        Bind(_audio, stack.Audio, showDetail: true);
        Bind(_transient, stack.Transient);
        Bind(_recordingChange, stack.RecordingChange);
        foreach (var result in stack.Results)
        {
            AddResult(result);
        }
        stack.ResultAdded += AddResult;
    }

    void AddResult(NoticeWindow notice)
    {
        var row = Row();
        Children.Insert(Children.IndexOf(_latest), row);
        Bind(row, notice, showDetail: true);
    }

    static Grid Row() => new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), IsVisible = false };

    void Bind(Grid row, NoticeWindow notice, bool showDetail = false)
    {
        var label = Ui.Label("", 13);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        var button = DismissButton(notice.Dismiss);
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        FileActions? actions = null;
        void Interaction() => notice.Interact(row,
            row.IsEffectivelyVisible && (row.IsPointerOver || row.IsKeyboardFocusWithin));
        if (showDetail)
        {
            row.RowDefinitions = new RowDefinitions("Auto,Auto");
            row.PropertyChanged += (_, change) =>
            {
                if (change.Property == IsPointerOverProperty || change.Property == IsKeyboardFocusWithinProperty)
                {
                    Interaction();
                }
            };
            row.EffectiveViewportChanged += (_, _) => Interaction();
            row.DetachedFromVisualTree += (_, _) => notice.Interact(row, false);
        }
        void Refresh()
        {
            label.Text = showDetail ? notice.Heading + " · " + notice.Detail : notice.Heading;
            AutomationProperties.SetName(button, "Dismiss " + notice.Heading);
            if (showDetail)
            {
                if (notice.Publication is { } replay && IsReplayPath(replay.Path))
                {
                    actions ??= new FileActions(_closeOverlay);
                    if (actions.Parent == null)
                    {
                        Grid.SetRow(actions, 1);
                        Grid.SetColumnSpan(actions, 2);
                        row.Children.Add(actions);
                    }
                    actions.SetFile(replay);
                }
                else if (actions != null)
                {
                    row.Children.Remove(actions);
                    actions = null;
                }
            }
            row.IsVisible = notice.HasNotice;
            if (showDetail)
            {
                Interaction();
            }
            UpdateVisibility();
        }
        notice.PresentationChanged += Refresh;
        Refresh();
    }

    static bool IsReplayPath(string path) => !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) &&
        string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase);

    void Published(string path, bool success)
    {
        if (success && IsReplayPath(path))
        {
            _latest.SetFile(new SavedReplay(path, null), latest: true);
            UpdateVisibility();
        }
    }

    void UpdateVisibility()
    {
        // Keep the existing last-file shortcut after the matching result expires.
        _latest.IsVisible = _latest.FilePath is string path &&
            _stack?.Results.Any(card => card.HasNotice && card.Publication?.Path == path) != true;
        IsVisible = Children.Any(row => row.IsVisible);
    }

    sealed class FileActions : StackPanel
    {
        readonly TextBlock _file = Ui.Label("", 13, Ui.Muted);
        readonly TextBlock _error = Ui.Label("", 12, Ui.Warning);
        readonly Action? _closeOverlay;
        SavedReplay? _replay;

        internal FileActions(Action? closeOverlay)
        {
            _closeOverlay = closeOverlay;
            IsVisible = false;
            Spacing = 6;
            var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
            var openFile = Ui.Button("Open file");
            var openFolder = Ui.Button("Open folder");
            openFile.Click += async (_, _) => await OpenAsync(false);
            openFolder.Click += async (_, _) => await OpenAsync(true);
            actions.Children.Add(openFile);
            actions.Children.Add(openFolder);
            Children.Add(_file);
            Children.Add(actions);
            Children.Add(_error);
            _error.IsVisible = false;
        }

        internal string? FilePath => _replay?.Path;

        internal void SetFile(SavedReplay replay, bool latest = false)
        {
            _replay = replay;
            _file.Text = (latest ? "Last saved replay · " : "") + Path.GetFileName(replay.Path);
            ToolTip.SetTip(_file, replay.Path);
            _error.IsVisible = false;
            IsVisible = true;
        }

        async Task OpenAsync(bool folder)
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (_replay is not { } selected)
            {
                return;
            }
            try
            {
                await Task.Run(() =>
                {
                    string path = folder
                        ? Path.GetDirectoryName(selected.Path) ?? throw new IOException("The save folder is unavailable.")
                        : selected.Path;
                    if (folder ? !Directory.Exists(path) : !File.Exists(path))
                    {
                        throw new IOException(folder ? "The save folder is unavailable." : "The saved replay is unavailable.");
                    }
                    using var launched = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                });
                if (_replay == selected)
                {
                    _error.IsVisible = false;
                    if (owner?.IsVisible == true && TopLevel.GetTopLevel(this) == owner)
                    {
                        _closeOverlay?.Invoke();
                    }
                }
            }
            catch (Exception ex)
            {
                if (_replay == selected)
                {
                    _error.Text = ex.Message;
                    _error.IsVisible = true;
                }
            }
        }
    }

    static Button DismissButton(Action dismiss)
    {
        // Phosphor X (bold), MIT. Preserve its 256-unit viewBox so the filled
        // vector remains optically centered rather than using a font baseline.
        var closeCanvas = new Canvas { Width = 256, Height = 256 };
        closeCanvas.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Fill = Ui.Text,
            Data = Geometry.Parse(
                    "M208.49,191.51a12,12,0,0,1-17,17L128,145,64.49,208.49a12,12,0,0,1-17-17L111,128,47.51,64.49a12,12,0,0,1,17-17L128,111l63.51-63.52a12,12,0,0,1,17,17L145,128Z")
        });
        var button = Ui.Button("", dismiss);
        button.Content = new Viewbox { Width = 20, Height = 20, Stretch = Stretch.Uniform, Child = closeCanvas };
        button.Width = 36;
        button.Height = 36;
        button.Padding = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.VerticalAlignment = VerticalAlignment.Top;
        ToolTip.SetTip(button, "Dismiss notification");
        return button;
    }
}
