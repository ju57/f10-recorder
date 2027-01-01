namespace F10Recorder;

// Storage, source changes and the results of accepted requests can all arrive
// in one worker reply. Dismissing any one of them must leave the others alone.
internal sealed class StorageNoticeStack : IDisposable
{
    internal NoticeWindow Transient { get; } = new();
    internal NoticeWindow Problem { get; } = new();
    internal NoticeWindow Target { get; } = new();
    internal NoticeWindow Audio { get; } = new();
    (string Playback, string Microphone, string Heading, string Detail) _audioWarning;
    internal NoticeWindow RecordingChange { get; } = new();
    readonly FullscreenNotice _fullscreen = FullscreenNotice.Installed();
    WorkerRecorder _noticeWorker;
    internal uint? FullscreenDisplay { get; private set; }
    Guid _warningScope;
    Guid _targetSelection;

    internal void AttachRecorder(IWindowsRecorder recorder)
    {
        if (_fullscreen != null && recorder is WorkerRecorder worker)
        {
            _noticeWorker = worker;
            worker.WaitForNoticeExit = _fullscreen.DismissAsync;
        }
    }

    void ShowTarget()
    {
        Target.ShowPrepared();
        PresentFullscreen();
    }

    void PresentFullscreen()
    {
        if (_noticeWorker?.CorrelatedScreenshots == true && _noticeWorker.Config?.CaptureMode == "window" &&
            _noticeWorker.CaptureModeKnown && !_noticeWorker.Paused && !_noticeWorker.ScreenshotInProgress &&
            !_screenshotPreparing && Target.IsVisible && IsWindowWarning && HasRoomForFullscreenNotice &&
            FullscreenDisplay is uint display)
        {
            _fullscreen.Present(display);
        }
    }

    bool _showingPause;
    bool _sourceRearmed;
    long? _pendingVideoStartQpc;
    (int Worker, int Producer, long Frames) _videoProgress;
    readonly TimeProvider _clock;
    string _lastVideoSampleTag;
    long _lastVideoReportTimestamp;
    TimeSpan _unchangedVideoTime;
    bool _videoDelayed;
    NotificationKind _transientKind;
    // One exporting and two waiting requests can complete in one update.
    // Allocate passive windows on demand, then reuse them.
    const int VisibleResults = 3;
    const int PendingResults = WorkerProtocol.EventHistory;
    readonly List<NoticeWindow> _results = [];
    readonly List<RecorderNotice> _pending = [];
    internal IReadOnlyList<NoticeWindow> Results => _results;
    internal event Action<NoticeWindow> ResultAdded;
    CapturePhase _targetPhase;
    string _targetReason;
    Guid? _recoveryWarningId;
    bool _sourcePending;
    bool CanRestoreTarget => _deferredTarget && !_sourcePending;
    bool _deferredTarget;
    RecorderNotice _pendingWarning;
    readonly Queue<Guid> _observedWarnings = new();
    bool OutstandingWindow => IsWindowWarning && Target.HasNotice &&
        _targetPhase != CapturePhase.Unknown && (_deferredTarget || Target.IsVisible);
    internal bool HasRoomForFullscreenNotice { get; private set; }
    internal bool IsWindowWarning { get; private set; }
    int TargetDuration => _targetPhase == CapturePhase.Recovering ? 6000 : 4000;
    readonly List<NoticeWindow> _cards;
    internal NoticeWindow FirstVisible => _cards.Find(card => card.IsVisible);
    SettingsWindow _settings;
    Avalonia.PixelRect? _notificationBounds;
    bool _observedHold, _dismissedHold, _screenshotPreparing;
    string _holdId;
    internal StorageNoticeStack(TimeProvider clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _cards = [Problem, Target, Audio, Transient, RecordingChange];
        Target.PropertyChanged += (_, change) =>
        {
            if (change.Property == Avalonia.Visual.IsVisibleProperty && !Target.IsVisible)
            {
                _fullscreen?.Dismiss();
            }
        };
        Audio.Dismissed += () => Reposition(_settings);
        RecordingChange.Dismissed += () => Reposition(_settings);
        Transient.Dismissed += () => Reposition(_settings);
        Target.Dismissed += () =>
        {
            IsWindowWarning = false;
            _deferredTarget = false;
            Reposition(_settings);
        };
        Problem.Dismissed += () =>
        {
            _dismissedHold = _observedHold;
            Reposition(_settings);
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

    internal void PresentFromRecorder(IWindowsRecorder recorder, RecorderNotice notice, SettingsWindow currentSettings)
    {
        FollowCapture(recorder, currentSettings);
        var kind = notice.Kind;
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
                _videoDelayed = false;
                _lastVideoSampleTag = null;
                _showingPause = paused;
                Show(RecordingChange, notice with
                {
                    Kind = paused ? NotificationKind.Warning : NotificationKind.Info,
                    Saved = null
                }, currentSettings);
            }
            return;
        }
        // A worker batch can include loss, recovery and a Save outcome.
        // Report the interruption without replacing the outcome or storage hold.
        if (kind == NotificationKind.TargetWarning)
        {
            ObserveSource(recorder, currentSettings, notice);
            return;
        }
        if (kind == NotificationKind.RecordingReady)
        {
            // The producer recovered even if the latest status already shows another loss.
            // Remember that transition without showing a stale ready notification.
            _sourceRearmed = true;
            // Readiness is already in the current status. Keep a concurrent
            // result even when the user has dismissed the source warning.
            if (_videoDelayed || !IsBuffering(recorder) || Transient.HasNotice ||
                _results.Exists(card => card.HasNotice))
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
            ShowResult(notice with
            {
                Kind = style,
                DurationMilliseconds = kind == NotificationKind.ReplayFailed ? 0 : notice.DurationMilliseconds,
                Saved = kind == NotificationKind.ReplaySaved ? notice.Saved : null
            }, currentSettings);
            return;
        }
        Present(notice with { Saved = null }, currentSettings);
    }

    bool CanShowResult(RecorderNotice result)
    {
        int visible = _results.Count(card => card.HasNotice);
        // Three persistent failures cannot expire to make room. Lend one
        // extra slot to a timed result, even behind another waiting failure.
        return visible < VisibleResults || visible == VisibleResults && result.DurationMilliseconds > 0 &&
            _results.TrueForAll(card => !card.HasNotice || card.RequiresDismissal);
    }

    void ShowResult(RecorderNotice result, SettingsWindow currentSettings)
    {
        if (!CanShowResult(result))
        {
            // A later poll can deliver more results before the first three expire.
            if (_pending.Count == PendingResults)
            {
                Present("More replay results", "Too many results to show individually.",
                    NotificationKind.Warning, 6000, currentSettings);
                return;
            }
            _pending.Add(result);
            return;
        }
        var card = _results.Find(window => !window.HasNotice);
        if (card == null)
        {
            card = new NoticeWindow();
            _results.Add(card);
            _cards.Add(card);
            card.Dismissed += () =>
            {
                // Revealing a third failure can also free the timed slot.
                int index;
                while ((index = _pending.FindIndex(CanShowResult)) >= 0)
                {
                    var next = _pending[index];
                    _pending.RemoveAt(index);
                    ShowResult(next, _settings);
                }
                Reposition(_settings);
            };
            ResultAdded?.Invoke(card);
        }
        Show(card, result, currentSettings);
    }

    internal void Present(
        string title,
        string message,
        NotificationKind kind,
        int duration,
        SettingsWindow currentSettings) =>
        Present(new RecorderNotice(title, message, kind, duration), currentSettings);

    void Present(RecorderNotice notice, SettingsWindow currentSettings)
    {
        var kind = notice.Kind;
        var window = kind == NotificationKind.Warning && notice.DurationMilliseconds <= 0 ? Problem : Transient;
        if (window == Transient)
        {
            _transientKind = kind;
            if (kind == NotificationKind.RecordingReady)
            {
                notice = notice with { Kind = NotificationKind.Success };
            }
        }
        if (window == Problem && _observedHold && _dismissedHold)
        {
            return;
        }
        Show(window, notice, currentSettings);
    }

    void Show(NoticeWindow window, RecorderNotice notice, SettingsWindow currentSettings)
    {
        window.Prepare(notice.Title, notice.Message, notice.Kind, notice.DurationMilliseconds, notice.Saved);
        if (!_screenshotPreparing)
        {
            Reposition(currentSettings, window);
            window.ShowPrepared();
        }
    }
    // The supervisor alone confirms an interruption. This warning reports missing progress
    // while the same producer is still buffering, leaving time for polling and presentation.
    bool UpdateVideoProgress(IWindowsRecorder recorder)
    {
        if (!IsBuffering(recorder) || recorder.Metrics is not
            { WorkerProcessId: > 0, CaptureProcessId: > 0, EncodedFrames: > 0, SampledUtc.Length: > 0 } sample)
        {
            _lastVideoSampleTag = null;
            return false;
        }
        var progress = (sample.WorkerProcessId, sample.CaptureProcessId, sample.EncodedFrames);
        long now = _clock.GetTimestamp();
        if (_lastVideoSampleTag == null || _videoProgress != progress)
        {
            _videoProgress = progress;
            _unchangedVideoTime = TimeSpan.Zero;
        }
        else
        {
            // Repainting a status cannot start a warning. Use the tag for equality only.
            if (_lastVideoSampleTag == sample.SampledUtc || _videoDelayed)
            {
                return _videoDelayed;
            }
            // One delayed reply can account for at most one normal client poll. A batch
            // queued behind the UI thread therefore cannot count as a sustained stall.
            var elapsed = _clock.GetElapsedTime(_lastVideoReportTimestamp, now);
            var poll = TimeSpan.FromMilliseconds(250);
            _unchangedVideoTime += elapsed < poll ? elapsed : poll;
        }
        _lastVideoSampleTag = sample.SampledUtc;
        _lastVideoReportTimestamp = now;
        return _unchangedVideoTime >= TimeSpan.FromMilliseconds(750);
    }

    void ObserveVideo(IWindowsRecorder recorder, SettingsWindow currentSettings)
    {
        // Apply can preserve the producer. Keep both active and dismissed warnings
        // until confirmation identifies the current launch and frame count.
        if (recorder.Applying && !recorder.Paused && recorder.Metrics?.ReplayStorageSafetyHeld != true)
        {
            return;
        }
        bool wasDelayed = _videoDelayed;
        _videoDelayed = UpdateVideoProgress(recorder);
        if (_videoDelayed)
        {
            if (!wasDelayed)
            {
                if (recorder.ScreenshotInProgress)
                {
                    HideForScreenshot();
                }
                Show(RecordingChange, new RecorderNotice("Video updates delayed",
                    "No new frames reported. Part of the replay may be missing.", NotificationKind.Warning, 0),
                    currentSettings);
            }
            return;
        }
        if (wasDelayed && RecordingChange.HasNotice)
        {
            RecordingChange.Dismiss();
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
                Show(RecordingChange, new RecorderNotice("Waiting for video",
                    "No video frame confirmed yet. F10 is still trying.", NotificationKind.Warning, 0), currentSettings);
            }
            return;
        }
        if (RecordingChange.HasNotice && (_pendingVideoStartQpc.HasValue || !CurrentChange(recorder, _showingPause)))
        {
            RecordingChange.Dismiss();
        }
        _pendingVideoStartQpc = null;
    }

    void FollowCapture(IWindowsRecorder recorder, SettingsWindow currentSettings)
    {
        if (_targetSelection != recorder.TargetSelection || _warningScope != recorder.WarningScope)
        {
            _targetSelection = recorder.TargetSelection;
            _warningScope = recorder.WarningScope;
            _fullscreen?.Dismiss();
            _targetPhase = CapturePhase.Unknown;
            _pendingWarning = null;
            _observedWarnings.Clear();
            _recoveryWarningId = null;
            _sourceRearmed = false;
            _deferredTarget = false;
            if (Target.HasNotice)
            {
                Target.Dismiss();
            }
        }
        // The primary fallback can have the same bounds as the last
        // destination. Never leave a helper waiting on that old display.
        var name = recorder.NotificationDisplayName;
        var display = FullscreenNotice.DisplayId(name);
        bool moved = display != FullscreenDisplay;
        if (moved)
        {
            _fullscreen?.Dismiss();
            FullscreenDisplay = display;
        }
        var next = Problem.NotificationBounds(name);
        if (_notificationBounds != next)
        {
            _notificationBounds = next;
            Reposition(currentSettings);
        }
        if (moved)
        {
            PresentFullscreen();
        }
    }

    internal void ObserveSource(IWindowsRecorder recorder, SettingsWindow currentSettings, RecorderNotice warning = null)
    {
        FollowCapture(recorder, currentSettings);
        ObserveVideo(recorder, currentSettings);
        if (Transient.HasNotice && (IsObsoleteProgress(recorder, _transientKind) ||
            _transientKind == NotificationKind.RecordingReady && (_videoDelayed || !IsBuffering(recorder))))
        {
            Transient.Dismiss();
        }
        // A confirmed window loss takes precedence over a later probe
        // failure until Apply confirms the selection and configures exclusion.
        if (warning != null && !Observed(warning.WarningId) &&
            (_pendingWarning?.WindowLoss != true || warning.WindowLoss))
        {
            _pendingWarning = warning;
        }
        // A transport timeout reuses the last worker snapshot. Keep the
        // existing card, any dismissal and any event deferred by Apply
        // until a reply confirms which warning scope is still current.
        _sourcePending = !recorder.Paused && (recorder.Applying || recorder.Phase == CapturePhase.Reconnecting ||
            recorder is WorkerRecorder { SourceStatusPending: true });
        if (_sourcePending)
        {
            return;
        }
        warning = _pendingWarning;
        _pendingWarning = null;
        ObserveTarget(recorder.Phase, recorder.State, recorder.Paused,
            recorder.ScreenshotInProgress, currentSettings, warning,
            monitor: recorder.Config?.CaptureMode == "monitor", recoveryWarningId: recorder.RecoveryWarningId);
        ObserveAudio(recorder, currentSettings);
    }

    void ObserveAudio(IWindowsRecorder recorder, SettingsWindow currentSettings)
    {
        var worker = recorder as WorkerRecorder;
        var mic = worker?.Microphone;
        var metrics = recorder.Metrics;
        bool recording = !recorder.Paused && recorder.Config?.SystemAudio == true &&
            recorder.Phase is CapturePhase.Starting or CapturePhase.Buffering && metrics?.CaptureProcessId > 0;
        bool playback = recording && metrics.PlaybackUnavailable;
        bool denied = mic?.Access == MicrophoneAccess.Denied;
        bool disabled = mic?.Choice.Mode == "disabled";
        string error = worker?.MicrophoneError;
        bool microphone = recording && mic?.Choice.Id.Length > 0 &&
            (denied || error != null || mic.Access == MicrophoneAccess.Missing && !disabled);
        if (!playback && !microphone)
        {
            _audioWarning = default;
            if (Audio.HasNotice)
            {
                Audio.Dismiss();
            }
            return;
        }

        const string both = "Both audio inputs unavailable";
        var (heading, detail) = (playback, microphone) switch
        {
            (true, true) when denied => (both,
                "Check playback and allow microphone access in Windows. Then enable it in Audio."),
            (true, true) => (both, error ?? "Video continues without sound. Check both devices in Audio."),
            (true, false) => (metrics.PlaybackFormatMismatch
                ? "Playback format incompatible" : "Playback device unavailable",
                "System audio is silent. Retrying the selected device."),
            _ when denied => ("Microphone access denied", "Allow access in Windows, then enable the microphone in Audio."),
            _ when disabled => ("Microphone disabled", error),
            _ => ("Microphone unavailable", error ?? "Microphone audio is silent. Reconnect the selected device.")
        };
        // Dismissal lasts for this condition on these selections only.
        var warning = (playback ? recorder.Config.PlaybackEndpointId : null,
            microphone ? mic.Choice.Id : null, heading, detail);
        if (_audioWarning != warning)
        {
            _audioWarning = warning;
            Show(Audio, new(heading, detail, NotificationKind.Warning, 0), currentSettings);
        }
    }

    // A command reply can show a warning before the worker poll delivers
    // its event. Keep dismissals across intervening failures on this source.
    bool Observed(Guid? id) => id.HasValue && _observedWarnings.Contains(id.Value);

    bool RememberWarning(Guid? id)
    {
        if (id == null)
        {
            return true;
        }
        if (Observed(id))
        {
            return false;
        }
        if (_observedWarnings.Count == WorkerProtocol.EventHistory)
        {
            _observedWarnings.Dequeue();
        }
        _observedWarnings.Enqueue(id.Value);
        return true;
    }

    internal void ObserveTarget(CapturePhase phase, string reason, bool paused, bool screenshot,
        SettingsWindow currentSettings, RecorderNotice warning = null, bool monitor = false, Guid? recoveryWarningId = null)
    {
        bool lossEvent = warning != null && RememberWarning(warning.WarningId);
        bool windowLoss = lossEvent && !monitor && warning.WindowLoss;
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
            bool returning = !lossEvent && !monitor && _targetPhase == CapturePhase.TargetMinimized && OutstandingWindow;
            bool recent = lossEvent || _targetPhase != CapturePhase.Unknown && (Target.IsVisible || _deferredTarget);
            // The notice describes the observed source. The separate Save
            // policy can report an interruption without attributing its cause.
            bool windowUnavailable = !monitor && (windowLoss || OutstandingWindow);
            _targetPhase = CapturePhase.Unknown;
            if (!paused && phase is CapturePhase.Starting or CapturePhase.Buffering)
            {
                // One poll can deliver both an ended window loss and a
                // subsequent probe error. Keep the specific interruption
                // visible. A new active problem still supplies its own advice.
                if (lossEvent && !windowLoss && IsWindowWarning && Target.HasNotice && !Target.KeepInActions)
                {
                    return;
                }
                if (returning)
                {
                    // The original loss still owns this card. Preserve the
                    // expiry and recheck fullscreen after the focus change.
                    _targetReason = RecorderNotifications.InterruptionDetail;
                    Target.MarkInterrupted();
                    Reposition(currentSettings);
                    PresentFullscreen();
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
                windowLoss = windowUnavailable;
                heading = windowUnavailable ? RecorderNotifications.WindowInterruptionTitle : "Recording was interrupted";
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
            bool identified = recoveryWarningId.HasValue;
            RememberWarning(recoveryWarningId);
            // An identified retry can fail again before a Buffering poll.
            // Preserve legacy phase and event handling for untagged workers.
            bool sameWarning = recoveryWarningId == _recoveryWarningId &&
                (phase == CapturePhase.Recovering || reason == _targetReason);
            bool reissued = !identified && (rearmed || lossEvent && phase == CapturePhase.TargetMinimized);
            bool earlierWindow = windowLoss && phase == CapturePhase.Recovering;
            if (!reissued && !earlierWindow && phase == _targetPhase && sameWarning)
            {
                return;
            }
            // The loss may have arrived in a status before the probe failed.
            // A dismissed card or a previous, ended outage is not attribution.
            if (earlierWindow || !monitor && phase == CapturePhase.Recovering && OutstandingWindow)
            {
                windowLoss = true;
                heading = RecorderNotifications.WindowInterruptionTitle;
            }
            _targetPhase = phase;
            _recoveryWarningId = recoveryWarningId;
        }
        _targetReason = reason;
        Target.KeepInActions = _targetPhase != CapturePhase.Unknown;
        _fullscreen?.Dismiss();
        IsWindowWarning = !monitor && (windowLoss || WindowTargetSnapshot.IsWindowLoss(_targetPhase));
        Target.Prepare(heading, reason, NotificationKind.Warning, TargetDuration);
        _deferredTarget = _screenshotPreparing;
        if (!_deferredTarget)
        {
            Reposition(currentSettings, Target);
            ShowTarget();
        }
    }
    internal void Observe(
        bool storageHeld,
        bool screenshotInProgress,
        SettingsWindow currentSettings,
        string reason = null,
        string currentHoldId = null)
    {
        bool restore = _screenshotPreparing && !screenshotInProgress;
        if (screenshotInProgress && !_screenshotPreparing)
        {
            HideForScreenshot();
        }
        _screenshotPreparing = screenshotInProgress;
        if (storageHeld)
        {
            if (!_observedHold || _holdId != null && currentHoldId != null && _holdId != currentHoldId)
            {
                _observedHold = true;
                _dismissedHold = false;
                _holdId = currentHoldId;
                Present("Replay recording paused for storage",
                    string.IsNullOrWhiteSpace(reason) ? "Check storage, then resume recording explicitly." : reason,
                    NotificationKind.Warning, 0, currentSettings);
            }
            else
            {
                _holdId ??= currentHoldId;
            } // Missing identity is not evidence of a new hold.
        }
        else if (_observedHold)
        {
            _observedHold = false;
            _dismissedHold = false;
            _holdId = null;
            Problem.Dismiss();
        }
        // The screenshot and the source confirmation can finish in either
        // order. Only the target warning needs both before it can return.
        if (restore)
        {
            Reposition(currentSettings, restoring: true);
            foreach (var card in _cards)
            {
                if (card != Target && !card.IsVisible)
                {
                    card.ShowPrepared();
                }
            }
        }
        if (!_screenshotPreparing && CanRestoreTarget)
        {
            _deferredTarget = false;
            Reposition(currentSettings, Target);
            ShowTarget();
        }
        Reposition(currentSettings);
    }
    internal void HideForScreenshot()
    {
        if (_screenshotPreparing)
        {
            return;
        }
        _screenshotPreparing = true;
        _deferredTarget |= Target.IsVisible;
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
        _settings = currentSettings;
        var area = _notificationBounds ?? Problem.NotificationBounds(currentSettings?.NotificationDisplayName);
        double scale = Problem.DisplayScale(area.X, area.Y);
        PlaceCards(area, scale, opening, restoring);
    }

    internal void PlaceCards(Avalonia.PixelRect area, double scale, NoticeWindow opening, bool restoring)
    {
        bool Include(NoticeWindow card) => card.IsVisible || card == opening ||
            restoring && card.HasNotice && (card != Target || CanRestoreTarget);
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
        double available = area.Height / scale;
        // On very short displays, continue to the left instead of hiding a result below the screen.
        int rows = total <= available ? count : Math.Max(1, (int)((available + 12) / (tallest + 12)));
        int columns = (count + rows - 1) / rows;
        // The passive copy leaves room for one ordinary column. A later
        // Save result can wrap the stack while that copy is already visible.
        HasRoomForFullscreenNotice = columns == 1;
        if (!HasRoomForFullscreenNotice)
        {
            _fullscreen?.Dismiss();
        }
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
                area.Y + (int)(NoticeWindow.StackY(available, total, offset) * scale));
            offset += card.Height + 12;
        }
    }
    public void Dispose()
    {
        _fullscreen?.Dispose();
        foreach (var card in _cards)
        {
            card.Close();
        }
    }
}
