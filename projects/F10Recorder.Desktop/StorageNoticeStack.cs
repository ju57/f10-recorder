namespace F10Recorder;

// Storage, source changes and the results of accepted requests can all arrive
// in one worker reply. Dismissing any one of them must leave the others alone.
internal sealed class StorageNoticeStack : IDisposable
{
    internal NoticeWindow Transient { get; } = new();
    internal NoticeWindow Problem { get; } = new();
    internal NoticeWindow Target { get; } = new();
    internal NoticeWindow RecordingChange { get; } = new();
    bool _showingPause;
    bool _sourceRearmed;
    long? _pendingVideoStartQpc;
    NotificationKind _transientKind;
    // One exporting and two waiting requests can complete in one update.
    // Allocate passive windows on demand, then reuse them.
    const int VisibleResults = 3;
    const int PendingResults = 64; // One full worker event history.
    readonly List<NoticeWindow> _results = [];
    readonly Queue<ReplayNotice> _pending = new();
    readonly record struct ReplayNotice(string Title, string Message, NotificationKind Kind,
        int DurationMilliseconds, SavedReplay Saved);
    internal IReadOnlyList<NoticeWindow> Results => _results;
    internal event Action<NoticeWindow> ResultAdded;
    CapturePhase targetPhase;
    string targetReason;
    bool deferredTarget;
    bool _pendingInterruption;
    int TargetDuration => targetPhase == CapturePhase.Recovering ? 6000 : 4000;
    readonly List<NoticeWindow> _cards;
    internal NoticeWindow FirstVisible => _cards.Find(card => card.IsVisible);
    SettingsWindow settings;
    bool observedHold, dismissedHold, screenshotPreparing;
    string holdId;
    internal StorageNoticeStack()
    {
        _cards = [Problem, Target, Transient, RecordingChange];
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

    // A worker update may contain both old outcomes and requests that are still active.
    static bool IsObsoleteProgress(IWindowsRecorder recorder, NotificationKind kind) => kind switch
    {
        NotificationKind.ReplaySaving => !recorder.Saving,
        NotificationKind.ReplayQueued => !recorder.Saving ||
            !recorder.ReplayRequests.Any(request => request.State == "Queued"),
        _ => false
    };

    internal void PresentFromRecorder(IWindowsRecorder recorder, string title, string message,
        NotificationKind kind, int duration, SettingsWindow currentSettings, SavedReplay saved = null)
    {
        if (recorder.ScreenshotInProgress)
        {
            HideForScreenshot();
        }
        if (IsObsoleteProgress(recorder, kind))
        {
            return;
        }
        // Pause or Resume can arrive in the same reply as a saved interval.
        // Overwriting that interval would also erase its gap disclosure.
        if (kind is NotificationKind.ReplayPaused or NotificationKind.ReplayResuming)
        {
            bool paused = kind == NotificationKind.ReplayPaused;
            if (CurrentChange(recorder, paused) && (paused || recorder.Metrics?.PendingVideoStartQpc == null))
            {
                _pendingVideoStartQpc = null;
                _showingPause = paused;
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
            // The producer recovered even if the latest status already shows another loss.
            // Remember that transition without showing a stale ready notification.
            _sourceRearmed = true;
            // Readiness is already in the current status. Keep a concurrent
            // result even when the user has dismissed the source warning.
            if (Transient.HasNotice || _results.Exists(card => card.HasNotice) || !IsBuffering(recorder))
            {
                return;
            }
        }
        if (kind is NotificationKind.ReplaySaved or NotificationKind.ReplayFailed or
            NotificationKind.ReplayCanceled or NotificationKind.ReplaySkipped)
        {
            if (Transient.HasNotice && IsObsoleteProgress(recorder, _transientKind))
            {
                Transient.Dismiss();
            }
            var style = kind switch
            {
                NotificationKind.ReplaySaved => NotificationKind.Success,
                NotificationKind.ReplayFailed => NotificationKind.Warning,
                _ => NotificationKind.Info
            };
            ShowResult(new(title, message, style, kind == NotificationKind.ReplayFailed ? 0 : duration,
                kind == NotificationKind.ReplaySaved ? saved : null), currentSettings);
            return;
        }
        Present(title, message, kind, duration, currentSettings);
    }

    void ShowResult(ReplayNotice result, SettingsWindow currentSettings)
    {
        var card = _results.Find(window => !window.HasNotice);
        if (card == null && _results.Count == VisibleResults)
        {
            // A later poll can deliver more results before the first three expire.
            if (_pending.Count == PendingResults)
            {
                Present("More replay results", "Too many results to show individually.",
                    NotificationKind.Warning, 6000, currentSettings);
                return;
            }
            _pending.Enqueue(result);
            return;
        }
        if (card == null)
        {
            card = new NoticeWindow();
            _results.Add(card);
            _cards.Add(card);
            card.Dismissed += () =>
            {
                if (_pending.TryDequeue(out var next))
                {
                    ShowResult(next, settings);
                }
                Reposition(settings);
            };
            ResultAdded?.Invoke(card);
        }
        Show(card, result.Title, result.Message, result.Kind, result.DurationMilliseconds, currentSettings, result.Saved);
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
            _transientKind = kind;
            if (kind == NotificationKind.RecordingReady)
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
        int durationMilliseconds, SettingsWindow currentSettings, SavedReplay saved = null)
    {
        window.Prepare(title, message, kind, durationMilliseconds, saved);
        if (!screenshotPreparing)
        {
            Reposition(currentSettings, window);
            window.ShowPrepared();
        }
    }
    void ObserveStartup(IWindowsRecorder recorder, SettingsWindow currentSettings)
    {
        // The current producer can survive Apply. A tentative update must
        // not clear a dismissal for that same launch.
        if (recorder.Applying && !recorder.Paused && recorder.Metrics?.ReplayStorageSafetyHeld != true)
        {
            return;
        }
        long? pending = CurrentChange(recorder, paused: false) ? recorder.Metrics?.PendingVideoStartQpc : null;
        if (pending.HasValue)
        {
            // Use the startup card, keeping real loss, storage and saved intervals independent.
            // A dismissal applies only to this launch, even if a poll skips the next transition.
            if (pending != _pendingVideoStartQpc)
            {
                if (recorder.ScreenshotInProgress)
                {
                    HideForScreenshot();
                }
                _pendingVideoStartQpc = pending;
                Show(RecordingChange, "Waiting for video", "No video frame confirmed yet. F10 is still trying.",
                    NotificationKind.Warning, 0, currentSettings);
            }
            return;
        }
        if (RecordingChange.HasNotice && (_pendingVideoStartQpc.HasValue || !CurrentChange(recorder, _showingPause)))
        {
            RecordingChange.Dismiss();
        }
        _pendingVideoStartQpc = null;
    }

    internal void ObserveSource(IWindowsRecorder recorder, SettingsWindow currentSettings, bool lossEvent = false)
    {
        ObserveStartup(recorder, currentSettings);
        if (Transient.HasNotice && (IsObsoleteProgress(recorder, _transientKind) ||
            _transientKind == NotificationKind.RecordingReady && !IsBuffering(recorder)))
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
        bool rearmed = _sourceRearmed;
        _sourceRearmed = false;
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
            if (!rearmed && phase == targetPhase && reason == targetReason)
            {
                return;
            }
            targetPhase = phase;
        }
        targetReason = reason;
        Target.KeepInActions = targetPhase != CapturePhase.Unknown;
        Target.Prepare(heading, reason, NotificationKind.Warning, TargetDuration);
        deferredTarget = screenshotPreparing;
        if (!deferredTarget)
        {
            Reposition(currentSettings, Target);
            Target.ShowPrepared();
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
            foreach (var card in _cards)
            {
                if (!card.IsVisible && (card != Target || deferredTarget))
                {
                    card.ShowPrepared();
                }
            }
            deferredTarget = false;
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
        deferredTarget = Target.IsVisible;
        foreach (var card in _cards)
        {
            if (card.IsVisible)
            {
                card.Suspend();
            }
        }
    }
    internal void Reposition(SettingsWindow currentSettings, NoticeWindow opening = null, bool restoring = false)
    {
        settings = currentSettings;
        bool Include(NoticeWindow card) => card.IsVisible || card == opening ||
            restoring && card.HasNotice && (card != Target || deferredTarget);
        int count = 0;
        double total = -12, tallest = 0;
        foreach (var card in _cards)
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
        foreach (var card in _cards)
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
        foreach (var card in _cards)
        {
            card.Close();
        }
    }
}
