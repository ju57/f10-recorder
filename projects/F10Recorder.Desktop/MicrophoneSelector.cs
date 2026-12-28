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
    // Phosphor fill paths from docs/m0-review/assets. See THIRD_PARTY_NOTICES.
    static readonly Geometry On = Geometry.Parse(
        "M80,128V64a48,48,0,0,1,96,0v64a48,48,0,0,1-96,0Zm128,0a8,8,0,0,0-16,0,64,64,0,0,1-128,0,8,8,0,0,0-16,0,80.11,80.11,0,0,0,72,79.6V240a8,8,0,0,0,16,0V207.6A80.11,80.11,0,0,0,208,128Z");
    static readonly Geometry Slash = Geometry.Parse(
        "M213.38,229.92a8,8,0,0,1-11.3-.54l-30.92-34A78.83,78.83,0,0,1,136,207.59V240a8,8,0,0,1-16,0V207.6A80.11,80.11,0,0,1,48,128a8,8,0,0,1,16,0,64.07,64.07,0,0,0,64,64,63.41,63.41,0,0,0,32.21-8.68l-11.1-12.2A48,48,0,0,1,80,128V95.09L42.08,53.38A8,8,0,0,1,53.92,42.62l160,176A8,8,0,0,1,213.38,229.92Zm-24.19-63.13a7.88,7.88,0,0,0,3.51.82,8,8,0,0,0,7.19-4.49A79.16,79.16,0,0,0,208,128a8,8,0,0,0-16,0,63.32,63.32,0,0,1-6.48,28.09A8,8,0,0,0,189.19,166.79Zm-27.33-29.22A8,8,0,0,0,175.74,133a49.49,49.49,0,0,0,.26-5V64A48,48,0,0,0,84,44.87a8,8,0,0,0,1.41,8.57Z");
    static readonly IBrush Active = new SolidColorBrush(Color.Parse("#76B900"));
    static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#F48B91"));
    sealed record Item(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    readonly ComboBox picker = new()
    {
        Name = "MicrophoneEndpoint",
        MinHeight = 40,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        PlaceholderText = "No microphone"
    };
    readonly UniformGrid meter = new()
    {
        Name = "MicrophoneMeter",
        Rows = 1,
        Columns = 20,
        Height = 8,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly Button button = Ui.Button("");
    readonly TextBlock formatWarning = Ui.Label(MicrophoneState.PlaybackRequirement, 12, Ui.Warning);
    readonly PathIcon icon = new() { Width = 20, Height = 20 };
    MicrophoneState current;
    MicrophoneDevice[] inventory = [];
    bool updating;

    internal event Action<MicrophoneCommand> Requested;
    internal bool ShortcutReady
    {
        get; set;
    }
    internal string SelectedId => (picker.SelectedItem as Item)?.Id;
    internal bool Pending => current != null && SelectedId != null && SelectedId != current.Choice.Id;
    internal MicrophoneRevision Revision => current.Revision;

    internal MicrophoneSelector()
    {
        Spacing = 8;
        AutomationProperties.SetName(picker, "Microphone");
        AutomationProperties.SetName(meter, "Microphone level");
        for (int i = 0; i < meter.Columns; i++)
        {
            meter.Children.Add(new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(1, 0) });
        }
        button.Name = "MicrophoneAction";
        button.Content = icon;
        button.Padding = new Thickness(8);
        button.IsEnabled = false;
        button.Click += (_, _) =>
        {
            if (button.IsEnabled && current != null)
            {
                Requested?.Invoke(new(current.Revision, current.Action));
            }
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (!updating)
            {
                ShowState();
            }
        };
        var line = new Grid { ColumnDefinitions = new("Auto,10,*") };
        Grid.SetColumn(meter, 2);
        line.Children.Add(button);
        line.Children.Add(meter);
        Children.Add(picker);
        Children.Add(line);
        formatWarning.Name = "MicrophonePlaybackWarning";
        formatWarning.IsVisible = false;
        Children.Add(formatWarning);
    }

    // Only a committed device can be enabled. A pending selection requires Apply.
    internal void Load(MicrophoneState state, IReadOnlyList<MicrophoneDevice> devices, bool reset = true)
    {
        if (!reset && current?.Revision.Session == state.Revision.Session)
        {
            if (state.Revision.Number < current.Revision.Number)
            {
                return;
            }
            if (current.Choice.Id == state.Choice.Id && inventory.SequenceEqual(devices))
            {
                Update(state);
                return;
            }
        }
        var draft = !reset && Pending && current.Revision.Session == state.Revision.Session
            ? picker.SelectedItem as Item : null;
        inventory = devices.ToArray();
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
        updating = true;
        try
        {
            picker.ItemsSource = items;
            picker.SelectedItem = items.FirstOrDefault(d => d.Id == (draft?.Id ?? state.Choice.Id));
            picker.IsEnabled = devices.Count != 0;
        }
        finally
        {
            updating = false;
        }
        current = state;
        ShowState();
    }

    internal void Update(MicrophoneState state)
    {
        if (current == null || state.Revision.Session != current.Revision.Session ||
            state.Revision.Number < current.Revision.Number || current.Choice.Id != state.Choice.Id)
        {
            return;
        }
        current = state;
        ShowState();
    }

    void ShowState()
    {
        if (current == null)
        {
            return;
        }
        bool selected = SelectedId == current.Choice.Id;
        // A pending device change must not hide an open mic or remove Mute.
        bool available = current.CanMute || selected && current.CanMix;
        formatWarning.IsVisible = current.UnsupportedPlayback;
        formatWarning.Text = current.CanMute
            ? "Microphone paused. It will resume with 48 kHz stereo float playback unless muted."
            : MicrophoneState.PlaybackRequirement;
        button.IsEnabled = available;
        string action = current.Action + " microphone";
        string tip = !selected && current.CanMute ? "Mute current microphone · " + current.Choice.Name :
            !selected && SelectedId != null ? "Apply the microphone selection first" :
            current.Access == MicrophoneAccess.Denied ? "Allow microphone access in Windows" :
            current.UnsupportedPlayback && !available && current.Access == MicrophoneAccess.Available ? formatWarning.Text :
            !available ? "Microphone unavailable" : action;
        AutomationProperties.SetName(button, tip);
        AutomationProperties.SetHelpText(button, current.UnsupportedPlayback ? formatWarning.Text : "");
        ToolTip.SetTip(button, ShortcutReady && current.CanMix && available && current.Action != MicrophoneAction.Enable
            ? tip + " · Alt+F2" : tip);
        ToolTip.SetTip(picker, picker.SelectedItem?.ToString());
        bool active = available && current.Audible;
        icon.Data = current.CanMute ? On : Slash;
        icon.Foreground = active ? Active : available && current.Choice.Mode == "muted" ? Muted : Ui.Muted;
        float? level = active ? current.Peak : null;
        int bars = (int)Math.Ceiling((level ?? 0) * meter.Columns);
        for (int i = 0; i < meter.Children.Count; i++)
        {
            ((Border)meter.Children[i]).Background = i < bars ? Active : Ui.Border;
        }
        AutomationProperties.SetHelpText(meter, level.HasValue ? $"{level:P0}" : "Inactive");
    }
}
