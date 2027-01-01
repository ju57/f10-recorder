using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace F10Recorder;

internal static class PlaybackChecks
{
    internal static int Run(string root)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Fresh playback fixture required.");
        }
        Directory.CreateDirectory(root);
        AppBuilder.Configure<Application>().UsePlatformDetect()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] }).SetupWithoutStarting();
        Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
        Application.Current.Styles.Add(new FluentTheme()); Ui.AddStyles(Application.Current.Styles);
        using var done = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        int applied = 0;
        string error = "Timeout";
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var a = new PlaybackDevice("opaque-A", "Studio speakers", true);
                var b = new PlaybackDevice("opaque-B", "Studio speakers", false);
                var remembered = new MicrophoneChoice("input-A", "Studio microphone", "muted");
                var config = new Settings();
                remembered.Store(config);
                var status = new WorkerStatus { Instance = "playback", Revision = 1, Config = config,
                    ProfileStatus = new ProfileStatus { ExistingProfile = true, ActivationRequired = true },
                    Paused = true, Phase = CapturePhase.Paused, Metrics = new RecorderMetrics() };
                using var client = new WorkerRecorder(status.ForClient(), request =>
                {
                    Require(request.Command == "apply", "Unexpected worker action.");
                    applied++;
                    RecordingProfile.Load(root).Commit(request.Settings, true, true, true);
                    var saved = RecordingProfile.Load(root);
                    Require(saved.Status.ActivationRequired && saved.State.Paused, "Activated recording.");
                    status.Config = saved.Settings;
                    status.Revision++;
                    status.CompletedApply = request.OperationId;
                    return Task.FromResult(new WorkerReply { Status = status.ForClient() });
                }, root);
                var panel = new SettingsPanel(client);
                T Find<T>(string name) where T : Control => panel.GetLogicalDescendants().OfType<T>().Single(x => x.Name == name);
                var codec = new EncoderOption { Codec = status.Config.VideoCodec, Name = "Fixture" };
                var codecs = Find<ComboBox>("VideoCodec");
                codecs.ItemsSource = new[] {codec}; codecs.SelectedItem = codec;
                panel.SelectPage(1);
                var selector = panel.GetLogicalDescendants().OfType<PlaybackSelector>().Single();
                var picker = Find<ComboBox>("PlaybackEndpoint");
                var enabled = Find<CheckBox>("SystemAudio");
                var tracks = Find<ComboBox>("AudioTracks");
                var appliedTracks = Find<TextBlock>("AppliedAudioTracks");
                Require(tracks.SelectedIndex == 0 && tracks.IsEnabled, "Expected mixed audio by default.");
                tracks.SelectedIndex = 1;
                panel.UpdateState();
                Require(appliedTracks.Text.Contains("one mixed") && tracks.SelectedIndex == 1, "Draft changed applied tracks.");
                var meter = Find<UniformGrid>("PlaybackMeter");
                var policy = Find<TextBlock>("PlaybackDevicePolicy");
                int Bars() => meter.Children.OfType<Border>().Count(x => x.Background != Ui.Border);
                selector.Refresh([a,b]);
                Require(picker.SelectedIndex == 0 && picker.Items[0].ToString() != picker.Items[1].ToString(), "Ambiguous selection.");
                var newDefault = b with { IsDefault = true };
                var previous = a with { IsDefault = false };
                selector.Refresh([previous, newDefault]);
                Require(picker.SelectedIndex == 0, "Followed a new Windows default.");
                picker.SelectedIndex = 1;
                selector.Refresh([b, a]);
                Require(picker.SelectedIndex == 0, "Followed Windows default after reordering.");
                selector.ShowPeak(0f);
                Require(Bars() == 0 && policy.Text == "Playback level", "Idle signal misreported.");
                selector.ShowPeak(null);
                Require(Bars() == 0 && policy.Text == "Meter unavailable", "Failed meter reported as silence.");
                selector.ShowPeak(.6f);
                Require(Bars() == 12, "Wrong peak.");
                Require(await panel.ApplyAsync(), panel.Error);
                Require(client.Config.PlaybackEndpointId == b.Id && client.Config.PlaybackEndpointName == b.Name, "Apply lost identity.");
                Require(MicrophoneChoice.From(client.Config) == remembered, "Playback Apply changed microphone consent.");
                panel.UpdateState();
                Require(client.Config.AudioTracks == "separate" && appliedTracks.Text.Contains("two separate"), "Missing applied track selection.");
                tracks.SelectedIndex = 0;
                picker.SelectedIndex = 1;
                Find<Button>("ResetStorageEdits").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(picker.SelectedIndex == 0 && tracks.SelectedIndex == 1 && applied == 1, "Reset lost device, tracks or wrote preferences.");
                selector.ShowPeak(1f);
                Require(Bars() == 20, "Selected device did not reach full scale.");
                selector.Refresh([a]);
                Require(picker.SelectedItem.ToString().Contains("unavailable") && policy.Text.Contains("silence") &&
                    Bars() == 0, "Lost selection or stale reading.");
                selector.Refresh([]);
                Require(!picker.IsEnabled, "An empty device list remained editable.");
                Require(await panel.ApplyAsync(), panel.Error);
                var absent = RecordingProfile.Load(root).Settings;
                Require(absent.SystemAudio && absent.PlaybackEndpointId == b.Id && absent.PlaybackEndpointName == b.Name,
                    "Empty inventory lost the saved playback choice.");
                selector.Load(absent);
                selector.Refresh([a]);
                Require(picker.SelectedItem.ToString().Contains("unavailable"), "Reopen substituted the same-name default.");
                CheckRecoveryWarnings(panel, client);
                enabled.IsChecked = false;
                selector.ShowPeak(1f);
                Require(!picker.IsEnabled && policy.Text.Contains("Not used") && Bars() == 0, "Off still active.");
                Require(await panel.ApplyAsync(), panel.Error);
                Require(!client.Config.SystemAudio && client.Config.PlaybackEndpointId == b.Id, "Off forgot selected device.");
                Require(!tracks.IsEnabled && RecordingProfile.Load(root).Settings.AudioTracks == "separate", "Off lost layout.");
                enabled.IsChecked = true;
                selector.Refresh([a with { IsDefault = false }, b with { Name = "Headphones" }]);
                Require(picker.SelectedIndex == 1 && picker.SelectedItem.ToString() == "Headphones", "Same ID did not return.");
                selector.ShowPeak(.6f);
                Render(panel, root);
                Require(applied == 3, "Unexpected Apply count.");
                CheckAudioNotice(root);
                error = null;
            }
            catch (Exception ex) { error = ex.ToString(); }
            finally { done.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new { applied, error,
            result = error == null ? "passed" : "failed", effects = "Offscreen UI, controlled playback list/peak and worker transport, real profile commit." }));
        return error == null ? 0 : 1;
    }

    internal static WorkerStatus PlaybackLoss() => new()
    {
        Instance = "audio-recovery",
        Config = new Settings { SystemAudio = true, PlaybackEndpointId = "selected" },
        Phase = CapturePhase.Buffering,
        Ready = true,
        ScreenshotInProgress = true,
        Metrics = new RecorderMetrics { PlaybackUnavailable = true, CaptureProcessId = 42 },
        Microphone = new(new(Guid.NewGuid(), 1), new("mic", "Mic", "enabled"), MicrophoneAccess.Available, null)
    };

    static void CheckAudioNotice(string root)
    {
        var status = PlaybackLoss();
        using var client = new WorkerRecorder(status, _ => throw new IOException("Unexpected action."), root);
        using var stack = new StorageNoticeStack();
        stack.HideForScreenshot();
        var actions = new NoticeActions(client);
        actions.Attach(stack);
        void Observe() => stack.ObserveSource(client, null);
        Button Dismiss(string heading) => actions.GetLogicalDescendants().OfType<Button>().SingleOrDefault(button =>
            button.Parent is Grid { IsVisible: true } && AutomationProperties.GetName(button) == "Dismiss " + heading);
        const string playback = "Playback device unavailable";
        const string microphone = "Microphone unavailable";
        const string both = "Both audio inputs unavailable";
        const string denied = "Microphone access denied";
        Observe();
        Require(Dismiss(playback) != null && stack.FirstVisible == null, "Missing playback notice or screenshot leak.");
        stack.ObserveTarget(CapturePhase.Recovering, "Source interrupted.", false, true, null);
        Dismiss(playback).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(stack.Target.HasNotice && status.Metrics.PlaybackUnavailable,
            "Dismissal cleared source or device loss.");
        Observe();
        Require(Dismiss(playback) == null, "A poll redisplayed a dismissed warning.");
        status.Metrics.PlaybackFormatMismatch = true;
        Observe();
        Require(Dismiss("Playback format incompatible") != null, "Changed format was not reported.");
        status.Metrics.PlaybackFormatMismatch = false;
        status.Microphone = status.Microphone with { Access = MicrophoneAccess.Missing };
        Observe();
        Require(Dismiss(both) != null, "Simultaneous loss omitted an input.");
        status.Metrics.PlaybackUnavailable = false;
        Observe();
        Require(Dismiss(microphone) != null && Dismiss(both) == null, "Playback return hid microphone loss.");
        RenderControl(actions, actions, Path.Combine(root, "audio-recovery.png"), 410, 140);
        status.Microphone = status.Microphone with { Choice = new("mic", "Mic", "disabled") };
        Observe();
        Require(Dismiss(microphone) == null, "Intentional silence triggered a missing input warning.");
        status.Microphone = status.Microphone with { Access = MicrophoneAccess.Denied };
        Observe();
        Require(Dismiss(denied) != null, "Denial was described as a disconnection.");
        status.Microphone = status.Microphone with { Access = MicrophoneAccess.Available };
        Observe();
        Require(Dismiss(denied) == null && !status.Microphone.Audible,
            "Permission return retained a stale warning or enabled input.");
        status.MicrophoneError = MicrophoneState.AccessRevoked;
        Observe();
        Require(Dismiss("Microphone disabled") != null && actions.GetLogicalDescendants().OfType<TextBlock>()
            .Any(text => text.Text == "Microphone disabled · " + status.MicrophoneError),
            "A native denial disappeared during inventory refresh.");
        status.MicrophoneError = null;
        Observe();
        Require(Dismiss("Microphone disabled") == null, "Cleared denial left a warning behind.");
        status.Metrics.PlaybackUnavailable = true;
        Observe();
        Require(Dismiss(playback) != null, "Second outage did not rearm the warning.");
        status.Paused = true;
        Observe();
        Require(Dismiss(playback) == null && stack.FirstVisible == null, "Paused recording reported an active loss.");
    }

    static void CheckRecoveryWarnings(SettingsPanel panel, WorkerRecorder client)
    {
        bool Shows(string text) => panel.GetLogicalDescendants().OfType<TextBlock>()
            .Any(x => x.Text?.Contains(text) == true);
        const string missing = "Playback device unavailable.", mismatch = "Playback format incompatible.";
        client.Metrics.PlaybackUnavailable = true;
        client.Metrics.PlaybackFormatMismatch = true;
        panel.UpdateState();
        Require(Shows(mismatch) && !Shows(missing), "Missing incompatible format warning.");
        client.Metrics.PlaybackFormatMismatch = false;
        panel.UpdateState();
        Require(Shows(missing) && !Shows(mismatch), "Stale format warning after device loss.");
        client.Metrics.PlaybackUnavailable = false;
        panel.UpdateState();
        Require(!Shows(missing) && !Shows(mismatch), "Stale warning after recovery.");
    }

    internal static void Render(SettingsPanel panel, string root)
    {
        var body = (Control)panel.GetLogicalDescendants().OfType<ContentControl>().Single(c=>c.Name=="ProfileEditor").Content;
        RenderControl(panel, body, Path.Combine(root,"audio.png"), 650, 600);
    }

    internal static void RenderControl(Control content, Control body, string path, int width, int height)
    {
        var window = new Window { Content = content, ShowInTaskbar = false };
        static void Prepare(Control control)
        {
            control.ApplyStyling(); control.ApplyTemplate();
            if (control is ContentPresenter presenter)
            {
                presenter.UpdateChild();
            }
            foreach(var child in control.GetVisualChildren().OfType<Control>())
            {
                Prepare(child);
            }
        }
        Prepare(window); Prepare(body);
        body.Measure(new Size(width,height)); body.Arrange(new Rect(0,0,width,height));
        using var bitmap = new RenderTargetBitmap(new PixelSize(width,height));
        bitmap.Render(body); bitmap.Save(path,PngBitmapEncoderOptions.Default);
        window.Content = null; window.Close();
    }

    static void Require(bool ok, string why)
    {
        if (!ok)
        {
            throw new IOException(why);
        }
    }
}
