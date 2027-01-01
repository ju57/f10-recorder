#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace F10Recorder;

internal static class NoticeFixture
{
    const string Plan = """
        --notice-fixture <fresh-directory> <mode> <30..240 FPS> notice|overlay|loss|presenter
        Modes: windowed, borderless, borderless-chain, borderless-zero, fullscreen.
        Visible primary D3D11 source, temporary DXGI fullscreen request only in fullscreen.
        Notice: 3 s of focus then one startup card (4 s plus fade). Overlay: press O in the
        source to open the disconnected F10 overlay and close it with Esc or the close button.
        Presenter: isolated passive simulated loss, no input, 8 s child limit. No recording.
        Presenter requests 0x11 capture exclusion. This can interrupt NVIDIA Instant Replay.
        Loss: click the setup prompt within 8 s, then read the digits
        on the simulated warning and left-click its center once.
        Esc in source aborts. Render loop limit 18 s. Use a 25 s process-tree deadline.
        Overlay reads startup status. No recorder, global hotkeys, preference writes or ETW.
        Exit zero checks mechanics only. Record visible output and interruption separately.
        """;

    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);

    internal static void InitializeUi(bool exclude = false)
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().SetupWithoutStarting();
        var app = Application.Current ?? throw new InvalidOperationException("Avalonia initialization failed.");
        app.RequestedThemeVariant = ThemeVariant.Dark;
        app.Styles.Add(new FluentTheme());
        app.Resources["SystemAccentColor"] = Color.Parse("#53C58B");
        app.Resources["SystemControlHighlightAccentBrush"] = new SolidColorBrush(Color.Parse("#53C58B"));
        Ui.AddStyles(app.Styles);
        CaptureVisibility.Configure(new Settings { CaptureMode = "window" }, known: !exclude);
    }

    internal static WorkerRecorder CreateClient(string root, CapturePhase phase) => new(new WorkerStatus
    {
        Config = new Settings { CaptureMode = "window" },
        ProfileStatus = new ProfileStatus { ExistingProfile = true },
        Phase = phase,
        Ready = phase == CapturePhase.Buffering,
        Metrics = new RecorderMetrics()
    }, _ => throw new IOException("Recorder commands are disabled."), root);

    internal static void PresentStart(StorageNoticeStack stack, string root, Action<string> note)
    {
        using var client = CreateClient(root, CapturePhase.Starting);
        new RecorderNotifications(item =>
        {
            note("present " + item.Title);
            stack.PresentFromRecorder(client, item, null);
        }).PauseChanged(false);
    }

    // Reserve measurement selectors before any UI route can interpret one as its data directory.
    internal static bool IsMeasurementCommand(string[] args) =>
        args.Any(arg => arg.TrimStart().StartsWith("--notice-measure", StringComparison.OrdinalIgnoreCase));

    static bool TryMeasurementRoot(string[] args, out string directory)
    {
        directory = string.Empty;
        return args is ["--notice-measure-plan" or "--notice-measure-close", var output]
            && FunctionalCapture.TryOutput(output, out directory);
    }

    internal static int RunMeasurement(string[] args) => TryMeasurementRoot(args, out string root)
        ? NoticeMeasurement.Run(root, args[0] == "--notice-measure-plan")
        : 2;

    internal static int Run(string[] args)
    {
        if (args is ["--notice-presenter"])
        {
            return NoticePresenter.Run();
        }
        if (args is ["--notice-fixture", "--plan"])
        {
            Console.WriteLine(Plan);
            return 0;
        }
        if (args is ["--notice-fixture", "--check"])
        {
            return CheckPolicy();
        }
        if (args is not ["--notice-fixture", var path, var mode, var fps, "notice" or "overlay" or "loss" or "presenter"] ||
            string.IsNullOrWhiteSpace(path) || path.StartsWith("--", StringComparison.Ordinal))
        {
            return 2;
        }
        string root = Path.GetFullPath(path);
        if (Path.Exists(root))
        {
            return 2;
        }
        if (args[4] == "loss")
        {
            return NoticeTrial.Run(root, mode, fps, (display, trial) => RunUi(root, display, "loss", trial));
        }
        NoticeDisplay other;
        try
        {
            other = NoticeDisplay.Parse(mode, fps);
        }
        catch (ArgumentException) { return 2; }
        Directory.CreateDirectory(root);
        return RunUi(root, other, args[4], null);
    }

    static int RunUi(string root, NoticeDisplay display, string action, NoticeTrial? trial)
    {
        using var log = new StreamWriter(new FileStream(Path.Combine(root, "notice.log"), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        void Note(string message) => log.WriteLine($"{Stopwatch.GetTimestamp()} {message}");
        void Fail(Exception error)
        {
            trial?.Fail(error);
            try
            {
                Note(error.ToString());
            }
            catch (Exception logging) { Console.Error.WriteLine(error); Console.Error.WriteLine(logging); }
        }
        try
        {
            InitializeUi();
            using var done = new CancellationTokenSource();
            bool completed = false;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await Exercise(root, display, action, Note, trial);
                    completed = true;
                }
                catch (Exception e) { Fail(e); }
                finally { done.Cancel(); }
            });
            Dispatcher.UIThread.MainLoop(done.Token);
            return completed ? 0 : 1;
        }
        catch (Exception e) { Fail(e); return 1; }
    }

    static async Task Exercise(string root, NoticeDisplay display, string action, Action<string> note, NoticeTrial? trial)
    {
        var witness = trial == null ? null : new NoticeWitness();
        Task RunSource() => ObserveSource(root, display, action, note, witness, trial);
        if (witness == null)
        {
            await RunSource();
        }
        else
        {
            await witness.Observe(RunSource, () => File.ReadLines(Path.Combine(root, "source", "source.log")),
                trial!.WriteWitness);
        }
    }

    static async Task ObserveSource(string root, NoticeDisplay display, string action, Action<string> note, NoticeWitness? witness, NoticeTrial? trial)
    {
        using var stack = new StorageNoticeStack();
        bool interactive = action == "overlay";
        var notice = action switch
        {
            "loss" => stack.Target,
            "notice" => stack.RecordingChange,
            _ => stack.Transient
        };
        bool activated = false;
        notice.Activated += (_, _) => { activated = true; note("notice activated"); };
        notice.Opened += (_, _) => note($"opened {notice.Position} {notice.Bounds} scale={notice.RenderScaling}");
        notice.Dismissed += () => note("dismissed");
        string folder = Path.Combine(root, "source");
        var launch = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "F10Recorder.WorkerChecks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { witness == null ? "--notice-source" : "--notice-loss-source", folder, display.Mode, display.Fps.ToString() }
        };
        long start = 0, endObservation = 0;
        using var source = Process.Start(launch) ?? throw new IOException("Notice source did not start.");
        try
        {
            trial?.Started(source.Id);
            note($"pid={source.Id} frequency={Stopwatch.Frequency} mode={display.Mode} interactive={interactive}");
            string ready = Path.Combine(folder, "ready.json");
            var clock = Stopwatch.StartNew();
            while (!File.Exists(ready))
            {
                if (source.HasExited)
                {
                    throw new IOException($"Source exited during setup ({source.ExitCode}).");
                }
                if (clock.ElapsedMilliseconds > (witness == null ? 5000 : 11000))
                {
                    throw new TimeoutException("Source readiness deadline.");
                }
                await Task.Delay(20);
            }
            var info = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(ready));
            nint hwnd = (nint)info.GetProperty("hwnd").GetInt64();
            if (info.GetProperty("pid").GetInt32() != source.Id ||
                info.GetProperty("Mode").GetString() != display.Mode ||
                info.GetProperty("Fps").GetInt32() != display.Fps ||
                info.GetProperty("chainFlags").GetUInt32() != display.ChainFlags ||
                info.GetProperty("flags").GetUInt32() != display.PresentFlags ||
                info.GetProperty("fullscreen").GetBoolean() != display.Fullscreen)
            {
                throw new IOException("Unexpected source identity or fullscreen state.");
            }
            witness?.BindSource(info);
            void Check(nint allowed)
            {
                GetWindowThreadProcessId(hwnd, out int owner);
                if (source.HasExited)
                {
                    throw new IOException($"Source exited during observation ({source.ExitCode}).");
                }
                if (owner != source.Id || IsIconic(hwnd) || activated ||
                    allowed == 0 || Native.GetForegroundWindow() != allowed)
                {
                    throw new NoticeObservationException("Source identity, focus or minimization check failed.");
                }
            }
            async Task Watch(int ms)
            {
                long end = clock.ElapsedMilliseconds + ms;
                while (clock.ElapsedMilliseconds < end)
                {
                    Check(hwnd);
                    witness?.Sample(notice);
                    await Task.Delay(10);
                }
                Check(hwnd);
            }
            start = Stopwatch.GetTimestamp();
            if (interactive)
            {
                note("waiting for O");
                while (!File.Exists(Path.Combine(folder, "open.request")))
                {
                    if (clock.ElapsedMilliseconds > 8000)
                    {
                        throw new TimeoutException("Press O in the source.");
                    }
                    await Watch(50);
                }
                using var client = CreateClient(root, CapturePhase.Unknown);
                var settings = new SettingsWindow(client);
                try
                {
                    settings.Overlay.Notices.Attach(stack);
                    Check(hwnd);
                    settings.ToggleOverlay();
                    foreach (var button in settings.Overlay.GetLogicalDescendants().OfType<Button>())
                    {
                        if (button.Name != "CloseOverlay")
                        {
                            button.IsEnabled = false;
                        }
                    }
                    nint panel = settings.OverlaySurface?.TryGetPlatformHandle()?.Handle ?? throw new IOException("Overlay window unavailable.");
                    note("overlay opened");
                    Check(panel);
                    long end = clock.ElapsedMilliseconds + 5000;
                    while (settings.OverlayVisible)
                    {
                        if (clock.ElapsedMilliseconds > end)
                        {
                            throw new TimeoutException("Close the overlay.");
                        }
                        Check(panel);
                        await Task.Delay(10);
                    }
                    note("overlay dismissed");
                }
                finally { settings.PrepareExit(); settings.Close(); }
            }
            else
            {
                await Watch(3000);
                if (action == "presenter")
                {
                    await NoticePresenter.ExerciseAsync(Watch, note);
                }
                else if (witness != null)
                {
                    witness.Show(stack, root);
                    await Watch(4500);
                    if (notice.IsVisible || !notice.HasNotice)
                    {
                        throw new NoticeAssertionException("Loss card did not expire independently of the current problem.");
                    }
                    stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, false, null);
                    if (notice.HasNotice)
                    {
                        throw new NoticeAssertionException("Restored status left a stale warning.");
                    }
                }
                else
                {
                    PresentStart(stack, root, note);
                    if (!notice.IsVisible)
                    {
                        throw new IOException("Notice never opened.");
                    }
                    var rect = notice.PointToScreen(new Point(notice.Bounds.Width, notice.Bounds.Height));
                    note($"notice screen={notice.Position} to {rect}");
                    await Watch(4500);
                    if (notice.IsVisible || notice.HasNotice)
                    {
                        throw new IOException("Notice did not expire.");
                    }
                }
            }
            await Watch(1500);
            endObservation = Stopwatch.GetTimestamp();
            note("observation complete, visual result required");
        }
        catch (Exception error)
        {
            trial?.Fail(error);
            throw;
        }
        finally
        {
            if (trial == null)
            {
                await Shutdown();
            }
            else
            {
                await trial.Cleanup(Shutdown);
            }
        }

        async Task<int> Shutdown()
        {
            if (!source.HasExited)
            {
                source.CloseMainWindow();
                if (!await Task.Run(() => source.WaitForExit(3000)) && !source.HasExited)
                {
                    source.Kill();
                    if (await Task.Run(() => source.WaitForExit(2000)))
                    {
                        trial?.Exited(source.ExitCode);
                    }
                    throw new IOException("Source required forced shutdown. Verify display restoration.");
                }
            }
            trial?.Exited(source.ExitCode);
            note($"source exit={source.ExitCode}");
            return source.ExitCode;
        }
        if (source.ExitCode != 0)
        {
            throw new IOException("Source failed. Check source.log.");
        }
        var frames = File.ReadLines(Path.Combine(folder, "frames.csv")).Skip(1).Select(line => line.Split(','));
        if (!interactive && File.ReadLines(Path.Combine(folder, "source.log")).Any(line =>
            line.EndsWith(" deactivated", StringComparison.Ordinal) && long.Parse(line.Split(' ')[0]) >= start &&
            long.Parse(line.Split(' ')[0]) <= endObservation))
        {
            throw new NoticeObservationException("Unexpected source deactivation.");
        }
        long last = start;
        foreach (var frame in frames)
        {
            long tick = long.Parse(frame[2]);
            if (tick < start || tick > endObservation)
            {
                continue;
            }
            if (!interactive && !bool.Parse(frame[3]))
            {
                throw new NoticeObservationException("Source lost focus.");
            }
            RequireProgress(last, tick);
            last = tick;
        }
        RequireProgress(last, endObservation);
        note("source progress verified");
    }

    // Reject a frozen source even if the UI thread continued to poll focus.
    static void RequireProgress(long last, long now)
    {
        if (now < last || now - last > Stopwatch.Frequency / 4)
        {
            throw new IOException("Source progress gap exceeded 250 ms or clock reversed.");
        }
    }

    static async Task CheckStalledScreenshotAsync()
    {
        int acknowledgements = 0;
        var drain = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var recorder = new WorkerRecorder(new WorkerStatus { Instance = "held" }, _ =>
        {
            Interlocked.Increment(ref acknowledgements);
            return Task.FromResult(new WorkerReply());
        });
        WorkerStatus Request(int sequence) => new()
        {
            Instance = "held",
            ScreenshotInProgress = true,
            CorrelatedScreenshots = true,
            Events = [new WorkerEvent { Kind = "prepareScreenshot", Message = "pending",
                Sequence = sequence, CreatedQpc = Stopwatch.GetTimestamp() }]
        };
        recorder.WaitForNoticeExit = () => drain.Task;
        recorder.Update(Request(1));
        recorder.Update(Request(2));
        await Task.Delay(1700);
        drain.SetResult(true);
        await Task.Delay(100);
        recorder.WaitForNoticeExit = () => Task.FromResult(false);
        recorder.Update(Request(3));
        recorder.Update(Request(4));
        if (Volatile.Read(ref acknowledgements) != 0)
        {
            throw new IOException("A stalled or unconfirmed helper allowed a screenshot.");
        }
    }

    static void CheckRejectedImage<T>(string path, string digest) where T : Exception
    {
        try
        {
            using var unexpected = FullscreenNotice.OpenVerified(path, digest);
        }
        catch (T)
        {
            return;
        }
        throw new IOException($"Expected host rejection with {typeof(T).Name}.");
    }

    static async Task CheckHostAsync()
    {
        // A verifier that always rejects would also pass every negative case.
        var runtime = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "coreclr.dll");
        using var sample = File.OpenRead(runtime);
        var trustedPin = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sample));
        using var verified = FullscreenNotice.OpenVerified(runtime, trustedPin);
        var fixture = typeof(NoticeFixture).Assembly.Location;
        var pin = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(fixture)));
        CheckRejectedImage<FileNotFoundException>(fixture + Guid.NewGuid().ToString("N"), pin);
        CheckRejectedImage<InvalidDataException>(fixture, new string('0', 64));
        CheckRejectedImage<UnauthorizedAccessException>(fixture, pin);
        if (FullscreenNotice.Installed() != null || FullscreenNotice.CoversMonitor(0, 1))
        {
            throw new IOException("An unpackaged fixture must retain the ordinary presenter.");
        }
        if (FullscreenNotice.DisplayId(null) != null || FullscreenNotice.DisplayId("primary") != null ||
            FullscreenNotice.DisplayId(@"\\.\DISPLAY") != null || FullscreenNotice.DisplayId(@"\\.\DISPLAY0") != null ||
            FullscreenNotice.DisplayId(@"\\.\DISPLAY01") != null || FullscreenNotice.DisplayId(@"\\.\DISPLAY1 ") != null ||
            FullscreenNotice.DisplayId(@"\\.\DISPLAY4294967296") != null ||
            FullscreenNotice.DisplayId(@"\\.\DISPLAY1") != 1 || FullscreenNotice.DisplayId(@"\\.\display2") != 2)
        {
            throw new IOException("Fullscreen warning display identity was ambiguous.");
        }
        using var running = Process.GetCurrentProcess();
        using var elapsed = new CancellationTokenSource();
        elapsed.Cancel();
        if (Native.TryWindowDisplay((nint)(-1234), out _, out _) ||
            await FullscreenNotice.ConfirmExitAsync(running, elapsed.Token))
        {
            throw new IOException("An unavailable display or unconfirmed exit was accepted.");
        }
        var guid = Guid.ParseExact("0123456789abcdef0123456789abcdef", "N");
        if (FullscreenNotice.RequestId(unchecked((nint)0x89abcdef), 2, guid) !=
            "89abcdef000000020123456789abcdef0123456789abcdef")
        {
            throw new IOException("Host request format changed.");
        }
        var id = FullscreenNotice.RequestId(1, 1, Guid.NewGuid());
        using var stop = FullscreenNotice.CreateStop(id);
        using var reader = EventWaitHandle.OpenExisting(@"Local\F10.Loss." + id);
        if (reader.WaitOne(0))
        {
            throw new IOException("Host started cancelled.");
        }
        bool rejected = false;
        try
        {
            using var other = FullscreenNotice.CreateStop(id);
        }
        catch (IOException)
        {
            rejected = true;
        }
        stop.Set();
        if (!rejected || !reader.WaitOne(0))
        {
            throw new IOException("Cancellation was not isolated.");
        }
        using var image = new MemoryStream([1, 2, 3]);
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.ToArray()));
        if (!FullscreenNotice.Matches(image, digest))
        {
            throw new IOException("Matching image rejected.");
        }
        image.Position = 0;
        image.WriteByte(4);
        image.Position = 0;
        if (FullscreenNotice.Matches(image, digest))
        {
            throw new IOException("Modified image accepted.");
        }

        var hidden = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var recorder = new WorkerRecorder(new WorkerStatus { Instance = "test" }, request =>
        {
            if (RecorderWorker.MatchesScreenshot("current", request) &&
                !RecorderWorker.MatchesScreenshot("previous", request) &&
                !RecorderWorker.MatchesScreenshot(null, request))
            {
                acknowledged.TrySetResult();
            }
            return Task.FromResult(new WorkerReply());
        });
        if (recorder.CorrelatedScreenshots || !new WorkerRequest { AttachUi = true }.ForDispatch().CorrelateScreenshots)
        {
            throw new IOException("Unexpected screenshot negotiation.");
        }
        recorder.WaitForNoticeExit = () => hidden.Task;
        recorder.Update(new WorkerStatus
        {
            Instance = "test",
            ScreenshotInProgress = true,
            CorrelatedScreenshots = true,
            Events = [new WorkerEvent { Kind = "prepareScreenshot", Message = "current", Sequence = 1, CreatedQpc = Stopwatch.GetTimestamp() }]
        });
        if (acknowledged.Task.IsCompleted)
        {
            throw new IOException("Screenshot acknowledged before host exit.");
        }
        hidden.SetResult(true);
        await acknowledged.Task.WaitAsync(TimeSpan.FromSeconds(2));
        int hides = 0, drains = 0;
        recorder.PreparingScreenshot += () => hides++;
        recorder.WaitForNoticeExit = () =>
        {
            drains++;
            return Task.FromResult(true);
        };
        // A source loss cancelled preparation before the first event poll.
        // Its stale request must not hide the warning that replaced it.
        recorder.Update(new WorkerStatus
        {
            Instance = "test",
            ScreenshotInProgress = false,
            CorrelatedScreenshots = true,
            Events = [new WorkerEvent { Kind = "prepareScreenshot", Message = "cancelled", Sequence = 2,
                CreatedQpc = Stopwatch.GetTimestamp() }]
        });
        if (hides != 0 || drains != 0)
        {
            throw new IOException("Cancelled screenshot preparation hid the source warning.");
        }
        var legacyAck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var legacy = new WorkerRecorder(new WorkerStatus { Instance = "legacy" }, request =>
        {
            if (RecorderWorker.MatchesScreenshot(null, request) &&
                !RecorderWorker.MatchesScreenshot("current", request))
            {
                legacyAck.TrySetResult();
            }
            return Task.FromResult(new WorkerReply());
        });
        legacy.WaitForNoticeExit = () => Task.FromResult(true);
        legacy.Update(new WorkerStatus
        {
            Instance = "legacy",
            ScreenshotInProgress = true,
            Events = [new WorkerEvent { Kind = "prepareScreenshot", Sequence = 1, CreatedQpc = Stopwatch.GetTimestamp() }]
        });
        await legacyAck.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await CheckStalledScreenshotAsync();
        Console.WriteLine("Notification host fallback, digest, cancellation, legacy and correlated screenshot ordering passed.");
    }

    static int CheckPolicy()
    {
        foreach (string selector in new[] { "--notice-measure-plan", "--notice-measure-close" })
        {
            if (!IsMeasurementCommand([selector, "--target-notice-ui"])
                || !IsMeasurementCommand(["--target-notice-ui", selector])
                || TryMeasurementRoot([selector, "--target-notice-ui"], out _)
                || TryMeasurementRoot(["--target-notice-ui", selector], out _)
                || !TryMeasurementRoot([selector, "artifacts/notice"], out string output)
                || output != Path.GetFullPath("artifacts/notice")
                || TryMeasurementRoot([selector, "../outside"], out _)
                || TryMeasurementRoot([selector, " --window-minimize-plan"], out _))
            {
                throw new IOException("Unexpected notice measurement destination policy.");
            }
        }
        NoticeMeasurement.CheckFailure().GetAwaiter().GetResult();
        NoticeWitness.CheckPolicy();
        NoticePresenter.CheckProtocol();
        CheckHostAsync().GetAwaiter().GetResult();
        // Each adjacent borderless/fullscreen comparison changes one DXGI decision.
        (string Mode, bool Fullscreen, uint Chain, uint Present)[] cases =
        [
            ("windowed", false, 2048, 512),
            ("borderless", false, 2048, 512),
            ("borderless-chain", false, 2048, 0),
            ("borderless-zero", false, 0, 0),
            ("fullscreen", true, 0, 0)
        ];
        foreach (var expected in cases)
        {
            var d = NoticeDisplay.Parse(expected.Mode, "200");
            if (d.Fullscreen != expected.Fullscreen || d.Windowed != (expected.Mode == "windowed") ||
                d.ChainFlags != expected.Chain || d.PresentFlags != expected.Present)
            {
                return 1;
            }
            Console.WriteLine($"{d.Mode} fullscreen={d.Fullscreen} chain={d.ChainFlags} present={d.PresentFlags}");
        }
        foreach (var (mode, fps) in new[] { ("unknown", "200"), ("fullscreen", "29"), ("windowed", "241"), ("borderless", "x") })
        {
            try
            {
                NoticeDisplay.Parse(mode, fps);
                return 1;
            }
            catch (ArgumentException) { }
        }
        RequireProgress(0, Stopwatch.Frequency / 4);
        foreach (long tick in new[] { -1L, Stopwatch.Frequency / 4 + 1 })
        {
            try
            {
                RequireProgress(0, tick);
                return 1;
            }
            catch (IOException) { }
        }
        Console.WriteLine("Display modes, invalid requests and frame progress boundaries checked. No windows opened.");
        return 0;
    }
}
