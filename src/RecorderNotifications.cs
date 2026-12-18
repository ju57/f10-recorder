using System;
namespace F10Recorder
{
    internal enum NotificationKind { Info, Success, Warning, TargetWarning }
    internal sealed class RecorderNotifications
    {
        readonly Action<string, string, NotificationKind, int> show;
        bool _activeAnnounced, recovering;
        DateTime lastRecovery = DateTime.MinValue;
        CapturePhase lastTargetPhase = CapturePhase.Unknown;

        internal void ResetConfirmation()
        {
            _activeAnnounced = false;
            recovering = false;
            lastTargetPhase = CapturePhase.Unknown;
        }

        internal RecorderNotifications(Action<string, string, NotificationKind, int> present) { show = present; }
        internal void PauseChanged(bool paused)
        {
            ResetConfirmation();
            show(paused ? "Replay recording paused" : "Starting replay recording", paused ? "Replay buffering is off until you resume." : "Preparing your replay buffer…", paused ? NotificationKind.Warning : NotificationKind.Info, 4000);
        }
        internal void StateChanged(CapturePhase phase, string message, bool ready, bool paused, Settings settings, bool saveShortcutAvailable)
        {
            if (paused)
            {
                ResetConfirmation();
                return;
            }
            if (ready)
            {
                if (!_activeAnnounced)
                {
                    show(recovering ? "Replay recording recovered" : "Replay recording active",
                        "Up to " + settings.ReplayMinutes + " minutes · " +
                        (saveShortcutAvailable ? settings.HotkeyText + " to save" : "Save from the overlay"),
                        NotificationKind.Success, 4000);
                }
                _activeAnnounced = true;
                recovering = false;
                return;
            }
            // Display changes can publish Starting before minimize. Keep the confirmation
            // for the same window through automatic startup, but reset on a genuine fault.
            if (settings.CaptureMode != "window" || phase is not (CapturePhase.Starting or CapturePhase.Buffering))
            {
                _activeAnnounced = false;
            }
            if (phase == CapturePhase.Recovering)
            {
                recovering = true;
                if (DateTime.UtcNow - lastRecovery > TimeSpan.FromMinutes(2)) { lastRecovery = DateTime.UtcNow; show("Recording is recovering", message, NotificationKind.Warning, 6000); }
            }
        }
        internal const string InterruptionTitle = "Selected window was unavailable";
        internal const string InterruptionDetail = "Capture was interrupted. Check recording status for current availability.";
        internal static string TargetHeading(CapturePhase phase) => phase switch
        {
            CapturePhase.TargetMinimized => "Selected window minimized",
            CapturePhase.TargetClosed => "Selected window unavailable",
            CapturePhase.WaitingForTarget => "Waiting for a window",
            _ => null
        };
        internal void CaptureChanged(CapturePhase phase, string message, bool ready, bool paused, Settings settings, bool saveShortcutAvailable,
            bool newTargetLoss = false)
        {
            if (TargetHeading(phase) is string heading)
            {
                if (paused || phase != CapturePhase.TargetMinimized)
                {
                    _activeAnnounced = false;
                }
                if (!paused && (newTargetLoss || phase != lastTargetPhase))
                {
                    show(heading, message, NotificationKind.TargetWarning, 4000);
                }
                lastTargetPhase = phase; return;
            }
            if (newTargetLoss && !paused)
            {
                // Both loss and return may have happened between worker polls.
                show(InterruptionTitle, InterruptionDetail, NotificationKind.TargetWarning, 4000);
            }
            lastTargetPhase = phase;
            StateChanged(phase, message, ready, paused, settings, saveShortcutAvailable);
        }
        internal void SaveStarted() { show("Saving replay…", "Saving the available completed footage.", NotificationKind.Info, 0); }
        internal void SaveFinished(string message, bool success) => SaveFinished(message, success, null);
        internal void SaveFinished(string message, bool success, RecorderMetrics metrics)
        {
            if (metrics?.ReplaySaveState is "Skipped" or "Canceled")
            {
                show(metrics.ReplaySaveState == "Skipped" ? "Replay skipped" : "Replay canceled", message, NotificationKind.Info, 4000);
                return;
            }
            string detail = success ? System.IO.Path.GetFileName(message) : message;
            if (success && metrics != null)
            {
                string duration = metrics.LastSaveAvailableSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                if (metrics.LastSaveLimitedHistory)
                    detail = "Saved " + duration + " s of " + metrics.LastSaveRequestedSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                        + (metrics.LastSaveEarlierFootageExpired ? " s. Earlier unsaved footage expired." : " s. Earlier history unavailable.");
                else if (metrics.LastSaveOnlyNewFootage)
                    detail = "Saved " + duration + " s of new footage.";
            }
            show(success ? "Replay saved" : "Replay not saved", detail, success ? NotificationKind.Success : NotificationKind.Warning, success ? 4000 : 6000);
        }
    }
}
