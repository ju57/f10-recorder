using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Exercise the real document check and the first held-out admission after T03.
    // The catalog fixture supplies a training model. No producer or device is used.
    internal static void CheckWindowCollection(string root, ReplayStorageCoordinator storage, Settings settings,
        WindowCanvas canvas)
    {
        var native = DurationPreview(NativeWindowAdmission, settings.ReplayMinutes);
        var hd = DurationPreview(WindowAdmission, settings.ReplayMinutes);
        var (plan, other) = canvas == WindowCanvas.Native900 ? (native, hd) : (hd, native);
        var directory = Path.Combine(root, "cohort-" + canvas);
        TrustedStorage.CreatePrivateDirectory(directory);
        var start = DateTime.UtcNow;
        CalibrationPlan Document(string name, WindowCanvas size)
        {
            string path = Path.Combine(directory, name + ".json");
            Write(path, new
            {
                kind = plan.FreshCandidateAdmission,
                windowsSha256 = ReplayReferenceModel.AssemblyHash,
                coreSha256 = ReplayReferenceModel.CoreHash,
                recipeHash = ReplayCalibrationCatalog.RecipeFor(size),
                observationMilliseconds = ReplayCapacityPolicy.CoverageMilliseconds,
                sourceSeconds = AcquisitionSeconds(plan),
                sources = plan.Order.Length,
                replayMinutes = plan.ReplayMinutes,
                newCohortBytes = NewCohortBytes(plan),
                newCohortFiles = QualificationFileForecast(plan),
                importHistoricalSamplesOrModel = false,
                retainedRoots = plan.RetainedRoots,
                createdUtc = start,
                expiresUtc = start.AddMinutes(1)
            });
            return plan with
            {
                EvidenceRoles = new() { ["fresh-candidate-qualification"] = path },
                Files = new() { [path] = HashFile(path) }
            };
        }

        static void Refuse(Action action, string reason)
        {
            try
            {
                action();
            }
            catch (IOException)
            {
                // Both the document and storage checks refuse the other window recipe.
                return;
            }
            throw new InvalidOperationException(reason);
        }

        var expected = Document("expected", canvas);
        var substitution = Document("substitution", MeasurementCanvas(other));
        ValidateCapacityDocument(expected);
        Refuse(() => ValidateCapacityDocument(substitution), "The other size supplied the cohort recipe.");
        RequireCollectorAdmission(expected, storage, directory, settings);
        Refuse(() => RequireCollectorAdmission(other, storage, directory, settings), "The wrong training model passed H02.");
    }

    static void CheckFunctionalTimeouts(Action<bool> check, Func<Action, bool> rejected, TimeSpan limit)
    {
        long ticks = 0;
        TimeSpan Elapsed() => TimeSpan.FromTicks(Interlocked.Read(ref ticks));
        void Advance(int seconds) => Interlocked.Add(ref ticks, TimeSpan.FromSeconds(seconds).Ticks);
        using var fallback = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        using (var watch = new FunctionalWatchdog(limit, Elapsed, fallback.Set))
        {
            watch.Poll();
            watch.Until(() => true, 2, "On time", watch.Poll);
            check(rejected(() => watch.Until(() => true, 2, "Slow request", watch.Poll, () => Advance(2))));
        }
        using (var watch = new FunctionalWatchdog(limit, Elapsed, fallback.Set))
        {
            check(rejected(() => watch.Until(() =>
            {
                Advance(9);
                return true;
            }, 8, "Slow response", watch.Poll)));
        }
        Interlocked.Exchange(ref ticks, limit.Ticks - 1);
        using (var watch = new FunctionalWatchdog(limit, Elapsed, fallback.Set))
        {
            watch.Poll();
            Interlocked.Increment(ref ticks);
            check(rejected(watch.Poll));
        }
        Interlocked.Exchange(ref ticks, 0);
        using (var watch = new FunctionalWatchdog(limit, Elapsed, fallback.Set))
        {
            watch.Arm(stopped.Set);
            Advance(3);
            // No controller poll. The independent watcher must still request a stop.
            check(stopped.Wait(3000));
            check(rejected(watch.Poll));
        }
        check(!fallback.IsSet);
        // Even a controller with no active encoder can stall in fixture cleanup.
        using (var watch = new FunctionalWatchdog(limit, Elapsed, fallback.Set, TimeSpan.FromMilliseconds(50)))
        {
            Interlocked.Exchange(ref ticks, limit.Ticks);
            check(fallback.Wait(3000));
            check(rejected(watch.Poll));
        }
        fallback.Reset();
        Interlocked.Exchange(ref ticks, 0);
        using var release = new ManualResetEventSlim();
        using var returned = new ManualResetEventSlim();
        using var blocked = new FunctionalWatchdog(limit, Elapsed, fallback.Set, TimeSpan.FromMilliseconds(100));
        blocked.Arm(() =>
        {
            release.Wait(5000);
            returned.Set();
        });
        try
        {
            Advance(3);
            check(fallback.Wait(3000) && !returned.IsSet);
        }
        finally
        {
            release.Set();
            check(returned.Wait(3000));
        }
    }

    static void CheckWindowAdmission(Action<bool> check, Func<Action, bool> rejected)
    {
        const string endpoint = "fixture-device";
        const string clock = "setpts='PTS+100'";
        string root = Path.GetFullPath("controlled-cell");
        string session = Path.Combine(root, "buffer", "session-example");
        var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 123 };
        var arguments = CaptureGraphTemplate(CaptureSession.WindowVideoSource(target, 120, true))
            .Select(a => a.Replace("<clock>", clock).Replace("<session>", session)
                .Replace("<audio-pipe>", @"\\.\pipe\F10Recorder-0123456789abcdef0123456789abcdef")).ToArray();
        CheckWindowCommand(arguments, root, target.Handle);
        var binding = WindowReplayProfile.Bind(arguments, target, session, clock, endpoint, 48000, 2, "f32le");
        check(binding != null && binding == WindowBinding(endpoint) && binding != WindowBinding("other"));
        check(rejected(() => CheckWindowCommand(arguments, root, 456)));
        check(rejected(() => CheckWindowCommand(arguments, root, 0)));
        check(rejected(() => CheckWindowCommand(arguments, Path.Combine(root, "other"), 123)));
        string[] Replace(string from, string to) => arguments.Select(a => a.Replace(from, to)).ToArray();
        check(rejected(() => CheckWindowCommand(Replace("width=1920", "width=-2"), root, 123)));
        check(rejected(() => CheckWindowCommand(Replace("gfxcapture=hwnd=123", "ddagrab=output_idx=0"), root, 123)));
        check(rejected(() => CheckWindowCommand(Replace("h264_nvenc", "hevc_nvenc"), root, 123)));
        check(rejected(() => CheckWindowCommand(["-i", "ddagrab", .. arguments], root, 123)));
        const WindowCanvas Smaller = WindowCanvas.Native900;
        var nativeArgs = Replace("width=1920:height=1080", "width=1600:height=900");
        CheckWindowCommand(nativeArgs, root, target.Handle, Smaller);
        var nativeProfile = WindowReplayProfile.Bind(nativeArgs, target, session, clock, endpoint, 48000, 2, "f32le", Smaller);
        check(nativeProfile != null && nativeProfile == WindowBinding(endpoint, Smaller) && nativeProfile != binding);
        check(rejected(() => CheckWindowCommand(nativeArgs, root, 123)));
        check(rejected(() => CheckWindowCommand(arguments, root, 123, Smaller)));
        check(rejected(() => CheckWindowCommand(nativeArgs, root, 124, Smaller)));
        check(rejected(() => CheckWindowCommand(["-i", "ddagrab", .. nativeArgs], root, 123, Smaller)));
        check(rejected(() => InspectionArguments(root, "fixture", 60, false, canvas: Smaller)));
        check(rejected(() => InspectionArguments(root, "fixture", 60, true, AudioTrackLayout.Separate, Smaller)));
        const string Input = "Input #0, mov,mp4\n  Stream #0:0[0x1](und): Video: h264, yuv420p, 1600x900, 60 fps\n";
        const string Output = "Stream mapping:\nOutput #0\n  Stream #0:0: Video: rawvideo, 1600x900\n";
        check(NativeWindowInput(Input + Output));
        check(!NativeWindowInput(Input.Replace("1600x900", "1920x1080") + Output));
        check(!NativeWindowInput(Input.Replace("1600x900", "1600x9000") + Output));
        check(!NativeWindowInput("input 1600x900.mp4\n" + Output));
        check(!NativeWindowInput(Input + Input + Output));
        var live = new CaptureHealthSnapshot(false, null, null, 20, 19.9, .1, 19, 1, 1200, "");
        CalibrationReferencePhase.CheckRecordingDuringSave(false, live);
        check(rejected(() => CalibrationReferencePhase.CheckRecordingDuringSave(false,
            live with { VideoStalled = true })));
        check(rejected(() => CalibrationReferencePhase.CheckRecordingDuringSave(true, live)));
        var plan = DurationPreview(WindowAdmission, 5);
        var monitor = DurationPreview(DurationAdmission, 5);
        JsonElement Review(object effects, object recipe, string device = endpoint) =>
            JsonSerializer.SerializeToElement(new { effects, recipe, environment = new { EndpointId = device, FfmpegFormat = "f32le" } });
        var reviewed = Review(Effects(plan), Recipe(plan));
        const string host = "dotnet.exe";
        check(rejected(() => CheckWindowPlan(plan, reviewed, host)));
        plan.Files.Add(WindowFixtureHost, "controlled");
        CheckWindowPlan(plan, reviewed, host);

        void CheckFixtureCoverage(CalibrationPlan candidate, bool fullScreen)
        {
            var effects = JsonSerializer.SerializeToNode(Effects(candidate));
            check(effects["fullScreenControlledFixture"].GetValue<bool>() == fullScreen);
            effects["fullScreenControlledFixture"] = !fullScreen;
            var changed = Review(effects, Recipe(candidate));
            check(rejected(() => CheckWindowPlan(candidate, changed, host)));
        }

        foreach (int minutes in new[] { 1, 5, 30 })
        {
            var native = DurationPreview("selected-window-native-1600x900-fresh-v2", minutes);
            native.Files.Add(WindowFixtureHost, "controlled");
            var proposal = Review(Effects(native), Recipe(native));
            CheckWindowPlan(native, proposal, host);
            var proposedRecipe = proposal.GetProperty("recipe");
            check(proposedRecipe.GetProperty("captureArguments").EnumerateArray().Count(a =>
                a.GetString().Contains("gfxcapture=hwnd=<window>:capture_cursor=1:capture_border=0:width=1600:height=900:")) == 1);
            check(proposedRecipe.GetProperty("analysisArguments").EnumerateArray().Count(a =>
                a.GetString().Contains("crop=1600:804:0:96")) == 1);
            var hd = DurationPreview(WindowAdmission, minutes);
            hd.Files.Add(WindowFixtureHost, "controlled");
            CheckFixtureCoverage(hd, fullScreen: true);
            CheckFixtureCoverage(native, fullScreen: false);
            check(rejected(() => CheckWindowPlan(native, Review(Effects(native), Recipe(hd)), host)));
            check(rejected(() => CheckWindowPlan(native, Review(Effects(hd), Recipe(native)), host)));
            check(rejected(() => CheckWindowPlan(hd, proposal, host)));
            check(rejected(() => CheckWindowPlan(native with { CompositeExplicitForegroundRelease = false }, proposal, host)));
        }
        foreach (string mode in new[] { "close", "restore", "minute" })
        {
            using var preview = JsonDocument.Parse(WindowMeasurement.Preview(root, mode));
            check(!preview.RootElement.GetProperty("captureStarted").GetBoolean());
            check(preview.RootElement.TryGetProperty("verification", out var scope));
            check(scope.GetProperty("level").GetString() == "functional"
                && !scope.GetProperty("productionAdmission").GetBoolean()
                && !scope.GetProperty("issuesCalibration").GetBoolean());
            check(scope.GetProperty("captures").GetInt32() == (mode == "restore" ? 2 : 1)
                && scope.GetProperty("closedSaves").GetInt32() == (mode == "restore" ? 2 : 1)
                && scope.GetProperty("controllerSeconds").GetInt32() == (mode == "minute" ? 120 : 90)
                && scope.GetProperty("segmentWaitSeconds").GetInt32() == (mode == "minute" ? 72 : 12));
            var footprint = preview.RootElement.GetProperty("footprint").Deserialize<RecordingFootprint>();
            check(footprint == FunctionalCapture.Measurement(root, mode).Footprint && footprint.Output == root);
            check(footprint.OutputBudget == (mode == "minute" ? 1536L : 512L) << 20
                && preview.RootElement.GetProperty("sharedVolumeCommitment").GetInt64() == footprint.OutputBudget + (64L << 20));
            check(footprint.OutputShutdown == (mode == "minute" ? 384L : 128L) << 20
                && footprint.ScratchShutdown == 32L << 20 && footprint.MinimumFree == 100L << 30);
            var trial = FunctionalCapture.Measurement(root, mode);
            var deadline = TimeSpan.FromSeconds(mode == "minute" ? 120 : 90);
            check(trial.ControllerLimit == deadline && trial.UsesSystemAudio);
            check(rejected(trial.CheckCounts));
            for (int i = 0; i < (mode == "restore" ? 2 : 1); i++)
            {
                trial.BeginCapture();
                var phase = mode == "restore" && i == 0 ? CapturePhase.TargetMinimized : CapturePhase.TargetClosed;
                check(rejected(trial.BeginCapture));
                check(rejected(() => trial.ConfirmStopped(false, phase, phase)));
                check(rejected(() => trial.ConfirmStopped(true, phase, CapturePhase.Buffering)));
                check(rejected(trial.BeginClosedSave));
                trial.ConfirmStopped(true, phase, phase);
                check(rejected(trial.BeginCapture));
                check(rejected(trial.CheckCounts));
                trial.BeginClosedSave();
                check(rejected(trial.BeginClosedSave));
            }
            trial.CheckCounts();
            check(rejected(trial.BeginCapture));
        }
        check(rejected(() => WindowMeasurement.Preview(root, "worker")));
        check(WindowPrivacyChecks.Plan.Contains("--window-minimize", StringComparison.Ordinal));
        foreach (string[] invalid in new string[][]
        {
            ["--window-av-checks", "--window-minimize-plan"],
            ["--window-av-checks", "--window-privacy-plan"],
            ["--window-measure", "--window-measure-plan", "close"],
            ["--window-measure-plan", "artifacts/", "close"],
            ["--window-identity-checks", "outside"],
            ["--window-minimize-plan", "--window-av-checks"],
            ["--window-measure", "--window-minimize-plan", "close"],
            ["--window-privacy-checks", "--WINDOW-MINIMIZE-CHECKS"],
            ["--window-minimize-checks", "artifacts/../outside"],
            ["--window-minimize-checks", "--window-minimize-plan"],
            ["--window-minimize-plan", "artifacts/probe", "extra"]
        })
        {
            check(WorkerChecks.IsFunctionalWindowCommand(invalid) && !WorkerChecks.TryFunctionalRoot(invalid, out _));
        }
        check(WorkerChecks.TryFunctionalRoot(["--window-minimize-plan", "artifacts/probe"], out string previewRoot)
            && previewRoot == Path.GetFullPath("artifacts/probe"));
        check(WorkerChecks.TryFunctionalRoot(["--window-measure", "artifacts/measure", "close"], out _));
        check(WorkerChecks.TryFunctionalRoot(["--window-av-checks", "artifacts/av"], out _));
        check(!WorkerChecks.IsFunctionalWindowCommand(["--window-storage-plan"]));
        check(rejected(() => FunctionalCapture.Privacy(root, "--window-minimize-plan")));
        var probe = FunctionalCapture.Privacy(root, "--window-minimize-checks");
        check(probe.IsMinimizeOnly && probe.RecordsVideo && !probe.TakesScreenshots && !probe.UsesSystemAudio);
        CheckFunctionalTimeouts(check, rejected, probe.ControllerLimit);
        using var probePlan = JsonDocument.Parse(WindowPrivacyChecks.MinimizePreview(root));
        var previewScope = probePlan.RootElement.GetProperty("verification");
        check(!probePlan.RootElement.GetProperty("captureStarted").GetBoolean()
            && previewScope.GetProperty("captures").GetInt32() == 1
            && previewScope.GetProperty("closedSaves").GetInt32() == 0
            && previewScope.GetProperty("controllerSeconds").GetInt32() == 30
            && previewScope.GetProperty("segmentWaitSeconds").GetInt32() == 8);
        probe.BeginCapture();
        foreach (var interrupted in new[] { CapturePhase.Starting, CapturePhase.TargetClosed, CapturePhase.WaitingForTarget })
        {
            check(rejected(() => probe.ConfirmStopped(true, CapturePhase.TargetMinimized, interrupted)));
            check(rejected(probe.CheckCounts));
        }
        probe.ConfirmStopped(true, CapturePhase.TargetMinimized, CapturePhase.TargetMinimized);
        check(rejected(probe.BeginCapture));
        check(rejected(probe.BeginClosedSave));
        probe.CheckCounts();
        var paused = FunctionalCapture.Privacy(root, "--window-identity-checks");
        check(rejected(paused.BeginCapture));
        paused.CheckCounts();
        foreach (string selector in new[] { "--window-privacy-checks", "--window-av-checks" })
        {
            var privacy = FunctionalCapture.Privacy(root, selector);
            check(privacy.RecordsVideo && privacy.UsesSystemAudio == (selector == "--window-av-checks")
                && privacy.TakesScreenshots == (selector == "--window-privacy-checks"));
            check(privacy.SegmentWaitSeconds == 8);
            for (int i = 0; i < 2; i++)
            {
                privacy.BeginCapture();
                var phase = i == 0 ? CapturePhase.TargetMinimized : CapturePhase.WaitingForTarget;
                privacy.ConfirmStopped(true, phase, phase);
                check(rejected(privacy.BeginClosedSave));
            }
            privacy.CheckCounts();
            check(rejected(privacy.BeginCapture));
        }
        var settings = new Settings { SystemAudio = true, ReplayMinutes = 5 };
        check(rejected(() => BindWindowPlayback(settings, "", binding)));
        check(rejected(() => BindWindowPlayback(settings, "other", binding)));
        BindWindowPlayback(settings, endpoint, binding);
        check(ReplayPlaybackKey.From(settings) == new ReplayPlaybackKey(5, true, endpoint));
        check(rejected(() => BindWindowPlayback(new Settings { SystemAudio = false }, endpoint, binding)));
        check(rejected(() => CheckWindowPlan(plan, reviewed, WindowFixtureHost)));
        check(rejected(() => CheckWindowPlan(plan, Review(Effects(monitor), Recipe(plan)), host)));
        check(rejected(() => CheckWindowPlan(plan, Review(Effects(plan), new { version = WindowAdmission }), host)));
        check(rejected(() => CheckWindowPlan(plan, Review(Effects(plan), Recipe(plan), ""), host)));
        check(rejected(() => CheckWindowPlan(plan with { ReplayMinutes = 1 }, reviewed, host)));
    }
}
