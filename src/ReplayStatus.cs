using System;

namespace F10Recorder
{
    public enum CapturePhase
    {
        Unknown,
        Starting,
        Buffering,
        Recovering,
        WaitingForTarget,
        TargetMinimized,
        TargetClosed,
        Paused,
        Reconnecting,
        Applying,
        Stopped
    }

    // Stable user intent belongs in Settings. These identities are session-only.
    internal sealed class WindowTargetSnapshot
    {
        internal long Handle, ProcessStartedUtcTicks, Generation;
        internal int ProcessId;
        internal string ApplicationName;
        internal CapturePhase Phase;
        internal string Reason;
        internal Guid? RecoveryWarningId;
        internal static bool IsWindowLoss(CapturePhase phase) =>
            phase is CapturePhase.TargetClosed or CapturePhase.TargetMinimized or CapturePhase.WaitingForTarget;

        // A reset can interrupt a healthy window without making it unavailable.
        internal static ReplaySourceLoss LossCause(CapturePhase? phase) =>
            phase is CapturePhase.TargetClosed or CapturePhase.TargetMinimized
                ? ReplaySourceLoss.Window : ReplaySourceLoss.Interruption;

        internal bool Available
        {
            get
            {
                return Phase == CapturePhase.Starting && Handle != 0;
            }
        }
    }

    // Both the worker protocol and the UI report these Save refusals.
    // Keep them inside the storage identity even when presentation changes.
    internal static class ReplayRejections
    {
        internal const string StorageHold = "Storage safety hold. New replay saves are blocked.";
        internal const string PausedEmpty = "Replay paused. No confirmed footage is available to save.";
    }

    internal sealed class ReplayPresentation
    {
        internal string Heading, Detail;
        internal bool Healthy, Paused, CanSave;

        internal static ReplayPresentation Describe(CapturePhase phase, string reason, bool paused, bool ready,
            bool canSave, bool applying, bool saving, bool shortcutAvailable, RecorderMetrics metrics)
        {
            var result = new ReplayPresentation
            {
                CanSave = canSave
            };
            if (phase == CapturePhase.Reconnecting || phase == CapturePhase.Unknown)
            {
                result.Heading = "Recorder unavailable";
                result.Detail = "Checking the worker connection. Recording readiness cannot be confirmed.";
                result.CanSave = false;
                return result;
            }
            if (metrics?.ReplayStorageSafetyHeld == true)
            {
                result.Heading = "Storage safety hold";
                result.Detail = ReplayRejections.StorageHold + (saving ? " Finishing an accepted replay." : "");
                result.CanSave = false;
                return result;
            }
            if (applying)
            {
                result.Heading = "Applying recording settings";
                result.Detail = "Wait for the settings change to finish.";
                result.CanSave = false;
            }
            else if (paused)
            {
                result.Heading = "Replay paused";
                result.Paused = phase == CapturePhase.Paused && !ready;
                result.CanSave &= result.Paused && !saving;
                result.Detail = result.CanSave
                    ? "Buffering is off. Save the replay before you choose Resume or exit."
                    : "Buffering is off until you choose Resume. Saved clips are kept.";
            }
            else if (ready && phase == CapturePhase.Buffering)
            {
                result.Heading = "Replay recording active";
                result.Detail = "About " + Math.Max(0, (int)(metrics?.BufferedSeconds ?? 0)) + " seconds of completed footage available.";
                result.Healthy = true;
            }
            else
            {
                switch (phase)
                {
                    case CapturePhase.WaitingForTarget:
                        result.Heading = "Waiting for a window";
                        break;
                    case CapturePhase.TargetMinimized:
                        result.Heading = "Application unavailable · minimized";
                        break;
                    case CapturePhase.TargetClosed:
                        result.Heading = "Application unavailable";
                        break;
                    case CapturePhase.Recovering:
                        result.Heading = "Recording is recovering";
                        break;
                    case CapturePhase.Stopped:
                        result.Heading = "Recorder stopped";
                        result.CanSave = false;
                        break;
                    default:
                        result.Heading = "Starting replay recording";
                        break;
                }
                result.Detail =
                    string.IsNullOrWhiteSpace(reason) ? "Waiting for completed footage. Replay is enabled." : reason;
                if (result.CanSave)
                {
                    result.Detail += " Previously buffered footage can still be saved.";
                }
            }
            if (saving)
            {
                result.Detail = result.Healthy
                    ? "Saving the available replay footage. Recording continues."
                    : "Saving an accepted replay. " + result.Detail;
            }
            if (result.Healthy && !shortcutAvailable)
            {
                result.Detail += result.CanSave
                    ? " Save shortcut unavailable. You can use Save replay here."
                    : " Save shortcut unavailable.";
            }
            return result;
        }
    }
}
