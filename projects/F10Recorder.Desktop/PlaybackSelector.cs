using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace F10Recorder;

internal sealed class PlaybackSelector : StackPanel
{
    sealed record Choice(PlaybackDevice Device, string Label)
    {
        public override string ToString() => Label;
    }

    readonly ComboBox picker = new()
    {
        Name = "PlaybackEndpoint",
        MinHeight = 40,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        PlaceholderText = "No playback device"
    };
    readonly TextBlock status = Ui.Label("", 12, Ui.Muted);
    readonly UniformGrid meter = new() { Name = "PlaybackMeter", Rows = 1, Columns = 20, Height = 8 };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    static readonly IBrush Signal = new SolidColorBrush(Color.Parse("#76B900"));
    PlaybackDevice[] devices = [];
    string id = "", label = "";
    bool busy, enabled, loaded, refreshing;
    long nextRefresh;
    int version;
    float? peak;

    internal PlaybackSelector()
    {
        status.Name = "PlaybackDevicePolicy";
        Spacing = 8;
        AutomationProperties.SetName(picker, "Playback device");
        AutomationProperties.SetName(meter, "Playback level");
        for (int i = 0; i < meter.Columns; i++)
        {
            meter.Children.Add(new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(1, 0) });
        }
        Children.Add(picker);
        Children.Add(meter);
        Children.Add(status);
        picker.SelectionChanged += (_, _) =>
        {
            if (refreshing || picker.SelectedItem is not Choice choice)
            {
                return;
            }
            id = choice.Device.Id;
            label = choice.Device.Name;
            ToolTip.SetTip(picker, choice.Label);
            ClearPeak();
        };
        timer.Tick += async (_, _) => await SampleAsync();
        AttachedToVisualTree += (_, _) =>
        {
            nextRefresh = 0;
            timer.Start();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            ClearPeak();
        };
    }

    internal void Load(Settings settings)
    {
        id = settings.PlaybackEndpointId;
        label = settings.PlaybackEndpointName;
        enabled = settings.SystemAudio;
        Rebuild();
    }

    internal void Store(Settings settings)
    {
        settings.PlaybackEndpointId = id;
        settings.PlaybackEndpointName = label;
    }

    internal void Enable(bool value)
    {
        if (enabled == value)
        {
            return;
        }
        enabled = value;
        Rebuild();
    }

    internal void Refresh(PlaybackDevice[] current)
    {
        if (loaded && current.SequenceEqual(devices))
        {
            return;
        }
        devices = current;
        loaded = true;
        Rebuild();
    }

    void Rebuild()
    {
        var selected = devices.FirstOrDefault(d => d.Id == id);
        if (id.Length == 0 && enabled)
        {
            selected = devices.FirstOrDefault(d => d.IsDefault);
        }
        if (selected != null)
        {
            id = selected.Id;
            label = selected.Name;
        }
        var choices = devices.Select(d => new Choice(d,
            devices.Count(x => x.Name == d.Name) == 1 ? d.Name :
                d.Name + " · " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(d.Id)))[..6])).ToList();
        if (selected == null && id.Length != 0)
        {
            choices.Insert(
                0,
                new(
                    new(id, label, false),
                    (label.Length == 0 ? "Saved device" : label) + (loaded ? " · unavailable" : "")));
        }
        refreshing = true;
        try
        {
            picker.ItemsSource = choices;
            picker.SelectedItem = choices.FirstOrDefault(d => d.Device.Id == id);
            picker.IsEnabled = enabled && devices.Length != 0;
            ToolTip.SetTip(picker, picker.SelectedItem?.ToString());
        }
        finally
        {
            refreshing = false;
        }
        ClearPeak();
    }

    void ClearPeak()
    {
        version++;
        ShowPeak(null);
    }

    internal void ShowPeak(float? value)
    {
        bool available = devices.Any(d => d.Id == id);
        peak = enabled && available ? value : null;
        int bars = (int)Math.Ceiling((peak ?? 0) * meter.Columns);
        for (int i = 0; i < meter.Children.Count; i++)
        {
            ((Border)meter.Children[i]).Background = i < bars ? Signal : Ui.Border;
        }
        AutomationProperties.SetHelpText(meter, peak.HasValue ? $"{peak:P0}" : "Inactive");
        status.Foreground = enabled && loaded && !available ? Ui.Warning : Ui.Muted;
        status.Text = !enabled ? "Not used · system audio is off" : !loaded ? "Checking devices…" :
            !available ? "No signal · recording uses silence" : peak == null ? "Meter unavailable" : "Playback level";
    }

    async Task SampleAsync()
    {
        if (busy || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not Window { IsVisible: true } || picker.IsDropDownOpen)
        {
            return;
        }
        busy = true;
        int token = version;
        try
        {
            if (Environment.TickCount64 >= nextRefresh)
            {
                nextRefresh = Environment.TickCount64 + 2000;
                var current = await Task.Run(LoopbackAudio.PlaybackDevices);
                if (token != version)
                {
                    return;
                }
                Refresh(current);
                token = version;
            }
            if (!enabled || !devices.Any(d => d.Id == id))
            {
                return;
            }
            string selected = id;
            var value = await Task.Run(() => LoopbackAudio.PlaybackPeak(selected));
            if (token == version)
            {
                ShowPeak(value);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            if (token == version)
            {
                ShowPeak(null);
            }
        }
        finally
        {
            busy = false;
        }
    }
}
