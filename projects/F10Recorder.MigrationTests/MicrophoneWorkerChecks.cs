using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using Avalonia.Threading;

namespace F10Recorder;

// A real RecorderWorker, profile lock, STA and private pipe. Only the device
// inventory and normalized samples are supplied by the test.
internal static class MicrophoneWorkerChecks
{
    static readonly MicrophoneDevice s_a = new("input-A", "Studio microphone", MicrophoneAccess.Available, true);
    static readonly MicrophoneDevice s_b = new("input-B", s_a.Name, MicrophoneAccess.Available);
    static volatile MicrophoneDevice[] s_devices = [s_a, s_b];
    static void Check(bool success, string reason)
    {
        if (!success)
        {
            throw new InvalidDataException(reason);
        }
    }

    internal static int Run(string root, MicrophoneRehearsal rehearsal = null)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Fresh worker fixture required.");
        }
        if (rehearsal == null)
        {
            Directory.CreateDirectory(root);
        }
        else
        {
            TrustedStorage.CreatePrivateDirectory(root);
        }
        string error = "Worker check timed out.";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(rehearsal == null ? 35 : 45));
        try
        {
            AppBuilder.Configure<Application>().UsePlatformDetect()
                .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] }).SetupWithoutStarting();
            Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
            Application.Current.Styles.Add(new FluentTheme()); Ui.AddStyles(Application.Current.Styles);
            if (rehearsal == null)
            {
                PersistenceChecks(root);
            }
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    if (rehearsal == null)
                    {
                        await SetupChecks(root, timeout.Token);
                        await SetupChecks(root, timeout.Token, unplug: true);
                        await SetupChecks(root, timeout.Token, unplug: true, playbackOff: true);
                    }
                    await Exercise(root, timeout.Token, rehearsal);
                    rehearsal?.Complete(root);
                    error = null;
                }
                catch (Exception ex) { error = ex.ToString(); }
                finally { timeout.Cancel(); }
            });
            Dispatcher.UIThread.MainLoop(timeout.Token);
        }
        catch (Exception ex) { error = ex.ToString(); }
        if (error == null)
        {
            return 0;
        }
        File.WriteAllText(Path.Combine(root, "failure.txt"), error);
        return 1;
    }

    static void PersistenceChecks(string root)
    {
        var legacy = Directory.CreateDirectory(Path.Combine(root, "legacy-mic")).FullName;
        var settings = Path.Combine(legacy, "settings.json");
        var state = Path.Combine(legacy, "worker-state.json");
        const string old = """{"MicrophoneEndpointId":"input-A","MicrophoneEndpointName":"Studio microphone","MicrophoneMode":"enabled"}""";
        const string unpaused = """{"SchemaVersion":1,"ActivationRequired":false}""";
        File.WriteAllText(settings, old);
        File.WriteAllText(state, unpaused);
        var legacyInput = new WorkerMicrophone(() => [s_a]);
        using (var host = new RecorderHost(legacy, action => action(), true, "F10.LegacyMic." + Guid.NewGuid().ToString("N"),
            syntheticSource: true, virtualInput: legacyInput))
        {
            Check(host.Paused && !host.SaveRegistered && !legacyInput.State.Audible &&
                host.ProfileStatus.Outcome == "migration-required", "Migration unexpectedly granted access.");
            legacyInput.Change(new(legacyInput.State.Revision, MicrophoneAction.Enable), Stopwatch.GetTimestamp(), default);
            legacyInput.Change(new(legacyInput.State.Revision, MicrophoneAction.Mute), Stopwatch.GetTimestamp(), default);
        }
        Check(File.ReadAllBytes(settings).SequenceEqual(System.Text.Encoding.UTF8.GetBytes(old)) &&
            File.ReadAllBytes(state).SequenceEqual(System.Text.Encoding.UTF8.GetBytes(unpaused)) &&
            RecordingProfile.Load(legacy).Status.ActivationRequired, "Microphone edits migrated a held profile.");
        var path = Directory.CreateDirectory(Path.Combine(root, "persistence")).FullName;
        var profile = RecordingProfile.Load(path);
        new MicrophoneChoice(s_a.Id, s_a.Name, "enabled").Store(profile.Settings);
        profile.Commit(profile.Settings, true, true, true);
        bool denied = true;
        var source = new WorkerMicrophone(() => denied ? throw new UnauthorizedAccessException() : [s_a]);
        var saved = "";
        source.Start(profile, c => saved = c.Mode);
        Check(source.State.Access == MicrophoneAccess.Denied && saved == "disabled", "Denied initial inventory ignored.");
        denied = false;
        source.Refresh();
        Check(!source.State.Audible, "Permission restoration enabled capture.");
        new MicrophoneChoice(s_a.Id, s_a.Name, "disabled").Store(profile.Settings);
        profile.Commit(profile.Settings, true, true, true);
        foreach (var fault in new[] { "cancel", "revoke", "write", "none" })
        {
            using var timeout = new CancellationTokenSource();
            denied = false;
            source = new WorkerMicrophone(() => denied ? throw new UnauthorizedAccessException() : [s_a]);
            MicrophoneRevision opening = default;
            float[] stereo = new float[4];
            source.Start(profile, choice =>
            {
                if (choice.Mode == "enabled")
                {
                    opening = source.State.Revision;
                    source.Mix(stereo, 0, [1f, 1f], 0, opening);
                    if (fault == "write")
                    {
                        throw new IOException("Controlled preference failure.");
                    }
                    if (fault == "cancel")
                    {
                        timeout.Cancel();
                    }
                    if (fault == "revoke")
                    {
                        denied = true;
                    }
                }
                saved = choice.Mode;
            });
            bool rejected = false;
            try { source.Change(new(source.State.Revision, MicrophoneAction.Enable), Stopwatch.GetTimestamp(), timeout.Token); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { rejected = true; }
            source.Refresh();
            source.Mix(stereo, 2, [1f, 1f], 2, opening);
            Check(opening != default && stereo.All(x => x == 0) && rejected == (fault != "none") &&
                source.State.Audible == !rejected && saved == (rejected ? "disabled" : "enabled"),
                "Unexpected open during " + fault);
            source.Stop();
        }
    }

    static async Task SetupChecks(string root, CancellationToken token, bool unplug = false, bool playbackOff = false)
    {
        var path = Directory.CreateDirectory(Path.Combine(root,
            playbackOff ? "setup-both-off" : unplug ? "setup-unplug" : "setup-mic")).FullName;
        var profile = RecordingProfile.Load(path);
        var config = profile.Settings;
        config.OutputDirectory = Directory.CreateDirectory(Path.Combine(path, "video")).FullName;
        config.ScreenshotDirectory = Directory.CreateDirectory(Path.Combine(path, "pictures")).FullName;
        MicrophoneDevice[] available = [s_a, s_b];
        var source = new WorkerMicrophone(() => available);
        source.Start(profile, c => c.Store(config));
        source.State.Choice.Store(config);
        void RejectSelection(string id, MicrophoneRevision expected, bool setup)
        {
            var before = source.State;
            try { source.Select(expected, id, Stopwatch.GetTimestamp(), token, setup); }
            catch (InvalidOperationException) when (source.State == before) { return; }
            throw new InvalidDataException("Unexpected selection of " + id);
        }
        long revision = 0;
        var shortcut = MicrophoneShortcutStatus.Inactive;
        WorkerStatus Snapshot(string completed = null)
        {
            var microphone = source.ReadStatus();
            return new WorkerStatus
            {
                Instance = "setup", Revision = ++revision, ProfileStatus = profile.Status, Config = config,
                Paused = true, Phase = CapturePhase.Paused, Microphone = microphone.State,
                MicrophoneDevices = microphone.Devices, MicrophoneError = microphone.Error,
                MicrophoneShortcut = shortcut, CompletedApply = completed, Metrics = new()
            }.ForClient();
        }
        using var client = new WorkerRecorder(Snapshot(), request =>
        {
            Check(request.Command == "apply" && request.Settings.PlaybackEndpointId == "render-A", "Missing playback default.");
            RecorderHost.PrepareMicrophoneSelection(source, config, request, RecorderHost.StageMicrophone(profile.Status), token);
            Check(request.Settings.MicrophoneEndpointId == s_b.Id && request.Settings.MicrophoneMode == "disabled" &&
                !File.Exists(Path.Combine(path, "settings.json")), "Selection committed too soon or carried consent.");
            profile.Commit(request.Settings, true, false, true);
            config = profile.Settings;
            return Task.FromResult(new WorkerReply { Status = Snapshot(request.OperationId) });
        }, path);
        var panel = new SettingsPanel(client);
        client.Changed += panel.UpdateState;
        T Find<T>(string name) where T : Control => panel.GetLogicalDescendants().OfType<T>().Single(x => x.Name == name);
        var codec = new EncoderOption { Codec = config.VideoCodec, Name = "Fixture" };
        var codecs = Find<ComboBox>("VideoCodec");
        codecs.ItemsSource = new[] {codec}; codecs.SelectedItem = codec;
        panel.SelectPage(1);
        var playback = panel.GetLogicalDescendants().OfType<PlaybackSelector>().Single();
        playback.Refresh([new PlaybackDevice("render-A", "Studio playback", true)]);
        var audio = Find<CheckBox>("SystemAudio");
        var button = Find<Button>("MicrophoneAction");
        shortcut = MicrophoneShortcutStatus.Ready;
        client.Update(Snapshot());
        Check(ToolTip.GetTip(button)?.ToString()?.Contains("Alt+F2") == true, "Missing shortcut hint.");
        panel.SelectPage(2);
        var hint = Find<TextBlock>("MicrophoneShortcut");
        Check(hint.Text == "Alt+F2", "Wrong shortcut label.");
        shortcut = MicrophoneShortcutStatus.Conflict;
        client.Update(Snapshot());
        Check(hint.Text.Contains("another F10 action"), "Binding conflict not shown.");
        shortcut = MicrophoneShortcutStatus.Unavailable;
        client.Update(Snapshot());
        Check(hint.Text.Contains("unavailable"), "Unowned shortcut presented as active.");
        var editor = Find<ContentControl>("ProfileEditor");
        if (!unplug)
        {
            PlaybackChecks.RenderControl(panel, (Control)editor.Content, Path.Combine(root, "shortcut.png"), 650, 610);
        }
        panel.SelectPage(1);
        Check(ToolTip.GetTip(button)?.ToString()?.Contains("Alt+F2") == false && button.IsEffectivelyEnabled,
            "Shortcut conflict hid the button or retained its hint.");
        shortcut = MicrophoneShortcutStatus.Inactive;
        client.Update(Snapshot());
        audio.IsChecked = false;
        Check(Find<TextBlock>("AudioFormat").Text == "Off · no audio track", "Incorrect video-only summary.");
        audio.IsChecked = true;
        var picker = Find<ComboBox>("MicrophoneEndpoint");
        if (!unplug)
        {
            source.Lost(source.State.Revision, s_a.Id, MicrophoneAccess.Missing, "Select another input.");
            source.Refresh();
            client.Update(Snapshot());
            Check(picker.IsEffectivelyEnabled && !Find<Button>("MicrophoneAction").IsEffectivelyEnabled,
                "Recovery selector blocked or failed input enabled.");
        }
        picker.SelectedIndex = 1;
        if (unplug)
        {
            available = [s_a];
            if (playbackOff)
            {
                audio.IsChecked = false;
                playback.Refresh([]);
                source.Refresh();
                client.Update(Snapshot());
                Check(picker.SelectedItem.ToString().Contains("unavailable"), "Lost the pending input.");
                var current = source.State.Revision;
                RejectSelection("unknown-input", current, setup: true);
                RejectSelection(s_b.Id, current with { Number = current.Number - 1 }, setup: true);
                RejectSelection(s_b.Id, current, setup: false);
            }
            // Otherwise the worker discovers the unplug during Apply itself.
        }
        Check(await panel.ApplyAsync(), "Setup selection failed. " + panel.Error);
        var saved = RecordingProfile.Load(path);
        Check(saved.Settings.MicrophoneEndpointId == s_b.Id && saved.Settings.PlaybackEndpointId == "render-A" &&
            saved.Settings.MicrophoneEndpointName == s_b.Name && saved.Settings.SystemAudio == !playbackOff &&
            saved.Status.ActivationRequired && saved.Settings.MicrophoneMode == "disabled", "Wrong setup outcome.");
        if (unplug)
        {
            Check(source.State.Access == MicrophoneAccess.Missing, "Disconnected input reported present.");
            available = [s_a, s_b];
            source.Refresh();
            Check(source.State.Access == MicrophoneAccess.Available && !source.TryAcquire(out _, out _),
                "Reconnection enabled a newly selected microphone.");
            available = [s_b];
            RejectSelection(s_a.Id, source.State.Revision, setup: true);
        }
        source.Stop();
    }

    static async Task Exercise(string root, CancellationToken token, MicrophoneRehearsal rehearsal)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, "profile")).FullName;
        ProfileOwnership.RootDirectory = Path.Combine(root, "authority");
        var fresh = RecordingProfile.Load(path);
        var config = fresh.Settings;
        config.OutputDirectory = Directory.CreateDirectory(Path.Combine(root, "video")).FullName;
        config.ScreenshotDirectory = Directory.CreateDirectory(Path.Combine(root, "pictures")).FullName;
        config.PlaybackEndpointId = "render-A";
        config.PlaybackEndpointName = "Studio playback";
        if (rehearsal == null)
        {
            config.AudioTracks = "separate";
        }
        config.AdditionalPreferences["RetainMe"] = JsonSerializer.SerializeToElement(47);
        MicrophoneChoice.Load(fresh, s_devices).Store(config);
        rehearsal?.Prepare(root, path, config, s_a);
        fresh.Commit(config, paused: true, userStopped: true, activationRequired: true);
        var source = new WorkerMicrophone(() => s_devices);
        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                exit.SetResult(RecorderWorker.Run(path, paused: true, synthetic: true, virtualInput: source,
                    setStartup: _ => throw new IOException("Startup prohibited."),
                    screenshotSource: (_, _) => throw new IOException("Screenshot prohibited."),
                    repairEngine: () => throw new IOException("Repair prohibited.")));
            }
            catch (Exception ex) { exit.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var trace = new List<object>();
        Task<WorkerReply> Send(WorkerRequest request) => WorkerProtocol.CallAsync(path, request, token);
        bool connected = false;
        try
        {
            var first = await Send(new());
            connected = true;
            if (rehearsal == null)
            {
                var legacy = await Send(new() { Version = 9, Command = "apply", Settings = new Settings() });
                Check(legacy.Error?.Contains("Unsupported recorder protocol version") == true &&
                    (await Send(new())).Status.Config.AudioTracks == "separate", "Legacy Apply reached the worker.");
            }
            Check(first.Error == null && first.Status.Microphone.Audible == (rehearsal == null) && first.Status.Paused &&
                !first.Status.SaveRegistered && first.Status.MicrophoneShortcut == MicrophoneShortcutStatus.Inactive &&
                first.Status.Metrics.CaptureProcessId == 0, "Unsafe worker startup.");
            using var client = new WorkerRecorder(first.Status, Send, path);
            var panel = new SettingsPanel(client);
            client.Changed += panel.UpdateState;
            T Find<T>(string name) where T : Control => panel.GetLogicalDescendants().OfType<T>().Single(x => x.Name == name);
            var codec = new EncoderOption { Codec = config.VideoCodec, Name = "Fixture" };
            var codecs = Find<ComboBox>("VideoCodec");
            codecs.ItemsSource = new[] {codec}; codecs.SelectedItem = codec;
            panel.SelectPage(1);
            var picker = Find<ComboBox>("MicrophoneEndpoint");
            var icon = Find<Button>("MicrophoneAction");
            var playback = panel.GetLogicalDescendants().OfType<PlaybackSelector>().Single();
            playback.Refresh([new PlaybackDevice(config.PlaybackEndpointId, config.PlaybackEndpointName, true)]);
            playback.ShowPeak(.4f);
            async Task Poll()
            {
                var reply = await Send(new());
                Check(reply.Error == null && reply.Status.Instance == first.Status.Instance && reply.Status.Paused &&
                    reply.Status.Metrics.CaptureProcessId == 0 && !reply.Status.SaveRegistered, "Worker changed or capture started.");
                client.Update(reply.Status);
            }
            async Task Click(string label)
            {
                Check(icon.IsEffectivelyEnabled && AutomationProperties.GetName(icon) == label,
                    "Expected " + label + ". " + panel.Error);
                var version = client.Microphone.Revision;
                icon.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 200 && client.Microphone.Revision == version; i++)
                {
                    await Task.Delay(10, token);
                }
                Check(client.Microphone.Revision != version && string.IsNullOrEmpty(panel.Error), "Action failed. " + panel.Error);
            }

            if (rehearsal != null)
            {
                var meter = Find<UniformGrid>("MicrophoneMeter");
                await rehearsal.Exercise(root, path, source, client, meter, Click, Poll, token);
                return;
            }
            using var file = new FileStream(Path.Combine(root, "mix.mka"), FileMode.CreateNew, FileAccess.Write);
            var writer = new TimestampedAudio(file, 48000, 2, "f32le");
            int frame = 0;
            async Task Second(bool playback, bool audible)
            {
                var lease = client.Microphone.Revision;
                byte[] pcm = new byte[480 * 8];
                float[] mono = new float[480];
                for (int n = 0; n < 100; n++)
                {
                    var stereo = MemoryMarshal.Cast<byte, float>(pcm.AsSpan());
                    for (int i = 0; i < mono.Length; i++)
                    {
                        MicrophoneChecks.Tone(stereo, mono, i, frame, playback);
                    }
                    source.Mix(stereo, frame, mono, frame, lease);
                    writer.Write(pcm, 0, pcm.Length, frame);
                    frame += mono.Length;
                }
                await Poll();
                Check(client.Microphone.Audible == audible && client.Microphone.Peak.HasValue == audible,
                    "Unexpected audio state at " + frame);
                trace.Add(new { frame, client.Microphone });
            }
            await Second(true, true);
            var tracks = Find<ComboBox>("AudioTracks");
            Check(tracks.SelectedIndex == 1 && client.Config.AudioTracks == "separate", "Worker lost audio layout.");
            PlaybackChecks.Render(panel, root);
            var obsolete = client.Microphone.Revision;
            picker.SelectedIndex = 1;
            tracks.SelectedIndex = 0;
            await Poll();
            Check(tracks.SelectedIndex == 0 && Find<TextBlock>("AppliedAudioTracks").Text.Contains("two separate"), "Poll replaced draft or applied tracks.");
            Check(icon.IsEnabled && picker.SelectedIndex == 1, "The draft hid active capture.");
            await Click("Mute current microphone · " + s_a.Name);
            Check(!icon.IsEnabled && !client.Microphone.Audible, "Mute did not apply to the active device.");
            picker.SelectedIndex = 0;
            var stale = await Send(new() { Command = "microphone", Microphone = new(obsolete, MicrophoneAction.Unmute),
                MicrophoneIssued = Stopwatch.GetTimestamp() });
            Check(stale.Error != null && !stale.Status.Microphone.Audible, "Stale request opened input.");
            await Second(true, false);
            s_devices = [s_b with { Default = true }];
            await Poll();
            Check(!icon.IsEnabled && picker.SelectedItem.ToString().Contains("unavailable"), "Missing input not shown.");
            await Second(true, false);
            s_devices = [s_b with { Default = true }, s_a with { Default = false }];
            await Poll();
            Check(picker.SelectedIndex == 1, "Followed a different default.");
            await Second(true, false);
            await Click("Unmute microphone");
            await Second(true, true);
            s_devices = [s_a with { Access = MicrophoneAccess.Denied }];
            await Poll();
            Check(!icon.IsEnabled && picker.SelectedItem.ToString().Contains("access denied"), "Denied input not shown.");
            await Second(true, false);
            Check(RecordingProfile.Load(path).Settings.MicrophoneMode == "disabled", "Revocation not persisted.");
            s_devices = [s_a, s_b];
            await Poll();
            Check(client.MicrophoneError?.Contains("denied") == true &&
                client.Microphone.Action == MicrophoneAction.Enable && !client.Microphone.Audible,
                "The worker snapshot hid the access revocation.");
            var expired = await Send(new() { Command = "microphone",
                Microphone = new(client.Microphone.Revision, MicrophoneAction.Enable),
                MicrophoneIssued = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 6 });
            Check(expired.Error != null && !expired.Status.Microphone.Audible, "Expired command opened input.");
            await Second(true, false);
            await Click("Enable microphone");
            Check(client.MicrophoneError == null, "Explicit Enable retained the previous access warning.");
            await Second(true, true);
            await Second(false, true);
            await client.SetMicrophoneAsync(new(client.Microphone.Revision, MicrophoneAction.Disable));
            await Second(false, false);
            await Second(true, false);
            picker.SelectedIndex = 1;
            await Poll();
            Check(picker.SelectedIndex == 1 && !icon.IsEnabled, "Poll discarded selection draft.");
            Find<Button>("ResetStorageEdits").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(picker.SelectedIndex == 0 && tracks.SelectedIndex == 1, "Reset did not restore worker device and tracks.");
            picker.SelectedIndex = 1;
            Check(await panel.ApplyAsync(), "Selection Apply failed. " + panel.Error);
            Check(client.Microphone.Choice.Id == s_b.Id && !client.Microphone.Audible, "Selection transferred consent.");
            var saved = RecordingProfile.Load(path);
            Check(saved.Settings.AudioTracks == "separate" && saved.Settings.MicrophoneEndpointId == s_b.Id && saved.Settings.MicrophoneMode == "disabled" &&
                saved.State.Paused && saved.State.UserStopped && saved.Status.ActivationRequired &&
                saved.Settings.AdditionalPreferences["RetainMe"].GetInt32() == 47, "Profile state changed.");
        }
        finally
        {
            if (connected)
            {
                using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                Check((await WorkerProtocol.CallAsync(path, new() { Command = "quit" }, shutdown.Token)).Error == null,
                    "Quit failed.");
            }
            if (connected || exit.Task.IsCompleted)
            {
                Check(await exit.Task.WaitAsync(TimeSpan.FromSeconds(6)) == 0 && thread.Join(1000), "Worker failed to exit.");
            }
        }
        File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            workerJoined = true, transport = "current-user pipe", capture = false, virtualInputs = true, trace
        }));
    }
}
