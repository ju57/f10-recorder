#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal static class BoundedRecording
{
    internal static object ReservationPlan(string parent, BoundedVolume volume) => new[]
    {
        new
        {
            parent,
            budget = volume.CommitmentBytes,
            reserve = volume.MinimumFreeBytes,
            shutdown = volume.CommitmentBytes - volume.StopBytes,
            outputs = volume.Spendable.ToDictionary(row => row.Role, row => new { bytes = row.ReservedBytes })
        }
    };

    internal static int Dispatch(string[] args)
    {
        if (args is ["--bounded-recording-audio-readiness"])
        {
            try
            {
                using var probe = new CalibrationSourceReference("", mode: CalibrationSourceReference.PlaybackMode.Readiness);
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("Defer audio-save. " + error.GetBaseException().Message);
                return 2;
            }
        }
        bool interruption = args.Length > 2 && args[2] is "window-interruption" or "desktop-warning";
        bool supported = args.Length > 2 && args[2] is "active-save" or "desktop-save" or "window-interruption"
            or "desktop-warning" or "audio-save";
        bool run = supported && args is ["--bounded-recording-run", _, _, "--reviewed-turn", var id, "--notice-given"]
            && Path.IsPathFullyQualified(id);
        string path = args.Length > 1 ? args[1] : "";
        bool retained = args is ["--bounded-recording-audio-retained", _, _, _];
        bool plan = supported && args is ["--bounded-recording-plan", _, _];
        if (!run && !retained && !plan
            || !FunctionalCapture.TryOutput(path, out string root) || Path.Exists(root)
            || Path.GetDirectoryName(root) is not string parent || !Directory.Exists(parent)
            || Path.GetFileName(root).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || path.EndsWith('.') || path.EndsWith(' '))
        {
            Console.Error.WriteLine("Expected --bounded-recording-plan <fresh directory under artifacts> active-save|audio-save|desktop-save|window-interruption|desktop-warning");
            return 2;
        }
        BoundedVolume volume;
        try
        {
            volume = BoundedVolume.Plan(ReplayStorage.ObserveCapacity(root), interruption);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OverflowException
            or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"Cannot verify private storage: {error.Message}");
            return 2;
        }
        if (retained)
        {
            return ActiveSave.Retained(root, volume, args[2], args[3]);
        }
        bool audio = args[2] == "audio-save";
        string preview = JsonSerializer.Serialize(new
        {
            Scenario = args[2],
            Desktop = args[2] is "desktop-save" or "desktop-warning" ? DesktopSession.Preview(interruption) : null,
            Mode = "Background",
            Reason = "The owned counter and publication can be observed without activating a window.",
            Profile = Path.Combine(root, "profile"),
            Source = "owned child counter window, same checks assembly via distinct host",
            FixtureHost = BackgroundCounter.Host,
            FixtureHostSha256 = ReplayWorkerLatencyPilot.Hash(BackgroundCounter.Host),
            Video = "1920x1080 60 FPS H.264 NVENC 20 Mbps",
            Audio = audio,
            ReplayMinutes = 1,
            Acquisitions = interruption ? 2 : 1,
            Saves = interruption ? 2 : 1,
            CaptureSeconds = 30,
            Effects = args[2] switch
            {
                "audio-save" => "Non-activating counter window, audible coded tones (0.045 peak, up to 16 s), default system audio including other apps, stereo 48 kHz mixed. No microphone, focus or setting changes.",
                "desktop-warning" => "Non-activating counter, minimize, decoy, restore, private Desktop tray and notices. No focus or audio.",
                "desktop-save" => "Non-activating counter, private Desktop tray and possible save notice. No global shortcuts or focus changes.",
                "window-interruption" => "Non-activating counter window, minimize, same-title decoy, restore. No focus, games or audio.",
                _ => "A non-activating 1080p counter window may be visible. No focus, games, audio or startup changes."
            },
            ForegroundRequired = false,
            RunArguments = new[] { "--bounded-recording-run", root, args[2], "--reviewed-turn",
                "<absolute path to coordinator's turn-guid.json>", "--notice-given" },
            Prerequisites = "Verify assignment, permission, holds, independent plan review and host turn. Announce first."
                + (audio ? " Defer if host or playback use is busy or unknown. Check --bounded-recording-audio-readiness for local unlocked desktop, five idle seconds, unmuted active endpoint, zero peak and no active playback sessions. Leave other media, volume and mute unchanged." : ""),
            Retention = audio
                ? "Retain the manifest, engine, protected segments, clocks, pictures and published audio replay through review."
                : "Keep the manifest, pinned engine, pre-save segments, witnesses and replay through review.",
            Limits = interruption
                ? "One worker, two captures, retained and fresh saves. No probe, retry, calibration or external export."
                : audio
                ? "One worker, one capture. Export a nine-second interior interval after shutdown with AAC context. No active Save, external file export, retry or calibration."
                : "One worker, one capture, one warm-up save. No external file export, automatic retry or calibration.",
            ControllerSeconds = 25,
            DecoderSeconds = 15,
            Engine = MediaDependency.ExecutableSha256,
            Build = typeof(BoundedRecording).Assembly.ManifestModule.ModuleVersionId,
            Revision = ScenarioTurn.CurrentRevision,
            Executables = args[2] is not ("desktop-save" or "desktop-warning")
                || Directory.Exists(Path.Combine(AppContext.BaseDirectory, "desktop"))
                ? ScenarioTurn.Fingerprint(args[2]) : null,
            ProductionAdmission = false,
            IssuesCalibration = false,
            Output = root,
            Scratch = Path.Combine(root, "scratch"),
            Volumes = new[] { volume },
            ReservationPlan = ReservationPlan(parent, volume),
            ObservationSeconds = FunctionalWatchdog.HeartbeatSeconds,
            ShutdownSeconds = FunctionalWatchdog.ShutdownSeconds,
            CanStart = false,
            Refusals = volume.Refusals(null, null)
        });
        if (run)
        {
            return ActiveSave.Run(root, args[4], volume, preview, args[2]);
        }
        Console.WriteLine(preview);
        return 0;
    }
}
