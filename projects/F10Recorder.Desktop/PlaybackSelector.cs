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

    readonly ComboBox _picker = new()
    {
        Name = "PlaybackEndpoint",
        MinHeight = 40,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        PlaceholderText = "No playback device"
    };
    readonly TextBlock _status = Ui.Label("", 12, Ui.Muted);
    readonly UniformGrid _meter = new() { Name = "PlaybackMeter", Rows = 1, Columns = 20, Height = 8 };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    static readonly IBrush s_signal = new SolidColorBrush(Color.Parse("#76B900"));
    PlaybackDevice[] _devices = [];
    string _id = "", _label = "";
    bool _busy, _enabled, _loaded, _refreshing;
    long _nextRefresh;
    int _version;
    float? _peak;

    internal PlaybackSelector()
    {
        _status.Name = "PlaybackDevicePolicy";
        Spacing = 8;
        AutomationProperties.SetName(_picker, "Playback device");
        AutomationProperties.SetName(_meter, "Playback level");
        for (int i = 0; i < _meter.Columns; i++)
        {
            _meter.Children.Add(new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(1, 0) });
        }
        Children.Add(_picker);
        Children.Add(_meter);
        Children.Add(_status);
        _picker.SelectionChanged += (_, _) =>
        {
            if (_refreshing || _picker.SelectedItem is not Choice choice)
            {
                return;
            }
            _id = choice.Device.Id;
            _label = choice.Device.Name;
            ToolTip.SetTip(_picker, choice.Label);
            ClearPeak();
        };
        _timer.Tick += async (_, _) => await SampleAsync();
        AttachedToVisualTree += (_, _) =>
        {
            _nextRefresh = 0;
            _timer.Start();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _timer.Stop();
            ClearPeak();
        };
    }

    internal void Load(Settings settings)
    {
        _id = settings.PlaybackEndpointId;
        _label = settings.PlaybackEndpointName;
        _enabled = settings.SystemAudio;
        Rebuild();
    }

    internal void Store(Settings settings)
    {
        settings.PlaybackEndpointId = _id;
        settings.PlaybackEndpointName = _label;
    }

    internal void Enable(bool value)
    {
        if (_enabled == value)
        {
            return;
        }
        _enabled = value;
        Rebuild();
    }

    internal void Refresh(PlaybackDevice[] current)
    {
        if (_loaded && current.SequenceEqual(_devices))
        {
            return;
        }
        _devices = current;
        _loaded = true;
        Rebuild();
    }

    void Rebuild()
    {
        var selected = _devices.FirstOrDefault(d => d.Id == _id);
        if (_id.Length == 0 && _enabled)
        {
            selected = _devices.FirstOrDefault(d => d.IsDefault);
        }
        if (selected != null)
        {
            _id = selected.Id;
            _label = selected.Name;
        }
        var choices = _devices.Select(d => new Choice(d,
            _devices.Count(x => x.Name == d.Name) == 1 ? d.Name :
                d.Name + " · " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(d.Id)))[..6])).ToList();
        if (selected == null && _id.Length != 0)
        {
            choices.Insert(
                0,
                new(
                    new(_id, _label, false),
                    (_label.Length == 0 ? "Saved device" : _label) + (_loaded ? " · unavailable" : "")));
        }
        _refreshing = true;
        try
        {
            _picker.ItemsSource = choices;
            _picker.SelectedItem = choices.FirstOrDefault(d => d.Device.Id == _id);
            _picker.IsEnabled = _enabled && _devices.Length != 0;
            ToolTip.SetTip(_picker, _picker.SelectedItem?.ToString());
        }
        finally
        {
            _refreshing = false;
        }
        ClearPeak();
    }

    void ClearPeak()
    {
        _version++;
        ShowPeak(null);
    }

    internal void ShowPeak(float? value)
    {
        bool available = _devices.Any(d => d.Id == _id);
        _peak = _enabled && available ? value : null;
        int bars = (int)Math.Ceiling((_peak ?? 0) * _meter.Columns);
        for (int i = 0; i < _meter.Children.Count; i++)
        {
            ((Border)_meter.Children[i]).Background = i < bars ? s_signal : Ui.Border;
        }
        AutomationProperties.SetHelpText(_meter, _peak.HasValue ? $"{_peak:P0}" : "Inactive");
        _status.Foreground = _enabled && _loaded && !available ? Ui.Warning : Ui.Muted;
        _status.Text = !_enabled ? "Not used · system audio is off" : !_loaded ? "Checking devices…" :
            !available ? "No signal · recording uses silence" : _peak == null ? "Meter unavailable" : "Playback level";
    }

    async Task SampleAsync()
    {
        if (_busy || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not Window { IsVisible: true } || _picker.IsDropDownOpen)
        {
            return;
        }
        _busy = true;
        int token = _version;
        try
        {
            if (Environment.TickCount64 >= _nextRefresh)
            {
                _nextRefresh = Environment.TickCount64 + 2000;
                var current = await Task.Run(LoopbackAudio.PlaybackDevices);
                if (token != _version)
                {
                    return;
                }
                Refresh(current);
                token = _version;
            }
            if (!_enabled || !_devices.Any(d => d.Id == _id))
            {
                return;
            }
            string selected = _id;
            var value = await Task.Run(() => LoopbackAudio.PlaybackPeak(selected));
            if (token == _version)
            {
                ShowPeak(value);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            if (token == _version)
            {
                ShowPeak(null);
            }
        }
        finally
        {
            _busy = false;
        }
    }
}
