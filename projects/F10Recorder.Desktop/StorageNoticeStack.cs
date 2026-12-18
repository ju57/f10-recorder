namespace F10Recorder;

// An accepted save can finish while capture remains held. Its transient result
// must not replace the independent, individually dismissible storage problem.
internal sealed class StorageNoticeStack : IDisposable
{
    internal NoticeWindow Transient { get; } = new();
    internal NoticeWindow Problem { get; } = new();
    internal NoticeWindow Target { get; } = new();
    readonly FullscreenNotice _fullscreen = FullscreenNotice.Installed();
    WorkerRecorder _noticeWorker;
    IWindowsRecorder _recorder;
    Guid _targetSelection;
    CapturePhase _targetPhase;
    string _targetReason;
    bool _deferredTarget;
    const int TargetDuration = 4000;
    readonly NoticeWindow[] cards;
    SettingsWindow settings;
    bool observedHold, dismissedHold, screenshotPreparing;
    int deferredDuration;
    string holdId;
    internal StorageNoticeStack()
    {
        cards = [Problem, Target, Transient];
        Target.PropertyChanged += (_, change) =>
        {
            if (change.Property == Avalonia.Visual.IsVisibleProperty && !Target.IsVisible)
            {
                _fullscreen?.Dismiss();
            }
        };
        Transient.Dismissed += () => Reposition(settings);
        Target.Dismissed += () => { _deferredTarget = false; Reposition(settings); };
        Problem.Dismissed += () => { dismissedHold = observedHold; Reposition(settings); };
    }
    internal void Present(string title, string message, NotificationKind kind, int duration, SettingsWindow currentSettings)
    {
        var window = kind == NotificationKind.Warning && duration <= 0 ? Problem : Transient;
        if (window == Problem && observedHold && dismissedHold) return;
        if (screenshotPreparing)
        {
            window.Prepare(title, message, kind);
            if (window == Transient) deferredDuration = duration;
            return;
        }
        window.Prepare(title, message, kind);
        Reposition(currentSettings, window);
        window.ShowPrepared(duration);
    }
    internal void ObserveTarget(CapturePhase phase, string reason, bool paused, bool screenshot,
        SettingsWindow currentSettings, bool lossEvent = false)
    {
        if (screenshot) HideForScreenshot();
        if (_recorder != null && _targetSelection != _recorder.TargetSelection)
        {
            _targetSelection = _recorder.TargetSelection;
            _targetPhase = CapturePhase.Unknown;
            _deferredTarget = false;
            if (Target.HasNotice)
            {
                Target.Dismiss();
            }
        }
        var heading = paused ? null : RecorderNotifications.TargetHeading(phase);
        if (heading == null)
        {
            // A brief outage can start and end within one worker poll. Report
            // the interruption without telling the user to restore a healthy window.
            bool returning = !lossEvent && _targetPhase == CapturePhase.TargetMinimized && Target.IsVisible;
            bool recent = lossEvent || _targetPhase != CapturePhase.Unknown && (Target.IsVisible || _deferredTarget);
            _targetPhase = CapturePhase.Unknown;
            if (!paused && phase is CapturePhase.Starting or CapturePhase.Buffering)
            {
                if (returning)
                {
                    _targetReason = RecorderNotifications.InterruptionDetail;
                    Target.MarkInterrupted();
                    Reposition(currentSettings);
                    return;
                }
                if (!recent)
                {
                    if (Target.KeepInActions && Target.HasNotice)
                    {
                        Target.Dismiss();
                    }
                    return;
                }
                heading = RecorderNotifications.InterruptionTitle;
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
            // A second minimize can arrive during expiry, with the entire
            // restoration between polls. Give that new event its full duration.
            if (!lossEvent && phase == _targetPhase && reason == _targetReason)
            {
                return;
            }
            _targetPhase = phase;
        }
        _targetReason = reason;
        Target.KeepInActions = _targetPhase != CapturePhase.Unknown;
        Target.Prepare(heading, reason, NotificationKind.Warning);
        _deferredTarget = screenshotPreparing;
        if (!_deferredTarget)
        {
            Reposition(currentSettings, Target);
            ShowTarget();
        }
    }
    void ShowTarget()
    {
        // Keep the ordinary card and action available even if the host fails.
        Target.ShowPrepared(TargetDuration);
        if (_noticeWorker?.CorrelatedScreenshots == true)
        {
            _fullscreen.Present(_noticeWorker.TargetDisplay);
        }
    }
    internal void Observe(bool storageHeld, bool screenshotInProgress, SettingsWindow currentSettings, string reason = null, string currentHoldId = null)
    {
        bool restore = screenshotPreparing && !screenshotInProgress;
        if (screenshotInProgress && !screenshotPreparing) HideForScreenshot();
        screenshotPreparing = screenshotInProgress;
        if (storageHeld)
        {
            if (!observedHold || holdId != null && currentHoldId != null && holdId != currentHoldId)
            {
                observedHold = true; dismissedHold = false;
                holdId = currentHoldId;
                Present("Replay recording paused for storage",
                    string.IsNullOrWhiteSpace(reason) ? "Check storage, then resume recording explicitly." : reason,
                    NotificationKind.Warning, 0, currentSettings);
            }
            else holdId ??= currentHoldId; // Missing identity is not evidence of a new hold.
        }
        else if (observedHold)
        {
            observedHold = false; dismissedHold = false; holdId = null;
            Problem.Dismiss();
        }
        if (restore)
        {
            Reposition(currentSettings, restoring: true);
            if (!Problem.IsVisible) Problem.ShowPrepared(0);
            if (_deferredTarget)
            {
                ShowTarget();
            }
            _deferredTarget = false;
            Transient.ShowPrepared(deferredDuration);
        }
        Reposition(currentSettings);
    }
    internal void AttachRecorder(IWindowsRecorder recorder)
    {
        _recorder = recorder;
        if (_fullscreen != null && recorder is WorkerRecorder worker)
        {
            _noticeWorker = worker;
            worker.WaitForNoticeExit = _fullscreen.DismissAsync;
        }
    }
    internal void HideForScreenshot()
    {
        if (screenshotPreparing) return;
        screenshotPreparing = true;
        Problem.Hide(); // Temporary capture preparation is not user dismissal.
        if (Target.IsVisible)
        {
            _deferredTarget = true;
            Target.Hide();
            Target.Prepare(Target.Heading, _targetReason, NotificationKind.Warning);
        }
        Transient.Dismiss();
    }
    internal Native.DesktopRectangle NoticeBounds(string device)
    {
        if (device == null)
        {
            return Native.DisplayBounds(Native.GetForegroundWindow());
        }
        // Resolve in the UI DPI context. A disconnected display must not strand the cards.
        foreach (var screen in Target.Screens.All)
        {
            var bounds = screen.Bounds;
            if (Native.DisplayAt(bounds.Center.X, bounds.Center.Y) == device)
            {
                return new Native.DesktopRectangle
                {
                    Left = bounds.X, Top = bounds.Y, Right = bounds.Right, Bottom = bounds.Bottom
                };
            }
        }
        return Native.PrimaryBounds();
    }

    internal void Reposition(SettingsWindow currentSettings, NoticeWindow opening = null, bool restoring = false)
    {
        settings = currentSettings;
        bool Include(NoticeWindow card) => card.IsVisible || card == opening ||
            restoring && card.HasNotice && (card != Target || _deferredTarget);
        int count = 0;
        double total = -12, tallest = 0;
        foreach (var card in cards)
        {
            if (!Include(card)) continue;
            count++;
            total += card.Height + 12;
            tallest = Math.Max(tallest, card.Height);
        }
        if (total <= 0) return;
        var area = NoticeBounds(_recorder?.TargetDisplay);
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
            if (!Include(card)) continue;
            int column = index / rows;
            if (index++ % rows == 0) offset = 0;
            card.Width = width;
            card.Position = new Avalonia.PixelPoint(area.Right - (int)((width + column * (width + 12)) * scale),
                area.Top + (int)(NoticeWindow.StackY(available, total, offset) * scale));
            offset += card.Height + 12;
        }
    }
    public void Dispose() { _fullscreen?.Dispose(); Transient.Close(); Target.Close(); Problem.Close(); }
}
