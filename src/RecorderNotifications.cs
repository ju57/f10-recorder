using System;
namespace F10Recorder
{
    internal enum NotificationKind
    {
        Info,
        Success,
        Warning,
        TargetWarning,
        RecordingReady,
        ReplayPaused,
        ReplayResuming,
        ReplaySaving,
        ReplaySaved,
        ReplaySkipped,
        ReplayCanceled,
        ReplayFailed,
        ReplayQueued
    }
    internal sealed record SavedReplay(string Path, Guid? RequestId);
    internal sealed record RecorderNotice(string Title, string Message, NotificationKind Kind,
        int DurationMilliseconds, SavedReplay Saved = null);

    internal sealed class RecorderNotifications
    {
        readonly Action<RecorderNotice> _show;
        bool buffering, recovering;
        DateTime lastRecovery = DateTime.MinValue;
        CapturePhase lastTargetPhase = CapturePhase.Unknown;
        internal RecorderNotifications(Action<RecorderNotice> present)
        {
            _show = present;
        }
        internal void PauseChanged(bool paused)
        {
            buffering = false;
            recovering = false;
            lastTargetPhase = CapturePhase.Unknown;
            _show(new(paused ? "Replay recording paused" : "Starting replay recording",
                paused ? "Replay buffering is off until you resume." : "Preparing your replay buffer…",
                paused ? NotificationKind.ReplayPaused : NotificationKind.ReplayResuming, 4000));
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
                    _show(new(recovering ? "Replay recording recovered" : "Replay recording active", "Up to " +
                        settings.ReplayMinutes + " minutes · " + (saveShortcutAvailable ? settings.HotkeyText +
                        " to save" : "Save from the overlay"), NotificationKind.RecordingReady, 4000));
                }
                buffering = true;
                recovering = false;
                // Throttle retries within one outage, never the next loss.
                lastRecovery = DateTime.MinValue;
                return;
            }
            buffering = false;
            if (phase == CapturePhase.Recovering)
            {
                recovering = true;
                if (DateTime.UtcNow - lastRecovery > TimeSpan.FromMinutes(2))
                {
                    lastRecovery = DateTime.UtcNow;
                    // A Save can finish in this same worker batch. Keep the
                    // interruption on the independent source notice.
                    _show(new(TargetHeading(phase), message, NotificationKind.TargetWarning, 6000));
                }
            }
        }
        internal const string InterruptionDetail = "Capture was interrupted. Check recording status for current availability.";
        internal void ReportInterruption() =>
            _show(new("Recording was interrupted", InterruptionDetail, NotificationKind.TargetWarning, 4000));
        internal static string TargetHeading(CapturePhase phase) => phase switch
        {
            CapturePhase.Recovering => "Recording is recovering",
            CapturePhase.TargetMinimized => "Selected window minimized",
            CapturePhase.TargetClosed => "Selected window unavailable",
            CapturePhase.WaitingForTarget => "Waiting for a window",
            _ => null
        };
        internal void CaptureChanged(CapturePhase phase, string message, bool ready, bool paused,
            Settings settings, bool saveShortcutAvailable)
        {
            if (phase != CapturePhase.Recovering && TargetHeading(phase) is string heading)
            {
                buffering = false;
                if (!paused && phase != lastTargetPhase)
                {
                    _show(new(heading, message, NotificationKind.TargetWarning, 4000));
                }
                lastTargetPhase = phase;
                return;
            }
            lastTargetPhase = phase;
            StateChanged(phase, message, ready, paused, settings, saveShortcutAvailable);
        }
        internal void SaveQueued()
        {
            _show(new("Replay queued", "Your replay will save after the earlier request.",
                NotificationKind.ReplayQueued, 2500));
        }

        internal void SaveStarted()
        {
            _show(new("Saving replay…", "Saving the available completed footage.", NotificationKind.ReplaySaving, 0));
        }
        internal void SaveFinished(string message, bool success) => SaveFinished(message, success, null);
        internal void SaveFinished(string message, bool success, RecorderMetrics metrics, Guid? requestId = null)
        {
            if (metrics?.ReplaySaveState is "Skipped" or "Canceled")
            {
                bool skipped = metrics.ReplaySaveState == "Skipped";
                _show(new(skipped ? "Replay skipped" : "Replay canceled", message,
                    skipped ? NotificationKind.ReplaySkipped : NotificationKind.ReplayCanceled, 4000));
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
                else if (metrics.LastSaveAfterSourceLoss.HasValue)
                {
                    detail = "Saved " + duration + " s.";
                }
                if (metrics.LastSaveAfterSourceLoss is ReplaySourceLoss loss)
                {
                    string gap = loss switch
                    {
                        ReplaySourceLoss.Window => "No footage after window loss. ",
                        ReplaySourceLoss.Display => "No footage after display loss. ",
                        _ => "No footage after recording was interrupted. "
                    };
                    detail = gap + detail;
                }
            }
            // A rejection before admission has no result of its own to keep in the replay queue.
            var kind = success ? NotificationKind.ReplaySaved
                : metrics == null ? NotificationKind.Warning : NotificationKind.ReplayFailed;
            int visibleMilliseconds = success ? 5000 : kind == NotificationKind.ReplayFailed ? 0 : 6000;
            _show(new(success ? "Replay saved" : "Replay not saved", detail, kind, visibleMilliseconds,
                success ? new SavedReplay(message, requestId) : null));
        }
    }
}
