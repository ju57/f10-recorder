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
    readonly Grid problem, target, transient;
    readonly Grid _recordingChange = Row();
    readonly StackPanel saved = new() { Spacing = 6, IsVisible = false };
    readonly TextBlock file = Ui.Label("", 13, Ui.Muted);
    readonly TextBlock error = Ui.Label("", 12, Ui.Warning);
    readonly Action? closeOverlay;
    string? publishedPath;

    internal NoticeActions(IWindowsRecorder recorder, Action? closeOverlay = null)
    {
        this.closeOverlay = closeOverlay;
        Spacing = 6;
        IsVisible = false;
        problem = Row();
        target = Row();
        transient = Row();
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        var openFile = Ui.Button("Open file");
        var openFolder = Ui.Button("Open folder");
        openFile.Click += async (_, _) => await OpenAsync(false);
        openFolder.Click += async (_, _) => await OpenAsync(true);
        actions.Children.Add(openFile);
        actions.Children.Add(openFolder);
        saved.Children.Add(file);
        saved.Children.Add(actions);
        saved.Children.Add(error);
        error.IsVisible = false;
        Children.Add(problem);
        Children.Add(target);
        Children.Add(transient);
        Children.Add(_recordingChange);
        Children.Add(saved);
        recorder.Saved += Published;
    }

    internal void Attach(StorageNoticeStack stack)
    {
        Bind(problem, stack.Problem);
        Bind(target, stack.Target);
        Bind(transient, stack.Transient);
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
        Children.Insert(Children.IndexOf(saved), row);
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
        void Refresh()
        {
            label.Text = showDetail ? notice.Heading + " · " + notice.Detail : notice.Heading;
            AutomationProperties.SetName(button, "Dismiss " + notice.Heading);
            row.IsVisible = notice.HasNotice;
            UpdateVisibility();
        }
        notice.PresentationChanged += Refresh;
        Refresh();
    }

    void Published(string path, bool success)
    {
        if (!success || string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
            !string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        publishedPath = path;
        file.Text = "Last saved replay · " + Path.GetFileName(path);
        ToolTip.SetTip(file, path);
        error.IsVisible = false;
        saved.IsVisible = true;
        UpdateVisibility();
    }

    void UpdateVisibility() => IsVisible = Children.Any(row => row.IsVisible);

    async Task OpenAsync(bool folder)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (publishedPath is not string replay)
        {
            return;
        }
        try
        {
            await Task.Run(() =>
                {
                    var path = folder ? Path.GetDirectoryName(replay) ?? throw new IOException("The save folder is unavailable.") : replay;
                    if (folder ? !Directory.Exists(path) : !File.Exists(path))
                    {
                        throw new IOException(folder ? "The save folder is unavailable." : "The saved replay is unavailable.");
                    }
                    using var launched = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                });
            if (publishedPath == replay)
            {
                error.IsVisible = false;
            }
            if (owner?.IsVisible == true && TopLevel.GetTopLevel(this) == owner)
            {
                closeOverlay?.Invoke();
            }
        }
        catch (Exception ex)
        {
            if (publishedPath != replay)
            {
                return;
            }
            error.Text = ex.Message;
            error.IsVisible = true;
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
