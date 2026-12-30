using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace F10Recorder;

internal static class RecorderWorker
{
    internal static WorkerEvent[] ReadEvents(IEnumerable<WorkerEvent> events, long after, Guid warningScope) =>
        after < 0 ? [] : events.Where(e => e.Sequence > after && e.AppliesTo(warningScope)).Take(16).ToArray();

    // Older v10 clients send an untagged acknowledgement. New clients echo
    // a per-request ID so a late reply cannot release a subsequent capture.
    internal static bool MatchesScreenshot(string pending, WorkerRequest reply) =>
        reply.Command == "screenshotPrepared" && pending == reply.OperationId;

    internal static async Task WaitForScreenshotAsync(Task prepared, string operationId = null,
        CancellationToken interruption = default)
    {
        try
        {
            // Only tagged acknowledgements can be retired early. A late
            // legacy reply must not release a subsequent screenshot.
            var cancel = operationId != null ? interruption : CancellationToken.None;
            await prepared.WaitAsync(TimeSpan.FromSeconds(3), cancel);
        }
        catch (TimeoutException error)
        {
            interruption.ThrowIfCancellationRequested();
            // A stalled UI and an unconfirmed notice-host exit both withhold
            // preparation. Neither permits the image reader to start.
            throw new IOException("F10 could not confirm that all notices closed. Reopen F10 and try again.", error);
        }
    }

    internal static int Run(string data, bool paused, string uiExecutable = null,
        bool synthetic = false, Action<bool> setStartup = null, Func<int, string, string> screenshotSource = null,
        Func<int> repairEngine = null, ClosedReplayCheck closed = null, WorkerMicrophone virtualInput = null,
        bool nativeMicrophone = false, ReplayQualificationBinding qualification = null, IBoundedWorker bounded = null)
    {
        data = WorkerIdentity.DataPath(data);
        RecorderHost.Initialize(data);
        Log.FileName = "worker.log";
        IDisposable profileOwnership;
        try
        {
            profileOwnership = ProfileOwnership.Acquire(data, out string bound);
            data = bound;
            Log.DirectoryPath = data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("Recording profile ownership could not be established. Another session may own it, or private ownership storage needs repair. " + ex.Message);
            return 1;
        }
        using var profileLifetime = profileOwnership;
        Log.Write("Worker build " + BuildIdentity.CurrentJson);
        var loop = new WorkerLoop();
        using var host = new RecorderHost(data, loop.Post, paused, WorkerIdentity.ControlTitle(data),
            syntheticSource: synthetic, setStartup: setStartup, screenshotSource: screenshotSource,
            repairEngine: repairEngine, closed: closed, virtualInput: virtualInput,
            nativeMicrophone: nativeMicrophone, qualification: qualification, bounded: bounded);
        using var lifetime = new CancellationTokenSource();
        var events = new Queue<WorkerEvent>();
        long sequence = 0;
        long revision = 0;
        string instance = Guid.NewGuid().ToString("N");
        string completedApply = null;
        Process attachedUi = null;
        bool stopping = false;
        TaskCompletionSource screenshotPrepared = null;
        bool correlateScreenshots = false;
        string screenshotId = null;
        int ticks = 0;
        var metricsClock = Stopwatch.StartNew();
        double workerCpuAt = 0, workerCpuSeconds = 0, workerCpuPercent = 0;
        double uiCpuAt = 0, uiCpuSeconds = 0, uiCpuPercent = 0;
        void Enqueue(WorkerEvent item)
        {
            if (item.Kind == "notification" && item.NotificationKind == (int)NotificationKind.TargetWarning)
            {
                item.WarningScope = host.WarningScope;
            }
            item.Sequence = ++sequence;
            item.CreatedQpc = Stopwatch.GetTimestamp();
            events.Enqueue(item);
            while (events.Count > WorkerProtocol.EventHistory)
            {
                events.Dequeue();
            }
        }
        void Event(string kind, string message = null, bool success = false, string title = null,
            int notificationKind = 0, int duration = 0) =>
            Enqueue(new WorkerEvent
            {
                Kind = kind,
                Message = message,
                Success = success,
                Title = title,
                NotificationKind = notificationKind,
                Duration = duration
            });
        bool UiAlive()
        {
            try
            {
                return attachedUi != null && !attachedUi.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
        void UiAction(string kind, string argument)
        {
            if (UiAlive())
            {
                Event(kind);
                return;
            }
            var info = new ProcessStartInfo(uiExecutable ?? Environment.ProcessPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            WorkerProtocol.AddProfileArguments(info, data);
            info.ArgumentList.Add(argument);
            try
            {
                using var child = Process.Start(info);
            }
            catch (Exception ex)
            {
                Log.Write("UI could not open: " + ex.Message);
            }
        }
        void PersistPause(bool userStopped = false)
        {
            try
            {
                host.PersistState(userStopped);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write("Pause state could not persist: " + ex.Message);
                Event("notification", "The current recording state could not be saved for the next launch.",
                    title: "Recording state not persisted", notificationKind: (int)NotificationKind.Warning,
                    duration: 6000);
            }
        }
        WorkerStatus Snapshot(long after = -1)
        {
            host.Microphone?.Refresh();
            host.SyncMicrophoneShortcut();
            var (replay, canSave, metrics) = host.ReadReplayStatus();
            metrics.WorkerProcessId = Environment.ProcessId;
            double now = metricsClock.Elapsed.TotalSeconds;
            using (var process = Process.GetCurrentProcess())
            {
                metrics.WorkerWorkingSetBytes = process.WorkingSet64;
                if (now - workerCpuAt >= 1)
                {
                    double seconds = process.TotalProcessorTime.TotalSeconds;
                    workerCpuPercent = (seconds - workerCpuSeconds) / (now - workerCpuAt) / Environment.ProcessorCount * 100;
                    workerCpuAt = now;
                    workerCpuSeconds = seconds;
                }
                metrics.WorkerCpuPercent = workerCpuPercent;
            }
            if (UiAlive())
            {
                try
                {
                    attachedUi.Refresh();
                    metrics.UiWorkingSetBytes = attachedUi.WorkingSet64;
                    if (now - uiCpuAt >= 1)
                    {
                        double seconds = attachedUi.TotalProcessorTime.TotalSeconds;
                        uiCpuPercent = (seconds - uiCpuSeconds) / (now - uiCpuAt) / Environment.ProcessorCount * 100;
                        uiCpuAt = now;
                        uiCpuSeconds = seconds;
                    }
                    metrics.UiCpuPercent = uiCpuPercent;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
            var microphone = host.Microphone?.ReadStatus();
            return new WorkerStatus
            {
                Development = RecorderHost.Development,
                DevelopmentLaunchId = RecorderHost.DevelopmentLaunchId,
                Build = BuildIdentity.Current,
                CorrelatedScreenshots = correlateScreenshots,
                ReplayRequests = replay.Requests.ToArray(),
                CanSave = canSave,
                Saving = replay.Saving,
                Instance = instance,
                CompletedApply = completedApply,
                EngineCapabilityContext = host.EngineCapabilityContext,
                Revision = ++revision,
                Config = host.Config,
                ProfileStatus = host.ProfileStatus,
                Paused = host.Paused,
                Ready = host.Ready && metrics.CaptureProcessId != 0,
                Phase = host.Phase,
                Applying = host.Applying,
                ScreenshotInProgress = host.ScreenshotInProgress,
                NotificationDisplayName = host.NotificationDisplayName,
                RecoveryWarningId = host.RecoveryWarningId,
                Microphone = microphone?.State,
                MicrophoneDevices = microphone?.Devices,
                MicrophoneError = microphone?.Error,
                MicrophoneShortcut = host.MicrophoneShortcutState,
                SaveRegistered = host.SaveRegistered,
                OverlayRegistered = host.OverlayRegistered,
                ScreenshotRegistered = host.ScreenshotRegistered,
                WarningScope = host.WarningScope,
                TargetSelection = host.TargetSelection,
                State = host.State,
                LastScreenshot = host.LastScreenshot,
                ApplicationName = host.ApplicationName,
                WorkerProcessId = Environment.ProcessId,
                Sequence = sequence,
                Metrics = metrics,
                Stopping = stopping,
                Events = ReadEvents(events, after, host.WarningScope)
            }.ForClient();
        }
        void Stop()
        {
            if (stopping)
            {
                return;
            }
            try
            {
                host.StopAsync().GetAwaiter().GetResult();
                stopping = true;
                PersistPause(true);
                loop.Stop();
            }
            catch (Exception ex)
            {
                Log.Write(ex.ToString());
            }
        }
        host.OpenSettingsRequested += () => UiAction("settings", "--settings");
        host.OverlayRequested += () => UiAction("overlay", "--overlay");
        host.QuitRequested += () =>
        {
            if (UiAlive())
            {
                Event("quit");
            }
            else
            {
                Stop();
            }
        };
        host.ReplayOutcome += (message, success, request,
            state) => Enqueue(WorkerEvent.Saved(message, success, request, state));
        host.Notification += notice => Enqueue(WorkerEvent.Notice(notice));
        host.PrepareRemoteScreenshot = async interruption =>
        {
            if (!UiAlive())
            {
                return;
            }
            screenshotPrepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            screenshotId = correlateScreenshots ? Guid.NewGuid().ToString("N") : null;
            Event("prepareScreenshot", screenshotId);
            try
            {
                await WaitForScreenshotAsync(screenshotPrepared.Task, screenshotId, interruption);
            }
            finally
            {
                screenshotPrepared = null;
                screenshotId = null;
            }
        };
        async Task<WorkerReply> Handle(WorkerRequest request, int clientPid, CancellationToken token)
        {
            string error = null;
            RecordingEngineCapabilities capabilities = null;
            SaveSubmission replay = null;
            try
            {
                if (request.Version != WorkerProtocol.Version &&
                    !(RecorderHost.Development && request.Version == WorkerProtocol.DevelopmentVersion &&
                        request.DevelopmentLaunchId == RecorderHost.DevelopmentLaunchId))
                {
                    throw new InvalidDataException("Unsupported recorder protocol version.");
                }
                if (bounded != null && !bounded.Accept(request, clientPid))
                {
                    throw new InvalidOperationException("Command outside the private recording scenario.");
                }
                if (virtualInput != null &&
                    (request.AttachUi || request.Command is not ("status" or "microphone" or "quit" or "apply")
                    || request.Command == "apply" && request.SelectMicrophone == null))
                {
                    throw new InvalidOperationException("The virtual input worker only accepts microphone checks.");
                }
                if (request.AttachUi)
                {
                    correlateScreenshots = request.CorrelateScreenshots;
                    if (attachedUi == null || attachedUi.Id != clientPid || !UiAlive())
                    {
                        attachedUi?.Dispose();
                        attachedUi = Process.GetProcessById(clientPid);
                        uiCpuAt = metricsClock.Elapsed.TotalSeconds;
                        uiCpuSeconds = attachedUi.TotalProcessorTime.TotalSeconds;
                        uiCpuPercent = 0;
                        host.ExcludeUiProcess(clientPid);
                    }
                }
                if (stopping && request.Command != "status")
                {
                    throw new InvalidOperationException("Recorder is stopping.");
                }
                if (host.Applying &&
                    request.Command is "save" or "pause" or "restart" or "apply" or "repairMedia" or "probeMedia" or
                    "screenshot" or "quit" or "microphone")
                {
                    throw new InvalidOperationException("Wait for the current settings change.");
                }
                switch (request.Command)
                {
                    case "status":
                        break;
                    case "microphone":
                        if (host.Microphone == null)
                        {
                            throw new InvalidOperationException("Microphone capture is unavailable.");
                        }
                        host.Microphone.Change(request.Microphone, request.MicrophoneIssued, token);
                        break;
                    case "apply" when request.SelectMicrophone != null:
                        await host.SelectMicrophoneAsync(request, token);
                        break;
                    case "save":
                        replay = host.SubmitReplay(request.ReadReplayTrigger());
                        break;
                    case "cancelReplay":
                        error = host.CancelReplay(request.ReplayRequestId ?? Guid.Empty);
                        break;
                    case "pause":
                        host.Pause(request.Value);
                        PersistPause();
                        break;
                    case "restart":
                        host.Restart();
                        break;
                    case "apply":
                        await host.ApplyAsync(request.Settings ??
                            throw new ArgumentException("Capture settings are required."), request.Value,
                            request.WindowSelection);
                        break;
                    case "repairMedia":
                        await host.RepairMediaAsync();
                        break;
                    case "probeMedia":
                        capabilities = await host.ProbeMediaAsync();
                        break;
                    case "screenshot":
                        host.TakeScreenshot();
                        break;
                    case "screenshotPrepared":
                        if (MatchesScreenshot(screenshotId, request))
                        {
                            screenshotPrepared?.TrySetResult();
                        }
                        break;
                    case "developmentQuit":
                    case "quit" when request.Exit != null:
                        // Validate twice. UI dispatch can stall or race a resume after the request.
                        if (request.Version != WorkerProtocol.DevelopmentVersion ||
                            !Guid.TryParseExact(request.DevelopmentLaunchId, "N", out _) ||
                            !UiAlive() || request.Exit?.IsCurrent(instance, attachedUi.Id) != true ||
                            !host.Paused || host.Phase != CapturePhase.Paused ||
                            host.Saving || host.Applying || host.ScreenshotInProgress || token.IsCancellationRequested)
                        {
                            throw new InvalidOperationException("Development ownership changed or recorder is busy.");
                        }
                        if (request.Command == "developmentQuit")
                        {
                            Enqueue(new WorkerEvent { Kind = "developmentQuit", Exit = request.Exit });
                            break;
                        }
                        if (clientPid != attachedUi.Id)
                        {
                            throw new InvalidOperationException("The attached UI must confirm development shutdown.");
                        }
                        goto case "quit";
                    case "quit":
                        await host.StopAsync();
                        stopping = true;
                        PersistPause(true);
                        break;
                    default:
                        throw new ArgumentException("Unknown recorder command.");
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Write(ex.ToString());
            }
            if (request.Command is "apply" or "repairMedia")
            {
                completedApply = request.OperationId;
            }
            return WorkerReply.FromAdmission(replay, Snapshot(request.AfterEvent), error, capabilities);
        }
        loop.Tick = () =>
        {
            host.SampleForeground();
            if (++ticks % 4 != 0)
            {
                return;
            }
            try
            {
                string status = Path.Combine(data, "worker-status.json");
                File.WriteAllText(status + ".tmp", JsonSerializer.Serialize(Snapshot(), WorkerProtocol.Json));
                File.Move(status + ".tmp", status, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write("Worker status could not update: " + ex.Message);
            }
        };
        async Task Serve(NamedPipeServerStream pipe)
        {
            bool stopAfterReply = false;
            using (pipe)
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        var request = await WorkerProtocol.ReadAsync<WorkerRequest>(pipe,
                            deadline.Token).ConfigureAwait(false);
                        if (request.Command is "apply" or "quit" or "probeMedia")
                        {
                            deadline.CancelAfter(TimeSpan.FromSeconds(40));
                        }
                        if (request.Command == "repairMedia")
                        {
                            deadline.CancelAfter(TimeSpan.FromSeconds(180));
                        }
                        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint pid))
                        {
                            throw new IOException("Recorder client identity unavailable.");
                        }
                        var token = deadline.Token;
                        var reply = await loop.InvokeAsync(() => Handle(request, checked((int)pid),
                            token)).WaitAsync(token).ConfigureAwait(false);
                        stopAfterReply = request.Command == "quit" && reply.Error == null;
                        await WorkerProtocol.WriteAsync(pipe, reply, deadline.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or
                        ArgumentException)
                    {
                        Log.Write("Recorder connection ended: " + ex.Message);
                    }
                    finally
                    {
                        if (stopAfterReply)
                        {
                            loop.Stop();
                        }
                    }
                }
            }
        }
        async Task Accept()
        {
            var pending = new List<Task>();
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    pending.RemoveAll(t => t.IsCompleted);
                    if (pending.Count >= 8)
                    {
                        await Task.WhenAny(pending).ConfigureAwait(false);
                        continue;
                    }
                    var pipe = new NamedPipeServerStream(WorkerIdentity.PipeName(data), PipeDirection.InOut, 8,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 8192, 8192);
                    try
                    {
                        await pipe.WaitForConnectionAsync(lifetime.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        pipe.Dispose();
                        throw;
                    }
                    pending.Add(Serve(pipe));
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Log.Write(ex.ToString());
                loop.Stop();
            }
            finally
            {
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
        }
        var server = Accept();
        try
        {
            loop.Run();
            return 0;
        }
        finally
        {
            lifetime.Cancel();
            attachedUi?.Dispose();
            try
            {
                server.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException ex)
            {
                Log.Write(ex.ToString());
            }
        }
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeClientProcessId(IntPtr pipe,
        out uint processId);
}
