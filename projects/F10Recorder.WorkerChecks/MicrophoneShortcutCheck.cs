using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace F10Recorder;

// Exercise the product's hidden window and shortcut without constructing a
// recorder host, discovering audio devices or registering unrelated shortcuts.
internal static partial class ReplayCalibrationRun
{
    internal static int MicrophoneShortcutCommand(string[] args)
    {
        if (args is ["--microphone-shortcut-plan"])
        {
            Console.WriteLine("--microphone-shortcut-attended <fresh-artifacts-folder> --register-alt-f2 " +
                "uses an isolated paused profile, hidden STA window and generated microphone identity. " +
                "Alt+F2 only, up to 150 seconds. Wait for READY, press and release twice about two seconds apart. " +
                "Stops after both transitions, on conflict, environment change, stop.request, failure or timeout. " +
                "No audio devices, playback, recorder, input injection, other shortcuts or automatic retry. Allow 1 MB.");
            return 0;
        }
        if (args is not ["--microphone-shortcut-attended", var folder, "--register-alt-f2"])
        {
            return 2;
        }
        string root = Path.GetFullPath(folder);
        FreshPlaybackFolder(root);
        Log.DirectoryPath = root;
        string profilePath = Directory.CreateDirectory(Path.Combine(root, "profile")).FullName;
        var profile = RecordingProfile.Load(profilePath);
        var device = new MicrophoneDevice("virtual-mic", "Generated input", MicrophoneAccess.Available, true);
        profile.Settings.OutputDirectory = Path.Combine(root, "unused-video");
        profile.Settings.ScreenshotDirectory = Path.Combine(root, "unused-pictures");
        MicrophoneChoice.Load(profile, [device]).Store(profile.Settings);
        profile.Commit(profile.Settings, paused: true, userStopped: false, activationRequired: false);
        var input = new WorkerMicrophone(() => [device]);
        input.Start(RecordingProfile.Load(profilePath), choice =>
        {
            var current = RecordingProfile.Load(profilePath);
            choice.Store(current.Settings);
            current.Settings.Save(Path.Combine(profilePath, "settings.json"));
        });
        Require(input.State.Audible && input.State.Choice.Id == device.Id, "Virtual input not ready.");

        var loop = new WorkerLoop();
        var clock = new Stopwatch();
        var transitions = new List<object>();
        bool registered = false, finished = false, windowClosed = false;
        string registrationStatus = null;
        int? registrationError = null;
        string failure = null;
        var window = new HotkeyWindow("F10Recorder.MicCheck." + Guid.NewGuid().ToString("N"));
        bool Expired() => clock.Elapsed >= TimeSpan.FromSeconds(150);
        bool Cancelled() => File.Exists(Path.Combine(root, "stop.request"));
        void Finish(string reason)
        {
            if (finished)
            {
                return;
            }
            finished = true;
            failure = reason;
            window.Microphone?.Dispose();
            loop.Stop();
        }
        try
        {
            window.BindMicrophone(input);
            var shortcut = window.Microphone;
            window.EnvironmentChanged += () => Finish("Session, power or display changed.");
            window.MicrophonePressed += (time, payload) =>
            {
                if (finished)
                {
                    return;
                }
                try
                {
                    Require(!Expired() && !Cancelled(), "Expired or cancelled.");
                    var before = input.State;
                    bool accepted;
                    try { accepted = shortcut.Dispatch(MicrophoneShortcut.Id, payload, time); }
                    finally { shortcut.Sync(profile.Settings, true); }
                    var after = input.State;
                    var stored = RecordingProfile.Load(profilePath);
                    string expected = transitions.Count == 0 ? "muted" : "enabled";
                    var edge = new { time, payload = payload.ToInt64(), accepted, elapsedMs = clock.ElapsedMilliseconds,
                        previous = before.Choice.Mode, mode = after.Choice.Mode, revision = after.Revision.Number,
                        persisted = stored.Settings.MicrophoneMode };
                    File.AppendAllText(Path.Combine(root, "events.jsonl"), JsonSerializer.Serialize(edge) + Environment.NewLine);
                    Require(accepted && after.Choice.Mode == expected && before.Choice.Mode != expected &&
                        after.Choice.Id == device.Id && after.Revision.Session == before.Revision.Session &&
                        after.Revision.Number > before.Revision.Number && stored.State.Paused &&
                        stored.Status.Outcome == "current" && MicrophoneChoice.From(stored.Settings) == after.Choice,
                        "Unexpected event or stored microphone state.");
                    transitions.Add(edge);
                    if (transitions.Count == 2)
                    {
                        Finish(null);
                    }
                }
                catch (Exception error) { Finish(error.Message); }
            };
            loop.Tick = () =>
            {
                if (Expired() || Cancelled())
                {
                    Finish("Timed out or stopped.");
                }
            };
            clock.Start();
            Marshal.SetLastPInvokeError(0);
            shortcut.Sync(profile.Settings, true);
            int lastError = Marshal.GetLastPInvokeError();
            registrationStatus = shortcut.Status.ToString();
            if (shortcut.Status == MicrophoneShortcutStatus.Unavailable && lastError != 0)
            {
                registrationError = lastError;
            }
            registered = shortcut.Status == MicrophoneShortcutStatus.Ready;
            Require(registered, $"Alt+F2 registration failed ({registrationStatus}).");
            Require(!window.SaveRegistered && !window.OverlayRegistered && !window.ScreenshotRegistered,
                "Unexpected additional shortcut registration.");
            File.WriteAllText(Path.Combine(root, "ready.json"), JsonSerializer.Serialize(new
                { process = Environment.ProcessId, readyUtc = DateTimeOffset.UtcNow, deadlineSeconds = 150 }));
            Console.WriteLine("READY Alt+F2");
            loop.Run();
            Require(finished && failure == null && transitions.Count == 2, failure ?? "Unexpected loop exit.");
        }
        catch (Exception error)
        {
            failure ??= error.Message;
            throw;
        }
        finally
        {
            window.Dispose();
            windowClosed = true;
            input.Stop();
            File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
            {
                registered, registrationStatus, registrationError, windowClosed,
                status = window.Microphone?.Status.ToString(), transitions,
                failure, elapsedMs = clock.ElapsedMilliseconds, process = Environment.ProcessId,
                virtualInput = true, capture = false, exporter = ReplayReferenceModel.ExporterIdentity
            }));
        }
        return 0;
    }
}
