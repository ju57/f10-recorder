using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Forms = System.Windows.Forms;

namespace F10Recorder;

// Opt-in, private source and retained Save diagnostic. No production admission.
internal static class WindowMeasurement
{
    internal const string Plan = """
        Private functional check only. No ordinary worker admission or calibration is issued.
        Preview with --window-measure-plan <fresh-root> close|restore|minute before --window-measure.
        Keep pointer outside the top-right 768x384 throughout capture.
        Owned visible borderless 1920x1080 fixture and default loopback. May take focus.
        Quiet coded WASAPI playback, 60 FPS NVENC, no system volume or device changes.
        Close runs one session. Restore minimizes, saves, restores and closes in a second session.
        7 closed rows per session, up to 12 s wait plus initialization and shutdown.
        Actual post-loss ReplayCache Save on a private ledger, 32 MiB input cap per export.
        90 s controller plus cleanup, 512 MiB output stop 384 MiB, 64 MiB
        scratch stop 32 MiB, keep 100 GiB free on each affected volume. Preserve all recordings and reports.
        Minute instead runs one close after 63 rows, 72 s capture wait, 120 s total plus cleanup.
        Sparse playback at 6, 8, 30, 32, 56 and 58 s, capped at 78 s. Closed input limit 192 MiB.
        Minute output budget 1536 MiB stop at 1152 MiB. Same scratch budget and free floor.
        No games, desktop capture, vendor settings, startup, installation or activation.
        """;
    internal static string Preview(string root, string mode)
    {
        var trial = FunctionalCapture.Measurement(root, mode);
        var footprint = trial.Footprint;
        return JsonSerializer.Serialize(new
        {
            mode, effects = Plan, footprint, captureStarted = false, verification = trial.Verification,
            sharedVolumeCommitment = footprint.OutputBudget + footprint.ScratchBudget,
            policy = "Combine commitments on a shared volume. Keep the free floor on each affected volume."
        });
    }

    [DllImport("dwmapi.dll")] static extern int DwmFlush();

    internal sealed class CounterWindow : Forms.Form
    {
        internal int Number;
        readonly bool _background;
        protected override bool ShowWithoutActivation => _background;
        protected override Forms.CreateParams CreateParams
        {
            get
            {
                var style = base.CreateParams;
                if (_background)
                {
                    // Keep the fixture unowned for ordinary worker enumeration.
                    // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, without WS_EX_APPWINDOW.
                    style.ExStyle = (style.ExStyle & ~0x40000) | 0x08000080;
                }
                return style;
            }
        }
        internal CounterWindow(bool background = false)
        {
            _background = background;
            FormBorderStyle = Forms.FormBorderStyle.None;
            StartPosition = Forms.FormStartPosition.Manual;
            Bounds = new(0, 0, 1920, 1080);
            DoubleBuffered = true; BackColor = System.Drawing.Color.FromArgb(32, 72, 52);
            Text = "F10 selected-window clock check";
        }
        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            base.OnPaint(e);
            for (int bit = 0; bit < 16; bit++)
            {
                bool on = (Number & (1 << bit)) != 0;
                e.Graphics.FillRectangle(on ? System.Drawing.Brushes.White : System.Drawing.Brushes.Black, 64 + bit * 64, 64, 64, 64);
                e.Graphics.FillRectangle(!on ? System.Drawing.Brushes.White : System.Drawing.Brushes.Black, 64 + bit * 64, 128, 64, 64);
            }
            e.Graphics.FillRectangle(System.Drawing.Brushes.Cyan, Number * 5 % 1820, 400, 64, 64);
        }
    }

    internal static int Fixture(string root)
    {
        using var form = new CounterWindow();
        using var paints = new StreamWriter(new FileStream(Path.Combine(root, "paint.csv"), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        using var timer = new Forms.Timer { Interval = 8 };
        var lifetime = Stopwatch.StartNew();
        void RecordTransition(string name, long start, long end)
        {
            using var output = File.Open(Path.Combine(root, name + "-transition.json"), FileMode.CreateNew);
            JsonSerializer.Serialize(output, new { start, end, frequency = Stopwatch.Frequency });
        }
        timer.Tick += (_, _) =>
        {
            if (lifetime.Elapsed.TotalSeconds > 95) { form.Close(); return; }
            if (File.Exists(Path.Combine(root, "close")))
            {
                long beforeClose = Stopwatch.GetTimestamp();
                form.Close();
                long afterClose = Stopwatch.GetTimestamp();
                Require(form.IsDisposed, "Fixture close was cancelled.");
                RecordTransition("close", beforeClose, afterClose);
                return;
            }
            if (File.Exists(Path.Combine(root, "minimize")))
            {
                bool restore = File.Exists(Path.Combine(root, "restore"));
                var next = restore ? Forms.FormWindowState.Normal : Forms.FormWindowState.Minimized;
                if (form.WindowState != next)
                {
                    long start = Stopwatch.GetTimestamp();
                    form.WindowState = next;
                    long end = Stopwatch.GetTimestamp();
                    Require(form.WindowState == next, "Fixture transition failed.");
                    RecordTransition(restore ? "restore" : "minimize", start, end);
                }
                if (!restore)
                {
                    return;
                }
            }
            form.Number++;
            long before = Stopwatch.GetTimestamp();
            form.Refresh();
            Marshal.ThrowExceptionForHR(DwmFlush());
            paints.WriteLine($"{form.Number},{before},{Stopwatch.GetTimestamp()}");
            if (form.Number % 30 == 0)
            {
                paints.Flush();
            }
        };
        timer.Start();
        Forms.Application.Run(form);
        return 0;
    }

    static void Require(bool condition, string reason)
    {
        if (!condition)
        {
            throw new IOException(reason);
        }
    }
    static void Write(string root, string name, object value) =>
        File.WriteAllText(Path.Combine(root, name + ".json"), JsonSerializer.Serialize(value, new JsonSerializerOptions { IncludeFields = true }));

    internal static int Run(string root, string mode, Action<CapturePhase, nint> notify = null)
    {
        Require(Path.GetFileNameWithoutExtension(Environment.ProcessPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            && !Path.Exists(root), "Use dotnet and a fresh private root.");
        bool minute = mode == "minute";
        var trial = FunctionalCapture.Measurement(root, mode);
        var footprint = trial.Footprint;
        long budget = footprint.OutputBudget, stop = budget - footprint.OutputShutdown, floor = footprint.MinimumFree;
        using var disk = footprint.Begin(root, budget, stop, floor, budget);
        TrustedStorage.CreatePrivateDirectory(root);
        trial.RecordScope();
        RecorderHost.Initialize(root);
        var timer = Stopwatch.StartNew();
        using var watch = FunctionalWatchdog.Start(trial.ControllerLimit, timer);
        string Dir(string name)
        {
            string path = Path.Combine(root, name);
            TrustedStorage.CreatePrivateDirectory(path);
            return path;
        }
        void Signal(string name) => File.WriteAllText(Path.Combine(root, name), "1");
        Process fixture = null;
        using var fixtureJob = new Native.ProcessJob();
        try
        {
            MediaDependency.RootDirectory = Dir("media");
            Directory.CreateDirectory(Path.GetDirectoryName(MediaDependency.ExecutablePath));
            using (var input = TrialCopies.OpenFixture(Path.Combine(AppContext.BaseDirectory, "engine", "ffmpeg-queue.exe"), MediaDependency.ExecutableSha256))
            using (var copy = File.Open(MediaDependency.ExecutablePath, FileMode.CreateNew, FileAccess.Write)) input.CopyTo(copy);
            MediaDependency.ResolveExecutable();
            var authority = Dir("ledger");
            disk.PollOutput();
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "F10Recorder.WorkerChecks.exe"))
                { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--window-signal-fixture", root } };
            fixture = Process.Start(start);
            fixtureJob.Add(fixture);
            void Guard()
            {
                disk.PollOutput();
                watch.Poll();
            }
            void Until(Func<bool> done, double seconds, string reason)
            {
                watch.Until(done, seconds, reason, Guard);
            }
            WindowCaptureChoice choice = null;
            Until(() => { fixture.Refresh(); choice = WindowCaptureTarget.Inspect(fixture.MainWindowHandle);
                return choice?.ProcessId == fixture.Id; }, 5, "Owned window missing.");
            var config = new Settings { CaptureMode = "window", WindowExecutable = choice.Executable, WindowClass = choice.ClassName,
                ReplayMinutes = 1, FramesPerSecond = 60, BitrateMbps = 20, VideoCodec = "h264_nvenc", SystemAudio = trial.UsesSystemAudio };
            using var row = new WindowPickerItem(choice);
            using var target = new WindowCaptureTarget(config, row.Selection);
            bool normalExit = true;
            string profile = null;
            long generation = 0;
            void Measure(string transition)
            {
                string run = Dir(transition + "-evidence");
                string buffer = Dir(Path.Combine(transition + "-evidence", "buffer"));
                string clips = Dir(Path.Combine(transition + "-evidence", "clips"));
                config.OutputDirectory = clips;
                var original = target.Read();
                Require(original.Available && original.ProcessId == fixture.Id && original.Generation > generation
                    && WindowReplayProfile.ReferenceSize(original), "Expected a new generation of the original 1080p window.");
                generation = original.Generation;
                bool Valid() => ScreenshotCapture.SameTarget(original, target.Read());
                using var trace = new WindowAllocationTrace(run, buffer, clips);
                using var render = new WindowTones(run, minute);
                void Check()
                {
                    Guard(); trace.Check(); render.Check();
                }
                Check();
                trial.BeginCapture();
                trace.Phase("capture");
                using var session = new CaptureSession(config, buffer, false, () => { Check(); return false; }, original, Valid,
                    beforeLaunch: source =>
                    {
                        source.RetainEvidence = true;
                        Check();
                        watch.Arm(source.StopCapture);
                        Require(source.ContinuousPlayback, "Playback endpoint unavailable at launch.");
                        Require(source.WindowProfile != null && source.WindowProfile.EndpointHash == ReplayReferenceModel.Hash(render.Endpoint)
                            && source.ReferenceScope == source.WindowProfile.Scope(1), "Source or endpoint changed.");
                        profile ??= source.ReferenceScope;
                        Require(profile == source.ReferenceScope, "Prepared profile changed.");
                        var clock = source.AcquisitionClock;
                        Write(run, "source", new { mode, noticeRequired = notify != null, transitionTimingRequired = true,
                            recoveryTimingRequired = mode == "restore", playbackContinuityRequired = true,
                            original.Generation, clock.QpcEpoch, clock.QpcFrequency, clock.BridgeUncertaintyTicks,
                            source.WindowProfile, source.ReferenceScope, argumentsHash = ReplayReferenceModel.Hash(source.CaptureArguments),
                            arguments = source.CaptureArguments.Select(WindowCaptureTarget.RedactHandle), source.DirectoryPath, fixture.Id, fixture.StartTime,
                            exporter = ReplayReferenceModel.ExporterIdentity });
                    });
                // Cache joins any active export before disposal of the capture job.
                using var cache = new ReplayCache(cacheDirectory: buffer,
                    volumeReservations: new ReplayVolumeReservations(authority, ReplayStorageSafety.MinimumBytes));
                var source = (IReplaySessionSource)session;
                var id = cache.RegisterSession(new WindowRetainedChecks.ClosedReplay(source, minute
                    ? WindowRetainedChecks.SampleLimits.Minute : WindowRetainedChecks.SampleLimits.ShortAudio));
                cache.PreserveSession(id);
                long? firstHealthySegmentQpc = null;
                Until(() =>
                {
                    Check();
                    Require(session.ContinuousPlayback, "Playback interrupted during acquisition.");
                    Require(Valid() && session.Healthy, "Capture or target failed. " + session.ErrorTail);
                    var rows = source.ReadSegments();
                    session.CheckCaptureHealth(rows.Count == 0 ? 0 : rows[^1].End);
                    if (firstHealthySegmentQpc == null && rows.Count >= 1)
                    {
                        firstHealthySegmentQpc = Stopwatch.GetTimestamp();
                        notify?.Invoke(CapturePhase.Buffering, (nint)choice.Handle);
                    }
                    return rows.Count >= (minute ? 63 : 7);
                }, trial.SegmentWaitSeconds, "Insufficient closed history.");
                long requested = Stopwatch.GetTimestamp();
                CapturePhase expected = transition == "close" ? CapturePhase.TargetClosed : CapturePhase.TargetMinimized;
                watch.Until(() => target.Read().Phase == expected, 2, "Unexpected window state.",
                    Guard, () => Signal(transition));
                long lost = Stopwatch.GetTimestamp();
                notify?.Invoke(expected, (nint)choice.Handle);
                trace.Phase("stopping");
                // Preserve both observations and finish the drain even on audio failure.
                bool playbackBeforeStop = session.ContinuousPlayback;
                var stopping = cache.StopWindowAcquisitionAsync(id, lost);
                while (!stopping.Wait(30))
                {
                    Check();
                }
                long absent = Stopwatch.GetTimestamp();
                render.Stop();
                Require(session.CaptureProducerAbsent && session.HasExited && !target.Read().Available, "Missing producer closure.");
                trial.ConfirmStopped(session.CaptureProducerAbsent && session.HasExited, expected,
                    target.Read().Phase);
                watch.Arm(null);
                trace.Phase("closed");
                if (transition == "close")
                {
                    Require(fixture.WaitForExit(3000) && fixture.ExitCode == 0, "Fixture exit missing.");
                }
                Write(run, "closure", new { requested, lost, absent, firstHealthySegmentQpc, session.CaptureExitCode, session.CaptureProducerAbsent,
                    phase = expected.ToString(), fixtureExited = fixture.HasExited, session.ErrorTail,
                    playbackBeforeStop, playbackAfterStop = session.ContinuousPlayback });
                Require(playbackBeforeStop && session.ContinuousPlayback, "Playback interrupted before producer closure.");
                cache.ConfirmStoppedHistory(id);
                normalExit &= session.CaptureExitCode == 0;
                Require(!Directory.EnumerateFiles(clips, "*.mp4").Any(), "Unexpected automatic save.");
                Check();
                trace.Phase("export");
                trial.BeginClosedSave();
                var save = cache.TrySave(id, Stopwatch.GetTimestamp(), clips);
                Require(save.Accepted, save.Rejection);
                try
                {
                    while (!save.Completion.Wait(30))
                    {
                        Check();
                    }
                }
                catch { cache.Cancel(save.Request.RequestId); throw; }
                var result = save.Completion.GetAwaiter().GetResult();
                Require(result.Succeeded && result.Validation.PublicationIdentityBound && source.OutputProducerStopped,
                    result.Error ?? "Unconfirmed publication.");
                trace.Phase("published");
                Write(run, "saved", new { result.File, result.Interval.Start, result.Interval.End, result.Validation, session.CaptureExitCode,
                    save.Request.RequestedQpc, published = Stopwatch.GetTimestamp(), extent = ReplayStorage.Observe(result.File) });
                Require(!minute || Math.Abs(result.Interval.Seconds - 60) < 1e-9, "Incomplete one-minute replay.");
                cache.RetireSessionAsync(id).GetAwaiter().GetResult();
                Require(!cache.TrySave(id, Stopwatch.GetTimestamp(), clips).Accepted, "Retired session accepted Save.");
                Console.WriteLine($"{transition} -> {expected}, encoder exit {session.CaptureExitCode}, saved {result.Interval.Seconds:F3} s");
            }
            if (mode == "restore")
            {
                Measure("minimize");
                Signal("restore");
                Until(() => target.Read().Available, 3, "Original did not restore.");
            }
            Measure("close");
            Guard();
            Require(normalExit, "Nonzero or unknown capture exit. Retained media requires separate review.");
            trial.CheckCounts();
            disk.Completed = true;
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(root, "failure.txt"), ex.ToString()); Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (fixture != null)
            {
                if (!fixture.HasExited) { Signal("close"); if (!fixture.WaitForExit(3000)) { fixture.Kill(); fixture.WaitForExit(3000); } }
                Write(root, "fixture", new { fixture.Id, fixture.HasExited, fixture.ExitCode, seconds = timer.Elapsed.TotalSeconds });
                fixture.Dispose();
            }
        }
    }

    // Keep playback independent of storage and export waits, even if an
    // unexpected synchronous operation blocks the controller.
    sealed class WindowTones : IDisposable
    {
        readonly CalibrationSourceReference _render;
        readonly ManualResetEventSlim _finish = new(false);
        readonly Task _lifetime;
        internal string Endpoint => _render.Endpoint;
        internal WindowTones(string run, bool minute)
        {
            _render = new CalibrationSourceReference(run, mode: minute
                ? CalibrationSourceReference.PlaybackMode.WindowMinute : CalibrationSourceReference.PlaybackMode.WindowShort);
            _lifetime = Task.Factory.StartNew(() =>
            {
                bool stopped = _finish.Wait(TimeSpan.FromSeconds(minute ? 78 : 16));
                _render.Dispose();
                Require(stopped, "Coded playback exceeded its limit.");
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        internal void Check()
        {
            if (_lifetime.IsCompleted)
            {
                _lifetime.GetAwaiter().GetResult();
            }
            else
            {
                _render.Check();
            }
        }
        internal void Stop()
        {
            _finish.Set();
            _lifetime.GetAwaiter().GetResult();
        }
        public void Dispose()
        {
            try { Stop(); }
            finally { _finish.Dispose(); }
        }
    }
}
