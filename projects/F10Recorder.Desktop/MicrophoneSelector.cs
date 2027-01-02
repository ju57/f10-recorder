using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using System.Security.Cryptography;
using System.Text;

namespace F10Recorder;

internal sealed class MicrophoneSelector : StackPanel
{
    // Phosphor fill paths from docs/design/assets. See THIRD_PARTY_NOTICES.
    static readonly Geometry s_on = Geometry.Parse(
        "M80,128V64a48,48,0,0,1,96,0v64a48,48,0,0,1-96,0Zm128,0a8,8,0,0,0-16,0,64,64,0,0,1-128,0,8,8,0,0,0-16,0,80.11,80.11,0,0,0,72,79.6V240a8,8,0,0,0,16,0V207.6A80.11,80.11,0,0,0,208,128Z");
    static readonly Geometry s_slash = Geometry.Parse(
        "M213.38,229.92a8,8,0,0,1-11.3-.54l-30.92-34A78.83,78.83,0,0,1,136,207.59V240a8,8,0,0,1-16,0V207.6A80.11,80.11,0,0,1,48,128a8,8,0,0,1,16,0,64.07,64.07,0,0,0,64,64,63.41,63.41,0,0,0,32.21-8.68l-11.1-12.2A48,48,0,0,1,80,128V95.09L42.08,53.38A8,8,0,0,1,53.92,42.62l160,176A8,8,0,0,1,213.38,229.92Zm-24.19-63.13a7.88,7.88,0,0,0,3.51.82,8,8,0,0,0,7.19-4.49A79.16,79.16,0,0,0,208,128a8,8,0,0,0-16,0,63.32,63.32,0,0,1-6.48,28.09A8,8,0,0,0,189.19,166.79Zm-27.33-29.22A8,8,0,0,0,175.74,133a49.49,49.49,0,0,0,.26-5V64A48,48,0,0,0,84,44.87a8,8,0,0,0,1.41,8.57Z");
    static readonly IBrush s_active = new SolidColorBrush(Color.Parse("#76B900"));
    static readonly IBrush s_muted = new SolidColorBrush(Color.Parse("#F48B91"));
    sealed record Item(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    readonly ComboBox _picker = new()
    {
        Name = "MicrophoneEndpoint",
        MinHeight = 40,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        PlaceholderText = "No microphone"
    };
    readonly UniformGrid _meter = new()
    {
        Name = "MicrophoneMeter",
        Rows = 1,
        Columns = 20,
        Height = 8,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly Button _button = Ui.Button("");
    readonly TextBlock _formatWarning = Ui.Label(MicrophoneState.PlaybackRequirement, 12, Ui.Warning);
    readonly PathIcon _icon = new() { Width = 20, Height = 20 };
    MicrophoneState _current;
    MicrophoneDevice[] _inventory = [];
    bool _updating;

    internal event Action<MicrophoneCommand> Requested;
    internal bool ShortcutReady
    {
        get; set;
    }
    internal string SelectedId => (_picker.SelectedItem as Item)?.Id;
    internal bool Pending => _current != null && SelectedId != null && SelectedId != _current.Choice.Id;
    internal MicrophoneRevision Revision => _current.Revision;

    internal MicrophoneSelector()
    {
        Spacing = 8;
        AutomationProperties.SetName(_picker, "Microphone");
        AutomationProperties.SetName(_meter, "Microphone level");
        for (int i = 0; i < _meter.Columns; i++)
        {
            _meter.Children.Add(new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(1, 0) });
        }
        _button.Name = "MicrophoneAction";
        _button.Content = _icon;
        _button.Padding = new Thickness(8);
        _button.IsEnabled = false;
        _button.Click += (_, _) =>
        {
            if (_button.IsEnabled && _current != null)
            {
                Requested?.Invoke(new(_current.Revision, _current.Action));
            }
        };
        _picker.SelectionChanged += (_, _) =>
        {
            if (!_updating)
            {
                ShowState();
            }
        };
        var line = new Grid { ColumnDefinitions = new("Auto,10,*") };
        Grid.SetColumn(_meter, 2);
        line.Children.Add(_button);
        line.Children.Add(_meter);
        Children.Add(_picker);
        Children.Add(line);
        _formatWarning.Name = "MicrophonePlaybackWarning";
        _formatWarning.IsVisible = false;
        Children.Add(_formatWarning);
    }

    // Only a committed device can be enabled. A pending selection requires Apply.
    internal void Load(MicrophoneState state, IReadOnlyList<MicrophoneDevice> devices, bool reset = true)
    {
        if (!reset && _current?.Revision.Session == state.Revision.Session)
        {
            if (state.Revision.Number < _current.Revision.Number)
            {
                return;
            }
            if (_current.Choice.Id == state.Choice.Id && _inventory.SequenceEqual(devices))
            {
                Update(state);
                return;
            }
        }
        var draft = !reset && Pending && _current.Revision.Session == state.Revision.Session
            ? _picker.SelectedItem as Item : null;
        _inventory = devices.ToArray();
        var items = new List<Item>();
        foreach (var device in devices)
        {
            string label = device.Name;
            if (devices.Count(d => d.Name == device.Name) > 1)
            {
                label += " · " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.Id)))[..6];
            }
            label += device.Access switch
            {
                MicrophoneAccess.Denied => " · access denied",
                MicrophoneAccess.Missing => " · unavailable",
                _ => ""
            };
            items.Add(new(device.Id, label));
        }
        if (state.Choice.Id.Length > 0 && !items.Any(d => d.Id == state.Choice.Id))
        {
            items.Insert(0, new(state.Choice.Id, state.Choice.Name + " · unavailable"));
        }
        if (draft != null && items.All(d => d.Id != draft.Id))
        {
            items.Add(new(draft.Id, "Selected microphone · unavailable"));
        }
        _updating = true;
        try
        {
            _picker.ItemsSource = items;
            _picker.SelectedItem = items.FirstOrDefault(d => d.Id == (draft?.Id ?? state.Choice.Id));
            _picker.IsEnabled = devices.Count != 0;
        }
        finally
        {
            _updating = false;
        }
        _current = state;
        ShowState();
    }

    internal void Update(MicrophoneState state)
    {
        if (_current == null || state.Revision.Session != _current.Revision.Session ||
            state.Revision.Number < _current.Revision.Number || _current.Choice.Id != state.Choice.Id)
        {
            return;
        }
        _current = state;
        ShowState();
    }

    void ShowState()
    {
        if (_current == null)
        {
            return;
        }
        bool selected = SelectedId == _current.Choice.Id;
        // A pending device change must not hide an open mic or remove Mute.
        bool available = _current.CanMute || selected && _current.CanMix;
        _formatWarning.IsVisible = _current.UnsupportedPlayback;
        _formatWarning.Text = _current.CanMute
            ? "Microphone paused. It will resume with 48 kHz stereo float playback unless muted."
            : MicrophoneState.PlaybackRequirement;
        _button.IsEnabled = available;
        string action = _current.Action + " microphone";
        string tip = !selected && _current.CanMute ? "Mute current microphone · " + _current.Choice.Name :
            !selected && SelectedId != null ? "Apply the microphone selection first" :
            _current.Access == MicrophoneAccess.Denied ? "Allow microphone access in Windows" :
            _current.UnsupportedPlayback && !available && _current.Access == MicrophoneAccess.Available ? _formatWarning.Text :
            !available ? "Microphone unavailable" : action;
        AutomationProperties.SetName(_button, tip);
        AutomationProperties.SetHelpText(_button, _current.UnsupportedPlayback ? _formatWarning.Text : "");
        ToolTip.SetTip(_button, ShortcutReady && _current.CanMix && available && _current.Action != MicrophoneAction.Enable
            ? tip + " · Alt+F2" : tip);
        ToolTip.SetTip(_picker, _picker.SelectedItem?.ToString());
        bool active = available && _current.Audible;
        _icon.Data = _current.CanMute ? s_on : s_slash;
        _icon.Foreground = active ? s_active : available && _current.Choice.Mode == "muted" ? s_muted : Ui.Muted;
        float? level = active ? _current.Peak : null;
        int bars = (int)Math.Ceiling((level ?? 0) * _meter.Columns);
        for (int i = 0; i < _meter.Children.Count; i++)
        {
            ((Border)_meter.Children[i]).Background = i < bars ? s_active : Ui.Border;
        }
        AutomationProperties.SetHelpText(_meter, level.HasValue ? $"{level:P0}" : "Inactive");
    }
}
