namespace F10Recorder;

internal sealed class WorkerRecorder : IWindowsRecorder
{
    readonly Action<Action> _post;
    readonly HotkeyWindow _uiControl;
    readonly CancellationTokenSource _lifetime = new();
    readonly HashSet<string> _retiredInstances = [];
    readonly Func<WorkerRequest, Task<WorkerReply>> _send;
    readonly Queue<WorkerRequest> _submissions = new();
    WorkerStatus _status;
    long _sequence;
    long _capabilityRevision;
    bool _disposed, _stopping, _applying;
    bool _modeKnown = true;
    volatile string _awaitingSourcePoll;
    string _pendingApply, _applyInstance;
    public WorkerRecorder(string data, Action<Action> dispatch, bool paused, string controlTitle)
    {
        DataDirectory = WorkerIdentity.DataPath(data);
        _post = dispatch;
        var reply = WorkerProtocol.EnsureWorker(DataDirectory, paused);
        _status = reply.Status ?? throw new IOException(reply.Error ?? "Recorder did not return status.");
        _sequence = _status.Sequence;
        _uiControl = new HotkeyWindow(controlTitle + ".UI");
        _uiControl.CommandRequested += command =>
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
        };
        _ = Poll();
    }
    // Headless transport checks exercise the production acknowledgement policy
    // without constructing native windows or starting a worker.
    internal WorkerRecorder(WorkerStatus initial, Func<WorkerRequest, Task<WorkerReply>> transport,
        string dataDirectory = null, Action<Action> dispatch = null)
    {
        _status = initial;
        _send = transport;
        _post = dispatch ?? (action => action());
        DataDirectory = dataDirectory ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F10Recorder");
    }
    public Settings Config => _status.Config;
    internal BuildIdentity Build => _status.Phase == CapturePhase.Reconnecting ? null : _status.Build;
    public string NotificationDisplayName => _status.NotificationDisplayName;
    internal MicrophoneState Microphone => _status.Microphone;
    internal MicrophoneDevice[] MicrophoneDevices => _status.MicrophoneDevices;
    internal string MicrophoneError => _status.MicrophoneError;
    internal MicrophoneShortcutStatus MicrophoneShortcut => _status.MicrophoneShortcut;
    internal async Task SetMicrophoneAsync(MicrophoneCommand request)
    {
        if (request == null || _disposed || _stopping || Applying || _status.Stopping || Microphone == null ||
            Microphone.Revision != request.Expected ||
                _status.Phase is CapturePhase.Unknown or CapturePhase.Reconnecting)
        {
            throw new InvalidOperationException("Refresh microphone status before changing it.");
        }
        var id = Microphone.Choice.Id;
        var expected = request.TargetMode ?? throw new InvalidOperationException("Unknown microphone action.");
        await Command(new WorkerRequest
        {
            Command = "microphone",
            Microphone = request,
            MicrophoneIssued = System.Diagnostics.Stopwatch.GetTimestamp()
        });
        if (Microphone == null || Microphone.Revision.Session != request.Expected.Session ||
            Microphone.Revision.Number <= request.Expected.Number || Microphone.Choice.Id != id ||
            Microphone.Choice.Mode != expected || expected == "enabled" && !Microphone.Audible)
        {
            throw new InvalidOperationException("The microphone change was not confirmed.");
        }
    }
    public ProfileStatus ProfileStatus => _status.ProfileStatus;
    public string DataDirectory
    {
        get;
    }
    public bool Paused => _status.Paused;
    public bool Ready => _status.Ready;
    public CapturePhase Phase => _status.Phase;
    public Guid? RecoveryWarningId => _status.RecoveryWarningId;
    // A busy worker with no request rows has not demonstrated queue support.
    public bool CanSave => _status.CanSave && (!_status.Saving || _status.ReplayRequests is { Length: > 0 });
    public bool Saving => _status.Saving;
    public ReplayRequestStatus[] ReplayRequests => _status.ReplayRequests ?? [];
    public Task CancelReplayAsync(Guid id)
    {
        if (_disposed || _stopping)
        {
            throw new InvalidOperationException("The recorder is stopping.");
        }
        return Command(new WorkerRequest { Command = "cancelReplay", ReplayRequestId = id });
    }
    public bool Applying => _applying || _status.Applying;
    internal bool SourceStatusPending => _awaitingSourcePoll != null;
    public bool CaptureModeKnown => _modeKnown && !Applying;
    public bool ScreenshotInProgress => _status.ScreenshotInProgress;
    public string LastScreenshot => _status.LastScreenshot;
    public string State => _status.State;
    public bool SaveRegistered => _status.SaveRegistered;
    public bool OverlayRegistered => _status.OverlayRegistered;
    public bool ScreenshotRegistered => _status.ScreenshotRegistered;
    public string ApplicationName => _status.ApplicationName;
    public Guid WarningScope => _status.WarningScope;
    public Guid TargetSelection => _status.TargetSelection;
    public int CaptureProcessId => _status.Metrics?.CaptureProcessId ?? 0;
    public RecorderMetrics Metrics => _status.Metrics;
    public string EngineCapabilityContext => _status.Instance + ":" + _status.EngineCapabilityContext;
    public event Action Changed, OpenSettingsRequested, OverlayRequested, QuitRequested, PreparingScreenshot;
    internal event Action<DevelopmentExit> DevelopmentQuitRequested;
    public event Action<RecorderNotice> Notification;
    public event Action<string, bool> Saved;
    internal void Update(WorkerStatus next, string polledAfterApply = null)
    {
        if (_disposed || next == null)
        {
            return;
        }
        if (_retiredInstances.Contains(next.Instance))
        {
            return;
        }
        bool newer = next.Instance != _status.Instance || next.Revision > _status.Revision;
        string previousContext = EngineCapabilityContext;
        if (next.Instance != _status.Instance)
        {
            _retiredInstances.Add(_status.Instance);
            _status = next;
            _sequence = next.Sequence;
        }
        else if (next.Revision >= _status.Revision)
        {
            _status = next;
        }
        else
        {
            return;
        }
        if (previousContext != EngineCapabilityContext || _status.Applying ||
            _status.Phase is CapturePhase.Recovering or CapturePhase.Reconnecting or CapturePhase.Unknown)
        {
            _capabilityRevision++;
        }
        if (!_status.Applying && _pendingApply != null &&
            (_status.CompletedApply == _pendingApply || _status.Instance != _applyInstance))
        {
            _modeKnown = true;
            _pendingApply = null;
        }
        if (_pendingApply == null)
        {
            _modeKnown = !_status.Applying;
        }
        // A poll started after an unconfirmed command can identify the
        // current source even if the command never reached this worker.
        // Only a matching completion or a new worker releases exclusion.
        if (_pendingApply == null || newer && polledAfterApply == _pendingApply)
        {
            _awaitingSourcePoll = null;
        }
        foreach (var item in next.Events)
        {
            if (item.Sequence <= _sequence)
            {
                continue;
            }
            _sequence = item.Sequence;
            switch (item.Kind)
            {
                case "settings":
                    OpenSettingsRequested?.Invoke();
                    break;
                case "overlay":
                    OverlayRequested?.Invoke();
                    break;
                case "quit":
                    QuitRequested?.Invoke();
                    break;
                case "developmentQuit":
                    if (_status.Development && _status.Paused && !_status.Saving && !_status.Applying &&
                        item.Exit?.IsCurrent(_status.Instance, Environment.ProcessId) == true)
                    {
                        DevelopmentQuitRequested?.Invoke(item.Exit);
                    }
                    break;
                case "prepareScreenshot":
                    _ = PrepareScreenshotAsync(item);
                    break;
                case "notification":
                    Notification?.Invoke(item.ToNotice());
                    break;
                case "saved":
                    Saved?.Invoke(item.Message, item.Success);
                    break;
            }
        }
        Changed?.Invoke();
    }
    internal bool CorrelatedScreenshots => _status.CorrelatedScreenshots;
    internal Func<Task<bool>> WaitForNoticeExit
    {
        get; set;
    }
    long _preparingSequence;

    // The remote worker already times out after three seconds. If the presenter
    // has not exited, withhold acknowledgement and let the screenshot fail.
    async Task PrepareScreenshotAsync(WorkerEvent item)
    {
        // The worker can cancel on source loss before the UI polls the
        // request. Leave the replacement warning and its presenter alone.
        if (!ScreenshotInProgress)
        {
            return;
        }
        _preparingSequence = item.Sequence;
        string instance = _status.Instance;
        try
        {
            PreparingScreenshot?.Invoke();
            if (WaitForNoticeExit != null)
            {
                bool exited = await WaitForNoticeExit().WaitAsync(TimeSpan.FromMilliseconds(1500), _lifetime.Token);
                if (!exited)
                {
                    return;
                }
                if (_disposed || instance != _status.Instance || !ScreenshotInProgress ||
                    (CorrelatedScreenshots && string.IsNullOrEmpty(item.Message)) ||
                    _preparingSequence != item.Sequence || item.CreatedQpc <= 0 ||
                    System.Diagnostics.Stopwatch.GetElapsedTime(item.CreatedQpc) >= TimeSpan.FromSeconds(2))
                {
                    return;
                }
            }
            if (!_disposed && !_stopping)
            {
                await Command(new WorkerRequest { Command = "screenshotPrepared", OperationId = item.Message });
            }
        }
        catch (OperationCanceledException) when (_disposed)
        {
            // The UI no longer owns this request. Leave the worker timeout in charge.
        }
        catch (Exception error)
        {
            string message = $"Screenshot preparation failed ({error.GetType().Name}).";
            await Task.Run(() => Log.Write(message)).ConfigureAwait(false);
        }
    }
    async Task Poll()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            try
            {
                string afterApply = _awaitingSourcePoll;
                var reply = await WorkerProtocol.CallAsync(DataDirectory,
                    new WorkerRequest { AttachUi = true, AfterEvent = _sequence }, _lifetime.Token).ConfigureAwait(false);
                _post(() => Update(reply.Status, afterApply));
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                if (_lifetime.IsCancellationRequested)
                {
                    break;
                }
                Log.Write("Recorder connection unavailable: " + ex.Message);
                _post(() => ConnectionLost(ex));
                if (ex is WorkerProtocolMismatchException)
                {
                    break;
                }
                if (!_stopping && WorkerProtocol.WasStopped(DataDirectory))
                {
                    _stopping = true;
                    _post(() => QuitRequested?.Invoke());
                    break;
                }
                if (!_stopping)
                {
                    try
                    {
                        Reconnect(() => WorkerProtocol.EnsureWorker(DataDirectory, Paused));
                    }
                    catch (Exception retry)
                    {
                        Log.Write("Recorder reconnect failed: " + retry.Message);
                    }
                }
            }
            try
            {
                await Task.Delay(250, _lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal void ConnectionLost(Exception error)
    {
        if (_disposed)
        {
            return;
        }
        _capabilityRevision++;
        _modeKnown = false;
        _status.Ready = false;
        _status.CanSave = false;
        _status.Phase = CapturePhase.Reconnecting;
        _status.State = "Recorder unavailable · reconnecting…";
        if (error is WorkerProtocolMismatchException)
        {
            _status.State = error.Message;
            Notification?.Invoke(new("Recorder build mismatch", error.Message, NotificationKind.Warning, 6000));
        }
        Changed?.Invoke();
    }

    internal void Reconnect(Func<WorkerReply> ensureWorker)
    {
        // This is a new status request. Apply can finish while connecting
        // or while its reply waits for the UI thread.
        string afterApply = _awaitingSourcePoll;
        var reply = ensureWorker();
        _post(() => Update(reply.Status, afterApply));
    }

    internal event Action<WorkerReply> ReplayAdmission;

    async Task Command(WorkerRequest request)
    {
        var reply = await (_send == null ? WorkerProtocol.SendAsync(DataDirectory, request, _lifetime.Token) :
            _send(request));
        Update(reply.Status);
        if (reply.Error != null)
        {
            throw new InvalidOperationException(reply.Error);
        }
        if (request.Command == "save")
        {
            ReplayAdmission?.Invoke(reply);
        }
        if (request.Command == "save" && reply.ReplayAccepted == false)
        {
            throw new InvalidOperationException(reply.ReplayRejection ?? "Replay request was not accepted.");
        }
    }
    async void Fire(string command, bool value = false)
    {
        if (_disposed || _stopping)
        {
            return;
        }
        try
        {
            await Command(new WorkerRequest { Command = command, Value = value });
        }
        catch (Exception ex)
        {
            ReportCommandFailure(ex);
        }
    }

    void ReportCommandFailure(Exception error)
    {
        if (!_disposed)
        {
            Notification?.Invoke(new("Recorder command failed", error.Message, NotificationKind.Warning, 6000));
        }
        Log.Write(error.ToString());
    }
    public void SampleForeground()
    {
    }
    // The UI thread owns this queue. Only wait for admission, never for export.
    // Separate concurrent pipe connections could let a later press take the last slot.
    public void SaveReplay()
    {
        if (Applying || _disposed || _stopping)
        {
            return;
        }
        if (_submissions.Count >= 3)
        {
            Notification?.Invoke(new("Replay not saved", "Three replay requests are awaiting confirmation.",
                NotificationKind.Warning, 6000));
            return;
        }
        _submissions.Enqueue(new WorkerRequest { Command = "save" }.ForDispatch());
        if (_submissions.Count == 1)
        {
            _ = SubmitInOrder();
        }
    }

    async Task SubmitInOrder()
    {
        string instance = _status.Instance;
        while (!_disposed && !_stopping && _submissions.TryPeek(out var request))
        {
            try
            {
                if (instance != _status.Instance)
                {
                    throw new InvalidOperationException("The recorder restarted before confirming this request.");
                }
                await Command(request);
            }
            catch (Exception ex)
            {
                ReportCommandFailure(ex);
            }
            finally
            {
                _submissions.Dequeue();
            }
        }
    }
    public void Pause(bool value)
    {
        if (!Applying)
        {
            Fire("pause", value);
        }
    }
    public void Restart()
    {
        if (!Applying)
        {
            Fire("restart");
        }
    }
    public void TakeScreenshot()
    {
        if (!Applying && !ScreenshotInProgress)
        {
            Fire("screenshot");
        }
    }
    public async Task ApplyAsync(Settings next, bool startup, WindowSelection selection = null)
    {
        await ApplyCommand(new WorkerRequest
        {
            Command = "apply",
            Settings = next,
            Value = startup,
            WindowSelection = selection
        });
    }
    internal async Task ApplyMicrophoneAsync(Settings next, bool startup, MicrophoneRevision expected)
    {
        await ApplyCommand(new WorkerRequest
        {
            Command = "apply",
            Settings = next,
            Value = startup,
            SelectMicrophone = expected,
            MicrophoneIssued = System.Diagnostics.Stopwatch.GetTimestamp()
        });
        if (Microphone?.Choice.Id != next.MicrophoneEndpointId || Microphone.Choice.Mode != "disabled")
        {
            throw new IOException("The recorder did not confirm the selected microphone.");
        }
    }
    public Task RepairMediaAsync() => ApplyCommand(new WorkerRequest { Command = "repairMedia" });
    public async Task<RecordingEngineCapabilities> ProbeMediaAsync()
    {
        long revision = _capabilityRevision;
        string instance = _status.Instance, context = _status.EngineCapabilityContext;
        var request = new WorkerRequest { Command = "probeMedia" };
        var reply = await (_send == null ? WorkerProtocol.CallAsync(DataDirectory, request, _lifetime.Token) :
            _send(request));
        if (reply.Error != null)
        {
            throw new InvalidOperationException(reply.Error);
        }
        if (revision != _capabilityRevision || _status.Instance != instance ||
            _status.EngineCapabilityContext != context ||
            reply.Status == null || reply.Status.Instance != instance ||
                reply.Status.EngineCapabilityContext != context)
        {
            throw new IOException("Recorder changed during the engine check. Check again.");
        }
        Update(reply.Status);
        if (revision != _capabilityRevision || _status.Applying ||
            _status.Phase is CapturePhase.Recovering or CapturePhase.Reconnecting or CapturePhase.Unknown)
        {
            throw new IOException("Recorder became unavailable during the engine check. Check again.");
        }
        return reply.Capabilities ??
            throw new IOException("Recorder did not return recording engine capabilities. Reconnect to the current build.");
    }
    async Task ApplyCommand(WorkerRequest request)
    {
        RequireConfirmedSaves();
        if (Applying)
        {
            throw new InvalidOperationException("Wait for the current settings change.");
        }
        request.OperationId = Guid.NewGuid().ToString("N");
        _pendingApply = request.OperationId;
        _applyInstance = _status.Instance;
        _modeKnown = false;
        string instance = _status.Instance;
        long revision = _status.Revision;
        _applying = true;
        Changed?.Invoke();
        try
        {
            var reply = await (_send == null ? WorkerProtocol.CallAsync(DataDirectory, request, _lifetime.Token) :
                _send(request));
            // A completion from before this operation cannot release its privacy
            // hold. Newer polls and replacement-worker status keep normal ordering.
            if (reply.Status != null && (reply.Status.Instance != instance || reply.Status.Revision > revision))
            {
                Update(reply.Status);
            }
            if (reply.Error != null)
            {
                throw new InvalidOperationException(reply.Error);
            }
            if (reply.Status == null || reply.Status.Instance != instance || reply.Status.Revision <= revision ||
                reply.Status.CompletedApply != request.OperationId || reply.Status.Applying ||
                _status.Instance != instance || _status.CompletedApply != request.OperationId || _status.Applying ||
                request.Settings != null && _status.Config?.AudioTracks != request.Settings.AudioTracks)
            {
                throw new IOException("The recorder did not confirm this settings change. Your edits are retained; reconnect and check the applied settings before retrying.");
            }
        }
        finally
        {
            _awaitingSourcePoll = _pendingApply;
            _applying = false;
            Changed?.Invoke();
        }
    }
    void RequireConfirmedSaves()
    {
        if (_submissions.Count > 0)
        {
            throw new InvalidOperationException("Wait for the recorder to confirm the replay requests.");
        }
    }
    public Task StopAsync() => StopAsync(null);

    internal async Task StopAsync(DevelopmentExit exit)
    {
        RequireConfirmedSaves();
        _stopping = true;
        try
        {
            if (exit != null)
            {
                await Command(new WorkerRequest { Command = "quit", Exit = exit });
                return;
            }
            using var worker = System.Diagnostics.Process.GetProcessById(_status.WorkerProcessId);
            if (worker.HasExited)
            {
                return;
            }
            await Command(new WorkerRequest { Command = "quit" });
        }
        catch (ArgumentException) when (exit == null)
        {
        }
        catch
        {
            _stopping = false;
            throw;
        }
    }
    // UI shutdown detaches only. Explicit Quit separately acknowledges worker shutdown.
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _lifetime.Cancel();
        _uiControl?.Dispose();
    }
}
