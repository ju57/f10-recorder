using System;
namespace F10Recorder
{
    internal enum NotificationKind
    {
        Info,
        Success,
        Warning,
        TargetWarning
    }
    internal sealed class RecorderNotifications
    {
        // Presentation data ships separately from the worker's storage components.
        // Older isolated test packages may contain only the two product DLLs.
        static readonly System.Resources.ResourceSet s_titles = new System.Resources.ResourceManager(
            "F10Recorder.Core.NoticeTitles", typeof(RecorderNotifications).Assembly)
            .GetResourceSet(System.Globalization.CultureInfo.GetCultureInfo("en"), true, false);

        static string Title(string key, string fallback) => s_titles?.GetString(key) ?? fallback;

        readonly Action<string, string, NotificationKind, int> show;
        bool buffering, recovering;
        DateTime lastRecovery = DateTime.MinValue;
        CapturePhase lastTargetPhase = CapturePhase.Unknown;
        internal RecorderNotifications(Action<string, string, NotificationKind, int> present)
        {
            show = present;
        }
        internal void PauseChanged(bool paused)
        {
            buffering = false;
            recovering = false;
            lastTargetPhase = CapturePhase.Unknown;
            show(paused ? Title("Paused", "Replay recording paused") : Title("Starting", "Starting replay recording"),
                paused ? "Replay buffering is off until you resume." : "Preparing your replay buffer…",
                paused ? NotificationKind.Warning : NotificationKind.Info, 4000);
        }
        internal void StateChanged(CapturePhase phase, string message, bool ready, bool paused, Settings settings,
            bool saveShortcutAvailable)
        {
            if (paused)
            {
                buffering = false;
                recovering = false;
                return;
            }
            if (ready)
            {
                if (!buffering)
                {
                    show(recovering ? Title("Recovered", "Replay recording recovered") : Title("Active", "Replay recording active"), "Up to " +
                        settings.ReplayMinutes + " minutes · " + (saveShortcutAvailable ? settings.HotkeyText +
                        " to save" : "Save from the overlay"), NotificationKind.Success, 4000);
                }
                buffering = true;
                recovering = false;
                return;
            }
            buffering = false;
            if (phase == CapturePhase.Recovering)
            {
                recovering = true;
                if (DateTime.UtcNow - lastRecovery > TimeSpan.FromMinutes(2))
                {
                    lastRecovery = DateTime.UtcNow;
                    show(Title("Recovering", "Recording is recovering"), message, NotificationKind.Warning, 6000);
                }
            }
        }
        internal static string TargetHeading(CapturePhase phase) => phase switch
        {
            CapturePhase.TargetMinimized => Title("Minimized", "Selected window minimized"),
            CapturePhase.TargetClosed => Title("Closed", "Selected window unavailable"),
            CapturePhase.WaitingForTarget => Title("Waiting", "Waiting for a window"),
            _ => null
        };
        internal void CaptureChanged(CapturePhase phase, string message, bool ready, bool paused,
            Settings settings, bool saveShortcutAvailable)
        {
            if (TargetHeading(phase) is string heading)
            {
                buffering = false;
                if (!paused && phase != lastTargetPhase)
                {
                    show(heading, message, NotificationKind.TargetWarning, 4000);
                }
                lastTargetPhase = phase;
                return;
            }
            lastTargetPhase = phase;
            StateChanged(phase, message, ready, paused, settings, saveShortcutAvailable);
        }
        internal void SaveStarted()
        {
            show(Title("Saving", "Saving replay…"), "Saving the available completed footage.", NotificationKind.Info, 0);
        }
        internal void SaveFinished(string message, bool success) => SaveFinished(message, success, null);
        internal void SaveFinished(string message, bool success, RecorderMetrics metrics)
        {
            if (metrics?.ReplaySaveState is "Skipped" or "Canceled")
            {
                show(metrics.ReplaySaveState == "Skipped" ? Title("Skipped", "Replay skipped") : Title("Canceled", "Replay canceled"), message,
                    NotificationKind.Info, 4000);
                return;
            }
            string detail = success ? System.IO.Path.GetFileName(message) : message;
            if (success && metrics != null)
            {
                string duration = metrics.LastSaveAvailableSeconds.ToString("0.###",
                    System.Globalization.CultureInfo.InvariantCulture);
                if (metrics.LastSaveLimitedHistory)
                {
                    detail = "Saved " + duration + " s of " + metrics.LastSaveRequestedSeconds.ToString("0.###",
                        System.Globalization.CultureInfo.InvariantCulture)
                    +
                        (metrics.LastSaveEarlierFootageExpired ? " s. Earlier unsaved footage expired." : " s. Earlier history unavailable.");
                }
                else if (metrics.LastSaveOnlyNewFootage)
                {
                    detail = "Saved " + duration + " s of new footage.";
                }
            }
            show(success ? Title("Saved", "Replay saved") : Title("Failed", "Replay not saved"), detail,
                success ? NotificationKind.Success : NotificationKind.Warning, success ? 4000 : 6000);
        }
    }
}
