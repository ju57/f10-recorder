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
    internal readonly record struct SourceInterruption(Guid WarningId, bool WindowLoss);
    internal sealed record RecorderNotice(string Title, string Message, NotificationKind Kind,
        int DurationMilliseconds, SavedReplay Saved = null, bool WindowLoss = false, Guid? WarningId = null);

    internal sealed class RecorderNotifications
    {
        // Presentation data ships separately from the worker's storage components.
        // Older isolated test packages may contain only the two product DLLs.
        static readonly System.Resources.ResourceSet s_titles = new System.Resources.ResourceManager(
            "F10Recorder.Core.NoticeTitles", typeof(RecorderNotifications).Assembly)
            .GetResourceSet(System.Globalization.CultureInfo.GetCultureInfo("en"), true, false);

        static string Title(string key, string fallback) => s_titles?.GetString(key) ?? fallback;

        readonly Action<RecorderNotice> _show;
        bool _isBuffering, _isRecovering;
        DateTime _lastRecovery = DateTime.MinValue;
        CapturePhase _lastTargetPhase = CapturePhase.Unknown;
        internal RecorderNotifications(Action<RecorderNotice> present)
        {
            _show = present;
        }

        // Notification identity only. Manual commands can retire warnings without
        // authorizing a different capture target or invalidating saved results.
        internal Guid WarningScope { get; private set; } = Guid.NewGuid();

        (long Qpc, Guid? RecoveryId)? _sourceWarning;

        internal void ProtectWarning(Guid? warningId, long nowQpc)
        {
            // Periodic reminders for the same outage do not renew the guard.
            if (!warningId.HasValue || warningId != _sourceWarning?.RecoveryId)
            {
                _sourceWarning = (nowQpc, warningId);
            }
        }

        internal bool ProtectsWarning(long nowQpc) => _sourceWarning is { } warning &&
            System.Diagnostics.Stopwatch.GetElapsedTime(warning.Qpc, nowQpc) < TimeSpan.FromSeconds(2);

        internal void ResetConfirmation()
        {
            WarningScope = Guid.NewGuid();
            _sourceWarning = null;
            ClearConfirmation();
        }

        void ClearConfirmation()
        {
            _isBuffering = false;
            _isRecovering = false;
            _lastTargetPhase = CapturePhase.Unknown;
        }

        internal void PauseChanged(bool paused)
        {
            if (paused)
            {
                ResetConfirmation();
            }
            else
            {
                // Starting the engine can already have queued a new warning.
                ClearConfirmation();
            }
            _show(new(paused ? Title("Paused", "Replay recording paused")
                : Title("Starting", "Starting replay recording"),
                paused ? "Replay buffering is off until you resume." : "Preparing your replay buffer…",
                paused ? NotificationKind.ReplayPaused : NotificationKind.ReplayResuming, 4000));
        }
        internal void StateChanged(CapturePhase phase, string message, bool ready, bool paused, Settings settings,
            bool saveShortcutAvailable)
        {
            if (paused)
            {
                _isBuffering = false;
                _isRecovering = false;
                return;
            }
            if (ready)
            {
                if (!_isBuffering)
                {
                    _show(new(_isRecovering ? Title("Recovered", "Replay recording recovered")
                        : Title("Active", "Replay recording active"), "Up to " +
                        settings.ReplayMinutes + " minutes · " + (saveShortcutAvailable ? settings.HotkeyText +
                        " to save" : "Save from the overlay"), NotificationKind.RecordingReady, 4000));
                }
                _isBuffering = true;
                _isRecovering = false;
                // Throttle retries within one outage, never the next loss.
                _lastRecovery = DateTime.MinValue;
                return;
            }
            // Display changes can publish Starting before minimize. Keep the confirmation
            // for the same window through automatic startup, but reset on a genuine fault.
            if (settings.CaptureMode != "window" || phase is not (CapturePhase.Starting or CapturePhase.Buffering))
            {
                _isBuffering = false;
            }
            if (phase == CapturePhase.Recovering)
            {
                _isRecovering = true;
                if (DateTime.UtcNow - _lastRecovery > TimeSpan.FromMinutes(2))
                {
                    _lastRecovery = DateTime.UtcNow;
                    // A Save can finish in this same worker batch. Keep the
                    // interruption on the independent source notice.
                    _show(new(TargetHeading(phase), message, NotificationKind.TargetWarning, 6000));
                }
            }
        }
        internal const string WindowInterruptionTitle = "Selected window was unavailable";
        internal const string InterruptionDetail = "Capture was interrupted. Check recording status for current availability.";
        internal void ReportInterruption(SourceInterruption? loss = null) =>
            _show(new("Recording was interrupted", InterruptionDetail, NotificationKind.TargetWarning, 4000,
                WindowLoss: loss?.WindowLoss == true, WarningId: loss?.WarningId));
        internal static string TargetHeading(CapturePhase phase) => phase switch
        {
            CapturePhase.Recovering => Title("Recovering", "Recording is recovering"),
            CapturePhase.TargetMinimized => Title("Minimized", "Selected window minimized"),
            CapturePhase.TargetClosed => Title("Closed", "Selected window unavailable"),
            CapturePhase.WaitingForTarget => Title("Waiting", "Waiting for a window"),
            _ => null
        };
        internal void CaptureChanged(CapturePhase phase, string message, bool ready, bool paused,
            Settings settings, bool saveShortcutAvailable, bool newRecovery = false, bool newTargetLoss = false)
        {
            if (newRecovery)
            {
                _lastRecovery = DateTime.MinValue;
            }
            if (phase != CapturePhase.Recovering && TargetHeading(phase) is string heading)
            {
                if (paused || phase != CapturePhase.TargetMinimized)
                {
                    _isBuffering = false;
                }
                if (!paused && (newTargetLoss || phase != _lastTargetPhase))
                {
                    _show(new(heading, message, NotificationKind.TargetWarning, 4000,
                        WindowLoss: WindowTargetSnapshot.IsWindowLoss(phase)));
                }
                _lastTargetPhase = phase;
                return;
            }
            _lastTargetPhase = phase;
            StateChanged(phase, message, ready, paused, settings, saveShortcutAvailable);
        }
        internal void SaveQueued()
        {
            _show(new(Title("Queued", "Replay queued"), "Your replay will save after the earlier request.",
                NotificationKind.ReplayQueued, 2500));
        }

        internal void SaveStarted()
        {
            _show(new(Title("Saving", "Saving replay…"),
                "Saving the available completed footage.", NotificationKind.ReplaySaving, 0));
        }
        internal void SaveFinished(string message, bool success) => SaveFinished(message, success, null);
        internal void SaveFinished(string message, bool success, RecorderMetrics metrics, Guid? requestId = null)
        {
            if (metrics?.ReplaySaveState is "Skipped" or "Canceled")
            {
                bool skipped = metrics.ReplaySaveState == "Skipped";
                _show(new(skipped ? Title("Skipped", "Replay skipped")
                    : Title("Canceled", "Replay canceled"), message,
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
            _show(new(success ? Title("Saved", "Replay saved") : Title("Failed", "Replay not saved"),
                detail, kind, visibleMilliseconds,
                success ? new SavedReplay(message, requestId) : null));
        }
    }
}
