using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace F10Recorder;

internal static class MicrophoneChecks
{
    const int Rate = 48000;
    static readonly MicrophoneDevice s_mic = new("input-A", "Studio microphone", MicrophoneAccess.Available, true);
    static readonly MicrophoneDevice s_other = new("input-B", s_mic.Name, MicrophoneAccess.Available);
    static void Check(bool ok, string error)
    {
        if (!ok)
        {
            throw new InvalidDataException(error);
        }
    }

    internal static int Run(string root)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Fresh microphone fixture required.");
        }
        Directory.CreateDirectory(root);
        try
        {
            PrivacyChecks(root);
            AppBuilder.Configure<Application>().UsePlatformDetect()
                .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] }).SetupWithoutStarting();
            Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
            Application.Current.Styles.Add(new FluentTheme()); Ui.AddStyles(Application.Current.Styles);
            Exercise(root);
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(root, "failure.txt"), ex.ToString());
            return 1;
        }
    }

    static void PrivacyChecks(string root)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, "migration")).FullName;
        var fresh = RecordingProfile.Load(path);
        Check(MicrophoneChoice.Load(fresh, []).Mode == "disabled", "Empty setup enabled.");
        Check(MicrophoneChoice.Load(fresh, [s_mic with { Access = MicrophoneAccess.Denied }]).Mode == "disabled",
            "Denied setup enabled.");
        File.WriteAllText(Path.Combine(path, "worker-state.json"), "{\"SchemaVersion\":1}");
        Check(MicrophoneChoice.Load(RecordingProfile.Load(path), [s_mic]).Mode == "disabled", "Partial profile opted in.");
        File.WriteAllText(Path.Combine(path, "settings.json"), "{\"SchemaVersion\":1}");
        Check(MicrophoneChoice.Load(RecordingProfile.Load(path), [s_mic]).Mode == "disabled", "Old profile opted in.");

        var input = new MicrophoneInput(MicrophoneChoice.Load(fresh, [s_mic]));
        input.Observe([s_mic], 0);
        var original = input.State;
        var mute = new MicrophoneCommand(original.Revision, MicrophoneAction.Mute);
        Check(input.Apply(mute, 2) && !input.Apply(mute, 2), "Repeated request toggled twice.");
        var muted = input.State;
        Check(input.ToggleMute(5), "Enabled shortcut failed.");
        float[] stereo = new float[8];
        float[] samples = [1, 1, 1, 1];
        input.Mix(stereo, 3, samples, 3, input.State.Revision);
        Check(stereo.SequenceEqual(new float[] { 0,0,0,0,1,1,1,1 }), "Mic leaked before unmute boundary.");
        Array.Clear(stereo);
        input.Mix(stereo, 7, samples, 7, muted.Revision);
        input.Mix(stereo, 11, samples, 11, original.Revision);
        input.Mix(stereo, 15, samples, 5, input.State.Revision);
        Check(stereo.All(s => s == 0) && input.State.Peak == null, "Old or delayed samples escaped.");
        input.Mix(stereo, 19, [1, float.NaN, 1, 1], 19, input.State.Revision);
        Check(stereo.All(s => s == 0) && input.State.Peak == null, "Invalid input contaminated playback.");
        input.Mix(stereo, 23, [0,0,0,0], 23, input.State.Revision);
        Check(input.State.Peak == 0, "Digital silence was reported as missing.");
        input.Observe([s_other], 27);
        Check(!input.State.Audible && input.State.Choice.Id == s_mic.Id, "Same name replaced the device.");
        input.Observe([s_other, s_mic], 30);
        Check(input.State.Audible, "Same ID did not recover.");
        Check(input.Select(input.State.Revision, s_other.Id, [s_other, s_mic], 31) && !input.State.Audible &&
            !input.ToggleMute(31) && !input.Apply(mute, 31), "Selection transferred consent.");

        var setup = RecordingProfile.Load(Directory.CreateDirectory(Path.Combine(root, "first")).FullName);
        input.State.Choice.Store(setup.Settings);
        setup.Commit(setup.Settings, true, true, true);
        bool retained = MicrophoneChoice.Load(setup, [s_mic, s_other]) == input.State.Choice;
        var previous = new MicrophoneChoice(s_mic.Id, s_mic.Name, "enabled");
        previous.Store(setup.Settings);
        setup.Commit(setup.Settings, true, true, true);
        var denied = MicrophoneChoice.Load(RecordingProfile.Load(Path.Combine(root, "first")),
            [s_mic with { Access = MicrophoneAccess.Denied }]);
        var restored = new MicrophoneInput(denied);
        restored.Observe([s_mic], 32);
        Check(retained && !restored.State.Audible,
            $"Choice retained after commit = {retained}, active after denial = {restored.State.Audible}");
        using var wire = new MemoryStream();
        WorkerProtocol.WriteAsync(wire, new { Expected = restored.State.Revision }, CancellationToken.None)
            .GetAwaiter().GetResult();
        wire.Position = 0;
        var incomplete = WorkerProtocol.ReadAsync<MicrophoneCommand>(wire, CancellationToken.None)
            .GetAwaiter().GetResult();
        Check(!restored.Apply(incomplete, 32) &&
            !restored.Apply(new(restored.State.Revision, (MicrophoneAction)999), 32) &&
            !restored.State.Audible, "Incomplete or unknown command enabled microphone.");
    }

    // Exercise the same framed JSON codec on both sides of an in-memory worker
    // boundary. No recorder process, Windows shortcut or device is created.
    static T Transfer<T>(T message)
    {
        using var wire = new MemoryStream();
        WorkerProtocol.WriteAsync(wire, message, CancellationToken.None).GetAwaiter().GetResult();
        wire.Position = 0;
        return WorkerProtocol.ReadAsync<T>(wire, CancellationToken.None).GetAwaiter().GetResult();
    }

    static void Exercise(string root)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, "profile")).FullName;
        var profile = RecordingProfile.Load(path);
        MicrophoneDevice[] devices = [s_mic, s_other];
        var worker = new MicrophoneInput(MicrophoneChoice.Load(profile, devices));
        var control = new MicrophoneSelector();
        var body = new Border { Background = Ui.Surface, Padding = new Thickness(12), Child = control };
        var button = control.GetLogicalDescendants().OfType<Button>().Single();
        var picker = control.GetLogicalDescendants().OfType<ComboBox>().Single();
        var meter = control.GetLogicalDescendants().OfType<UniformGrid>().Single();
        int Bars() => meter.Children.OfType<Border>().Count(x => x.Background != Ui.Border);
        int position = 0;
        var status = new WorkerStatus { Instance = "virtual-input", Config = profile.Settings,
            Paused = true, Phase = CapturePhase.Paused };
        WorkerStatus Snapshot()
        {
            status.Revision++;
            status.Microphone = worker.State;
            status.Config = profile.Settings;
            return status.ForClient();
        }
        int commands = 0;
        using var client = new WorkerRecorder(Snapshot(), message =>
        {
            var request = Transfer(message);
            Check(request.Version == WorkerProtocol.Version && request.Command == "microphone" &&
                request.Microphone != null, "Unexpected worker message.");
            Check(worker.Apply(request.Microphone, position), "Worker rejected current UI command.");
            Save();
            commands++;
            return Task.FromResult(Transfer(new WorkerReply { Status = Snapshot() }));
        }, path);
        void Save()
        {
            worker.State.Choice.Store(profile.Settings);
            profile.Commit(profile.Settings, true, true, true);
            profile = RecordingProfile.Load(path);
            Check(!profile.Status.RequiresCorrection && MicrophoneChoice.Load(profile, devices) == worker.State.Choice,
                "Profile did not round-trip.");
        }
        void Refresh(params MicrophoneDevice[] inventory)
        {
            devices = inventory;
            worker.Observe(devices, position);
            Save();
            client.Update(Transfer(Snapshot()));
            control.Load(client.Microphone, devices);
        }
        control.Requested += command =>
        {
            // This injected transport always replies synchronously.
            client.SetMicrophoneAsync(command).GetAwaiter().GetResult();
            control.Update(client.Microphone);
        };
        void Click(string action)
        {
            Check(button.IsEnabled && AutomationProperties.GetName(button) == action + " microphone", "Wrong icon action.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        Refresh(s_mic, s_other);
        Check(picker.SelectedIndex == 0 && picker.Items[0].ToString() != picker.Items[1].ToString(), "Ambiguous IDs.");
        picker.SelectedIndex = 1;
        Check(button.IsEnabled && AutomationProperties.GetName(button).StartsWith("Mute current microphone"),
            "An unapplied device hid the active microphone.");
        picker.SelectedIndex = 0;
        Check(worker.State.Audible && button.IsEnabled, "New setup did not select the available default.");
        using var file = new FileStream(Path.Combine(root, "mix.mka"), FileMode.CreateNew, FileAccess.Write);
        var writer = new TimestampedAudio(file, Rate, 2, "f32le");
        var pcm = new byte[480 * 2 * sizeof(float)];
        float[] mono = new float[480];
        var trace = new System.Collections.Generic.List<object>();
        void Second(string stage, bool playback, bool microphone, string image = null)
        {
            int from = position;
            for (int n = 0; n < 100; n++)
            {
                var stereo = MemoryMarshal.Cast<byte, float>(pcm.AsSpan());
                var lease = worker.State.Revision;
                for (int i = 0; i < mono.Length; i++)
                {
                    Tone(stereo, mono, i, position, playback);
                }
                worker.Mix(stereo, position, mono, position, lease);
                writer.Write(pcm, 0, pcm.Length, position);
                position += mono.Length;
            }
            client.Update(Transfer(Snapshot()));
            control.Update(client.Microphone);
            Check(worker.State.Audible == microphone && (microphone ? Bars() == 5 : Bars() == 0), "Gate or meter at " + stage);
            trace.Add(new { stage, from, position, playback, microphone, state = worker.State });
            if (image != null)
            {
                PlaybackChecks.RenderControl(body, body, Path.Combine(root, image + ".png"), 400, 126);
            }
        }
        Second("mixed", true, true, "mixed");
        var warning = control.GetLogicalDescendants().OfType<TextBlock>().Single(x => x.Name == "MicrophonePlaybackWarning");
        var icon = (PathIcon)button.Content;
        var enabled = worker.State;
        worker.ResetTimeline(unsupportedPlayback: true);
        client.Update(Transfer(Snapshot()));
        control.Load(client.Microphone, devices, reset: false);
        control.Update(enabled);
        Check(warning.IsVisible && warning.Text.Contains("48 kHz") && warning.Text.Contains("resume") &&
            AutomationProperties.GetHelpText(button) == warning.Text && icon.Foreground == Ui.Muted && Bars() == 0 &&
            !client.Microphone.Audible && client.Microphone.Choice == enabled.Choice,
            "Playback restriction was hidden or stale status revived the microphone.");
        PlaybackChecks.RenderControl(body, body, Path.Combine(root, "unsupported.png"), 400, 170);
        var stale = worker.State;
        Click("Mute");
        Check(warning.IsVisible && !button.IsEnabled && !client.Microphone.Audible &&
            client.Microphone.Choice.Mode == "muted", "Could not mute before playback recovery.");
        worker.ResetTimeline();
        client.Update(Transfer(Snapshot()));
        control.Update(client.Microphone);
        Check(!warning.IsVisible && button.IsEnabled && !client.Microphone.Audible && Bars() == 0,
            "Compatible playback lost mute or retained a stale meter.");
        try
        {
            client.SetMicrophoneAsync(new(stale.Revision, MicrophoneAction.Mute)).GetAwaiter().GetResult();
            throw new InvalidDataException("Stale command reached the worker.");
        }
        catch (InvalidOperationException) { Check(commands == 1, "Duplicate command dispatched."); }
        control.Update(Transfer(stale));
        Check(AutomationProperties.GetName(button) == "Unmute microphone" && Bars() == 0, "Stale UI revived mic.");
        Second("muted", true, false, "muted");
        Refresh(s_other with { Default = true });
        Check(!button.IsEnabled && !worker.ToggleMute(position) && picker.SelectedItem.ToString().Contains("unavailable"),
            "Missing microphone lost its identity.");
        Second("missing", true, false);
        Refresh(s_other with { Default = true }, s_mic with { Default = false });
        Check(picker.SelectedIndex == 1, "Followed a changed default.");
        Second("returned-muted", true, false);
        Click("Unmute");
        Check(worker.ToggleMute(position) && !worker.State.Audible && worker.ToggleMute(position),
            "Shortcut did not toggle enabled input.");
        Save();
        Second("shortcut", true, true);
        Refresh(s_mic with { Access = MicrophoneAccess.Denied });
        Check(!button.IsEnabled && !worker.ToggleMute(position) && picker.SelectedItem.ToString().Contains("access denied"),
            "Permission loss not visible.");
        Second("denied", true, false, "denied");
        worker = new MicrophoneInput(MicrophoneChoice.Load(profile, [s_mic]));
        Refresh(s_mic);
        Check(!worker.ToggleMute(position) && !worker.Apply(new(stale.Revision, MicrophoneAction.Enable), position),
            "Shortcut or stale command enabled after permission return.");
        Second("restored-disabled", true, false, "restored");
        Click("Enable");
        Second("explicit-enable", true, true);
        Second("mic-only", false, true);
        Check(worker.Apply(new(worker.State.Revision, MicrophoneAction.Disable), position), "Disable failed.");
        Save();
        Second("both-off", false, false);
        Second("playback-only", true, false);
        Check(commands == 3, "Wrong number of worker commands.");
        File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            rate = Rate, frames = position, commands, trace, scope = "Offscreen controls, in-memory worker messages, virtual PCM"
        }));
    }

    internal static void Tone(Span<float> stereo, Span<float> mono, int i, int position, bool playback)
    {
        double t = (position + i) * 2 * Math.PI / Rate;
        stereo[2*i] = playback ? (float)(.15 * Math.Sin(440*t)) : 0;
        stereo[2*i+1] = playback ? (float)(.15 * Math.Sin(660*t)) : 0;
        mono[i] = (float)(.25 * Math.Sin(997*t));
    }
}
