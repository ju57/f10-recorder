using Microsoft.Win32;
using System.Diagnostics;

namespace F10Recorder;

// In-process checks can supply closed sources and an isolated storage model together.
// Neither the worker protocol nor the desktop can select this acquisition path.
internal sealed record ClosedReplayCheck(ReplayStorageCoordinator Storage,
    Func<IReplaySessionSource> Next, Action<ReplayCache, ReplaySessionId, Func<bool>> WaitForReplacement)
{
    internal Func<PrimaryMonitor> ReadPrimary
    {
        get; init;
    }
}

// All members except encoder callbacks run on the host's owner thread.
// NativeWindow is used only for its Win32 message dispatch, never visual controls.
internal sealed class RecorderHost : IWindowsRecorder
{
    readonly RecorderDispatch _owner;
    readonly string _settingsPath;
    readonly bool _synthetic;
    readonly ClosedReplayCheck _closed;
    readonly Func<int, string, string> _captureScreenshot;
    CancellationTokenSource _screenshot;
    bool _readingScreenshot;
    readonly Action<bool> _startupWriter;
    readonly bool _customStartupWriter;
    readonly Func<int> _repairMedia;
    readonly HotkeyWindow _shortcuts;
    readonly ForegroundApplicationTracker _foreground;
    readonly RecorderNotifications _notices;
    readonly ReplayStorageCoordinator _storage;
    internal WorkerMicrophone Microphone
    {
        get;
    }
    internal MicrophoneShortcutStatus MicrophoneShortcutState =>
        _shortcuts.Microphone?.Status ?? MicrophoneShortcutStatus.Inactive;
    readonly bool _virtualMicrophone;
    ReplayEngine _engine;
    RecordingProfile _profile;
    WindowCaptureTarget _windowTarget;
    MonitorReplayBinding _monitorBinding;
    readonly IndexedNotificationDisplay _indexedDisplay = new(Native.OutputMonitor);
    bool _disposed, _ready;
    bool _savedPauseIntent;
    bool _storageWarningPresented, _storageHoldPresented;
    public Settings Config
    {
        get; private set;
    }
    public ProfileStatus ProfileStatus => _profile.Status;
    public string DataDirectory
    {
        get;
    }
    public bool Paused
    {
        get; private set;
    }
    public bool Ready
    {
        get => _ready && !_storage.Stopped; private set => _ready = value;
    }
    public CapturePhase Phase { get; private set; } = CapturePhase.Starting;
    public Guid? RecoveryWarningId
    {
        get; private set;
    }
    public ReplayRequestStatus[] ReplayRequests => _engine?.ReplayRequests ?? [];
    internal string CancelReplay(Guid id) => _engine == null ? "The recorder is unavailable." : _engine.CancelReplay(id);
    public Task CancelReplayAsync(Guid id) => CancelReplay(id) is string error
        ? Task.FromException(new InvalidOperationException(error)) : Task.CompletedTask;
    bool SaveEnabled => !Applying && !_disposed;
    public bool CanSave => SaveEnabled && _engine?.CanSave == true;

    internal (ReplaySnapshot Replay, bool CanSave, RecorderMetrics Metrics) ReadReplayStatus()
    {
        if (_engine == null)
        {
            return (new ReplaySnapshot(0, 0, false, []), false, Metrics);
        }
        var (replay, canSave, metrics, loss) = _engine.ReadReplayStatus();
        // An entire retry can fit between owner callbacks. A second exit has
        // its own warning even if the previous one is still on screen.
        if (loss != null && !Applying && !Paused &&
            (Phase != loss.Phase || RecoveryWarningId != loss.RecoveryWarningId))
        {
            PresentCaptureStatus(loss, metrics, metrics.ReplayStorageSafetyHeld, _engine.Paused);
        }
        return (replay, SaveEnabled && canSave, metrics);
    }
    public bool Applying
    {
        get; private set;
    }
    public bool CaptureModeKnown => !Applying && ProfileStatus.CanWrite && !ProfileStatus.RequiresCorrection;
    // A cancelled preparation cannot read an image. Once reading has begun,
    // keep the UI hidden until the reader has actually joined.
    public bool ScreenshotInProgress => _readingScreenshot || _screenshot is { IsCancellationRequested: false };
    public string LastScreenshot
    {
        get; private set;
    }
    public string State { get; private set; } = "Starting replay buffer…";
    public bool SaveRegistered => _shortcuts.SaveRegistered;
    public bool OverlayRegistered => _shortcuts.OverlayRegistered;
    public bool ScreenshotRegistered => _shortcuts.ScreenshotRegistered;
    public string ApplicationName => Config.CaptureMode == "window" ?
        Path.GetFileNameWithoutExtension(Config.WindowExecutable) : _foreground.ApplicationName;
    public int CaptureProcessId => _engine?.CaptureProcessId ?? 0;
    public Guid WarningScope => _notices.WarningScope;
    public Guid TargetSelection { get; private set; } = Guid.NewGuid();
    public string NotificationDisplayName
    {
        get
        {
            if (Config.CaptureMode == "window")
            {
                return _windowTarget?.NotificationDisplayName;
            }
            if (Config.DisplayIndex < 0)
            {
                return _monitorBinding?.NotificationDisplayName;
            }
            return _indexedDisplay.Read(Config.DisplayIndex, Environment.TickCount64);
        }
    }
    public RecorderMetrics Metrics
    {
        get
        {
            if (_engine != null)
            {
                return _engine.Metrics;
            }
            var result = new RecorderMetrics();
            _storage.WriteMetrics(result);
            return result;
        }
    }
    public string EngineCapabilityContext
    {
        get; private set;
    }
    public bool Saving => _engine?.IsSaving == true;
    internal Func<CancellationToken, Task> PrepareRemoteScreenshot;
    internal void ExcludeUiProcess(int id) => _foreground.ExcludeProcess(id);
    public event Action Changed;
    public event Action OpenSettingsRequested;
    public event Action OverlayRequested;
    public event Action QuitRequested;
    public event Action PreparingScreenshot;
    public event Action<RecorderNotice> Notification;
    public event Action<string, bool> Saved;
    internal event Action<string, bool, ReplayRequestInfo, string> ReplayOutcome;

    internal static bool Development { get; set; }
    internal static string DevelopmentLaunchId => Development
        ? Environment.GetEnvironmentVariable("F10_DEVELOPMENT_LAUNCH_ID") : null;

    // Both Desktop and its worker inherit the launcher checkout. Never derive
    // executable trust or the canonical profile locks from the data directory.
    internal static bool TrySelectDevelopmentEngine()
    {
        string checkout = Environment.GetEnvironmentVariable("F10_DEVELOPMENT_CHECKOUT");
        if (!Development || string.IsNullOrEmpty(checkout) || !Path.IsPathFullyQualified(checkout))
        {
            return false;
        }
        MediaDependency.RootDirectory = Path.Combine(Path.GetFullPath(checkout), "artifacts",
            "development", "engines", MediaDependency.DevelopmentVariant);
        return true;
    }

    RecordingProfile LoadProfile()
    {
        var defaults = new Settings();
        if (Development)
        {
            defaults.OutputDirectory = Path.Combine(DataDirectory, "clips");
            defaults.ScreenshotDirectory = Path.Combine(DataDirectory, "screenshots");
        }
        return RecordingProfile.Load(DataDirectory, defaults);
    }
    internal static void Initialize(string data)
    {
        Directory.CreateDirectory(data);
        Log.DirectoryPath = data;
    }

    public RecorderHost(string data, Action<Action> dispatch, bool paused, string controlTitle,
        bool syntheticSource = false, Action<bool> setStartup = null, Func<int, string, string> screenshotSource = null,
        Func<int> repairEngine = null, ClosedReplayCheck closed = null, WorkerMicrophone virtualInput = null,
        bool nativeMicrophone = false, ReplayQualificationBinding qualification = null, IBoundedWorker bounded = null)
    {
        data = WorkerIdentity.DataPath(data);
        Initialize(data);
        _owner = new RecorderDispatch(dispatch);
        _synthetic = syntheticSource;
        _customStartupWriter = setStartup != null;
        _startupWriter = setStartup ?? WindowsStartup.SetEnabled;
        _captureScreenshot = screenshotSource;
        DataDirectory = data;
        _settingsPath = Path.Combine(data, "settings.json");
        _profile = LoadProfile();
        Config = _profile.Settings;
        if (bounded != null && (closed != null || syntheticSource || nativeMicrophone || virtualInput != null
            || qualification != null || Config.CaptureMode != "window" || !bounded.MatchesAudio(Config)))
        {
            throw new IOException("Bounded checks require a private window worker with the approved audio profile.");
        }
        if (qualification != null && (closed != null || syntheticSource || nativeMicrophone || virtualInput != null))
        {
            throw new InvalidOperationException("Private qualification requires a dedicated worker.");
        }
        if (virtualInput != null && (!paused || !_synthetic || closed != null))
        {
            throw new InvalidOperationException("Virtual microphone checks require a paused synthetic worker.");
        }
        if (nativeMicrophone && (_synthetic || closed != null || virtualInput != null))
        {
            throw new InvalidOperationException("Native input is unavailable to test workers.");
        }
        _virtualMicrophone = virtualInput != null;
        Microphone = nativeMicrophone ? new WorkerMicrophone(LoopbackAudio.MicrophoneDevices) : virtualInput;
        Microphone?.Start(_profile, SaveMicrophone);
        if (nativeMicrophone && StageMicrophone(_profile.Status))
        {
            Microphone.State.Choice.Store(Config);
        }
        this._closed = closed;
        _storage = closed?.Storage ?? new ReplayStorageCoordinator(new ReplayStorageStopLatch(data),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes)
            {
                BeforePersist = bounded == null ? null : bounded.ChargeMetadata
            },
            qualification: qualification, bounded: bounded);
        Paused = _storage.Hold.Held || paused || _profile.State.Paused || _profile.State.UserStopped ||
            ProfileStatus.ActivationRequired;
        _savedPauseIntent = paused || _profile.State.Paused;
        _repairMedia = repairEngine ?? (() => MediaDependency.Install(DataDirectory, true));
        _shortcuts = new HotkeyWindow(controlTitle);
        _foreground = new ForegroundApplicationTracker();
        if (nativeMicrophone)
        {
            _shortcuts.BindMicrophone(Microphone);
            _shortcuts.MicrophonePressed += (time, payload) => ShortcutAction(() =>
            {
                if (Applying || _disposed)
                {
                    return;
                }
                try
                {
                    if (_shortcuts.Microphone.Dispatch(MicrophoneShortcut.Id, payload, time))
                    {
                        Changed?.Invoke();
                    }
                }
                finally
                {
                    SyncMicrophoneShortcut();
                }
            });
        }
        _notices = new RecorderNotifications(item =>
        {
            if (item.Kind == NotificationKind.TargetWarning)
            {
                item = item with
                {
                    WarningId = item.WarningId ?? RecoveryWarningId
                };
                _notices.ProtectWarning(item.WarningId, Stopwatch.GetTimestamp());
            }
            Notification?.Invoke(item);
        });
        if (bounded != null)
        {
            // The test worker must not register global hotkeys or receive alternate control commands.
            if (!paused)
            {
                _windowTarget = new WindowCaptureTarget(Config, bounded.Fixture);
            }
            StartEngine();
            return;
        }
        _shortcuts.Pressed += () => ShortcutAction(SaveReplay);
        _shortcuts.OverlayPressed += () => OverlayRequested?.Invoke();
        _shortcuts.ScreenshotPressed += TakeScreenshot;
        _shortcuts.EnvironmentChanged += () => Restart(environmentChange: true);
        _shortcuts.CommandRequested += command => ShortcutAction(() =>
        {
            switch (command)
            {
                case 1:
                    OpenSettingsRequested?.Invoke();
                    break;
                case 2:
                    Pause(true);
                    break;
                case 3:
                    Pause(false);
                    break;
                case 4:
                    QuitRequested?.Invoke();
                    break;
                case 5:
                    OverlayRequested?.Invoke();
                    break;
                case 6:
                    TakeScreenshot();
                    break;
            }
        });
        if (closed == null && !_virtualMicrophone && ProfileStatus.CanWrite && !ProfileStatus.RequiresCorrection)
        {
            Register(Config);
        }
        StartEngine();
    }
    internal static bool StageMicrophone(ProfileStatus status) =>
        status.ActivationRequired && status.Outcome is "new-profile" or "migration-required";

    void SaveMicrophone(MicrophoneChoice choice)
    {
        var current = LoadProfile();
        if (StageMicrophone(ProfileStatus) && current.Status.Outcome == ProfileStatus.Outcome)
        {
            // Never create a partial setup or migrate settings outside the
            // paired settings/state commit on Apply or explicit Resume.
            choice.Store(Config);
            return;
        }
        if (current.Status.Outcome != "current" || !current.Status.CanWrite || !current.Status.ExistingProfile)
        {
            throw new IOException("No writable microphone profile.");
        }
        choice.Store(current.Settings);
        current.Settings.Save(_settingsPath);
        choice.Store(Config);
        _profile = current;
    }

    internal async Task SelectMicrophoneAsync(WorkerRequest request, CancellationToken token)
    {
        bool setup = !_virtualMicrophone && StageMicrophone(ProfileStatus);
        PrepareMicrophoneSelection(Microphone, Config, request, setup, token);
        if (setup)
        {
            await ApplyAsync(request.Settings, request.Value);
        }
    }

    internal static void PrepareMicrophoneSelection(WorkerMicrophone microphone, Settings config,
        WorkerRequest request, bool setup, CancellationToken token)
    {
        var next = request.Settings;
        if (microphone == null || request.SelectMicrophone == null || next == null ||
            request.WindowSelection != null)
        {
            throw new InvalidOperationException("Check the microphone selection.");
        }
        // A setup draft also contains the preselected playback device. Commit
        // both together, with the new input disabled. A virtual worker can
        // never apply unrelated changes or register shortcuts.
        if (!setup && (request.Value != WindowsStartup.Enabled ||
            Settings.StoredFields.Any(f => f.Name is not (nameof(Settings.MicrophoneEndpointId) or
                nameof(Settings.MicrophoneEndpointName) or nameof(Settings.MicrophoneMode)) &&
                !Equals(f.GetValue(config), f.GetValue(next)))))
        {
            throw new InvalidOperationException("Apply the microphone selection separately.");
        }
        microphone.Select(request.SelectMicrophone.Value, next.MicrophoneEndpointId, request.MicrophoneIssued, token,
            setup);
        microphone.State.Choice.Store(next);
    }
    void ShortcutAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Notification?.Invoke(new("Recording profile needs attention", ex.Message, NotificationKind.Warning, 6000));
            Log.Write(ex.Message);
        }
    }
    void Register(Settings settings)
    {
        try
        {
            _shortcuts.Register(settings);
        }
        catch (Exception ex)
        {
            State = ex.Message;
            Log.Write(ex.Message);
        }
        SyncMicrophoneShortcut(retry: true);
    }

    internal void SyncMicrophoneShortcut(bool retry = false)
    {
        if (!Applying && !_disposed)
        {
            _shortcuts.Microphone?.Sync(Config, ProfileStatus.CanWrite && !ProfileStatus.RequiresCorrection &&
                !ProfileStatus.ActivationRequired, retry);
        }
    }
    async Task RetireEngineAsync()
    {
        if (_engine == null)
        {
            return;
        }
        await Task.Run(_engine.Dispose);
        // A replacement may fail storage admission. Never route Save or Resume back to a closed engine.
        _engine = null;
        _notices.ResetConfirmation();
    }

    WindowCanvas CheckAdmission(Settings next, WindowCaptureTarget pending = null, bool keepSession = false)
    {
        var canvas = WindowCanvas.FullHd;
        if (next.CaptureMode == "window")
        {
            var active = keepSession ? _engine?.PlaybackChangeState.Active : null;
            if (active != null)
            {
                canvas = WindowGeometry.Supported(active.Width, active.Height)
                    ?? throw new IOException(WindowReplayProfile.SizeMessage);
            }
            else
            {
                var target = (pending ?? _windowTarget)?.Read();
                CheckWindowApply(target, keepSession);
                canvas = _storage.LaunchCanvas(target);
            }
        }
        _storage.RequireAdmission(ReplayCacheLocations.Current(next, DataDirectory), next.OutputDirectory, next, canvas);
        return canvas;
    }

    void StartEngine(bool explicitStorageResume = false)
    {
        var Dispatch = _owner.NextGeneration();
        EngineCapabilityContext = Guid.NewGuid().ToString("N");
        _indexedDisplay.Invalidate();
        _monitorBinding = MonitorReplayBinding.ForSelection(Config, _monitorBinding);
        // An engine restart, pause or repair does not authorize another window.
        if (Config.CaptureMode == "window" && !_synthetic)
        {
            _windowTarget ??= new WindowCaptureTarget(Config);
        }
        var hold = _storage.Hold;
        if (!explicitStorageResume && hold.Held)
        {
            Paused = true;
        }
        if (ProfileStatus.ActivationRequired || Paused)
        {
            _engine = null;
            Paused = true;
            Ready = false;
            Phase = CapturePhase.Paused;
            State = hold.Held ? "Storage safety hold: " + hold.Reason :
                ProfileStatus.ActivationRequired ? ProfileStatus.Message : "Paused";
            Changed?.Invoke();
            return;
        }
        try
        {
            PrepareWindowPlayback(Config);
            CheckAdmission(Config);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or OverflowException)
        {
            _storage.StopForStorageFailure(error.Message);
            Paused = true;
            Ready = false;
            Phase = CapturePhase.Paused;
            State = "Storage safety hold: " + error.Message;
            Changed?.Invoke();
            return;
        }
        _engine = new ReplayEngine(Config, DataDirectory, Paused, _synthetic,
            _windowTarget == null ? null : _windowTarget.Read,
            _storage, explicitStorageResume, _closed, Microphone, _monitorBinding);
        var current = _engine;
        current.StorageWarning += reason => Dispatch(() =>
        {
            if (!_storageWarningPresented)
            {
                Notification?.Invoke(new("Replay storage is low", reason, NotificationKind.Warning, 6000));
            }
            _storageWarningPresented = true;
        });
        current.CaptureStatusChanged += () => Dispatch(() => PresentCaptureStatus(current.ReadForPresentation()));
        PresentCaptureStatus(current.ReadForPresentation());
        _engine.SaveQueued += () => Dispatch(_notices.SaveQueued);
        _engine.SaveStarted += () => Dispatch(_notices.SaveStarted);
        _engine.SaveRejected += (message, success) =>
        {
            Dispatch(() =>
            {
                _notices.SaveFinished(message, success);
                ReportReplayOutcome(message, success, null, "Rejected");
            });
        };
        _engine.SaveCompleted += result =>
        {
            var savedMetrics = new RecorderMetrics
            {
                ReplaySaveState = result.State ??
                (result.Succeeded ? "Saved" : "Failed")
            };
            result.WriteInterval(savedMetrics);
            string message = result.Succeeded ? result.File : result.Error;
            string detail = result.State is "Skipped" or "Canceled" && result.Request != null
                ? $"{message} · requested at {result.Request.RequestedUtc.ToLocalTime():HH:mm:ss.fff}" : message;
            // The interval and gap belong to the accepted request, even after its engine retires.
            _owner.PostAcceptedOutcome(() =>
            {
                try
                {
                    _notices.SaveFinished(detail, result.Succeeded, savedMetrics, result.Request?.RequestId);
                }
                finally
                {
                    ReportReplayOutcome(message, result.Succeeded, result.Request, savedMetrics.ReplaySaveState);
                }
            });
        };
    }
    void PresentCaptureStatus(CaptureStatus status)
        => PresentCaptureStatus(status, Metrics, _engine?.StorageHeld == true, _engine?.Paused ?? Paused);
    internal void PresentCaptureStatus(CaptureStatus status, RecorderMetrics metrics, bool storageHeld,
        bool capturePaused)
    {
        // A complete retry can occur between polls. Protect the new warning
        // even if the previous one had exactly the same phase and message.
        bool newRecovery = !capturePaused && !storageHeld && status.Phase == CapturePhase.Recovering &&
            status.RecoveryWarningId.HasValue && status.RecoveryWarningId != RecoveryWarningId;
        // A worker status read can already have presented this same
        // interruption before the queued owner callback reached us.
        bool earlier = status.EarlierLoss is { } loss && loss.WarningId != RecoveryWarningId;
        if (_screenshot != null && !capturePaused && !storageHeld && (newRecovery || earlier || status.NewTargetLoss ||
            status.Phase != Phase && RecorderNotifications.TargetHeading(status.Phase) != null))
        {
            _screenshot.Cancel();
        }
        State = status.Ready && !_shortcuts.SaveRegistered ? "Buffering · save shortcut unavailable" : status.Message;
        Phase = status.Phase;
        Ready = status.Ready;
        RecoveryWarningId = storageHeld ? null : status.RecoveryWarningId;
        if (metrics.ReplayStorageSafetyWarning && !_storageWarningPresented)
        {
            Notification?.Invoke(new("Replay storage is low", "Unreserved replay storage is below five decimal GB.",
                NotificationKind.Warning, 6000));
        }
        _storageWarningPresented = metrics.ReplayStorageSafetyWarning;
        if (storageHeld)
        {
            // An automatic storage pause can bypass the Pause command.
            // Retire queued advice once, even if Resume precedes the next poll.
            if (capturePaused && !Paused)
            {
                _notices.ResetConfirmation();
            }
            // The previous guard remains durable until the replacement arms.
            // Preserve the engine's explicit Resume intent during that interval;
            // otherwise a later Pause is skipped as already satisfied.
            Paused = capturePaused;
            Ready = false;
            Phase = CapturePhase.Paused;
            State = "Storage safety hold: " + metrics.ReplayStorageSafetyReason;
            if (!_storageHoldPresented)
            {
                Notification?.Invoke(new("Replay recording paused for storage", metrics.ReplayStorageSafetyReason,
                    NotificationKind.Warning, 0));
            }
            _storageHoldPresented = true;
        }
        else
        {
            _storageHoldPresented = false;
        }
        if (earlier && !Paused && !storageHeld)
        {
            _notices.ReportInterruption(status.EarlierLoss);
        }
        _notices.CaptureChanged(status.Phase, status.Message, Ready, Paused, Config, _shortcuts.SaveRegistered,
            newRecovery: newRecovery, newTargetLoss: status.NewTargetLoss && !storageHeld);
        Changed?.Invoke();
    }
    public void SampleForeground() => _foreground.Sample();
    public void SaveReplay()
    {
        if (Applying || _disposed)
        {
            return;
        }
        if (_engine == null)
        {
            var (reason, profileIssue) = InactiveSaveRejection();
            if (profileIssue)
            {
                // ShortcutAction already presents profile correction instructions.
                throw new InvalidOperationException(reason);
            }
            _notices.SaveFinished(reason, false);
            return;
        }
        SubmitReplay(Stopwatch.GetTimestamp());
    }

    (string Reason, bool ProfileIssue) InactiveSaveRejection()
    {
        if (_storage.Hold.Held)
        {
            return (ReplayRejections.StorageHold, false);
        }
        if (ProfileStatus.ActivationRequired || ProfileStatus.RequiresCorrection || !ProfileStatus.CanWrite)
        {
            return (ProfileStatus.Message, true);
        }
        return (Paused ? ReplayRejections.PausedEmpty : "The recorder is unavailable.", false);
    }

    void ReportReplayOutcome(string message, bool success, ReplayRequestInfo request, string state)
    {
        ReplayOutcome?.Invoke(message, success, request, state);
        Saved?.Invoke(message, success);
        Changed?.Invoke();
    }

    internal SaveSubmission SubmitReplay(long triggerQpc)
    {
        if (Applying || _disposed)
        {
            return new("Wait for the current recorder operation.", null);
        }
        if (_engine == null)
        {
            return new(InactiveSaveRejection().Reason, null);
        }
        return _engine.SubmitSave(triggerQpc, Config.CaptureMode == "window" ? ApplicationName : _foreground.Sample());
    }
    // Older window profiles may not have a selected ID yet. Resolve it once
    // before comparing endpoint hashes. Never replace an existing choice.
    void PrepareWindowPlayback(Settings settings)
    {
        if (settings.CaptureMode == "window" && !_synthetic && _closed == null)
        {
            LoopbackAudio.PreselectPlayback(settings);
        }
    }

    public void Pause(bool value)
    {
        if (_virtualMicrophone && !value)
        {
            throw new InvalidOperationException("Virtual input cannot start capture.");
        }
        if (Applying || _disposed)
        {
            return;
        }
        bool held = _storage.Hold.Held;
        var canvas = WindowCanvas.FullHd;
        if (!value && (Paused || held))
        {
            if (Saving || ScreenshotInProgress)
            {
                throw new IOException("Wait for the accepted replay or screenshot to finish saving.");
            }
            _engine?.RequireResumeReady();
            PrepareWindowPlayback(Config);
            canvas = CheckAdmission(Config);
        }
        if (!value && held)
        {
            if (_engine != null)
            {
                _engine.RequireStorageResume();
            }
            else
            {
                _storage.RequireResume(ReplayCacheLocations.Current(Config, DataDirectory), Config.OutputDirectory,
                    ReplayPlaybackKey.From(Config, canvas), Config.CaptureMode == "window");
            }
        }
        if (value)
        {
            _savedPauseIntent = true;
        }
        if (Paused == value && !held)
        {
            return;
        }
        if (!value && ProfileStatus.ActivationRequired)
        {
            if (!ProfileStatus.CanWrite || ProfileStatus.RequiresCorrection)
            {
                throw new InvalidOperationException(ProfileStatus.Message);
            }
            if (!_synthetic && _closed == null)
            {
                LoopbackAudio.PreselectPlayback(Config);
            }
            Microphone?.Refresh();
            Microphone?.State.Choice.Store(Config);
            try
            {
                _profile.Commit(Config, paused: false, userStopped: false, activationRequired: false);
            }
            catch
            {
                _profile = LoadProfile();
                State = ProfileStatus.Message;
                Changed?.Invoke();
                throw;
            }
            Config = _profile.Settings;
            Paused = false;
            StartEngine(held);
        }
        else
        {
            if (_engine == null && !value)
            {
                Paused = false;
                StartEngine(held);
            }
            else
            {
                // Resume can still reject if an export was admitted during
                // the storage check. Keep the actual paused state on failure.
                _engine?.Pause(value);
                Paused = _engine?.Paused ?? value;
            }
        }
        if (!value && Paused)
        {
            // The final admission can fail after the preflight. Keep the saved intent and explain the refusal.
            throw new IOException(State);
        }
        _savedPauseIntent = value;
        if (_engine != null)
        {
            PresentCaptureStatus(_engine.ReadForPresentation());
        }
        else
        {
            Changed?.Invoke();
        }
        _notices.PauseChanged(value);
    }
    public void Restart() => Restart(environmentChange: false);
    void Restart(bool environmentChange)
    {
        _indexedDisplay.Invalidate();
        if (Applying || _disposed)
        {
            return;
        }
        if (_engine == null)
        {
            return;
        }
        if (!environmentChange)
        {
            _notices.ResetConfirmation();
        }
        _engine.Restart(environmentChange);
        PresentCaptureStatus(_engine.ReadForPresentation());
    }
    internal void PersistState(bool userStopped)
    {
        if (!ProfileStatus.ActivationRequired)
        {
            _profile.PersistState(_savedPauseIntent, userStopped || Paused && _profile.State.UserStopped);
        }
    }
    internal static bool RequiresPlaybackCheck(Settings current, Settings next) =>
        next.CaptureMode != current.CaptureMode || next.ReplayMinutes != current.ReplayMinutes
        || next.SystemAudio != current.SystemAudio || next.AppliedAudioLayout != current.AppliedAudioLayout
        || next.SystemAudio && next.PlaybackEndpointId != current.PlaybackEndpointId;
    const string PausedHistoryMessage =
        "Save the paused replay if needed, then resume replay or exit before replacing the recording session.";

    internal static bool KeepsSession(Settings current, Settings next) =>
        Settings.StoredFields.All(field => field.Name is
            nameof(Settings.OnlyNewFootage) or nameof(Settings.OutputDirectory) or nameof(Settings.PlaybackEndpointName)
            or nameof(Settings.SaveKey) or nameof(Settings.SaveModifiers) or nameof(Settings.OverlayKey)
            or nameof(Settings.OverlayModifiers) or nameof(Settings.ScreenshotKey) or
                nameof(Settings.ScreenshotModifiers)
            or nameof(Settings.ScreenshotDirectory) || Equals(field.GetValue(current), field.GetValue(next)));

    internal static void CheckWindowApply(WindowTargetSnapshot target, bool keepSession)
    {
        // The current producer fits a resize into its original canvas.
        // Its next launch must still validate the new client area.
        if (!keepSession)
        {
            WindowReplayProfile.RequireSize(target);
        }
    }

    public async Task ApplyAsync(Settings next, bool startup, WindowSelection selection = null)
    {
        if (Applying || _disposed)
        {
            throw new InvalidOperationException("Wait for the current settings change.");
        }
        if (ScreenshotInProgress)
        {
            throw new InvalidOperationException("Wait for the screenshot to finish saving.");
        }
        if (!ProfileStatus.CanWrite)
        {
            throw new InvalidOperationException(ProfileStatus.Message);
        }
        // A stale settings draft cannot change microphone consent.
        MicrophoneChoice.From(Config, ProfileStatus.RequiresCorrection).Store(next);
        next.Validate();
        if (selection == null && !ProfileStatus.ActivationRequired && !ProfileStatus.RequiresCorrection &&
            startup == WindowsStartup.Enabled
            && Settings.StoredFields.Where(f => f.Name is not (nameof(Settings.OnlyNewFootage) or
                nameof(Settings.OutputDirectory) or nameof(Settings.PlaybackEndpointName)))
                .All(f => Equals(f.GetValue(Config), f.GetValue(next))))
        {
            if (Config.OutputDirectory != next.OutputDirectory && !Paused)
            {
                CheckAdmission(next, keepSession: true);
            }
            next.AdditionalPreferences = new(Config.AdditionalPreferences);
            next.Save(_settingsPath);
            _engine?.SetSavePreferences(next);
            Config = next;
            _profile = LoadProfile();
            Changed?.Invoke();
            return;
        }
        if (Saving)
        {
            throw new InvalidOperationException("Wait for accepted replays before applying capture settings.");
        }
        bool pausedHistory = _engine?.HasPausedHistory == true;
        bool keepSession = _engine != null && selection == null && !ProfileStatus.ActivationRequired &&
            !ProfileStatus.RequiresCorrection && KeepsSession(Config, next);
        if (pausedHistory && !keepSession)
        {
            throw new InvalidOperationException(PausedHistoryMessage);
        }
        using var cacheSelection = ReplayCacheLocations.PinSelection(next);
        if (next.ReplayCacheBudgetBytes < Config.ReplayCacheBudgetBytes ||
            !string.Equals(ReplayCacheLocations.Current(next, DataDirectory),
            ReplayCacheLocations.Current(Config, DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            ValidateBudgetReduction(next.ReplayCacheBudgetBytes, next);
        }
        var pendingTarget = selection == null ? null : new WindowCaptureTarget(next, selection);
        try
        {
            if (!Paused)
            {
                PrepareWindowPlayback(next);
                var canvas = CheckAdmission(next, pendingTarget, keepSession);
                if (!_synthetic && _closed == null && RequiresPlaybackCheck(Config, next))
                {
                    var state = _engine?.PlaybackChangeState ?? default;
                    _storage.RequirePlaybackChange(state.Active, next, state.WaitingForWindow, canvas);
                }
            }
            // Reject an untrusted engine before changing shortcuts or stopping capture.
            if (!pausedHistory)
            {
                MediaDependency.ResolveExecutable();
            }
        }
        catch
        {
            pendingTarget?.Dispose();
            throw;
        }
        try
        {
            _shortcuts.Register(next);
        }
        catch
        {
            pendingTarget?.Dispose();
            Register(Config);
            throw;
        }
        Applying = true;
        try
        {
            Changed?.Invoke();
            bool previousStartup = WindowsStartup.Enabled;
            // Stop the old capture before replacing it, preserving the pause state.
            if (!keepSession)
            {
                await RetireEngineAsync();
            }
            // Input access can be revoked while the old producer drains. Use
            // the worker's latest choice for both the commit and any rollback.
            Microphone?.Refresh();
            Microphone?.State.Choice.Store(Config);
            MicrophoneChoice.From(Config, ProfileStatus.RequiresCorrection).Store(next);
            bool settingsCommitted = false;
            try
            {
                // Current UI editors know represented fields only. Preserve opaque future
                // preferences/device identities rather than dropping them on correction.
                next.AdditionalPreferences = new(_profile.Settings.AdditionalPreferences);
                ReplayCacheLocations.PreservePrevious(next, Config, DataDirectory);
                if (ProfileStatus.ActivationRequired)
                {
                    _profile.Commit(next, paused: _profile.State.Paused, userStopped: _profile.State.UserStopped,
                        activationRequired: true);
                }
                else
                {
                    next.Save(_settingsPath);
                }
                settingsCommitted = true;
                if (_customStartupWriter || startup != previousStartup)
                {
                    _startupWriter(startup);
                }
                var committed = LoadProfile();
                if (pendingTarget != null || Config.CaptureMode != next.CaptureMode ||
                    Config.WindowExecutable != next.WindowExecutable || Config.WindowClass != next.WindowClass)
                {
                    _windowTarget?.Dispose();
                    _windowTarget = pendingTarget;
                    TargetSelection = Guid.NewGuid();
                    _notices.ResetConfirmation();
                    pendingTarget = null;
                }
                Config = next;
                _profile = committed;
                if (keepSession)
                {
                    _engine.SetSavePreferences(next);
                }
            }
            catch
            {
                // A startup-write failure must not leave disk and live configuration different.
                _profile = LoadProfile();
                // A failed pre-commit check must not rewrite the original profile
                // using salvaged/defaulted in-memory values as a "rollback".
                if (settingsCommitted && ProfileStatus.CanWrite)
                {
                    Config.Save(_settingsPath);
                }
                if (WindowsStartup.Enabled != previousStartup)
                {
                    _startupWriter(previousStartup);
                }
                throw;
            }
            finally
            {
                if (!keepSession)
                {
                    StartEngine();
                }
            }
        }
        finally
        {
            pendingTarget?.Dispose();
            Applying = false;
            Register(Config);
            Changed?.Invoke();
        }
    }
    void ValidateBudgetReduction(long proposedBudgetBytes, Settings next)
    {
        try
        {
            if (_engine != null)
            {
                _engine.ValidateReplayCacheBudget(proposedBudgetBytes);
            }
            // Opaque history is worker-owned; a client supplies only the newly
            // selected represented folder, never extra roots to inspect.
            using var retained = new ReplayCache(retainedDirectories: ReplayCacheLocations.Roots(Config,
                DataDirectory).Append(ReplayCacheLocations.Current(next, DataDirectory)));
            retained.ValidateBudget(proposedBudgetBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or OverflowException)
        {
            throw new IOException("Replay-cache budget reduction could not be validated: " + ex.Message, ex);
        }
    }
    public async Task RepairMediaAsync()
    {
        if (Applying || _disposed || Saving || ScreenshotInProgress)
        {
            throw new InvalidOperationException("Wait for settings or saving to finish before repairing the recording engine.");
        }
        if (_engine?.HasPausedHistory == true)
        {
            throw new InvalidOperationException(PausedHistoryMessage);
        }
        var retained = _engine?.HoldInterruptedReplayForRepair() == true ? _engine : null;
        Applying = true;
        try
        {
            Ready = false;
            Phase = CapturePhase.Recovering;
            RecoveryWarningId = null;
            State = "Repairing recording engine…";
            Changed?.Invoke();
            if (retained == null)
            {
                await RetireEngineAsync();
            }
            try
            {
                if (await Task.Run(_repairMedia) != 0)
                {
                    throw new IOException("Recording engine repair failed. Check the connection and retry. Details are in media-install-error.txt.");
                }
                MediaDependency.ResolveExecutable();
                if (retained != null)
                {
                    RecoveryWarningId = Guid.NewGuid();
                    State = "Recording engine repaired. Checking the original capture source…";
                    return;
                }
                Phase = Paused ? CapturePhase.Paused : CapturePhase.Starting;
                State = Paused ? "Paused" : "Starting replay buffer…";
            }
            catch (Exception ex)
            {
                Phase = CapturePhase.Recovering;
                RecoveryWarningId = Guid.NewGuid();
                State = ex.Message;
                throw;
            }
            finally
            {
                if (retained == null)
                {
                    StartEngine();
                }
                else
                {
                    // Invalidate any capability probe that began before repair.
                    EngineCapabilityContext = Guid.NewGuid().ToString("N");
                }
            }
        }
        finally
        {
            retained?.EndRepair();
            Applying = false;
            Changed?.Invoke();
        }
    }
    public async Task<RecordingEngineCapabilities> ProbeMediaAsync()
    {
        if (Applying || _disposed)
        {
            throw new InvalidOperationException("Wait for the current recording engine operation.");
        }
        string current = EngineCapabilityContext;
        var receipt = await Task.Run(EncoderCapabilities.ProbeManaged);
        if (_disposed || Applying || current != EngineCapabilityContext)
        {
            throw new IOException("Recording engine changed during the check. Check again.");
        }
        return receipt;
    }
    public async void TakeScreenshot()
    {
        if (_disposed || ScreenshotInProgress || Applying)
        {
            return;
        }
        if (_screenshot != null)
        {
            Notification?.Invoke(new("Screenshot not saved", "Wait for the previous request to finish.",
                NotificationKind.Warning, 6000));
            return;
        }
        if (ProfileStatus.ActivationRequired)
        {
            Notification?.Invoke(new("Recording profile needs attention", ProfileStatus.Message,
                NotificationKind.Warning, 6000));
            return;
        }

        // A hotkey can arrive after the worker queued the warning but before
        // the UI polled it. Protect its first two seconds from either hide path.
        if (!Paused && _notices.ProtectsWarning(Stopwatch.GetTimestamp()))
        {
            Notification?.Invoke(new("Screenshot not saved", "Recording was interrupted. Try again in a moment.",
                NotificationKind.Warning, 6000));
            return;
        }

        using var interruption = new CancellationTokenSource();
        _screenshot = interruption;
        var token = interruption.Token;
        try
        {
            PreparingScreenshot?.Invoke();
            Changed?.Invoke();
            int display = Config.DisplayIndex;
            string folder = Config.ScreenshotDirectory;
            // A paused compatible profile still supports screenshots without
            // constructing a replay engine or clearing its retained inputs.
            bool window = Config.CaptureMode == "window";
            var selected = window ? _windowTarget?.ReadForScreenshot() : null;
            MonitorScreenshot? monitor = null;
            if (!window && display < 0 && (_captureScreenshot == null || _closed?.ReadPrimary != null))
            {
                if (_monitorBinding == null)
                {
                    throw new IOException("The selected display is unavailable. No screenshot was saved.");
                }
                monitor = _monitorBinding.PrepareScreenshot(_closed?.ReadPrimary);
                display = monitor.Value.Output;
            }
            if (PrepareRemoteScreenshot != null)
            {
                // Only the worker can tell whether a late acknowledgement
                // is distinguishable from the next operation.
                await PrepareRemoteScreenshot(token);
            }
            await Task.Delay(150, token);
            token.ThrowIfCancellationRequested();
            _readingScreenshot = true;
            string file = await Task.Run(() =>
            {
                if (!window)
                {
                    if (monitor is { } target && !target.StillSelected())
                    {
                        throw new IOException("The selected display changed. No screenshot was saved.");
                    }
                    return _captureScreenshot != null
                        ? _captureScreenshot(display, folder)
                        : ScreenshotCapture.Capture(display, folder, token, monitor?.StillSelected);
                }
                var verified = _windowTarget?.ReadForScreenshot();
                if (!ScreenshotCapture.SameTarget(selected, verified))
                {
                    string reason = selected is { Available: false } ? selected.Reason
                        : verified is { Available: false } ? verified.Reason : "The selected window changed.";
                    throw new IOException("No screenshot was saved. " + reason);
                }
                string source = CaptureSession.WindowVideoSource(verified, 1)
                    .Replace(":capture_cursor=1", ":capture_cursor=0");
                return ScreenshotCapture.CaptureSource(source, folder, true,
                    () => !_disposed && ScreenshotCapture.SameTarget(verified, _windowTarget?.ReadForScreenshot()),
                    token);
            }, token);
            if (!_disposed)
            {
                LastScreenshot = file;
                Notification?.Invoke(new("Screenshot saved", Path.GetFileName(file), NotificationKind.Success, 4000));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_disposed)
            {
                Notification?.Invoke(new("Screenshot not saved", "The recording source was interrupted.",
                    NotificationKind.Warning, 6000));
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex.ToString());
            if (!_disposed)
            {
                Notification?.Invoke(new("Screenshot not saved", ex.Message, NotificationKind.Warning, 6000));
            }
        }
        finally
        {
            _readingScreenshot = false;
            _screenshot = null;
            if (!_disposed)
            {
                Changed?.Invoke();
            }
        }
    }

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _owner.Dispose();
        Microphone?.Stop();
        _shortcuts.Dispose();
        _foreground.Dispose();
        _engine?.Dispose();
        _storage.Dispose();
        _windowTarget?.Dispose();
    }
    public Task StopAsync()
    {
        if (!_disposed && (Applying || Saving || ScreenshotInProgress))
        {
            throw new InvalidOperationException("Wait for settings, replay or screenshot saving to finish before quitting.");
        }
        Dispose();
        return Task.CompletedTask;
    }
}

internal sealed class StartupRegistration(Func<bool> read, Action<bool> write)
{
    internal bool Enabled => !RecorderHost.Development && read();

    internal void SetEnabled(bool enabled)
    {
        if (RecorderHost.Development)
        {
            throw new InvalidOperationException("Windows startup is unavailable in development.");
        }
        write(enabled);
    }
}

internal static class WindowsStartup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static readonly StartupRegistration s_registration = new(ReadRegistry, WriteRegistry);

    public static bool Enabled => s_registration.Enabled;
    public static void SetEnabled(bool enabled) => s_registration.SetEnabled(enabled);

    static bool ReadRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue("F10Recorder") != null;
        }
        catch (System.Security.SecurityException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    static void WriteRegistry(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key);
        if (enabled)
        {
            key.SetValue("F10Recorder", CaptureSession.Quote(Environment.ProcessPath), RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue("F10Recorder", false);
        }
    }
}
