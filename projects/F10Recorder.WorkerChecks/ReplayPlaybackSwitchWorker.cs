using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Five tiny nonmedia placeholders give ReplayCache real owned inputs.
    // Hold the first export until cancellation. Never invoke a media process.
    sealed class SwitchSource : IReplaySessionSource
    {
        public ReplaySessionInfo ReplayInfo { get; }
        public ReplayPlaybackKey Key { get; }
        public bool Stopped { get; private set; }
        public bool Released { get; private set; }
        public bool PreserveEvidence => true;
        public bool OutputProducerStopped => true;
        public string Diagnostics => "Closed switch fixture";
        public string OutputDemandIdentity => ReplayReferenceModel.ExporterIdentity;
        public readonly ManualResetEventSlim Registered = new(), Entered = new(), Release = new();
        readonly ReplayCalibrationAvailability _calibration;
        readonly string _scope;
        readonly List<Segment> _history = [];
        readonly string[] _hashes;

        internal SwitchSource(string directory, ReplayPlaybackKey key, ReplayCalibrationAvailability model, string scope)
        {
            TrustedStorage.CreatePrivateDirectory(directory);
            Key = key;
            _calibration = model;
            this._scope = scope;
            ReplayInfo = new(directory, Path.Combine(directory, "segments.csv"), 60, 20, 60, "h264_nvenc", ".ts", false, key.Audio)
                { TrackLayout = key.TrackLayout };
            for (int i = 0; i < 5; i++)
            {
                string path = Path.Combine(directory, $"chunk-{i:D9}.ts");
                File.WriteAllText(path, $"Closed switch placeholder {i}");
                _history.Add(new Segment { Path = path, Start = i, End = i + 1 });
            }
            _hashes = _history.Select(s => HashFile(s.Path)).ToArray();
        }
        public bool HistoryIntact() => !Stopped && !Released && _hashes.SequenceEqual(_history.Select(s => HashFile(s.Path)));
        public List<Segment> ReadSegments() => [.. _history];
        public double SaveCutoffAt(long timestamp) => 4.5;
        public void FreezeAt(long timestamp) { }
        public void CheckCaptureHealth(double completedEnd) { }
        public void StopCapture() => Stopped = true;
        public void Dispose() => Released = true;
        public ReplayOutputDemand EstimateOutput(ReplayOutputSelection selection) =>
            _calibration.Estimate(selection, _scope, ReplayInfo.Directory);
        public void Export(IReadOnlyList<string> arguments, string snapshot)
        {
            Entered.Set();
            Require(Release.Wait(TimeSpan.FromSeconds(15)), "Pending Save was not canceled in time.");
            // Return to IReplaySessionSource's post-export storage callback.
            // The real job checks its own cancellation before any validation.
        }
    }

    static void WaitSwitch(Func<bool> done, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            token.ThrowIfCancellationRequested();
            Require(clock.Elapsed.TotalSeconds < 10, "Closed worker transition timed out.");
            Thread.Sleep(20);
        }
    }

    static void RunSwitchWorker(string data, ClosedReplayCheck closed, CancellationToken token,
        List<object> trace, Action<Func<WorkerRequest, WorkerReply>> body, Action<CaptureSession> prelaunch = null,
        bool permitSingleTake = false, bool nativeMicrophone = false)
    {
        Require((closed == null) == (prelaunch != null) && (!permitSingleTake || prelaunch != null), "Choose one worker mode.");
        if (prelaunch != null)
        {
            // The default veto stays installed through shutdown.
            CaptureSession.StartingForChecks = source => {
                prelaunch(source);
                if (!permitSingleTake)
                {
                    throw new OperationCanceledException("Offline playback check stopped before acquisition.");
                }
            };
        }
        var exit = new TaskCompletionSource<int>();
        var worker = new Thread(() =>
        {
            try
            {
                exit.SetResult(RecorderWorker.Run(data, paused: false, synthetic: closed != null, closed: closed,
                    setStartup: enabled => Require(enabled == WindowsStartup.Enabled, "Startup mutation prohibited."),
                    screenshotSource: (_, _) => throw new IOException("Screenshots prohibited."),
                    repairEngine: () => throw new IOException("Engine installation prohibited."),
                    nativeMicrophone: nativeMicrophone));
            }
            catch (Exception e) { exit.SetException(e); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        string instance = null;
        WorkerReply Call(WorkerRequest request)
        {
            if (request.AfterEvent < 0)
            {
                request.AfterEvent = 0;
            }
            request.AttachUi = true;
            var reply = WorkerProtocol.CallAsync(data, request, token).GetAwaiter().GetResult();
            Require(reply.Error == null || request.Command == "apply", reply.Error);
            var s = reply.Status;
            Require(s?.Metrics != null && s.Metrics.WorkerProcessId == Environment.ProcessId
                && (permitSingleTake || s.Metrics.CaptureProcessId == 0 && !s.Ready) && !string.IsNullOrEmpty(s.Instance)
                && (instance == null || s.Instance == instance), "Unexpected worker identity or live process.");
            instance = s.Instance;
            return reply;
        }
        worker.Start();
        try
        {
            var started = Call(new()).Status;
            trace.Add(new { started.Instance, started.Paused, started.EngineCapabilityContext });
            body(Call);
        }
        finally
        {
            try
            {
                if (!exit.Task.IsCompleted && worker.IsAlive)
                {
                    using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var quit = WorkerProtocol.CallAsync(data, new() { Command = "quit" }, shutdown.Token).GetAwaiter().GetResult();
                    Require(quit.Error == null && quit.Status.Instance == instance, quit.Error ?? "Wrong worker closed.");
                }
            }
            finally
            {
                Require(worker.Join(10000) && exit.Task.GetAwaiter().GetResult() == 0, "Closed worker did not quit normally.");
            }
            trace.Add(new { quit = instance, normal = true });
        }
    }

    static WorkerStatus ApplySwitch(Func<WorkerRequest, WorkerReply> call, bool audio,
        string endpoint = null, string expectedError = null, string layout = null)
    {
        var next = call(new()).Status.Config;
        next.SystemAudio = audio;
        if (layout != null)
        {
            next.AudioTracks = layout;
        }
        if (endpoint != null)
        {
            next.PlaybackEndpointId = endpoint; // keep the same display label
        }
        string operation = Guid.NewGuid().ToString("N");
        var reply = call(new() { Command = "apply", OperationId = operation, Settings = next, Value = WindowsStartup.Enabled });
        Require(reply.Status.CompletedApply == operation && !reply.Status.Applying
            && (expectedError == null ? reply.Error == null : reply.Error?.Contains(expectedError) == true),
            "Wrong Apply result: " + (reply.Error ?? "accepted"));
        return reply.Status;
    }

    static void CheckSwitchState(WorkerStatus status, string data, Settings original, bool audio, bool paused)
    {
        bool Matches(Settings saved) => saved.SystemAudio == audio && saved.PlaybackEndpointId == original.PlaybackEndpointId
            && saved.PlaybackEndpointName == original.PlaybackEndpointName && saved.OutputDirectory == original.OutputDirectory
            && saved.ReplayMinutes == 1;
        Require(status.Paused == paused && Matches(status.Config) && Matches(RecordingProfile.Load(data).Settings)
            && !status.ProfileStatus.ActivationRequired, "Unexpected worker status or persisted playback identity.");
    }

    static void CheckPendingSwitchSave(Func<WorkerRequest, WorkerReply> call, string data, Settings original,
        SwitchSource source, WorkerStatus initial, CancellationToken token, List<object> trace)
    {
        var save = call(new() { Command = "save" });
        Require(save.ReplayAccepted == true && save.ReplayRequestId != null, "Pending Save refused: " + save.ReplayRejection);
        try
        {
            WaitSwitch(() => source.Entered.IsSet, token);
            var denied = ApplySwitch(call, false, expectedError: "Wait for accepted replays");
            CheckSwitchState(denied, data, original, true, false);
            Require(denied.Saving && denied.EngineCapabilityContext == initial.EngineCapabilityContext
                && source.HistoryIntact() && denied.ReplayRequests.Any(r => r.RequestId == save.ReplayRequestId),
                "Apply disturbed an accepted Save.");
            trace.Add(new { pendingSaveProtected = save.ReplayRequestId, denied.CompletedApply });
        }
        finally
        {
            try { call(new() { Command = "cancelReplay", ReplayRequestId = save.ReplayRequestId }); }
            finally { source.Release.Set(); }
        }
        WaitSwitch(() => {
            var status = call(new()).Status;
            return !status.Saving && status.Events.Any(e => e.ReplayRequestId == save.ReplayRequestId && e.ReplayOutcome == "Canceled");
        }, token);
        trace.Add(new { canceled = save.ReplayRequestId });
    }
}
