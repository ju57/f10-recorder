using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace F10Recorder
{
    public sealed class CaptureSession : IDisposable, IReplaySessionSource
    {
        internal static Action<CaptureSession> StartedForChecks;
        internal static Action<CaptureSession> StartingForChecks;
        internal bool RetainEvidence;
        bool IReplaySessionSource.PreserveEvidence => RetainEvidence;
        readonly Settings settings;
        readonly int captureRateLimit;
        readonly bool recordAudio;
        readonly string directory, manifest;
        readonly ReplayManifestStream manifestStream;
        readonly IBoundedWorker _bounded;
        readonly TaskCompletionSource diagnosticsCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Count before bridge parsing, redaction and tail truncation. EOF makes
        // the count final even when the process exits ahead of its reader.
        long _diagnosticLines;
        internal bool HasSingleDiagnosticLine => diagnosticsCompleted.Task.IsCompletedSuccessfully &&
            _diagnosticLines == 1;
        bool stdoutStarted, stderrStarted;
        readonly object gate = new object();
        readonly object producerGate = new object();
        volatile bool captureProducerAbsent = true;
        internal bool CaptureProducerAbsent => captureProducerAbsent && (audio == null || audio.ProducerAbsent);
        readonly Native.ProcessJob job = new Native.ProcessJob(recoverable: true);
        volatile bool producerLaunchSealed;
        internal ReplayProducerProof ProducerProof => ReplayProducerProof.Current(job.Name, producerLaunchSealed);
        ReplayProducerProof IReplaySessionSource.ProducerProof => ProducerProof;
        bool IReplaySessionSource.SupportsOwnedExport => true;
        internal bool StagedPreparationEnabled = true;
        ReplaySavePreparation preparation;
        internal ReplayStagedProcessTiming LastPreparationTiming => preparation?.Timing;
        bool IReplaySessionSource.SupportsStagedPreparation => StagedPreparationEnabled;
        readonly Stopwatch clock = Stopwatch.StartNew();
        Process process;
        LoopbackAudio audio;
        NamedPipeServerStream pipe;
        double progress, progressAt;
        ReplaySaveClock saveClock;
        internal MediaClock AcquisitionClock
        {
            get; private set;
        }
        double lastSegmentEnd, lastSegmentAt;
        long encodedFrames, reportedDrops, reportedDuplicates;
        readonly CaptureVideoProgress _videoProgress = new CaptureVideoProgress();
        internal bool WindowInputLost => _videoProgress.WindowInputLost;
        internal long? PendingVideoStartQpc => stopped || disposed
            ? null : _videoProgress.PendingStartQpc(Stopwatch.GetTimestamp());
        double encodingSpeed, metricsAt, cpuSeconds, cpuPercent;
        volatile bool disposed;
        volatile bool stopped;
        int? completedCaptureExitCode;
        readonly ReplaySessionInfo replayInfo;
        double? stoppedPosition;
        internal ReplayReferenceModel OutputCalibration;
        readonly ReplayQualificationBinding _sourceQualification;
        internal ReplayPlaybackKey PlaybackKey
        {
            get; private set;
        }
        internal bool ObserveOutputDemand;
        string outputCalibrationReason = "Output/finalization calibration is not available for this recording profile.";
        internal ReplayOutputSelection LastOutputSelection;
        internal ReplayOutputDemand LastOutputDemand;
        internal ReplayExportProcessReceipt LastExport;
        readonly List<ReplayExportProcessReceipt> exportProcesses = new();
        internal IReadOnlyList<ReplayExportProcessReceipt> LastExportProcesses => exportProcesses.ToArray();
        internal ReplayExportProcessReceipt LastValidation;
        internal ReplayManagedMuxReceipt LastManagedMux
        {
            get; private set;
        }
        internal ReplayTransportBatchTiming LastIndexBatch
        {
            get; private set;
        }
        internal ReplayIntegrityGateTiming LastIntegrityGate
        {
            get; private set;
        }
        internal ReplaySaveTiming LastExportTiming
        {
            get; private set;
        }
        internal string[] ValidationArguments
        {
            get; private set;
        }
        internal Action<IReadOnlyList<string>> ValidationArgumentObserver;
        internal string ReferenceScope
        {
            get; private set;
        }
        internal ReplayQualificationContext ReferenceContext
        {
            get; private set;
        }
        internal WindowReplayProfile WindowProfile
        {
            get; private set;
        }
        internal string[] CaptureArguments
        {
            get; private set;
        }
        internal string[] ExportArguments
        {
            get; private set;
        }
        readonly ReplayExportLifetime exportLifetime = new();
        string IReplaySessionSource.OutputDemandIdentity => ObserveOutputDemand || OutputCalibration != null || _bounded != null ?
            ReplayReferenceModel.ExporterIdentity : null;
        bool IReplaySessionSource.OutputProducerStopped => exportLifetime.Stopped && (preparation?.Joined ?? true);
        ReplayOutputDemand IReplaySessionSource.OutputDemandStatus => LastOutputDemand ??
            ReplayOutputDemand.Unmeasured(outputCalibrationReason);
        ReplayOutputDemand IReplaySessionSource.EstimateOutput(ReplayOutputSelection selection)
        {
            LastOutputSelection = selection;
            return LastOutputDemand = RecheckOutputDemand(selection);
        }
        ReplayOutputDemand IReplaySessionSource.RecheckOutputDemand(ReplayOutputSelection selection) => RecheckOutputDemand(selection);
        ReplayOutputDemand RecheckOutputDemand(ReplayOutputSelection selection)
        {
            if (_bounded != null)
            {
                return _bounded.Demand(selection);
            }
            var qualification = ObserveOutputDemand
                ? new ReplayCalibrationAvailability(OutputCalibration, outputCalibrationReason)
                :
                    ReplayCalibrationCatalog.LoadForSource(PlaybackKey, settings.CaptureMode == "window",
                    _sourceQualification);
            if (!ObserveOutputDemand && OutputCalibration != null &&
                !OutputCalibration.SameMeasurement(qualification.Model))
            {
                return ReplayOutputDemand.Unmeasured(qualification.Reason
                    ?? "Reference calibration changed after this capture session started.");
            }
            return qualification.Estimate(selection, ReferenceScope, directory);
        }
        ReplaySessionInfo IReplaySessionSource.ReplayInfo
        {
            get
            {
                return replayInfo;
            }
        }
        bool IReplaySessionSource.Stopped
        {
            get
            {
                return stopped;
            }
        }
        string IReplaySessionSource.Diagnostics
        {
            get
            {
                return ErrorTail;
            }
        }
        double IReplaySessionSource.SaveCutoffAt(long trigger)
        {
            return SaveCutoffAt(trigger);
        }
        void IReplaySessionSource.FreezeAt(long timestamp)
        {
            FreezeAt(timestamp);
        }
        void IReplaySessionSource.StopCapture()
        {
            StopCapture();
        }
        void IReplaySessionSource.CheckCaptureHealth(double end)
        {
            CheckCaptureHealth(end);
        }
        List<Segment> IReplaySessionSource.ReadSegments() => manifestStream.Read();
        double IReplaySessionSource.InputPrerollSeconds => ReplaySaveExport.Preroll(replayInfo);
        public string ErrorTail = "";
        public string DirectoryPath
        {
            get
            {
                return directory;
            }
        }
        internal int ProcessId
        {
            get
            {
                return process == null || stopped || process.HasExited ? 0 : process.Id;
            }
        }
        public bool HasExited
        {
            get
            {
                return disposed ? captureProducerAbsent : process == null || process.HasExited;
            }
        }
        internal int? CaptureExitCode => stopped || disposed ? completedCaptureExitCode :
            process != null && process.HasExited ? process.ExitCode : null;
        public double Position
        {
            get
            {
                lock (gate)
                {
                    return progress > 0 ? progress + Math.Min(0.5, clock.Elapsed.TotalSeconds - progressAt) : 0;
                }
            }
        }
        internal double SaveCutoffAt(long triggerQpc)
        {
            lock (gate)
            {
                double cutoff = saveClock == null ? stoppedPosition ?? Position : saveClock.PositionAt(triggerQpc);
                Log.Write("Replay save trigger: QPC=" + triggerQpc + "; session=" + directory + "; cutoff=" +
                    cutoff.ToString("R", CultureInfo.InvariantCulture)
                    + "; timeline=" + (saveClock == null ? "reported-progress" : "media-clock")
                    + "; epoch=" + (saveClock == null ? 0 : saveClock.EpochQpc) + "; frequency=" +
                        (saveClock == null ? 0 : saveClock.Frequency)
                    + "; reported progress=" + progress.ToString("R", CultureInfo.InvariantCulture));
                return cutoff;
            }
        }
        public bool Healthy
        {
            get
            {
                return ReadHealth().Healthy;
            }
        }
        // Intentional encoder shutdown can break the writer's pipe. Check
        // transport just before stopping, but keep endpoint history afterward.
        internal bool ContinuousPlayback => audio?.ContinuousPlayback == true && (stopped || audio.Failure == null);
        internal void WaitForWindowPoll()
        {
            // Account for time spent maintaining the cache and publishing status.
            lock (gate)
            {
                int delay = _videoProgress.PollDelayMilliseconds(clock.Elapsed.TotalSeconds);
                if (delay > 0)
                {
                    // A confirmed source interruption can arrive between progress reports.
                    Monitor.Wait(gate, delay);
                }
            }
        }
        internal CaptureHealthSnapshot ReadHealth()
        {
            lock (gate)
            {
                double now = clock.Elapsed.TotalSeconds;
                string failure = audio?.Failure?.ToString();
                bool exited = HasExited;
                if (failure?.Length > 3000)
                {
                    failure = failure.Substring(0, 3000);
                }
                return new CaptureHealthSnapshot(exited, exited ? CaptureExitCode : null, failure,
                    now, progress, now - progressAt, lastSegmentEnd, now - lastSegmentAt, encodedFrames, ErrorTail)
                {
                    WindowInputLost = _videoProgress.WindowInputLost,
                    VideoStalled = _videoProgress.Stalled(now),
                    VideoProgressQpc = _videoProgress.LastAdvanceQpc
                };
            }
        }
        public CaptureSession(Settings config, string root, bool synthetic,
            Func<bool> cancelled = null) : this(config, root, synthetic, cancelled, null)
        {
        }
        // Closed, task-private replay of retained inputs for qualification. No
        // acquisition/device/probe path is entered; all exports/validation still
        // use the same owned jobs, request scopes and publication gates below.
        internal static CaptureSession OpenRetainedForQualification(ReplaySessionInfo info, string originalScope,
            double end)
        {
            if (info.ReplaySeconds != 60 || info.Codec != "h264_nvenc" || info.FramesPerSecond != 60 ||
                !info.RecordAudio
                || info.Extension != ".ts" || !double.IsFinite(end) || end < 60 ||
                    string.IsNullOrWhiteSpace(originalScope))
            {
                throw new IOException("Retained qualification requires the fixed one-minute reference pair.");
            }
            return new(info, originalScope, end);
        }
        // A closed short sample has no measured scope or acquisition path.
        internal static CaptureSession OpenClosedForChecks(ReplaySessionInfo info, double end)
        {
            if (info == null || info.ReplaySeconds != 60 || info.Extension != ".ts" || info.Codec != "h264_nvenc"
                || !double.IsFinite(end) || end <= 0 || end >= info.ReplaySeconds)
            {
                throw new IOException("Incomplete closed replay sample.");
            }
            return new(info, null, end);
        }
        CaptureSession(ReplaySessionInfo info, string originalScope, double end)
        {
            settings = new Settings
            {
                ReplayMinutes = 1,
                FramesPerSecond = info.FramesPerSecond,
                BitrateMbps = info.BitrateMbps,
                VideoCodec = info.Codec,
                SystemAudio = info.RecordAudio,
                AudioTracks = info.SeparateAudio ? "separate" : "mixed"
            };
            directory = info.Directory;
            manifest = info.Manifest;
            replayInfo = info;
            recordAudio = info.RecordAudio;
            manifestStream = new ReplayManifestStream(directory, ".ts", 65);
            manifestStream.Complete();
            stopped = true;
            stoppedPosition = end;
            producerLaunchSealed = true;
            RetainEvidence = true;
            ReferenceScope = originalScope;
            ObserveOutputDemand = true;
        }
        internal CaptureSession(Settings config, string root, bool synthetic, Func<bool> cancelled,
            WindowTargetSnapshot target, Func<bool> sourceStillValid = null, Action<CaptureSession> beforeLaunch = null,
            Action<CaptureSession> afterLaunch = null, bool qualifyDesktopTiming = false,
            bool playbackPreselected = false, WorkerMicrophone microphone = null, MonitorReplayBinding monitor = null,
            ReplayQualificationBinding qualificationBinding = null, IBoundedWorker bounded = null)
        {
            settings = config;
            _bounded = bounded;
            if (_bounded != null)
            {
                if (synthetic || config.CaptureMode != "window" || !bounded.MatchesAudio(config)
                    || microphone != null || qualificationBinding != null)
                {
                    throw new IOException("Unexpected source for private worker.");
                }
                // This warm-up starts at the first eligible segment. No external boundary process is admitted.
                StagedPreparationEnabled = false;
            }
            _sourceQualification = qualificationBinding;
            recordAudio = synthetic || settings.SystemAudio;
            // Leave window acquisition headroom before the downstream output-FPS filter.
            // The requested rate is a ceiling, not a guarantee of fresh pictures.
            captureRateLimit = synthetic ? settings.FramesPerSecond :
                settings.FramesPerSecond * (settings.CaptureMode == "window" ? 2 : 4);
            directory = Path.Combine(root, "session-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            manifest = Path.Combine(directory, "segments.csv");
            manifestStream = new ReplayManifestStream(directory, settings.SegmentExtension,
                settings.ReplayMinutes * 60 + 20,
                beforePublish: bounded == null ? null : index => bounded.FinishSegment(index, process.Id));
            replayInfo = new ReplaySessionInfo(directory, manifest, settings.ReplayMinutes * 60, settings.BitrateMbps,
                settings.FramesPerSecond, settings.VideoCodec, settings.SegmentExtension, !synthetic, recordAudio)
            {
                TrackLayout = settings.AppliedAudioLayout
            };
            try
            {
                // Resolve/validate the engine and audio format before taking the
                // epoch so dependency discovery is not part of media startup.
                string executable = MediaDependency.ResolveExecutable();
                if (settings.CaptureMode == "window" && !synthetic && (target == null || !target.Available))
                {
                    throw new InvalidOperationException("A validated window target is required; monitor fallback is disabled.");
                }
                // Standalone qualification fixtures may explicitly probe the default.
                // A supervised restart must never resolve it again, even after absence.
                if (!synthetic && settings.SystemAudio)
                {
                    audio = !playbackPreselected && settings.PlaybackEndpointId == ""
                        ? new LoopbackAudio() : new LoopbackAudio(settings.PlaybackEndpointId, recording: true);
                }
                var canvas = !synthetic && WindowReplayProfile.Matches(settings)
                    ? WindowReplayProfile.ClientCanvas(target) : null;
                PlaybackKey = ReplayPlaybackKey.From(settings, canvas.GetValueOrDefault());
                bool referenceDesktop = !synthetic && ReplayReferenceModel.ReferenceVideoSettings(settings)
                    && Native.DisplayBounds(IntPtr.Zero) is { Width: 1920, Height: 1080 };
                bool referenceWindow = canvas.HasValue;
                bool delayedDesktop = MediaDependency.SupportsDelayedDesktop && referenceDesktop;
                var delayedCalibration = delayedDesktop && RecorderRuntime.CaptureArgumentProbe == null
                    ? ReplayCalibrationCatalog.LoadForSource(PlaybackKey, false, _sourceQualification) : null;
                if (_sourceQualification is WindowReceiptBinding receipt)
                {
                    if (!referenceWindow || receipt.Canvas != canvas || RecorderRuntime.CaptureArgumentProbe != null)
                    {
                        throw new IOException("Private qualification requires the measured window recipe.");
                    }
                }
                else if (_sourceQualification != null && delayedCalibration?.Model == null)
                {
                    throw new IOException(delayedCalibration?.Reason ??
                        "Private qualification requires the measured desktop recipe.");
                }
                bool requireDelayedSurface = qualifyDesktopTiming || delayedCalibration?.Model != null;
                MediaClock mediaClock = synthetic ? null : MediaClock.Capture();
                AcquisitionClock = mediaClock;
                if (mediaClock != null)
                {
                    saveClock = new ReplaySaveClock(mediaClock);
                }
                if (mediaClock != null)
                {
                    Log.Write("Media clock: QPC=" + mediaClock.QpcEpoch + "; frequency=" + mediaClock.QpcFrequency +
                        "; UTC microseconds=" + mediaClock.UnixMicroseconds + "; bridge bracket ticks=" +
                        mediaClock.BridgeUncertaintyTicks);
                }
                string videoGraph = null;
                int output = -1;
                if (!synthetic)
                {
                    string source = settings.CaptureMode == "window" ? WindowVideoSource(target, captureRateLimit,
                        referenceWindow, PlaybackKey.Canvas) : null;
                    output = source != null ? -1 :
                        settings.DisplayIndex < 0 ? Native.PrimaryOutputIndex() : settings.DisplayIndex;
                    source ??= "ddagrab=framerate=" + captureRateLimit + ":output_idx=" + output + ":draw_mouse=1";
                    videoGraph = delayedDesktop ? DelayedDesktopGraph(output.ToString(CultureInfo.InvariantCulture),
                        mediaClock.QpcEpoch.ToString(CultureInfo.InvariantCulture),
                        mediaClock.UnixMicroseconds.ToString(CultureInfo.InvariantCulture), requireDelayedSurface)
                        :
                            source + "," + mediaClock.VideoTimestampFilter + ",fps=fps=" + settings.FramesPerSecond +
                            ":round=near";
                }
                string audioInput = null;
                if (audio != null)
                {
                    string name = "F10Recorder-" + Guid.NewGuid().ToString("N");
                    pipe = AudioPipe.Create(name);
                    audioInput = @"\\.\pipe\" + name;
                }
                var args = CaptureCommand(settings, synthetic, videoGraph, directory, audioInput, audio?.Channels ?? 0);
                var argumentProbe = RecorderRuntime.CaptureArgumentProbe;
                if (argumentProbe != null)
                {
                    args = argumentProbe(args);
                }
                if (_bounded != null)
                {
                    _bounded.ObserveClock(mediaClock, audio == null ? null : () =>
                        audio.EndpointId == settings.PlaybackEndpointId &&
                        audio.LaunchFormat == (48000, 2, "f32le") && ContinuousPlayback);
                    args[^1] = _bounded.OpenSegments(settings, target, directory);
                }
                CaptureArguments = args.ToArray();
                RecorderRuntime.CaptureArgumentObserver?.Invoke(CaptureArguments);
                var launchFormat = audio?.LaunchFormat ?? (Rate: 0, Channels: 0, Format: "");
                if (referenceDesktop && argumentProbe == null)
                {
                    var normalized = args.Select(a => NormalizeDelayedGraph(a).Replace(directory, "<session>")
                        .Replace(mediaClock.VideoTimestampFilter, "<common-clock-filter>"))
                        .Select(a => a.StartsWith(@"\\.\pipe\F10Recorder-", StringComparison.Ordinal) ? "<audio-pipe>" :
                            a).ToArray();
                    ReferenceContext = new ReplayQualificationContext(normalized, 1920, 1080,
                        audio?.EndpointId ?? "", launchFormat.Rate, launchFormat.Channels, launchFormat.Format);
                    ReferenceScope = ReferenceContext.Scope(ReplayReferenceModel.ExporterIdentity,
                        settings.ReplayMinutes);
                }
                if (referenceWindow && argumentProbe == null)
                {
                    ReferenceContext = WindowReplayProfile.BindContext(CaptureArguments, target, directory,
                        mediaClock.VideoTimestampFilter,
                        audio.EndpointId, launchFormat.Rate, launchFormat.Channels, launchFormat.Format,
                        PlaybackKey.Canvas);
                    WindowProfile = WindowReplayProfile.FromContext(ReferenceContext);
                    ReferenceScope = WindowProfile?.Scope(settings.ReplayMinutes);
                }
                if (ReferenceScope != null)
                {
                    var qualification = delayedCalibration ??
                        ReplayCalibrationCatalog.LoadForSource(PlaybackKey, referenceWindow, _sourceQualification);
                    OutputCalibration = qualification.Model;
                    outputCalibrationReason = qualification.Reason ??
                        "Waiting for a closed reference replay selection.";
                }
                else
                {
                    outputCalibrationReason = "This recording profile is outside the measured reference envelope.";
                }
                // The same HWND can resize while storage admission is in progress.
                // Recheck the launch scope without constraining later in-session resizes.
                void VerifyLaunchSource()
                {
                    if (sourceStillValid?.Invoke() == false ||
                        WindowProfile != null &&
                            !WindowProfile.MatchesLaunch(target, settings.ReplayMinutes, ReferenceScope))
                    {
                        throw new OperationCanceledException("The selected window changed before capture could start.");
                    }
                    if (monitor != null && !monitor.Matches(output))
                    {
                        throw new OperationCanceledException("The selected display is unavailable.");
                    }
                }
                VerifyLaunchSource();
                StartingForChecks?.Invoke(this);
                beforeLaunch?.Invoke(this);
                if ((_sourceQualification != null || OutputCalibration?.WindowReceipt != null)
                    && !ReplayCalibrationCatalog.IsApplicableToDestination(OutputCalibration, directory))
                {
                    throw new IOException("Capture calibration was withdrawn before launch.");
                }
                lock (producerGate)
                {
                    if (stopped || cancelled?.Invoke() == true)
                    {
                        throw new OperationCanceledException("Capture was cancelled before acquisition.");
                    }
                    VerifyLaunchSource();
                    // Unknown creation outcomes retain the guard and growth claim.
                    _bounded?.BeforeLaunch();
                    captureProducerAbsent = false;
                    process = StartProcess(executable, args, directory);
                    job.Add(process);
                    _bounded?.ObserveProducer(process.Id);
                }
                if (!synthetic)
                {
                    _videoProgress.Launched(Stopwatch.GetTimestamp());
                }
                process.OutputDataReceived += delegate (object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null)
                    {
                        manifestStream.Complete();
                        return;
                    }
                    if (manifestStream.Accept(e.Data))
                    {
                        return;
                    }
                    if (e.Data.StartsWith("out_time_us="))
                    {
                        long value;
                        if (long.TryParse(e.Data.Substring(12), out value))
                        {
                            lock (gate)
                            {
                                double next = value / 1000000.0;
                                if (next > progress)
                                {
                                    progress = next;
                                    progressAt = clock.Elapsed.TotalSeconds;
                                }
                            }
                        }
                    }
                    else
                    {
                        int split = e.Data.IndexOf('=');
                        if (split <= 0)
                        {
                            return;
                        }
                        string key = e.Data.Substring(0, split), value = e.Data.Substring(split + 1);
                        long count;
                        double speed;
                        lock (gate)
                        {
                            if (key == "frame" && long.TryParse(value, out count))
                            {
                                encodedFrames = count;
                                if (!synthetic)
                                {
                                    _videoProgress.Observe(count, clock.Elapsed.TotalSeconds);
                                }
                            }
                            else if (key == "drop_frames" && long.TryParse(value, out count))
                            {
                                reportedDrops = count;
                            }
                            else if (key == "dup_frames" && long.TryParse(value, out count))
                            {
                                reportedDuplicates = count;
                            }
                            else if (key == "speed" &&
                                double.TryParse(value.TrimEnd('x'), NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out speed))
                            {
                                encodingSpeed = speed;
                            }
                        }
                    }
                };
                bool videoBridgeLogged = false;
                process.ErrorDataReceived += delegate (object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null)
                    {
                        diagnosticsCompleted.TrySetResult();
                        return;
                    }
                    if (target != null && !synthetic && e.Data.EndsWith(CaptureVideoProgress.WindowTimeoutSuffix,
                        StringComparison.Ordinal))
                    {
                        lock (gate)
                        {
                            if (_videoProgress.ObserveWindowInput(e.Data))
                            {
                                Monitor.PulseAll(gate);
                                return;
                            }
                        }
                    }
                    _diagnosticLines++;
                    double bridge;
                    string bridgeText = Regex.Match(e.Data, @"(?:^|\]\s+)([0-9]{15,17}(?:\.0+)?)$").Groups[1].Value;
                    if (mediaClock != null && !videoBridgeLogged &&
                        double.TryParse(bridgeText, NumberStyles.Float, CultureInfo.InvariantCulture, out bridge) &&
                        bridge > 1000000000000000)
                    {
                        videoBridgeLogged = true;
                        Log.Write("Video first-frame RTC microseconds=" +
                            bridge.ToString("F0", CultureInfo.InvariantCulture) +
                            (settings.CaptureMode == "window" ? "; experimental delivery anchor offset ms=" :
                            "; acquisition offset ms=") +
                            ((bridge - mediaClock.UnixMicroseconds) / 1000).ToString("F3",
                            CultureInfo.InvariantCulture));
                        return;
                    }
                    var message = WindowCaptureTarget.RedactHandle(e.Data);
                    lock (gate)
                    {
                        ErrorTail = (ErrorTail + "\n" + message);
                        if (ErrorTail.Length > 3000)
                        {
                            ErrorTail = ErrorTail.Substring(ErrorTail.Length - 3000);
                        }
                    }
                };
                process.BeginOutputReadLine();
                stdoutStarted = true;
                process.BeginErrorReadLine();
                stderrStarted = true;
                if (pipe != null)
                {
                    bool CancelAudio() => cancelled?.Invoke() == true || sourceStillValid?.Invoke() == false;
                    AudioPipe.Accept(pipe, process, CancelAudio, 10000);
                    lock (producerGate)
                    {
                        if (stopped || CancelAudio())
                        {
                            throw new OperationCanceledException("Capture was cancelled before audio acquisition.");
                        }
                        audio.Start(pipe, mediaClock, microphone, replayInfo.TrackLayout);
                    }
                }
                producerLaunchSealed = true;
                afterLaunch?.Invoke(this);
                StartedForChecks?.Invoke(this);
                Log.Write("Capture started; PID " + process.Id + "; " + directory);
            }
            catch (Exception error)
            {
                try
                {
                    (error as WindowLaunchInterruptedException)?.ReportLoss();
                }
                finally
                {
                    Dispose();
                }
                throw;
            }
        }
        // Both the preflight and the process launch use the same maps, encoders
        // and segment writer. Only session-specific operands are normalized.
        internal static ReplayQualificationContext ReferenceRecipe(ReplayPlaybackKey key, int output)
        {
            var profile = new Settings
            {
                ReplayMinutes = key.Minutes,
                SystemAudio = key.Audio,
                AudioTracks = key.TrackLayout == AudioTrackLayout.Separate ? "separate" : "mixed"
            };
            string index = output.ToString(CultureInfo.InvariantCulture);
            string graph = MediaDependency.SupportsDelayedDesktop
                ? DelayedDesktopGraph(index, "<qpc-epoch>", "<utc-us>", true)
                :
                    "ddagrab=framerate=240:output_idx=" + index +
                    ":draw_mouse=1,<common-clock-filter>,fps=fps=60:round=near";
            var arguments = CaptureCommand(profile, false, graph, "<session>", "<audio-pipe>", key.Audio ? 2 : 0);
            return new(arguments.ToArray(), 1920, 1080, key.Endpoint, key.Audio ? 48000 : 0,
                key.Audio ? 2 : 0, key.Audio ? "f32le" : "");
        }

        internal static string WindowReferenceGraph(WindowCanvas canvas) =>
            WindowVideoSource("<window>", 120, true, canvas) + ",<common-clock-filter>,fps=fps=60:round=near";

        // A preflight has no live HWND. Only the actual launch can bind a verified target.
        internal static ReplayQualificationContext WindowReferenceRecipe(ReplayPlaybackKey key)
        {
            if (key.TrackLayout != AudioTrackLayout.Mixed)
            {
                throw new IOException("Window recording requires mixed audio.");
            }
            if (!key.Audio || string.IsNullOrEmpty(key.Endpoint))
            {
                throw new IOException("A measured window requires a playback endpoint.");
            }
            var profile = new Settings { CaptureMode = "window", ReplayMinutes = key.Minutes, SystemAudio = true };
            string graph = WindowReferenceGraph(key.Canvas);
            var arguments = CaptureCommand(profile, false, graph, "<session>", "<audio-pipe>", 2);
            arguments[^1] = "<session>/chunk-%09d.ts";
            var (width, height) = key.Canvas.Size();
            return new(arguments.ToArray(), width, height, key.Endpoint, 48000, 2, "f32le");
        }

        static List<string> CaptureCommand(Settings settings, bool synthetic, string videoGraph, string directory,
            string audioInput, int channels)
        {
            var args = new List<string> { "-hide_banner", "-loglevel", "warning", "-y", "-stats_period", "0.25",
                "-progress", "pipe:1" };
            if (synthetic)
            {
                args.AddRange(new[] { "-re", "-f", "lavfi", "-i",
                    "testsrc2=size=640x360:rate=" + settings.FramesPerSecond });
            }
            // ddagrab's rate is a polling ceiling, not a guaranteed output clock.
            // Allow acquisition headroom, then pace the GPU frames in the graph.
            // Output-only CFR resampling still showed intermittent motion loss.
            // Audio/video use independent input queues but still share the
            // FFmpeg scheduler; delayed audio can throttle video acquisition.
            else if (!settings.SystemAudio)
            {
                args.AddRange(new[] { "-filter_complex", videoGraph + "[video]" });
            }
            if (synthetic)
            {
                args.AddRange(new[] { "-re", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000" });
            }
            else if (settings.SystemAudio)
            {
                args.AddRange(new[] { "-copyts", "-thread_queue_size", "64", "-probesize", "32", "-analyzeduration",
                        "0" });
                // The two-channel PCM bridge has a known stereo layout.
                // Declare it instead of asking FFmpeg to guess and warn.
                if (channels == 2)
                {
                    args.AddRange(new[] { "-ch_layout", "stereo" });
                }
                args.AddRange(new[] { "-f", "matroska", "-i", audioInput });
                // A separate video input queues frames while the audio jitter
                // buffer delays delivery, subject to shared scheduler limits.
                // gfxcapture 7fd2be97b9 subtracts its first SystemRelativeTime.
                // Re-anchor that relative timeline once at first delivery;
                // its unknown first-frame delivery delay needs live A/V qualification.
                args.AddRange(new[] { "-thread_queue_size", "32", "-f", "lavfi", "-i", videoGraph });
            }
            args.AddRange(new[] { "-map", synthetic ? "0:v:0" : !settings.SystemAudio ? "[video]" : "1:v:0" });
            if (synthetic || settings.SystemAudio)
            {
                args.AddRange(["-map", synthetic ? "1:a:0" : "0:a:0"]);
                if (settings.AppliedAudioLayout == AudioTrackLayout.Separate)
                {
                    if (synthetic || channels != 2 || settings.VideoCodec != "h264_nvenc")
                    {
                        throw new IOException("Separate audio requires stereo playback and H.264 recording.");
                    }
                    args.AddRange(["-map", "0:a:1"]);
                }
                args.AddRange(["-af", synthetic ? "aresample=async=1:first_pts=0" : AudioPacketClock.ResamplerFilter,
                    "-ac", "2", "-ar", "48000", "-c:a", "aac", "-b:a", "192k"]);
            }
            else
            {
                args.Add("-an");
            }
            if (!synthetic)
            {
                args.AddRange(new[] { "-fps_mode", "passthrough" });
            }
            args.AddRange(new[] { "-c:v", settings.VideoCodec, "-preset", "p3", "-tune", "ll", "-rc", "cbr", "-b:v",
                settings.BitrateMbps + "M", "-maxrate", settings.BitrateMbps + "M", "-bufsize",
                (settings.BitrateMbps * 2) + "M", "-g", settings.FramesPerSecond.ToString(), "-bf", "0", "-forced-idr",
                "1", "-force_key_frames", "expr:gte(t,n_forced*1)", "-flags", "+cgop", "-f", "segment", "-segment_time",
                "1", "-segment_format", settings.SegmentFormat, "-reset_timestamps", "0" });
            // Keep the session clock in every closed file. Explicit concat
            // inpoints then preserve the same audio/video origin at export.
            args.AddRange(new[] { "-avoid_negative_ts", "disabled" });
            args.AddRange(new[] { "-segment_format_options", settings.SegmentExtension == ".ts"
                ? "mpegts_copyts=1:avoid_negative_ts=disabled" : "avoid_negative_ts=disabled" });
            args.AddRange(ReplayManifestStream.OutputArguments());
            args.Add(Path.Combine(directory, "chunk-%09d" + settings.SegmentExtension));
            return args;
        }

        // A supported surface already emits epoch-relative 1/60 PTS. If the native
        // probe falls back to microsecond desktop frames, use the original RTC bridge and FPS filter.
        internal static string DelayedDesktopGraph(string output, string epoch, string utcMicroseconds,
            bool requireDelayedSurface) =>
            "ddagrab=f10_delay_epoch=" + epoch + (requireDelayedSurface ? ":f10_require_delay=1" : "") +
                ":framerate=240:output_idx=" + output + ":draw_mouse=1,"
            + "setpts='if(eq(TB,1/60),PTS," + MediaClock.VideoTimestampExpression(utcMicroseconds)
            + ")',fps=fps=60:round=near:f10_passthrough_clocked=1";

        internal static string NormalizeDelayedGraph(string graph)
        {
            if (!graph.StartsWith("ddagrab=f10_delay_epoch=", StringComparison.Ordinal))
            {
                return graph;
            }
            // Mask only the dynamic operands. Preserve the entire fallback expression and option set.
            graph = Regex.Replace(graph, @"(?<=^ddagrab=f10_delay_epoch=)[1-9][0-9]{0,18}(?=:)", "<qpc-epoch>");
            return Regex.Replace(graph, @"(?<=print\(RTCTIME,24\)-)[1-9][0-9]{0,18}(?=[)]/1000000/TB)", "<utc-us>");
        }

        internal static string WindowVideoSource(WindowTargetSnapshot target, int rate, bool referenceWindow = false,
            WindowCanvas canvas = WindowCanvas.FullHd)
        {
            if (target == null || !target.Available)
            {
                throw new InvalidOperationException("A live selected window is required.");
            }
            return WindowVideoSource(target.Handle.ToString(CultureInfo.InvariantCulture), rate, referenceWindow,
                canvas);
        }
        static string WindowVideoSource(string handle, int rate, bool referenceWindow, WindowCanvas canvas)
        {
            // A resize between checking the client and opening gfxcapture must
            // not expand the measured canvas. Screenshots retain native sizing.
            var (width, height) = canvas.Size();
            string size = referenceWindow ? FormattableString.Invariant($"width={width}:height={height}") :
                "width=-2:height=-2";
            return "gfxcapture=hwnd=" + handle + ":capture_cursor=1:capture_border=0:"
                + size + ":resize_mode=scale_aspect:max_framerate=" + rate.ToString(CultureInfo.InvariantCulture);
        }
        internal void StopCapture()
        {
            lock (producerGate)
            {
                if (stopped)
                {
                    return;
                }
                FreezeAt(Stopwatch.GetTimestamp());
                bool absent = captureProducerAbsent;
                Exception drainFailure = null;
                if (process != null)
                {
                    try
                    {
                        if (!process.HasExited)
                        {
                            process.StandardInput.WriteLine("q");
                            process.StandardInput.Flush();
                            if (!process.WaitForExit(1500))
                            {
                                process.Kill();
                                absent = process.WaitForExit(5000);
                            }
                            else
                            {
                                absent = true;
                            }
                        }
                        else
                        {
                            absent = true;
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or IOException or
                        System.ComponentModel.Win32Exception)
                    {
                        // Failure to request a graceful stop is not proof of exit.
                        try
                        {
                            if (!process.HasExited)
                            {
                                process.Kill();
                            }
                            absent = process.WaitForExit(5000);
                        }
                        catch (Exception failure) when (failure is InvalidOperationException or IOException or
                            System.ComponentModel.Win32Exception)
                        {
                            absent = false;
                        }
                    }
                }
                if (absent && stdoutStarted)
                {
                    try
                    {
                        manifestStream.WaitForCompletion(2000);
                    }
                    catch (IOException ex)
                    {
                        drainFailure = ex;
                    }
                }
                if (absent && stderrStarted && !diagnosticsCompleted.Task.Wait(2000))
                {
                    drainFailure ??= new IOException("Capture diagnostics did not drain before the shutdown deadline.");
                }
                try
                {
                    audio?.Dispose();
                    pipe?.Dispose();
                }
                catch
                {
                    absent = false;
                    throw;
                }
                finally
                {
                    if (absent && process != null)
                    {
                        completedCaptureExitCode = process.ExitCode;
                    }
                    captureProducerAbsent = absent;
                    stopped = true;
                }
                if (drainFailure != null)
                {
                    throw drainFailure;
                }
            }
        }
        void FreezeAt(long timestamp)
        {
            lock (gate)
            {
                if (saveClock != null)
                {
                    saveClock.StopAt(timestamp);
                }
                else if (!stoppedPosition.HasValue)
                {
                    stoppedPosition = Position;
                }
            }
        }
        internal void CheckCaptureHealth(double completedEnd)
        {
            manifestStream.CheckHealthy();
            var probe = RecorderRuntime.CaptureHealthProbe;
            string controlledFailure = probe == null ? null : probe();
            if (controlledFailure != null)
            {
                throw new IOException(controlledFailure);
            }
            lock (gate)
            {
                if (completedEnd > lastSegmentEnd)
                {
                    lastSegmentEnd = completedEnd;
                    lastSegmentAt = clock.Elapsed.TotalSeconds;
                }
            }
        }
        internal RecorderMetrics Metrics
        {
            get
            {
                lock (gate)
                {
                    var result = new RecorderMetrics();
                    if (disposed || process == null)
                    {
                        return result;
                    }
                    result.CaptureProcessId = ProcessId;
                    result.CaptureProgressSeconds = progress;
                    result.PlaybackUnavailable = audio?.Unavailable == true;
                    result.PlaybackFormatMismatch = audio?.Incompatible == true;
                    result.ConfiguredCaptureRateLimit = captureRateLimit;
                    result.ConfiguredOutputFramesPerSecond = settings.FramesPerSecond;
                    result.EncodedFrames = encodedFrames;
                    result.EncoderReportedDrops = reportedDrops;
                    result.EncoderReportedDuplicates = reportedDuplicates;
                    result.EncodingSpeed = encodingSpeed;
                    double now = clock.Elapsed.TotalSeconds;
                    try
                    {
                        process.Refresh();
                        result.CaptureWorkingSetBytes = process.WorkingSet64;
                        if (now - metricsAt >= 1)
                        {
                            double total = process.TotalProcessorTime.TotalSeconds;
                            cpuPercent = (total - cpuSeconds) / (now - metricsAt) / Environment.ProcessorCount * 100;
                            metricsAt = now;
                            cpuSeconds = total;
                        }
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                    }
                    catch (IOException)
                    {
                    }
                    result.CaptureCpuPercent = cpuPercent;
                    return result;
                }
            }
        }
        void IReplaySessionSource.Export(IReadOnlyList<string> arguments, string snapshot)
            => ExportSingle(arguments, snapshot, null, null);
        void IReplaySessionSource.Export(ReplayExportRequest request, string snapshot,
            Action<ReplayProducerProof> producerChanged, Action checkStorage)
            => ExportRequest(request, snapshot, producerChanged, checkStorage, ReplaySaveExport.DefaultConstruction);
        ReplaySavePreparation IReplaySessionSource.BeginPreparation(ReplayRootedFiles files, ReplayInterval interval,
            Segment candidate,
            string partial, Action requireAccepted, Action<ReplayProducerProof> producerChanged, Action checkStorage,
            Action<ReplaySavePreparation> takeOwnership)
        {
            if (!StagedPreparationEnabled || preparation is { Joined: false })
            {
                throw new IOException("Staged preparation is unavailable or still owned.");
            }
            requireAccepted();
            exportProcesses.Clear();
            LastExport = LastValidation = null;
            ExportArguments = ValidationArguments = null;
            var owned = new ReplaySavePreparation(files, replayInfo, interval, candidate, partial, checkStorage);
            owned.RecordReceipt = receipt =>
            {
                LastExport = receipt;
                exportProcesses.Add(receipt);
            };
            preparation = owned;
            takeOwnership(owned);
            owned.Start((arguments, retained) =>
            {
                ExportArguments = arguments.ToArray();
                producerLaunchSealed = false;
                producerChanged?.Invoke(ProducerProof);
                RecorderRuntime.ExportArgumentObserver?.Invoke(ExportArguments);
                return new ReplayStagedProcess(MediaDependency.ExecutablePath, arguments,
                    Path.GetDirectoryName(partial), job,
                    requireAccepted, checkStorage,
                    started: _ =>
                    {
                        producerLaunchSealed = true;
                        producerChanged?.Invoke(ProducerProof);
                    },
                    producerStopped: absent =>
                    {
                        if (!absent)
                        {
                            producerLaunchSealed = false;
                            producerChanged?.Invoke(ProducerProof);
                        }
                    },
                    retainedOwner: new object[] { this, retained, files });
            });
            return owned;
        }
        internal void ExportRequest(ReplayExportRequest request, string snapshot,
            Action<ReplayProducerProof> producerChanged,
            Action checkStorage, ReplaySaveExport.Construction construction)
        {
            using var activity = exportLifetime.Begin();
            if (request.Preparation == null)
            {
                exportProcesses.Clear();
                LastExport = null;
                ExportArguments = null;
            }
            LastValidation = null;
            ValidationArguments = null;
            LastManagedMux = null;
            LastIndexBatch = null;
            LastIntegrityGate = request.IntegrityGateTiming;
            LastExportTiming = request.Timing;
            request.MaximumPacketBytes = _bounded?.OutputLimit;
            request.ExternalProducersAbsent = () => exportLifetime.ChildrenAbsent &&
                (request.Preparation?.Stopped ?? true);
            try
            {
                ReplaySaveExport.Run(request,
                    (arguments, guard) =>
                    {
                        if (_bounded != null)
                        {
                            throw new IOException("Private warm-up requires managed packet mux without external writes.");
                        }
                        Export(arguments, snapshot, producerChanged, guard, inputLease: request.SourceProtection);
                    }, checkStorage, construction);
            }
            finally
            {
                LastManagedMux = request.ManagedMux;
                LastIndexBatch = request.IndexBatch;
                exportLifetime.ObserveRequest(request);
            }
        }
        void IReplaySessionSource.Export(IReadOnlyList<string> arguments, string snapshot,
            Action<ReplayProducerProof> producerChanged)
            => ExportSingle(arguments, snapshot, producerChanged, null);
        void IReplaySessionSource.Export(IReadOnlyList<string> arguments, string snapshot,
            Action<ReplayProducerProof> producerChanged, Action checkStorage)
            => ExportSingle(arguments, snapshot, producerChanged, checkStorage);
        void ExportSingle(IReadOnlyList<string> arguments, string snapshot, Action<ReplayProducerProof> producerChanged,
            Action checkStorage)
        {
            if (_bounded != null)
            {
                throw new IOException("External file export is outside the private write ceiling.");
            }
            using var activity = exportLifetime.Begin();
            exportProcesses.Clear();
            LastExport = LastValidation = null;
            ExportArguments = ValidationArguments = null;
            LastManagedMux = null;
            LastIndexBatch = null;
            LastIntegrityGate = null;
            LastExportTiming = null;
            Export(arguments, snapshot, producerChanged, checkStorage);
        }
        ReplayValidation IReplaySessionSource.ValidateOutput(string path, ReplayInterval interval,
            Action<ReplayProducerProof> producerChanged, Action checkStorage)
        {
            using var activity = exportLifetime.Begin();
            return ValidateFullOutput(path, interval, producerChanged, checkStorage);
        }
        ReplayValidation IReplaySessionSource.ValidateOutput(ReplayExportRequest request,
            Action<ReplayProducerProof> producerChanged, Action checkStorage)
        {
            using var activity = exportLifetime.Begin();
            try
            {
                if (request.Integrity == null)
                {
                    if (request.Recipe != ReplayExactExport.Recipe)
                    {
                        throw new IOException("Replay exporter failed to supply the required source-byte proof.");
                    }
                    return ValidateFullOutput(request.Partial, request.Interval, producerChanged, checkStorage,
                        request);
                }
                LastValidation = null;
                ValidationArguments = null;
                LastIntegrityGate = request.IntegrityGateTiming;
                long started = Stopwatch.GetTimestamp();
                var result = ReplayOutputIntegrity.Read(request, checkStorage, retainForPublication: true);
                return new(ReplayOutputIntegrity.Kind, 0, Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    result.CodedPictures, result.AudioPackets, request.Recipe, request.Integrity.Fingerprint,
                    request.ValidatedOutput?.CheckedIdentity);
            }
            finally
            {
                exportLifetime.ObserveRequest(request);
            }
        }
        ReplayValidation ValidateFullOutput(string path, ReplayInterval interval,
            Action<ReplayProducerProof> producerChanged,
            Action checkStorage, ReplayExportRequest request = null)
        {
            LastValidation = null;
            ValidationArguments = null;
            LastIntegrityGate = request?.IntegrityGateTiming;
            long started = Stopwatch.GetTimestamp();
            var input = new ReplayDecodeLease(path);
            try
            {
                input.BindObservation(request);
                var info = request?.Info ?? replayInfo;
                bool separate = info.SeparateAudio;
                Export(ReplayExactExport.DecodeArguments(path, info.RecordAudio, info.FramesPerSecond,
                    separate ? interval : null), Path.GetDirectoryName(path), producerChanged, checkStorage,
                    ReplayExactExport.Deadline(interval), validation: true, inputLease: input);
                if (!exportLifetime.ChildrenAbsent)
                {
                    throw new IOException("Full decoder closure is unconfirmed; its input remains pinned.");
                }
                var result = ReplayExactExport.ReadValidation(LastValidation, interval, info.FramesPerSecond, separate);
                input.VerifyUnchanged();
                checkStorage?.Invoke();
                var checkedOutput = input.CheckedIdentity;
                if (request != null)
                {
                    input.TransferTo(request);
                }
                return result with
                {
                    Milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    ExportRecipe = request?.Recipe,
                    CheckedOutput = checkedOutput
                };
            }
            finally
            {
                // Run retains this exact input together with its child handle
                // on unknown exit. A later exit cannot certify this failed save.
                input.EndObservation(uncertain: !exportLifetime.ChildrenAbsent);
                if (exportLifetime.ChildrenAbsent)
                {
                    input.Dispose();
                }
            }
        }
        void Export(IReadOnlyList<string> arguments, string snapshot, Action<ReplayProducerProof> producerChanged,
            Action checkStorage = null, int timeoutMilliseconds = 3_600_000, bool validation = false,
            IDisposable inputLease = null)
        {
            if (validation)
            {
                ValidationArguments = arguments.ToArray();
                ValidationArgumentObserver?.Invoke(ValidationArguments);
            }
            else
            {
                ExportArguments = arguments.ToArray();
                RecorderRuntime.ExportArgumentObserver?.Invoke(ExportArguments);
            }
            var receipt = ReplayExportProcess.Run(MediaDependency.ExecutablePath, arguments, snapshot, job,
                started: _ =>
                {
                    producerLaunchSealed = true; // The native job owns this child now.
                    producerChanged?.Invoke(ProducerProof);
                },
                producerStopped: absent =>
                {
                    if (!absent)
                    {
                        // Maintenance reads this same proof; it must never
                        // reseal an export still between CreateProcess and Add.
                        producerLaunchSealed = false;
                        producerChanged?.Invoke(ProducerProof);
                    }
                    exportLifetime.ChildStopped(absent);
                }, timeoutMilliseconds: timeoutMilliseconds, checkStorage: checkStorage, inputLease: inputLease);
            if (validation)
            {
                LastValidation = receipt;
            }
            else
            {
                LastExport = receipt;
                exportProcesses.Add(receipt);
            }
            if (!receipt.Success)
            {
                receipt.ThrowIfRequestCanceled();
                if (receipt.ProducerAbsent)
                {
                    Log.Write(FormattableString.Invariant($"Replay export guard invocation: work={receipt.LastStorageCheckWorkMilliseconds:F3}ms; preceding idle={receipt.LastStorageCheckIdleMilliseconds:F3}ms; producer absent=True."));
                }
                throw new IOException("Replay save failed (" + receipt.Failure + "): "
                    + receipt.Error + " " + receipt.StandardError[..Math.Min(4096, receipt.StandardError.Length)]);
            }
        }
        public static Process StartProcess(string executable, IEnumerable<string> args, string workDirectory)
        {
            // Every FFmpeg sink authenticates bytes and retains a read-only lease
            // through CreateProcess, including callers that retained an older path.
            using (var lease = MediaDependency.OpenVerifiedExecutable(executable))
            {
                return StartVerifiedProcess(lease, args);
            }
        }
        internal static Process StartVerifiedProcess(MediaDependency.ExecutableLease lease, IEnumerable<string> args)
        {
            ArgumentNullException.ThrowIfNull(lease);
            var info = new ProcessStartInfo(lease.PathName, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = Path.GetDirectoryName(lease.PathName)
            };
            info.EnvironmentVariables["PATH"] = Environment.SystemDirectory;
            return lease.Start(info);
        }
        public static string Quote(string argument)
        {
            // CommandLineToArgvW quoting, including trailing backslashes before the closing quote.
            return "\"" + Regex.Replace(argument, "(\\\\*)\"", "$1$1\\\"").Replace("\0", "") +
                new string('\\', argument.Reverse().TakeWhile(c => c == '\\').Count()) + "\"";
        }
        internal static void TryDeleteFile(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        internal static void TryDeleteDirectory(string path)
        {
            try
            {
                Directory.Delete(path, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }
                disposed = true;
            }
            try
            {
                StopCapture();
            }
            finally
            {
                job.Dispose();
                lock (producerGate)
                {
                    // Latch evidence while the owned handle is still valid. No caller
                    // queries a disposed Process as a substitute for an exit receipt.
                    if (!captureProducerAbsent && process != null)
                    {
                        try
                        {
                            captureProducerAbsent = process.WaitForExit(5000);
                            if (captureProducerAbsent)
                            {
                                completedCaptureExitCode = process.ExitCode;
                            }
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or
                            System.ComponentModel.Win32Exception)
                        {
                        }
                    }
                    if (process != null)
                    {
                        process.Dispose();
                    }
                }
                if (!string.IsNullOrWhiteSpace(ErrorTail))
                {
                    Log.Write("Capture diagnostics: " + ErrorTail);
                }
            }
        }
    }
    public sealed class ReplayEngine : IDisposable
    {
        readonly Settings settings;
        readonly string cache;
        readonly IDisposable cacheLease;
        readonly object gate = new object();
        readonly Thread worker;
        readonly bool synthetic;
        readonly Func<WindowTargetSnapshot> windowTarget;
        readonly MonitorReplayBinding _monitorBinding;
        readonly CaptureLifecycle capture;
        CaptureSession session;
        readonly ReplayCache replays;
        readonly ReplayStorageCoordinator storage;
        CaptureSession storageSession;
        volatile bool draining;
        volatile bool _repairing;
        volatile bool resumeStorage;
        int preserveForStorage;
        internal bool StorageHeld => storage.Hold.Held;
        internal (ReplayQualificationContext Active, bool WaitingForWindow) PlaybackChangeState
        {
            get
            {
                lock (gate)
                {
                    // A restored window profile has no recipe until the user selects a target.
                    return (session?.ReferenceContext, settings.CaptureMode == "window" && session == null
                        && capture.ReadCaptureStatus().Phase == CapturePhase.WaitingForTarget);
                }
            }
        }
        internal bool Paused => capture.Paused;
        internal event Action<string> StorageWarning;
        readonly ReplaySaveNotifications saveNotifications = new ReplaySaveNotifications();
        readonly WorkerMicrophone microphone;
        ReplaySessionId? sessionId;
        (ReplaySessionId Id, long CutoffQpc, ReplaySourceLoss? Loss)? _pauseRequest;
        bool _pauseConfirmed;
        int recoveries;
        internal void SetSavePreferences(Settings next)
        {
            lock (gate)
            {
                settings.OnlyNewFootage = next.OnlyNewFootage;
                settings.OutputDirectory = next.OutputDirectory;
                settings.SaveKey = next.SaveKey;
                settings.SaveModifiers = next.SaveModifiers;
            }
        }
        // A stop in progress and an Only-new checkpoint both hide CanSave.
        // Neither gives settings or repair permission to discard the session.
        internal bool HasPausedHistory
        {
            get
            {
                lock (gate)
                {
                    return _pauseRequest.HasValue && capture.Paused;
                }
            }
        }
        // A missing executable can prevent Save itself. Repair in place while
        // the interrupted session owns the cutoff, even with no request yet.
        internal bool HoldInterruptedReplayForRepair()
        {
            // The command can reach the owner before the next status poll.
            capture.ReadCaptureStatus();
            lock (gate)
            {
                if (sessionId is not ReplaySessionId id)
                {
                    return false;
                }
                if (!replays.HasSourceLoss(id))
                {
                    if (capture.InterruptionQpc.HasValue)
                    {
                        throw new InvalidOperationException("Wait for the interrupted replay to finish stopping before repair.");
                    }
                    return false;
                }
                if (_repairing || draining || IsSaving || capture.Closing || !ProducerReleased)
                {
                    throw new InvalidOperationException("Wait for capture and replay saves to finish stopping before repair.");
                }
                _repairing = true;
                return true;
            }
        }

        internal void EndRepair() => _repairing = false;

        internal ReplayRequestStatus[] ReplayRequests => replays.GetRequests();
        internal string CancelReplay(Guid id) => replays.Cancel(id);
        bool ProducerReleased => storageSession == null && !storage.CapturePending &&
            !storage.Stopped && Volatile.Read(ref preserveForStorage) == 0;
        bool CaptureClosedSafely => ProducerReleased && !storage.Hold.Held;

        // A retained source can have a durable hold without a live producer
        // or a Pause command. With a guard the coordinator uses its in-memory
        // fence. Read the inactive profile outside replay admission, then
        // recheck the selected session and pause state under gate.
        (ReplaySessionId? Id, bool Paused, bool Held) CheckSaveStorage(bool submitting)
        {
            ReplaySessionId? id;
            bool paused;
            lock (gate)
            {
                paused = capture.Paused;
                id = HistorySession(paused);
            }
            // An idle poll has nothing to offer. A real request still needs
            // the reason for rejection, even before a session is available.
            if (!submitting && !id.HasValue)
            {
                return (null, paused, false);
            }
            if (paused && !ProducerReleased)
            {
                id = null;
            }
            return (id, paused, storage.Hold.Held);
        }

        bool AllowsSave(ReplaySessionId? expectedId, bool paused) =>
            expectedId.HasValue && expectedId == sessionId && !storage.Stopped &&
            (paused
                ? _pauseConfirmed && _pauseRequest?.Id == expectedId &&
                    capture.Paused && !capture.Closing && ProducerReleased
                : capture.AllowsReplaySave);

        // A paused producer must finish stopping before its history can be offered.
        ReplaySessionId? HistorySession(bool paused) =>
            paused && (!_pauseConfirmed || _pauseRequest?.Id != sessionId) ? null : sessionId;

        static bool HasAvailableReplay(ReplaySnapshot replay, bool paused) =>
            replay.HasCapacity && (!paused || !replay.Saving) &&
                replay.EligibleSeconds >= ReplayCache.MinimumSaveSeconds;

        internal bool CanSave
        {
            get
            {
                var (expectedId, paused, held) = CheckSaveStorage(submitting: false);
                if (!expectedId.HasValue || held)
                {
                    return false;
                }
                lock (gate)
                {
                    return AllowsSave(expectedId, paused) &&
                        HasAvailableReplay(replays.ReadSnapshot(sessionId, settings.OnlyNewFootage), paused);
                }
            }
        }

        internal (ReplaySnapshot Replay, bool CanSave, RecorderMetrics Metrics, CaptureStatus Interruption) ReadReplayStatus()
        {
            RecorderMetrics metrics;
            ReplaySessionId? id;
            bool paused;
            lock (gate)
            {
                paused = capture.Paused;
                id = HistorySession(paused);
                metrics = ReadCaptureMetrics();
            }
            // Observing exit can notify the host and start a drain on the same
            // session. Take the single queue sample after those callbacks.
            var interruption = ReadWorkerInterruption(metrics);
            CompleteMetrics(metrics);
            lock (gate)
            {
                if (paused != capture.Paused || id != HistorySession(paused))
                {
                    id = null;
                }
                bool allowed = !metrics.ReplayStorageSafetyHeld && AllowsSave(id, paused);
                var (replay, status) = replays.ReadWorkerStatus(id, settings.OnlyNewFootage);
                WriteReplayMetrics(metrics, status, replay.BufferedSeconds);
                return (replay, allowed && HasAvailableReplay(replay, paused), metrics, interruption);
            }
        }

        internal RecorderMetrics Metrics
        {
            get
            {
                RecorderMetrics result;
                lock (gate)
                {
                    var id = HistorySession(capture.Paused);
                    double buffered = id.HasValue ? replays.GetStatus(id.Value).BufferedSeconds : 0;
                    result = ReadCaptureMetrics();
                    WriteReplayMetrics(result, replays.LastKnownStatus, buffered);
                }
                CompleteMetrics(result);
                return result;
            }
        }

        RecorderMetrics ReadCaptureMetrics()
        {
            var result = session?.Metrics ?? new RecorderMetrics();
            result.SampledUtc = DateTime.UtcNow.ToString("o");
            result.Recoveries = recoveries;
            return result;
        }

        static void WriteReplayMetrics(RecorderMetrics result, ReplayCacheStatus storage, double bufferedSeconds)
        {
            var save = storage.LastSave;
            result.LastSaveMilliseconds = save?.Milliseconds ?? 0;
            result.LastSaveRequestId = save?.Request?.RequestId;
            result.LastSaveBytes = save?.Bytes ?? 0;
            result.LastSaveSucceeded = save?.Succeeded == true;
            result.ReplaySaveState = storage.Saving ? "Accepted"
                : save == null ? "None" : save.Succeeded ? "Saved" : save.State ?? "Failed";
            save?.WriteInterval(result);
            result.LastSaveValidation = save?.Validation?.Kind;
            result.LastSaveDecodedFrames = save?.Validation?.Frames ?? 0;
            result.LastSaveCodedPictures = save?.Validation?.CodedPictures ?? 0;
            result.LastSaveAudioPackets = save?.Validation?.AudioPackets ?? 0;
            result.LastSaveValidationMilliseconds = save?.Validation?.Milliseconds ?? 0;
            result.LastSaveTiming = save?.Timing;
            result.BufferedSeconds = bufferedSeconds;
            result.CacheBytes = storage.CacheBytes ?? -1; // Unknown inventory is not an empty cache.
            result.CacheBytesObservedUtc = storage.CacheBytesObservedUtc;
            storage.OutputDemand.WriteMetrics(result);
            result.ReplayStorageError = ReplayOutputDemand.Bounded(storage.StorageError, 512);
        }

        // Reading a durable storage hold can block. Keep it outside replay admission.
        void CompleteMetrics(RecorderMetrics result)
        {
            // The new launch can be waiting on its audio pipe before it owns the Save target.
            result.PendingVideoStartQpc = Volatile.Read(ref storageSession)?.PendingVideoStartQpc;
            storage.WriteMetrics(result);
        }

        internal bool IsSaving
        {
            get
            {
                return replays.IsSaving;
            }
        }
        internal void ValidateReplayCacheBudget(long proposedBudgetBytes) => replays.ValidateBudget(proposedBudgetBytes);
        internal event Action CaptureStatusChanged
        {
            add
            {
                capture.CaptureStatusChanged += value;
            }
            remove
            {
                capture.CaptureStatusChanged -= value;
            }
        }
        internal CaptureStatus ReadCaptureStatus() => capture.ReadCaptureStatus();
        internal CaptureStatus ReadForPresentation() => capture.ReadCaptureStatus(presenting: true);
        CaptureStatus ReadWorkerInterruption(RecorderMetrics metrics) =>
            metrics.CaptureProcessId == 0 && capture.ReadCaptureStatus() is { Phase: CapturePhase.Recovering } loss
                ? loss : null;
        public event Action<string, bool> SaveFinished;
        internal event Action<string, bool> SaveRejected;
        internal event Action<ReplaySaveResult> SaveCompleted;
        public event Action SaveStarted;
        internal event Action SaveQueued;
        public ReplayEngine(Settings config, string dataDirectory,
            bool startPaused = false) : this(config, dataDirectory, startPaused, false)
        {
        }
        internal ReplayEngine(Settings config, string dataDirectory, bool startPaused,
            bool syntheticSource) : this(config, dataDirectory, startPaused, syntheticSource, null)
        {
        }
        internal ReplayEngine(Settings config, string dataDirectory, bool startPaused, bool syntheticSource,
            Func<WindowTargetSnapshot> targetProvider, ReplayStorageCoordinator storageCoordinator = null,
            bool explicitStorageResume = false, ClosedReplayCheck closed = null, WorkerMicrophone microphone = null,
            MonitorReplayBinding monitor = null)
        {
            this.microphone = !syntheticSource && closed == null && config.SystemAudio ? microphone : null;
            windowTarget = targetProvider;
            storage = storageCoordinator ?? new ReplayStorageCoordinator(new ReplayStorageStopLatch(dataDirectory),
                new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes));
            resumeStorage = explicitStorageResume;
            _monitorBinding = syntheticSource ? null : MonitorReplayBinding.ForSelection(config, monitor);
            storage.Warning += ForwardStorageWarning;
            settings = config;
            capture = new CaptureLifecycle(startPaused || !explicitStorageResume && storage.Hold.Held);
            synthetic = syntheticSource;
            cache = ReplayCacheLocations.Current(config, dataDirectory);
            if (!synthetic && closed == null)
            {
                LoopbackAudio.PreselectPlayback(settings);
            }
            Directory.CreateDirectory(cache);
            cacheLease = new TrustedStorage.ProfileDirectoryLease(cache);
            cache = ((TrustedStorage.ProfileDirectoryLease)cacheLease).DirectoryPath;
            // Old-session and failed-cleanup material still consumes this profile's
            // budget. Startup must not erase it merely to admit new capture.
            try
            {
                replays = new ReplayCache(cacheDirectory: cache, cacheBudgetBytes: config.ReplayCacheBudgetBytes,
                    retainedDirectories: ReplayCacheLocations.Roots(config, dataDirectory),
                    volumeReservations: storage.CreateExportReservations());
                worker = new Thread(closed == null ? Run : () => RunClosed(closed))
                {
                    IsBackground = true,
                    Name = "Capture supervisor"
                };
                worker.Start();
            }
            catch
            {
                cacheLease.Dispose();
                throw;
            }
        }
        public void Restart(bool environmentChange = false) => capture.Restart(environmentChange);
        public void Pause(bool value)
        {
            if (value)
            {
                capture.ReadCaptureStatus();
            }
            long cutoffQpc = Stopwatch.GetTimestamp();
            bool resumeHeld = false;
            if (!value)
            {
                // Producer closure and catalog reads can wait on storage. Let a
                // concurrent save finish admission and recheck it under gate.
                if (capture.Paused)
                {
                    RequireResumeReady();
                }
                resumeHeld = storage.Hold.Held;
                if (resumeHeld)
                {
                    RequireStorageResume();
                }
                else if (capture.Paused && storage.Hold.Held)
                {
                    throw new IOException("Storage safety changed. Check storage before resuming.");
                }
            }
            Action notify;
            lock (gate)
            {
                if (!value && capture.Paused)
                {
                    if (draining || IsSaving || storageSession != null)
                    {
                        throw new IOException("Wait for capture and accepted replay saves to finish stopping.");
                    }
                    if (!resumeHeld && storage.Stopped)
                    {
                        throw new IOException("Storage safety changed. Check storage before resuming.");
                    }
                }
                if (resumeHeld)
                {
                    resumeStorage = true;
                }
                // Storage stops call capture.Pause directly. They never nominate a
                // replay. A repeated Pause cannot extend an existing cutoff.
                if (value != capture.Paused)
                {
                    _pauseRequest = null;
                    if (value && capture.CanRetainHistory && sessionId.HasValue)
                    {
                        long? changedQpc = capture.InterruptionQpc;
                        ReplaySourceLoss? loss = null;
                        if (changedQpc.HasValue && changedQpc.Value <= cutoffQpc)
                        {
                            cutoffQpc = changedQpc.Value;
                            // Neither a process exit nor a system change identifies the lost source.
                            loss = ReplaySourceLoss.Interruption;
                        }
                        _pauseRequest = (sessionId.Value, cutoffQpc, loss);
                    }
                    _pauseConfirmed = false;
                    if (!value)
                    {
                        Monitor.PulseAll(gate);
                    }
                }
                notify = capture.ChangePause(value);
            }
            notify?.Invoke();
        }
        internal void RequireResumeReady()
        {
            if (draining || IsSaving)
            {
                throw new IOException("Wait for capture and accepted replay saves to finish stopping.");
            }
            if (storageSession != null)
            {
                if (!storageSession.CaptureProducerAbsent)
                {
                    throw new IOException("Wait for capture producer absence to be confirmed.");
                }
                CompleteStorageCapture();
            }
        }
        internal void RequireStorageResume()
        {
            RequireResumeReady();
            bool window = settings.CaptureMode == "window";
            var canvas = window ? storage.LaunchCanvas(windowTarget?.Invoke()) : WindowCanvas.FullHd;
            storage.RequireResume(cache, settings.OutputDirectory, ReplayPlaybackKey.From(settings, canvas), window);
        }
        void ForwardStorageWarning(string reason) => StorageWarning?.Invoke(reason);
        void BeforeCaptureLaunch(CaptureSession source)
        {
            // An attempt can have started setup just before the repair.
            // Admit either its producer or the repair, never both.
            lock (gate)
            {
                if (_repairing)
                {
                    throw new InvalidOperationException("Waiting for recording engine repair.");
                }
                Volatile.Write(ref storageSession, source);
            }
            bool resume = resumeStorage;
            resumeStorage = false;
            Interlocked.Exchange(ref preserveForStorage, 0);
            storage.BeginCapture(source.ReferenceScope, source.DirectoryPath, settings.OutputDirectory, () =>
            {
                // Invalidate readiness before metadata/persistence. Request the
                // actual stop on a separate thread before writing the cause.
                capture.Pause(true);
                Interlocked.Exchange(ref preserveForStorage, 1);
                _ = Task.Run(() =>
                {
                    try
                    {
                        source.StopCapture();
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Storage stop could not confirm capture closure: " + ex);
                    }
                });
            }, resume, source.ProducerProof, settings.ReplayMinutes, source.PlaybackKey,
                source.OutputCalibration?.Revision,
                settings.CaptureMode == "window");
            try
            {
                replays.ValidateBudget(settings.ReplayCacheBudgetBytes);
            }
            catch (ReplayCacheBudgetExceededException ex)
            {
                storage.StopForStorageFailure(ex.Message);
                throw;
            }
            storage.StartSupervision();
        }
        void AfterCaptureLaunch(CaptureSession source) => storage.SealProducer(source.ProducerProof);
        void PreserveStorageSession(ReplaySessionId? id)
        {
            if (id.HasValue && (Volatile.Read(ref preserveForStorage) != 0 || storage.Hold.Held))
            {
                replays.PreserveSession(id.Value);
            }
        }
        void CompleteStorageCapture()
        {
            if (storageSession == null)
            {
                return;
            }
            bool absent = storageSession.CaptureProducerAbsent;
            storage.CompleteCapture(absent);
            if (storage.Stopped || storage.Hold.Held)
            {
                capture.Pause(true);
            }
            // Retain the latched process proof and actual audio-thread observer
            // while closure is unknown; a later explicit Resume may recheck it.
            if (absent)
            {
                Volatile.Write(ref storageSession, null);
            }
        }
        // A window observation can finish after a pause requested during
        // discovery. Use the earlier boundary, including on discovery failure.
        Task StopWindowAsync(ReplaySessionId id, ReplaySourceLoss loss)
        {
            long lostAtQpc = capture.InterruptionQpc ?? Stopwatch.GetTimestamp();
            lock (gate)
            {
                if (_pauseRequest is { } pause && pause.Id == id && pause.CutoffQpc <= lostAtQpc)
                {
                    return replays.StopSourceAcquisitionAsync(id, pause.CutoffQpc, pause.Loss);
                }
            }
            return replays.StopSourceAcquisitionAsync(id, lostAtQpc, loss);
        }
        // The supervisor stays with this session until Resume or shutdown.
        // No rediscovery, replacement producer or cache retirement can race it.
        void DetachReplay(ReplaySessionId? id)
        {
            long cutoffQpc;
            ReplaySourceLoss? reason;
            lock (gate)
            {
                if (!id.HasValue || sessionId != id)
                {
                    return;
                }
                session = null;
                if (_pauseRequest is not { } pause || pause.Id != id || !capture.Paused || capture.Closing)
                {
                    sessionId = null;
                    return;
                }
                cutoffQpc = pause.CutoffQpc;
                reason = pause.Loss;
                draining = true;
            }
            bool retained = false;
            try
            {
                // If loss froze this session before the callback requested
                // Pause, the cache keeps that first cutoff and its cause.
                var stopping = replays.StopSourceAcquisitionAsync(id.Value, cutoffQpc, reason);
                retained = ConfirmAfterStop(id.Value, stopping);
            }
            catch (Exception error)
            {
                RetirementFailed(id, error);
            }
            finally
            {
                draining = false;
            }
            lock (gate)
            {
                _pauseConfirmed = retained && _pauseRequest?.Id == id;
                while (_pauseConfirmed && capture.Paused && !capture.Closing)
                {
                    Monitor.Wait(gate);
                }
                sessionId = null;
                _pauseRequest = null;
                _pauseConfirmed = false;
            }
        }
        void RetireCapture(ReplaySessionId? id)
        {
            draining = true;
            try
            {
                if (id.HasValue)
                {
                    try
                    {
                        storage.StopAndPreserve(replays, id.Value,
                            () => storageSession == null || storageSession.CaptureProducerAbsent,
                            () => Volatile.Read(ref preserveForStorage) != 0);
                        CompleteStorageCapture();
                        PreserveStorageSession(id);
                    }
                    catch (Exception error)
                    {
                        RetirementFailed(id, error);
                    }
                    // Even a failed metadata/producer drain must join accepted
                    // saves before disposing their source/job. Its faulted stop
                    // task is retained by ReplayCache and can be reported again.
                    try
                    {
                        replays.RetireSessionAsync(id.Value).GetAwaiter().GetResult();
                    }
                    catch (Exception error)
                    {
                        RetirementFailed(id, error);
                    }
                }
                else
                {
                    try
                    {
                        storageSession?.Dispose();
                    }
                    catch (Exception error)
                    {
                        RetirementFailed(id, error);
                    }
                }
            }
            finally
            {
                try
                {
                    CompleteStorageCapture();
                }
                catch (Exception error)
                {
                    RetirementFailed(id, error);
                }
                finally
                {
                    draining = false;
                }
            }
        }
        void RetirementFailed(ReplaySessionId? id, Exception error) =>
            HoldStoppedCapture(id, "Capture retirement", error);

        void HoldStoppedCapture(ReplaySessionId? id, string operation, Exception error)
        {
            if (id.HasValue)
            {
                replays.PreserveSession(id.Value);
            }
            capture.Pause(true);
            try
            {
                storage.StopForStorageFailure(operation + " failed: " + error.Message);
            }
            catch (Exception persistence)
            {
                Log.Write(operation + " hold persistence failed: " + persistence);
            }
            Log.Write(operation + " retained its session: " + error);
        }
        internal int CaptureProcessId
        {
            get
            {
                lock (gate)
                {
                    return session == null ? 0 : session.ProcessId;
                }
            }
        }
        // Only the supervisor moves a stopped session through a replacement.
        // Save reads the nominated id under gate, never the incoming producer.
        ReplaySessionId? _retainedReplay;
        // Three accepted Saves can each own a different session. Leave room for one more slow
        // disposal before delaying new producers. The last retained session can still retire on
        // reset or shutdown, so the supervisor owns at most five tasks even when all are blocked.
        const int HistoryRetirementLimit = 4;
        readonly List<Task> _historyRetirements = [];

        bool TryBeginReplay(string message, out CaptureAttempt attempt)
        {
            if (_repairing)
            {
                attempt = default;
                return false;
            }
            _historyRetirements.RemoveAll(task => task.IsCompletedSuccessfully);
            if (_historyRetirements.Count < HistoryRetirementLimit)
            {
                return capture.TryBeginAttempt(message, out attempt);
            }

            // Poll only between producers. Keep the stopped replay available to Save and never
            // block the supervisor, hold an admission lock or reuse stale window observations.
            capture.WaitForHistoryRetirement();
            attempt = default;
            return false;
        }

        internal static ReplaySessionId SaveSource(ReplaySessionId? retained, ReplaySessionId current,
            double bufferedSeconds)
            => retained.HasValue && !(bufferedSeconds >= ReplayCache.MinimumSaveSeconds) ? retained.Value : current;

        void AttachReplay(ReplaySessionId id, CaptureSession source)
        {
            lock (gate)
            {
                session = source;
                sessionId = SaveSource(_retainedReplay, id, 0);
            }
        }

        bool TrySelectFreshReplay(CaptureAttempt attempt, ReplaySessionId id, out double bufferedSeconds)
        {
            bufferedSeconds = replays.GetStatus(id).BufferedSeconds;
            if (!(bufferedSeconds > 0))
            {
                return false;
            }
            if (!_retainedReplay.HasValue)
            {
                return true;
            }
            if (SaveSource(_retainedReplay, id, bufferedSeconds) != id)
            {
                return false;
            }
            lock (gate)
            {
                if (!capture.IsCurrent(attempt))
                {
                    return false;
                }
                sessionId = id;
            }
            ReleaseHistory();
            return true;
        }

        void CheckHistoryReset(long reset)
        {
            if (!_retainedReplay.HasValue)
            {
                return;
            }
            // A topology notification can coincide with a supported return.
            // Acknowledge only that notification, keeping any later intent.
            capture.AcknowledgeUnavailableEnvironmentChange(reset);
            if (!capture.CanRetainHistory)
            {
                ReleaseHistory();
            }
        }

        void ReleaseHistory()
        {
            if (_retainedReplay is not ReplaySessionId old)
            {
                return;
            }
            _retainedReplay = null;
            DetachReplay(old);
            // A safety stop can occur before the replacement has one
            // usable second. Preserve both sources under the same hold.
            PreserveStorageSession(old);
            // This producer and guard are already closed. Never release the
            // replacement's guard or wait on its supervisor for an old export.
            // Only the supervisor changes this list. The cache joins its
            // own retirement, but the engine also owns the failure handler.
            _historyRetirements.Add(RetireHistoryAsync(old));
        }

        void FinishWindowSession(ReplaySessionId id)
        {
            // A failed or empty replacement must not displace a confirmed
            // session. Only this engine's original window can be restored.
            bool keep = !_retainedReplay.HasValue && capture.CanRetainHistory &&
                CaptureClosedSafely && replays.HasConfirmedWindowHistory(id);
            lock (gate)
            {
                session = null;
                if (keep && sessionId == id)
                {
                    _retainedReplay = id;
                    return;
                }
            }
            DetachReplay(id);
            RetireCapture(id);
        }

        void RunClosed(ClosedReplayCheck check)
        {
            while (!capture.Closing)
            {
                CheckHistoryReset(capture.ResetRequest);
                if (!TryBeginReplay("Opening closed replay source…", out var attempt))
                {
                    Thread.Sleep(10);
                    continue;
                }
                if (check.Next() is not { } source)
                {
                    capture.EndAttempt(attempt);
                    break;
                }
                var id = replays.RegisterSession(source);
                AttachReplay(id, null);
                try
                {
                    if (_retainedReplay.HasValue)
                    {
                        TrySelectFreshReplay(attempt, id, out _);
                    }
                    check.WaitForReplacement(replays, id, () => !capture.IsCurrent(attempt));
                }
                finally
                {
                    capture.EndAttempt(attempt);
                    FinishWindowSession(id);
                }
            }
            ReleaseHistory();
        }
        // A supported source can return just as the retry wait begins. Leave
        // six of the ten seconds for acquisition, encoding and healthy output.
        internal static int RetryDelaySeconds(int failures) => failures switch
        {
            <= 0 => 0,
            1 => 2,
            _ => 4
        };

        void Run()
        {
            if (!synthetic && settings.CaptureMode == "window")
            {
                RunWindow();
                return;
            }
            int failures = 0;
            while (!capture.Closing)
            {
                CheckHistoryReset(capture.ResetRequest);
                if (!TryBeginReplay("Starting replay buffer…", out var attempt))
                {
                    Thread.Sleep(250);
                    continue;
                }
                CaptureSession current = null;
                ReplaySessionId? currentReplay = null;
                Task stopping = null;
                bool videoStalled = false;
                try
                {
                    settings.Validate();
                    current = new CaptureSession(settings, cache, synthetic, () => !capture.IsCurrent(attempt), null,
                        beforeLaunch: BeforeCaptureLaunch, afterLaunch: AfterCaptureLaunch, playbackPreselected: true,
                        microphone: microphone, monitor: _monitorBinding,
                        qualificationBinding: storage.SourceQualification);
                    currentReplay = replays.RegisterSession(current);
                    PreserveStorageSession(currentReplay);
                    var observed = current;
                    if (!capture.AttachProcess(attempt, () => observed.ProcessId != 0))
                    {
                        continue;
                    }
                    AttachReplay(currentReplay.Value, current);
                    bool maintenanceDue = true;
                    while (capture.IsCurrent(attempt))
                    {
                        // Sample video between the existing half-second cache
                        // passes without doubling disk inventory and pruning.
                        if (maintenanceDue)
                        {
                            replays.Maintain(currentReplay.Value);
                        }
                        var health = current.ReadHealth();
                        if (!synthetic && health.VideoOnlyStall)
                        {
                            videoStalled = true;
                            throw new IOException("Display unavailable. Waiting for video.");
                        }
                        if (!health.Healthy)
                        {
                            // The session logs diagnostics locally. Do not copy
                            // encoder output into a notification on the desktop.
                            throw new IOException(health.AudioInterruption ?? "Capture stopped advancing.");
                        }
                        if (!maintenanceDue)
                        {
                            maintenanceDue = true;
                            Thread.Sleep(250);
                            continue;
                        }
                        maintenanceDue = false;
                        if (TrySelectFreshReplay(attempt, currentReplay.Value, out double bufferedSeconds))
                        {
                            failures = 0;
                            int seconds = Math.Min(settings.ReplayMinutes * 60, (int)bufferedSeconds);
                            capture.Publish(attempt, CapturePhase.Buffering,
                                "Buffering · " + seconds + "s · " + settings.HotkeyText + " to save",
                                true, health.VideoProgressQpc);
                        }
                        Thread.Sleep(250);
                    }
                }
                catch (Exception ex)
                {
                    if (ex is ReplayCacheBudgetExceededException)
                    {
                        storage.StopForStorageFailure(ex.Message);
                    }
                    failures++;
                    lock (gate)
                    {
                        recoveries++;
                    }
                    string message = ex.Message.Split('\n')[0];
                    if (!synthetic && currentReplay.HasValue)
                    {
                        stopping = BeginDisplayLossAsync(currentReplay.Value, message, videoStalled);
                    }
                    else
                    {
                        capture.Publish(attempt, CapturePhase.Recovering, message, false);
                    }
                    Log.Write(ex.ToString());
                }
                finally
                {
                    // A newer change can arrive while a producer stops. The
                    // next attempt consumes the reset, not this observation.
                    if (!synthetic && currentReplay.HasValue && stopping == null)
                    {
                        stopping = BeginDisplayLossAsync(currentReplay.Value);
                    }
                    capture.EndAttempt(attempt);
                    if (stopping != null && currentReplay.HasValue && !_retainedReplay.HasValue &&
                        capture.CanRetainHistory && RetainDisplay(currentReplay.Value, stopping))
                    {
                        _retainedReplay = currentReplay;
                    }
                    if (currentReplay != _retainedReplay)
                    {
                        DetachReplay(currentReplay);
                    }
                    lock (gate)
                    {
                        session = null;
                        sessionId = _retainedReplay;
                    }
                    if (!_retainedReplay.HasValue || currentReplay != _retainedReplay)
                    {
                        RetireCapture(currentReplay);
                    }
                }
                int delay = RetryDelaySeconds(failures);
                for (int i = 0; i < delay * 10 && !capture.Closing && !capture.Paused && !capture.RestartPending; i++)
                {
                    Thread.Sleep(100);
                }
            }
            ReleaseHistory();
        }
        async Task RetireHistoryAsync(ReplaySessionId id)
        {
            try
            {
                await replays.RetireSessionAsync(id).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                RetirementFailed(id, error);
            }
        }
        bool ConfirmAfterStop(ReplaySessionId id, Task stopping)
        {
            stopping.GetAwaiter().GetResult();
            CompleteStorageCapture();
            if (!CaptureClosedSafely)
            {
                return false;
            }
            return ConfirmHistory(id);
        }

        bool ConfirmHistory(ReplaySessionId id)
        {
            var result = replays.ConfirmStoppedHistory(id);
            if (result == ReplayHistoryConfirmation.Unverified)
            {
                RetirementFailed(id,
                    new IOException("Completed footage could not be verified. The recording files were retained."));
            }
            return result == ReplayHistoryConfirmation.Available;
        }

        // Freeze the cache before notifying the owner. A callback can submit
        // a Save synchronously, including while the process is still draining.
        Task BeginDisplayLossAsync(ReplaySessionId id, string failure = null, bool videoStalled = false)
        {
            Task stopping;
            lock (gate)
            {
                long? changedQpc = capture.InterruptionQpc;
                if (!capture.CanRetainHistory || changedQpc == null && failure == null)
                {
                    return null;
                }
                // An audio or encoder failure alone says nothing about the display.
                var cause = videoStalled ? ReplaySourceLoss.Display : ReplaySourceLoss.Interruption;
                stopping = replays.StopSourceAcquisitionAsync(id, changedQpc ?? Stopwatch.GetTimestamp(), cause);
            }
            capture.SourceUnavailable(CapturePhase.Recovering,
                failure ?? "Checking the selected display after a system change.", producerInterrupted: true);
            return stopping;
        }

        bool RetainDisplay(ReplaySessionId id, Task stopping)
        {
            draining = true;
            try
            {
                PreserveStorageSession(id);
                return ConfirmAfterStop(id, stopping) && capture.CanRetainHistory;
            }
            catch (Exception error)
            {
                RetirementFailed(id, error);
                return false;
            }
            finally
            {
                draining = false;
            }
        }
        // Source loss retains only this session's completed footage. A new source
        // session starts a new buffer; discontinuous timelines are never joined.
        void RunWindow()
        {
            CaptureSession current = null;
            ReplaySessionId? currentReplay = null;
            CaptureAttempt attempt = default;
            var binding = new WindowReplayBinding();
            var recovery = new WindowReturnProbe();
            long generation = -1;
            bool capturing = false, awaitingLoss = false;
            bool privateAttempted = false;
            int failures = 0;
            WindowTargetSnapshot CheckReturn(WindowTargetSnapshot expected, WindowTargetSnapshot waiting)
            {
                var canvas = WindowReplayProfile.ClientCanvas(expected);
                bool Available() => !_repairing && !capture.Closing && !capture.Paused && !capture.RestartPending &&
                    !capturing && !awaitingLoss && (current == null || current.CaptureProducerAbsent) &&
                    CaptureClosedSafely;
                bool Current()
                {
                    if (!Available())
                    {
                        return false;
                    }
                    var actual = binding.Verify(windowTarget());
                    return ScreenshotCapture.SameTarget(expected, actual) &&
                        WindowReplayProfile.ClientCanvas(actual) == canvas;
                }

                if (!recovery.Ready || !Available() || !canvas.HasValue)
                {
                    return recovery.Waiting(waiting, canvas);
                }
                try
                {
                    // This is a read-only observation. Check the real profile
                    // before it, then use normal admission for the new session.
                    if (!recovery.TryAdmit(storage, cache, settings, canvas.Value))
                    {
                        return recovery.Waiting(waiting, canvas);
                    }
                }
                catch (Exception error)
                {
                    HoldStoppedCapture(currentReplay, "Window recovery storage check", error);
                    return waiting;
                }
                // Pause can invalidate the reader immediately. Do not accept
                // Resume until the process and its last pipe read have joined.
                draining = true;
                try
                {
                    using var pictures = new WindowMotion(expected,
                        MediaDependency.SupportsWindowEpoch ? Stopwatch.GetTimestamp() : null);
                    if (!recovery.Observe(expected, pictures, Current))
                    {
                        return recovery.Waiting(waiting, canvas);
                    }
                    return binding.CheckDelivery(expected, false, pictures);
                }
                finally
                {
                    draining = false;
                }
            }

            // A producer exit can precede the first unavailable poll. Keep
            // that freeze time even if the window returned before discovery.
            void ConfirmWindowStop()
            {
                if (awaitingLoss && !capturing && currentReplay.HasValue &&
                    current.CaptureProducerAbsent && CaptureClosedSafely && capture.CanRetainHistory)
                {
                    ConfirmHistory(currentReplay.Value);
                    awaitingLoss = false;
                }
            }
            try
            {
                while (!capture.Closing)
                {
                    if (privateAttempted && !capturing)
                    {
                        // A return probe or relaunch would be a second acquisition.
                        break;
                    }
                    var (paused, reset) = capture.ReadSupervisorRequest();
                    WindowTargetSnapshot target = null;
                    try
                    {
                        // Pause must drain the old session even if window discovery fails.
                        // Only a real observation can acknowledge a source change.
                        if (!paused)
                        {
                            target = windowTarget == null
                                ?
                                    new WindowTargetSnapshot
                                    {
                                        Phase = CapturePhase.WaitingForTarget,
                                        Reason = "Window capture is available only through the independent Windows worker."
                                    }
                                : binding.Verify(windowTarget());
                        }
                        if (!capturing)
                        {
                            var observed = target == null ? null : WindowReplayProfile.ForSession(target, null);
                            target = binding.BeforeLaunch(observed, Environment.TickCount64,
                                capture.Paused || capture.RestartPending, out int waitMilliseconds);
                            if (waitMilliseconds > 0)
                            {
                                Thread.Sleep(waitMilliseconds);
                                continue;
                            }
                            if (observed?.Available == true && !target.Available &&
                                observed.Generation == binding.InterruptedGeneration)
                            {
                                if (storage.Bounded != null)
                                {
                                    // A read-only motion probe is an additional acquisition too.
                                    break;
                                }
                                target = WindowReplayProfile.ForSession(CheckReturn(observed, target), null);
                            }
                        }
                        else if (target != null)
                        {
                            bool stalled = target.Available && target.Generation == generation &&
                                current.ReadHealth().WindowVideoInterrupted;
                            target = WindowReplayProfile.ForSession(binding.CheckDelivery(target, stalled),
                                generation);
                        }
                        if (capture.Paused || capture.RestartPending || target?.Available != true ||
                            (capturing && target.Generation != generation))
                        {
                            Task stopping = null;
                            if (capturing && !capture.Paused)
                            {
                                PreserveStorageSession(currentReplay);
                                var cause = WindowTargetSnapshot.LossCause(target?.Phase);
                                stopping = StopWindowAsync(currentReplay.Value, cause);
                            }
                            if (target != null)
                            {
                                if (!target.Available || _retainedReplay.HasValue)
                                {
                                    capture.AcknowledgeUnavailableEnvironmentChange(reset);
                                }
                                capture.WindowChanged(target, capturing ? generation : null,
                                    producerInterrupted: stopping != null);
                            }
                            if (stopping != null)
                            {
                                stopping.GetAwaiter().GetResult();
                                CompleteStorageCapture();
                                capturing = false;
                                if (privateAttempted && target?.Phase == CapturePhase.TargetMinimized &&
                                    current.CaptureProducerAbsent && CaptureClosedSafely &&
                                    storage.Bounded.CanAwaitRestoration)
                                {
                                    // Only the reviewed two-capture scenario can await restoration.
                                    // OpenSegments still gates the second launch on a completed retained save.
                                    privateAttempted = false;
                                }
                            }
                            ConfirmWindowStop();
                            if (capture.Paused || capture.RestartPending)
                            {
                                // A mode change can precede minimization. Re-read the
                                // target after drain, even if the request did not change.
                                if (stopping != null || capture.ResetRequest != reset)
                                {
                                    continue;
                                }
                                binding.ResetDelivery();
                                capturing = false;
                                if (currentReplay.HasValue)
                                {
                                    FinishWindowSession(currentReplay.Value);
                                    current = null;
                                    currentReplay = null;
                                }
                                CheckHistoryReset(reset);
                                capture.CompleteReset(reset);
                                if (target is { Available: false })
                                {
                                    capture.SourceUnavailable(target.Phase, target.Reason,
                                        recoveryWarningId: target.RecoveryWarningId);
                                }
                                // Refresh geometry and generation after a reset
                                // before launching on a formerly active canvas.
                                if (!capture.Paused && target?.Available == true)
                                {
                                    continue;
                                }
                            }
                            if (capture.Paused || target?.Available != true)
                            {
                                Thread.Sleep(250);
                                continue;
                            }
                        }
                        if (!capturing)
                        {
                            if (capture.Closing)
                            {
                                break;
                            }
                            if (currentReplay.HasValue)
                            {
                                ConfirmWindowStop();
                                FinishWindowSession(currentReplay.Value);
                                current = null;
                                currentReplay = null;
                            }
                            awaitingLoss = false;
                            if (!TryBeginReplay(target.Reason, out attempt))
                            {
                                Thread.Sleep(250);
                                continue;
                            }
                            settings.Validate();
                            var expected = target;
                            var starting = attempt;
                            privateAttempted = storage.Bounded != null;
                            current = new CaptureSession(settings, cache, false, () => !capture.IsCurrent(starting),
                                target,
                                () => binding.CheckLaunch(expected, windowTarget(), capture, starting,
                                    Volatile.Read(ref storageSession)?.WindowInputLost == true),
                                BeforeCaptureLaunch, AfterCaptureLaunch, playbackPreselected: true,
                                microphone: microphone,
                                qualificationBinding: storage.SourceQualification, bounded: storage.Bounded);
                            currentReplay = replays.RegisterSession(current);
                            PreserveStorageSession(currentReplay);
                            var verified = binding.Verify(windowTarget());
                            if (!verified.Available || verified.Generation != expected.Generation)
                            {
                                capture.WindowChanged(verified, expected.Generation);
                                // This source was never attached. The next valid
                                // selection may never arrive to retire its guard.
                                RetireCapture(currentReplay);
                                current = null;
                                currentReplay = null;
                                continue;
                            }
                            var observed = current;
                            if (!capture.AttachProcess(attempt, () => observed.ProcessId != 0))
                            {
                                RetireCapture(currentReplay);
                                current = null;
                                currentReplay = null;
                                continue;
                            }
                            generation = target.Generation;
                            recovery.ProducerAttached();
                            binding.ResetDelivery();
                            capturing = true;
                            awaitingLoss = true;
                            AttachReplay(currentReplay.Value, current);
                        }
                        replays.Maintain(currentReplay.Value);
                        // Remember a stall or exit detected during maintenance, even
                        // if a late frame arrives before the next target poll.
                        var health = current.ReadHealth();
                        if (!binding.CheckDelivery(target, health.WindowVideoInterrupted).Available)
                        {
                            continue;
                        }
                        if (!health.Healthy)
                        {
                            throw new IOException(health.AudioInterruption ?? "Window capture stopped advancing.");
                        }
                        if (TrySelectFreshReplay(attempt, currentReplay.Value, out double bufferedSeconds))
                        {
                            failures = 0;
                            capture.Publish(attempt, CapturePhase.Buffering,
                                "Buffering · " + (int)bufferedSeconds + "s · " + target.ApplicationName,
                                true, health.VideoProgressQpc);
                        }
                        current.WaitForWindowPoll();
                    }
                    catch (Exception ex)
                    {
                        if (ex is ReplayCacheBudgetExceededException)
                        {
                            storage.StopForStorageFailure(ex.Message);
                        }
                        bool discoveryFailed = !capturing && target == null;
                        draining = true;
                        try
                        {
                            PreserveStorageSession(currentReplay);
                            var stopping = currentReplay.HasValue
                                ? StopWindowAsync(currentReplay.Value, ReplaySourceLoss.Interruption) : null;
                            string message = ex.Message.Split('\n')[0];
                            if (capturing && stopping != null)
                            {
                                capture.SourceUnavailable(CapturePhase.Recovering, message, producerInterrupted: true);
                            }
                            else if (discoveryFailed)
                            {
                                capture.DiscoveryFailed(reset, message);
                            }
                            else
                            {
                                capture.Publish(attempt, CapturePhase.Recovering, message, false);
                            }
                            capture.EndAttempt(attempt);
                            if (stopping != null)
                            {
                                stopping.GetAwaiter().GetResult();
                            }
                            else
                            {
                                storageSession?.Dispose();
                            }
                        }
                        catch (Exception closure)
                        {
                            RetirementFailed(currentReplay, closure);
                            RetireCapture(currentReplay);
                            current = null;
                            currentReplay = null;
                        }
                        finally
                        {
                            try
                            {
                                CompleteStorageCapture();
                            }
                            catch (Exception closure)
                            {
                                RetirementFailed(currentReplay, closure);
                            }
                            finally
                            {
                                draining = false;
                            }
                        }
                        capturing = false;
                        if (ex is WindowLaunchInterruptedException)
                        {
                            continue;
                        }
                        lock (gate)
                        {
                            recoveries++;
                        }
                        Log.Write(ex.ToString());
                        failures++;
                        if (discoveryFailed)
                        {
                            WaitForWindowDiscoveryRetry(reset, failures);
                            continue;
                        }
                        // Keep observing a known window while the encoder backs off.
                        binding.DelayEncoderRetry(Environment.TickCount64, failures);
                        Thread.Sleep(100);
                    }
                }
            }
            finally
            {
                capture.EndAttempt(attempt);
                lock (gate)
                {
                    session = null;
                    sessionId = null;
                }
                RetireCapture(currentReplay);
                ReleaseHistory();
            }
        }

        void WaitForWindowDiscoveryRetry(long observedReset, int failures)
        {
            // A pending Resume must not cancel its own retry. Only a
            // new command may interrupt the failed provider's delay.
            long retryAtMilliseconds = Environment.TickCount64 + RetryDelaySeconds(failures) * 1000;
            while (!capture.Closing && !capture.Paused && capture.ResetRequest == observedReset)
            {
                long remainingMilliseconds = retryAtMilliseconds - Environment.TickCount64;
                if (remainingMilliseconds <= 0)
                {
                    return;
                }
                Thread.Sleep((int)Math.Min(100, remainingMilliseconds));
            }
        }

        public void Save(string applicationName = null)
            => SubmitSave(Stopwatch.GetTimestamp(), applicationName);
        internal SaveSubmission SubmitSave(long triggerQpc, string applicationName)
        {
            SaveSubmission submission;
            try
            {
                var (expectedId, paused, held) = CheckSaveStorage(submitting: true);
                lock (gate)
                {
                    if (capture.Closing)
                    {
                        submission = new SaveSubmission("Recorder is stopping.", null);
                    }
                    else if (held || storage.Stopped)
                    {
                        submission = new SaveSubmission(ReplayRejections.StorageHold, null);
                    }
                    else if (!AllowsSave(expectedId, paused))
                    {
                        submission = new SaveSubmission(capture.Paused
                            ? ReplayRejections.PausedEmpty
                            : "The replay buffer is warming up or recovering.", null);
                    }
                    else if (paused && replays.IsSaving)
                    {
                        submission = new SaveSubmission("Wait for the accepted replay to finish before saving again.", null);
                    }
                    else
                    {
                        submission = replays.TrySave(sessionId.Value, triggerQpc,
                            ApplicationFolders.Destination(settings.OutputDirectory, applicationName),
                            settings.OnlyNewFootage);
                    }
                    // Preserve admission order even when consecutive Save calls
                    // arrive on different threads and the first export is fast.
                    if (submission.Queued)
                    {
                        ReplaySaveNotifications.Start(SaveQueued);
                    }
                    if (submission.Accepted)
                    {
                        _ = saveNotifications.Observe(submission.Completion, submission.Queued ? null : SaveStarted,
                            SaveFinished, SaveCompleted);
                    }
                }
            }
            catch (Exception ex)
            {
                NotifySave(ex.Message, false);
                return new SaveSubmission(ex.Message, null);
            }
            if (!submission.Accepted)
            {
                NotifySave(submission.Rejection, false);
            }
            return submission;
        }
        void NotifySave(string message, bool success)
        {
            ReplaySaveNotifications.Finish(SaveFinished, message, success);
            ReplaySaveNotifications.Finish(SaveRejected, message, success);
        }
        public void Dispose()
        {
            capture.Close();
            lock (gate)
            {
                Monitor.PulseAll(gate);
            }
            // Keep the worker's protected profile lease until retirement actually
            // completes. Export has its own timeout; elapsed join time is not cleanup.
            worker.Join();
            try
            {
                Task.WhenAll(_historyRetirements).GetAwaiter().GetResult();
            }
            finally
            {
                try
                {
                    replays.CloseAsync().GetAwaiter().GetResult();
                }
                catch (Exception error)
                {
                    RetirementFailed(null, error);
                }
                finally
                {
                    storage.Warning -= ForwardStorageWarning;
                    cacheLease.Dispose();
                }
            }
        }
    }
}
