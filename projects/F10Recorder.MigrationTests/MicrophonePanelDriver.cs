using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace F10Recorder;

// Keep the panel detached. Attaching it would start the audio page's own
// device polling and meter. Only the worker may own recording streams.
internal static class MicrophonePanelDriver
{
    internal static WorkerStatus Change(WorkerStatus before, MicrophoneAction action,
        Func<WorkerRequest, WorkerReply> call)
    {
        if (Application.Current == null)
        {
            AppBuilder.Configure<Application>().UsePlatformDetect()
                .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] }).SetupWithoutStarting();
            Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
            Application.Current.Styles.Add(new FluentTheme());
            Ui.AddStyles(Application.Current.Styles);
        }
        WorkerReply reply = null;
        Task<WorkerReply> Send(WorkerRequest request)
        {
            if (reply != null || request.Command != "microphone" ||
                request.Microphone != new MicrophoneCommand(before.Microphone.Revision, action))
            {
                throw new InvalidDataException("Unexpected Audio command.");
            }
            // The controller is synchronous on this STA. The private pipe
            // completes independently of Avalonia's dispatcher.
            reply = call(request);
            return Task.FromResult(reply);
        }

        using var client = new WorkerRecorder(before, Send);
        var panel = new SettingsPanel(client);
        panel.SelectPage(1);
        client.Changed += panel.UpdateState;
        if (action == MicrophoneAction.Disable)
        {
            client.SetMicrophoneAsync(new(before.Microphone.Revision, action)).GetAwaiter().GetResult();
        }
        else
        {
            var button = panel.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "MicrophoneAction");
            if (!button.IsEffectivelyEnabled || AutomationProperties.GetName(button) != action + " microphone")
            {
                throw new InvalidDataException("Wrong Audio control for " + action);
            }
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        if (reply?.Status == null || reply.Error != null || !string.IsNullOrEmpty(panel.Error) ||
            client.Microphone != reply.Status.Microphone)
        {
            throw new InvalidDataException("Unconfirmed Audio control. " + panel.Error);
        }
        return reply.Status;
    }
}
