namespace F10Recorder;

internal sealed class WorkerRecorder : IWindowsRecorder
{
    readonly Action<Action> post;
    readonly HotkeyWindow uiControl;
    readonly CancellationTokenSource lifetime = new();
    readonly HashSet<string> retiredInstances = [];
    readonly Func<WorkerRequest, Task<WorkerReply>> send;
    readonly Queue<WorkerRequest> submissions = new();
    WorkerStatus status;
    long sequence;
    long capabilityRevision;
    bool disposed, stopping, applying;
    bool modeKnown = true;
    volatile string _awaitingSourcePoll;
    string pendingApply, applyInstance;
    public WorkerRecorder(string data, Action<Action> dispatch, bool paused, string controlTitle)
    {
        DataDirectory = WorkerIdentity.DataPath(data);
        post = dispatch;
        var reply = WorkerProtocol.EnsureWorker(DataDirectory, paused);
        status = reply.Status ?? throw new IOException(reply.Error ?? "Recorder did not return status.");
        sequence = status.Sequence;
        uiControl = new HotkeyWindow(controlTitle + ".UI");
        uiControl.CommandRequested += command =>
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
        status = initial;
        send = transport;
        post = dispatch ?? (action => action());
        DataDirectory = dataDirectory ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F10Recorder");
    }
    public Settings Config => status.Config;
    internal BuildIdentity Build => status.Phase == CapturePhase.Reconnecting ? null : status.Build;
    public string NotificationDisplayName => status.NotificationDisplayName;
    internal MicrophoneState Microphone => status.Microphone;
    internal MicrophoneDevice[] MicrophoneDevices => status.MicrophoneDevices;
    internal string MicrophoneError => status.MicrophoneError;
    internal MicrophoneShortcutStatus MicrophoneShortcut => status.MicrophoneShortcut;
    internal async Task SetMicrophoneAsync(MicrophoneCommand request)
    {
        if (request == null || disposed || stopping || Applying || status.Stopping || Microphone == null ||
            Microphone.Revision != request.Expected ||
                status.Phase is CapturePhase.Unknown or CapturePhase.Reconnecting)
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
    public ProfileStatus ProfileStatus => status.ProfileStatus;
    public string DataDirectory
    {
        get;
    }
    public bool Paused => status.Paused;
    public bool Ready => status.Ready;
    public CapturePhase Phase => status.Phase;
    public Guid? RecoveryWarningId => status.RecoveryWarningId;
    // A busy worker with no request rows has not demonstrated queue support.
    public bool CanSave => status.CanSave && (!status.Saving || status.ReplayRequests is { Length: > 0 });
    public bool Saving => status.Saving;
    public ReplayRequestStatus[] ReplayRequests => status.ReplayRequests ?? [];
    public Task CancelReplayAsync(Guid id)
    {
        if (disposed || stopping)
        {
            throw new InvalidOperationException("The recorder is stopping.");
        }
        return Command(new WorkerRequest { Command = "cancelReplay", ReplayRequestId = id });
    }
    public bool Applying => applying || status.Applying;
    internal bool SourceStatusPending => _awaitingSourcePoll != null;
    public bool CaptureModeKnown => modeKnown && !Applying;
    public bool ScreenshotInProgress => status.ScreenshotInProgress;
    public string LastScreenshot => status.LastScreenshot;
    public string State => status.State;
    public bool SaveRegistered => status.SaveRegistered;
    public bool OverlayRegistered => status.OverlayRegistered;
    public bool ScreenshotRegistered => status.ScreenshotRegistered;
    public string ApplicationName => status.ApplicationName;
    public Guid WarningScope => status.WarningScope;
    public Guid TargetSelection => status.TargetSelection;
    public int CaptureProcessId => status.Metrics?.CaptureProcessId ?? 0;
    public RecorderMetrics Metrics => status.Metrics;
    public string EngineCapabilityContext => status.Instance + ":" + status.EngineCapabilityContext;
    public event Action Changed, OpenSettingsRequested, OverlayRequested, QuitRequested, PreparingScreenshot;
    internal event Action<DevelopmentExit> DevelopmentQuitRequested;
    public event Action<RecorderNotice> Notification;
    public event Action<string, bool> Saved;
    internal void Update(WorkerStatus next, string polledAfterApply = null)
    {
        if (disposed || next == null)
        {
            return;
        }
        if (retiredInstances.Contains(next.Instance))
        {
            return;
        }
        bool newer = next.Instance != status.Instance || next.Revision > status.Revision;
        string previousContext = EngineCapabilityContext;
        if (next.Instance != status.Instance)
        {
            retiredInstances.Add(status.Instance);
            status = next;
            sequence = next.Sequence;
        }
        else if (next.Revision >= status.Revision)
        {
            status = next;
        }
        else
        {
            return;
        }
        if (previousContext != EngineCapabilityContext || status.Applying ||
            status.Phase is CapturePhase.Recovering or CapturePhase.Reconnecting or CapturePhase.Unknown)
        {
            capabilityRevision++;
        }
        if (!status.Applying && pendingApply != null &&
            (status.CompletedApply == pendingApply || status.Instance != applyInstance))
        {
            modeKnown = true;
            pendingApply = null;
        }
        if (pendingApply == null)
        {
            modeKnown = !status.Applying;
        }
        // A poll started after an unconfirmed command can identify the
        // current source even if the command never reached this worker.
        // Only a matching completion or a new worker releases exclusion.
        if (pendingApply == null || newer && polledAfterApply == pendingApply)
        {
            _awaitingSourcePoll = null;
        }
        foreach (var item in next.Events)
        {
            if (item.Sequence <= sequence)
            {
                continue;
            }
            sequence = item.Sequence;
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
                    if (status.Development && status.Paused && !status.Saving && !status.Applying &&
                        item.Exit?.IsCurrent(status.Instance, Environment.ProcessId) == true)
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
    internal bool CorrelatedScreenshots => status.CorrelatedScreenshots;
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
        string instance = status.Instance;
        try
        {
            PreparingScreenshot?.Invoke();
            if (WaitForNoticeExit != null)
            {
                bool exited = await WaitForNoticeExit().WaitAsync(TimeSpan.FromMilliseconds(1500), lifetime.Token);
                if (!exited)
                {
                    return;
                }
                if (disposed || instance != status.Instance || !ScreenshotInProgress ||
                    (CorrelatedScreenshots && string.IsNullOrEmpty(item.Message)) ||
                    _preparingSequence != item.Sequence || item.CreatedQpc <= 0 ||
                    System.Diagnostics.Stopwatch.GetElapsedTime(item.CreatedQpc) >= TimeSpan.FromSeconds(2))
                {
                    return;
                }
            }
            if (!disposed && !stopping)
            {
                await Command(new WorkerRequest { Command = "screenshotPrepared", OperationId = item.Message });
            }
        }
        catch (OperationCanceledException) when (disposed)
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
        while (!lifetime.IsCancellationRequested)
        {
            try
            {
                string afterApply = _awaitingSourcePoll;
                var reply = await WorkerProtocol.CallAsync(DataDirectory,
                    new WorkerRequest { AttachUi = true, AfterEvent = sequence }, lifetime.Token).ConfigureAwait(false);
                post(() => Update(reply.Status, afterApply));
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                if (lifetime.IsCancellationRequested)
                {
                    break;
                }
                Log.Write("Recorder connection unavailable: " + ex.Message);
                post(() => ConnectionLost(ex));
                if (ex is WorkerProtocolMismatchException)
                {
                    break;
                }
                if (!stopping && WorkerProtocol.WasStopped(DataDirectory))
                {
                    stopping = true;
                    post(() => QuitRequested?.Invoke());
                    break;
                }
                if (!stopping)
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
                await Task.Delay(250, lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal void ConnectionLost(Exception error)
    {
        if (disposed)
        {
            return;
        }
        capabilityRevision++;
        modeKnown = false;
        status.Ready = false;
        status.CanSave = false;
        status.Phase = CapturePhase.Reconnecting;
        status.State = "Recorder unavailable · reconnecting…";
        if (error is WorkerProtocolMismatchException)
        {
            status.State = error.Message;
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
        post(() => Update(reply.Status, afterApply));
    }

    internal event Action<WorkerReply> ReplayAdmission;

    async Task Command(WorkerRequest request)
    {
        var reply = await (send == null ? WorkerProtocol.SendAsync(DataDirectory, request, lifetime.Token) :
            send(request));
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
        if (disposed || stopping)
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
        if (!disposed)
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
        if (Applying || disposed || stopping)
        {
            return;
        }
        if (submissions.Count >= 3)
        {
            Notification?.Invoke(new("Replay not saved", "Three replay requests are awaiting confirmation.",
                NotificationKind.Warning, 6000));
            return;
        }
        submissions.Enqueue(new WorkerRequest { Command = "save" }.ForDispatch());
        if (submissions.Count == 1)
        {
            _ = SubmitInOrder();
        }
    }

    async Task SubmitInOrder()
    {
        string instance = status.Instance;
        while (!disposed && !stopping && submissions.TryPeek(out var request))
        {
            try
            {
                if (instance != status.Instance)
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
                submissions.Dequeue();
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
        long revision = capabilityRevision;
        string instance = status.Instance, context = status.EngineCapabilityContext;
        var request = new WorkerRequest { Command = "probeMedia" };
        var reply = await (send == null ? WorkerProtocol.CallAsync(DataDirectory, request, lifetime.Token) :
            send(request));
        if (reply.Error != null)
        {
            throw new InvalidOperationException(reply.Error);
        }
        if (revision != capabilityRevision || status.Instance != instance ||
            status.EngineCapabilityContext != context ||
            reply.Status == null || reply.Status.Instance != instance ||
                reply.Status.EngineCapabilityContext != context)
        {
            throw new IOException("Recorder changed during the engine check. Check again.");
        }
        Update(reply.Status);
        if (revision != capabilityRevision || status.Applying ||
            status.Phase is CapturePhase.Recovering or CapturePhase.Reconnecting or CapturePhase.Unknown)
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
        pendingApply = request.OperationId;
        applyInstance = status.Instance;
        modeKnown = false;
        string instance = status.Instance;
        long revision = status.Revision;
        applying = true;
        Changed?.Invoke();
        try
        {
            var reply = await (send == null ? WorkerProtocol.CallAsync(DataDirectory, request, lifetime.Token) :
                send(request));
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
                status.Instance != instance || status.CompletedApply != request.OperationId || status.Applying ||
                request.Settings != null && status.Config?.AudioTracks != request.Settings.AudioTracks)
            {
                throw new IOException("The recorder did not confirm this settings change. Your edits are retained; reconnect and check the applied settings before retrying.");
            }
        }
        finally
        {
            _awaitingSourcePoll = pendingApply;
            applying = false;
            Changed?.Invoke();
        }
    }
    void RequireConfirmedSaves()
    {
        if (submissions.Count > 0)
        {
            throw new InvalidOperationException("Wait for the recorder to confirm the replay requests.");
        }
    }
    public Task StopAsync() => StopAsync(null);

    internal async Task StopAsync(DevelopmentExit exit)
    {
        RequireConfirmedSaves();
        stopping = true;
        try
        {
            if (exit != null)
            {
                await Command(new WorkerRequest { Command = "quit", Exit = exit });
                return;
            }
            using var worker = System.Diagnostics.Process.GetProcessById(status.WorkerProcessId);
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
            stopping = false;
            throw;
        }
    }
    // UI shutdown detaches only. Explicit Quit separately acknowledges worker shutdown.
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        lifetime.Cancel();
        uiControl?.Dispose();
    }
}
