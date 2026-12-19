namespace F10Recorder;

// An accepted save can finish while capture remains held. Its transient result
// must not replace the independent, individually dismissible storage problem.
internal sealed class StorageNoticeStack : IDisposable
{
    internal NoticeWindow Transient { get; } = new();
    internal NoticeWindow Problem { get; } = new();
    internal NoticeWindow Target { get; } = new();
    internal NoticeWindow RecordingChange { get; } = new();
    bool _showingPause;
    int _changeDurationMilliseconds;
    CapturePhase targetPhase;
    string targetReason;
    bool deferredTarget;
    bool _pendingInterruption;
    bool _showingReady;
    int TargetDuration => targetPhase == CapturePhase.Recovering ? 6000 : 4000;
    readonly NoticeWindow[] cards;
    internal NoticeWindow FirstVisible => Array.Find(cards, card => card.IsVisible);
    SettingsWindow settings;
    bool observedHold, dismissedHold, screenshotPreparing;
    int deferredDuration;
    string holdId;
    internal StorageNoticeStack()
    {
        cards = [Problem, Target, Transient, RecordingChange];
        RecordingChange.Dismissed += () => Reposition(settings);
        Transient.Dismissed += () => Reposition(settings);
        Target.Dismissed += () =>
        {
            deferredTarget = false;
            Reposition(settings);
        };
        Problem.Dismissed += () =>
        {
            dismissedHold = observedHold;
            Reposition(settings);
        };
    }
    static bool IsBuffering(IWindowsRecorder recorder) => recorder.Ready && recorder.Phase == CapturePhase.Buffering &&
        !recorder.Paused && !recorder.Applying && recorder.Metrics?.ReplayStorageSafetyHeld != true;

    static bool CurrentChange(IWindowsRecorder recorder, bool paused) => paused
        ? recorder.Paused && recorder.Phase == CapturePhase.Paused
        : !recorder.Paused && recorder.Phase == CapturePhase.Starting && !recorder.Ready &&
            !recorder.Applying && recorder.Metrics?.ReplayStorageSafetyHeld != true;

    internal void PresentFromRecorder(IWindowsRecorder recorder, string title, string message,
        NotificationKind kind, int duration, SettingsWindow currentSettings)
    {
        if (recorder.ScreenshotInProgress)
        {
            HideForScreenshot();
        }
        // Pause or Resume can arrive in the same reply as a saved interval.
        // Overwriting that interval would also erase its gap disclosure.
        if (kind is NotificationKind.ReplayPaused or NotificationKind.ReplayResuming)
        {
            bool paused = kind == NotificationKind.ReplayPaused;
            if (CurrentChange(recorder, paused))
            {
                _showingPause = paused;
                _changeDurationMilliseconds = duration;
                Show(RecordingChange, title, message, paused ? NotificationKind.Warning : NotificationKind.Info,
                    duration, currentSettings);
            }
            return;
        }
        // A worker batch can include loss, recovery and a Save outcome.
        // Report the interruption without replacing the outcome or storage hold.
        if (kind == NotificationKind.TargetWarning)
        {
            ObserveSource(recorder, currentSettings, lossEvent: true);
            return;
        }
        if (kind == NotificationKind.RecordingReady)
        {
            // Readiness is already in the current status. Keep a concurrent
            // result even when the user has dismissed the source warning.
            if (Transient.HasNotice || !IsBuffering(recorder))
            {
                return;
            }
        }
        Present(title, message, kind, duration, currentSettings);
    }

    internal void Present(
        string title,
        string message,
        NotificationKind kind,
        int duration,
        SettingsWindow currentSettings)
    {
        var window = kind == NotificationKind.Warning && duration <= 0 ? Problem : Transient;
        if (window == Transient)
        {
            _showingReady = kind == NotificationKind.RecordingReady;
            if (_showingReady)
            {
                kind = NotificationKind.Success;
            }
        }
        if (window == Problem && observedHold && dismissedHold)
        {
            return;
        }
        Show(window, title, message, kind, duration, currentSettings);
    }

    void Show(NoticeWindow window, string title, string message, NotificationKind kind,
        int durationMilliseconds, SettingsWindow currentSettings)
    {
        if (screenshotPreparing)
        {
            window.Prepare(title, message, kind);
            if (window == Transient)
            {
                deferredDuration = durationMilliseconds;
            }
            return;
        }
        window.Prepare(title, message, kind);
        Reposition(currentSettings, window);
        window.ShowPrepared(durationMilliseconds);
    }
    internal void ObserveSource(IWindowsRecorder recorder, SettingsWindow currentSettings, bool lossEvent = false)
    {
        if (RecordingChange.HasNotice && !CurrentChange(recorder, _showingPause))
        {
            RecordingChange.Dismiss();
        }
        if (_showingReady && Transient.HasNotice && !IsBuffering(recorder))
        {
            Transient.Dismiss();
        }
        if (recorder.Applying && !recorder.Paused)
        {
            // The client may consume an event before Apply confirms the
            // capture mode. Keep the current card and present new loss
            // against the confirmed state, after exclusion is configured.
            _pendingInterruption |= lossEvent;
            return;
        }
        bool interrupted = lossEvent || _pendingInterruption;
        _pendingInterruption = false;
        ObserveTarget(recorder.Phase, recorder.State, recorder.Paused,
            recorder.ScreenshotInProgress, currentSettings, interrupted,
            monitor: recorder.Config?.CaptureMode == "monitor");
    }

    internal void ObserveTarget(CapturePhase phase, string reason, bool paused, bool screenshot,
        SettingsWindow currentSettings, bool lossEvent = false, bool monitor = false)
    {
        if (screenshot)
        {
            HideForScreenshot();
        }
        var heading = paused ? null : RecorderNotifications.TargetHeading(phase);
        if (heading == null)
        {
            // A brief outage can start and end within one worker poll. Report
            // the interruption without telling the user to restore a healthy window.
            bool recent = lossEvent || targetPhase != CapturePhase.Unknown && (Target.IsVisible || deferredTarget);
            bool windowUnavailable = !monitor && WindowTargetSnapshot.LossCause(targetPhase) == ReplaySourceLoss.Window;
            targetPhase = CapturePhase.Unknown;
            if (!paused && phase is CapturePhase.Starting or CapturePhase.Buffering)
            {
                if (!recent)
                {
                    if (Target.KeepInActions && Target.HasNotice)
                    {
                        Target.Dismiss();
                    }
                    return;
                }
                heading = windowUnavailable ? "Selected window was unavailable" : "Recording was interrupted";
                reason = RecorderNotifications.InterruptionDetail;
            }
            else
            {
                if (Target.HasNotice)
                {
                    Target.Dismiss();
                }
                return;
            }
        }
        else
        {
            // WaitingForTarget covers both stalled video and ambiguous windows.
            if (phase == targetPhase && reason == targetReason)
            {
                return;
            }
            targetPhase = phase;
        }
        targetReason = reason;
        Target.KeepInActions = targetPhase != CapturePhase.Unknown;
        Target.Prepare(heading, reason, NotificationKind.Warning);
        deferredTarget = screenshotPreparing;
        if (!deferredTarget)
        {
            Reposition(currentSettings, Target);
            Target.ShowPrepared(TargetDuration);
        }
    }
    internal void Observe(
        bool storageHeld,
        bool screenshotInProgress,
        SettingsWindow currentSettings,
        string reason = null,
        string currentHoldId = null)
    {
        bool restore = screenshotPreparing && !screenshotInProgress;
        if (screenshotInProgress && !screenshotPreparing)
        {
            HideForScreenshot();
        }
        screenshotPreparing = screenshotInProgress;
        if (storageHeld)
        {
            if (!observedHold || holdId != null && currentHoldId != null && holdId != currentHoldId)
            {
                observedHold = true;
                dismissedHold = false;
                holdId = currentHoldId;
                Present("Replay recording paused for storage",
                    string.IsNullOrWhiteSpace(reason) ? "Check storage, then resume recording explicitly." : reason,
                    NotificationKind.Warning, 0, currentSettings);
            }
            else
            {
                holdId ??= currentHoldId;
            } // Missing identity is not evidence of a new hold.
        }
        else if (observedHold)
        {
            observedHold = false;
            dismissedHold = false;
            holdId = null;
            Problem.Dismiss();
        }
        if (restore)
        {
            Reposition(currentSettings, restoring: true);
            if (!Problem.IsVisible)
            {
                Problem.ShowPrepared(0);
            }
            if (deferredTarget)
            {
                Target.ShowPrepared(TargetDuration);
            }
            deferredTarget = false;
            Transient.ShowPrepared(deferredDuration);
            RecordingChange.ShowPrepared(_changeDurationMilliseconds);
        }
        Reposition(currentSettings);
    }
    internal void HideForScreenshot()
    {
        if (screenshotPreparing)
        {
            return;
        }
        screenshotPreparing = true;
        Problem.Hide(); // Temporary capture preparation is not user dismissal.
        if (Target.IsVisible)
        {
            deferredTarget = true;
            Target.Hide();
            Target.Prepare(Target.Heading, targetReason, NotificationKind.Warning);
        }
        Transient.Dismiss();
        RecordingChange.Dismiss();
    }
    internal void Reposition(SettingsWindow currentSettings, NoticeWindow opening = null, bool restoring = false)
    {
        settings = currentSettings;
        bool Include(NoticeWindow card) => card.IsVisible || card == opening ||
            restoring && card.HasNotice && (card != Target || deferredTarget);
        int count = 0;
        double total = -12, tallest = 0;
        foreach (var card in cards)
        {
            if (!Include(card))
            {
                continue;
            }
            count++;
            total += card.Height + 12;
            tallest = Math.Max(tallest, card.Height);
        }
        if (total <= 0)
        {
            return;
        }
        var area = Native.DisplayBounds(Native.GetForegroundWindow());
        double scale = Problem.DisplayScale(area.Left, area.Top);
        double available = area.Height / scale;
        // On very short displays, continue to the left instead of hiding a result below the screen.
        int rows = total <= available ? count : Math.Max(1, (int)((available + 12) / (tallest + 12)));
        int columns = (count + rows - 1) / rows;
        double width = Math.Min(360, (area.Width / scale - (columns - 1) * 12) / columns);
        double offset = 0;
        int index = 0;
        foreach (var card in cards)
        {
            if (!Include(card))
            {
                continue;
            }
            int column = index / rows;
            if (index++ % rows == 0)
            {
                offset = 0;
            }
            card.Width = width;
            card.Position = new Avalonia.PixelPoint(area.Right - (int)((width + column * (width + 12)) * scale),
                area.Top + (int)(NoticeWindow.StackY(available, total, offset) * scale));
            offset += card.Height + 12;
        }
    }
    public void Dispose()
    {
        Transient.Close();
        Target.Close();
        RecordingChange.Close();
        Problem.Close();
    }
}
