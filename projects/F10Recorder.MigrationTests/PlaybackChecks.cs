using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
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
        if (Directory.Exists(root)) throw new IOException("Fresh playback fixture required.");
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
                var status = new WorkerStatus { Instance = "playback", Revision = 1, Config = new Settings(),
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
                var meter = Find<UniformGrid>("PlaybackMeter");
                var policy = Find<TextBlock>("PlaybackDevicePolicy");
                selector.Refresh([a,b]);
                Require(picker.SelectedIndex == 0 && picker.Items[0].ToString() != picker.Items[1].ToString(), "Ambiguous selection.");
                picker.SelectedIndex = 1;
                selector.Refresh([b, a]);
                Require(picker.SelectedIndex == 0, "Followed Windows default after reordering.");
                selector.ShowPeak(.6f);
                Require(meter.Children.OfType<Border>().Count(x => x.Background != Ui.Border) == 12, "Wrong peak.");
                Require(await panel.ApplyAsync(), panel.Error);
                Require(client.Config.PlaybackEndpointId == b.Id && client.Config.PlaybackEndpointName == b.Name, "Apply lost identity.");
                picker.SelectedIndex = 1;
                Find<Button>("ResetStorageEdits").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(picker.SelectedIndex == 0 && applied == 1, "Reset lost device or wrote preferences.");
                selector.Refresh([a]);
                Require(picker.SelectedItem.ToString().Contains("unavailable") && policy.Text.Contains("silence") &&
                    meter.Children.OfType<Border>().All(x => x.Background == Ui.Border), "Lost selection or stale reading.");
                enabled.IsChecked = false;
                Require(!picker.IsEnabled && policy.Text.Contains("Not used"), "Off still active.");
                Require(await panel.ApplyAsync(), panel.Error);
                Require(!client.Config.SystemAudio && client.Config.PlaybackEndpointId == b.Id, "Off forgot selected device.");
                enabled.IsChecked = true;
                selector.Refresh([a with { IsDefault = false }, b with { Name = "Headphones" }]);
                Require(picker.SelectedIndex == 1 && picker.SelectedItem.ToString() == "Headphones", "Same ID did not return.");
                selector.ShowPeak(.6f);
                Render(panel, root);
                Require(applied == 2, "Unexpected Apply count.");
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

    static void Render(SettingsPanel panel, string root)
    {
        var window = new Window { Content = panel, ShowInTaskbar = false };
        var body = (Control)panel.GetLogicalDescendants().OfType<ContentControl>().Single(c=>c.Name=="ProfileEditor").Content;
        static void Prepare(Control control)
        {
            control.ApplyStyling(); control.ApplyTemplate();
            if (control is ContentPresenter presenter) presenter.UpdateChild();
            foreach(var child in control.GetVisualChildren().OfType<Control>()) Prepare(child);
        }
        Prepare(window); Prepare(body);
        body.Measure(new Size(650,420)); body.Arrange(new Rect(0,0,650,420));
        using var bitmap = new RenderTargetBitmap(new PixelSize(650,420));
        bitmap.Render(body); bitmap.Save(Path.Combine(root,"audio.png"),PngBitmapEncoderOptions.Default);
        window.Content = null; window.Close();
    }

    static void Require(bool ok, string why) { if (!ok) throw new IOException(why); }
}
