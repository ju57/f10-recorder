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
            var footprint = preview.RootElement.GetProperty("footprint").Deserialize<RecordingFootprint>();
            check(footprint == WindowMeasurement.Footprint(root, mode) && footprint.Output == root);
            check(footprint.OutputBudget == (mode == "minute" ? 1536L : 512L) << 20
                && preview.RootElement.GetProperty("sharedVolumeCommitment").GetInt64() == footprint.OutputBudget + (64L << 20));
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
