using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    static void CheckShortcut(string path)
    {
        const int chord = 0x710001;
        var settings = new Settings();
        var device = new MicrophoneDevice("capture-A", "Studio", MicrophoneAccess.Available, true);
        MicrophoneDevice[] devices = [device];
        var input = new WorkerMicrophone(() => devices);
        var saved = new List<string>();
        bool failWrite = false;
        input.Start(RecordingProfile.Load(Path.Combine(path, "fresh")), choice =>
        {
            if (failWrite)
            {
                throw new IOException("Controlled preference failure.");
            }
            saved.Add(choice.Mode);
        });
        int registrations = 0, releases = 0;
        bool external = false;
        long now = uint.MaxValue - 50L;
        using var hotkey = new MicrophoneShortcut(input, (id, flags, key) =>
        {
            Require(id == 4 && flags == 0x4001 && key == 113, "Wrong Alt+F2 registration.");
            registrations++;
            return !external;
        }, id =>
        {
            Require(id == 4, "Released another action.");
            releases++;
            return true;
        }, () => now);
        bool Press(int age = 0) => hotkey.Dispatch(4, chord, unchecked((uint)(now - age)));
        void Refresh()
        {
            input.Refresh();
            hotkey.Sync(settings, true);
        }
        void Change(MicrophoneAction action) =>
            input.Change(new(input.State.Revision, action), Stopwatch.GetTimestamp(), default);

        hotkey.Sync(settings, false);
        hotkey.Sync(new Settings { SystemAudio = false }, true);
        Require(registrations == 0 && !Press(), "Inactive input claimed a shortcut.");
        foreach (var action in new[] { MicrophoneAction.Mute, MicrophoneAction.Disable })
        {
            Require(input.Attach(playbackSupported: false), "Could not report unsupported stream.");
            Change(action);
            var choice = input.State.Choice;
            Refresh();
            try
            {
                Change(input.State.Action);
                throw new InvalidDataException("Enabled microphone on unsupported playback.");
            }
            catch (InvalidOperationException ex) when (ex.Message == MicrophoneState.PlaybackRequirement) { }
            input.Detach();
            Require(input.Attach(playbackSupported: true) && input.State.Choice == choice && !input.State.Audible &&
                registrations == 0, "Restoring playback changed microphone consent.");
            input.Detach();
            Change(input.State.Action);
        }
        Require(input.Attach(playbackSupported: false), "Could not simulate permission loss during format mismatch.");
        devices = [device with { Access = MicrophoneAccess.Denied }];
        Refresh();
        Require(input.State.Access == MicrophoneAccess.Denied && saved.Last() == "disabled",
            "Playback restriction hid permission revocation.");
        input.Detach();
        devices = [device];
        Refresh();
        Require(!input.State.Audible && input.State.Action == MicrophoneAction.Enable,
            "Permission restoration bypassed explicit Enable.");
        Change(MicrophoneAction.Enable);
        saved.Clear();
        foreach (var legacy in new[] {
            new Settings { SaveModifiers = 1, SaveKey = 113 }, new Settings { OverlayKey = 113 },
            new Settings { ScreenshotKey = 113 } })
        {
            hotkey.Sync(legacy, true);
            Require(hotkey.Status == MicrophoneShortcutStatus.Conflict && registrations == 0 && !Press(),
                "Existing binding displaced.");
        }
        external = true;
        Refresh();
        Refresh();
        Require(registrations == 1 && releases == 0 && hotkey.Status == MicrophoneShortcutStatus.Unavailable &&
            !Press(), "Unowned or repeated registration.");
        external = false;
        hotkey.Sync(settings, true, retry: true);
        Require(registrations == 2 && hotkey.Status == MicrophoneShortcutStatus.Ready, "Retry failed.");
        try
        {
            hotkey.Validate(new Settings { ScreenshotKey = 113 });
            throw new InvalidDataException("A new conflict displaced microphone mute.");
        }
        catch (InvalidOperationException) { }
        hotkey.Validate(settings);
        now += 80; // The key was pressed before the 32-bit timer wrapped.
        Require(!hotkey.Dispatch(1, chord, (uint)now) && !hotkey.Dispatch(4, 0x710003, (uint)now) &&
            !hotkey.Dispatch(4, 0x700001, (uint)now) && !Press(100) && !Press(-1), "Wrong chord, id or epoch.");
        Require(Press(40) && !Press(40) && saved.SequenceEqual(["muted"]), "First press or duplicate failed.");
        now += 6000;
        Require(!Press(5100) && input.State.Choice.Mode == "muted", "Expired key reopened input.");
        Require(Press() && saved.SequenceEqual(["muted", "enabled"]), "Unmute failed.");

        now += 100;
        Change(MicrophoneAction.Mute);
        Require(!Press(), "Shortcut raced a UI change.");
        Refresh();
        now += 20;
        Require(!Press(30) && input.State.Choice.Mode == "muted", "Queued key crossed a revision.");
        devices = [];
        Refresh();
        Require(!Press() && releases == 1 && input.State.Choice.Mode == "muted", "Missing device toggled.");
        devices = [device];
        Refresh();
        now += 100;
        devices = [device with { Access = MicrophoneAccess.Denied }];
        try
        {
            Press();
            throw new InvalidDataException("Denial during refresh was ignored.");
        }
        catch (InvalidOperationException) { }
        Refresh();
        devices = [device];
        Refresh();
        now += 100;
        Require(!Press() && input.State.Action == MicrophoneAction.Enable && saved[^1] == "disabled",
            "Shortcut restored permission without explicit Enable.");
        Change(MicrophoneAction.Enable);
        Refresh();
        now += 100;
        Require(Press(), "Explicit enable did not restore mute.");
        now += 100;
        failWrite = true;
        try
        {
            Press();
            throw new InvalidDataException("Failed unmute was acknowledged.");
        }
        catch (IOException) { }
        Require(!input.State.Audible && input.State.Choice.Mode == "disabled" && input.Error != null,
            "Failed write opened input.");
        failWrite = false;
        Refresh();
        Change(MicrophoneAction.Enable);
        Refresh();
        now += 100;
        hotkey.Dispose();
        Require(!Press() && releases == registrations - 1, "Shortcut still owned after shutdown.");
        input.Stop();
        File.WriteAllText(Path.Combine(path, "shortcut.json"), JsonSerializer.Serialize(new
        {
            registrations, releases, rejectedRegistrations = 1, saved, simulated = true
        }));
        Console.WriteLine("Passed simulated Alt+F2 registration, conflicts, stale events, access and shutdown.");
    }
}
