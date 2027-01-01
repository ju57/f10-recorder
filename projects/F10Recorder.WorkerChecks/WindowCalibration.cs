using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    const string WindowAdmission = "issue19-selected-window-fresh-v1";
    const string NativeWindowAdmission = "selected-window-native-1600x900-fresh-v2";
    const string NativeFixtureSelector = "--replay-native-window-fixture";
    const string WindowController = "issue19-window-cohort-v1";
    static IEnumerable<string> WindowControllerFiles()
    {
        yield return Path.GetFullPath(Path.Combine("tests", "window-storage-owner.ps1"));
        foreach (var name in new[] { "Operations", "CreatorProof", "UnheldControls", "Common", "Arguments", "Storage", "State", "Result", "Flow" })
        {
            yield return Path.GetFullPath(Path.Combine("tests", "confirmation-controller", $"ProcessController.{name}.ps1"));
        }
    }

    // The usual trusted-storage lease rejects foreign writes. Audio and raw
    // commands also require confidentiality, including inherited read access.
    static IDisposable PrivateWindowDirectory(string path)
    {
        var pin = TrustedStorage.Acquire(path);
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            var acl = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access);
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Allow)
                {
                    Require(rule.IdentityReference.Value == user.User.Value || rule.IdentityReference.Value is "S-1-5-18" or "S-1-5-32-544",
                        "A private directory is required for window measurement evidence.");
                }
            }
            return pin;
        }
        catch { pin.Dispose(); throw; }
    }
    static bool WindowAdmissionKind(string kind) =>
        kind is WindowAdmission or NativeWindowAdmission or WindowRecoveryAdmission;
    static bool WindowQualification(CalibrationPlan plan) => WindowAdmissionKind(plan?.FreshCandidateAdmission);
    static WindowCanvas MeasurementCanvas(CalibrationPlan plan) =>
        plan?.FreshCandidateAdmission == NativeWindowAdmission ? WindowCanvas.Native900 : WindowCanvas.FullHd;

    // The controller runs under dotnet. A separate, bound apphost lets the
    // production picker exclude its own image without excluding the fixture.
    static string WindowFixtureHost => Path.Combine(AppContext.BaseDirectory, "F10Recorder.WorkerChecks.exe");

    static string[] WindowTemplate(string handle, WindowCanvas canvas = WindowCanvas.FullHd)
    {
        var (width, height) = canvas.Size();
        string size = FormattableString.Invariant($"width={width}:height={height}");
        return CaptureGraphTemplate("gfxcapture=hwnd=" + handle
            + ":capture_cursor=1:capture_border=0:" + size + ":resize_mode=scale_aspect:max_framerate=120");
    }

    static string WindowArgumentsHash(WindowCanvas canvas = WindowCanvas.FullHd)
    {
        var normalized = WindowTemplate("<window>", canvas).Select(a => a.Replace("<clock>", "<common-clock-filter>")).ToArray();
        normalized[^1] = "<session>/chunk-%09d.ts";
        return ReplayReferenceModel.Hash(normalized);
    }

    static WindowReplayProfile WindowBinding(string endpoint, WindowCanvas canvas = WindowCanvas.FullHd)
    {
        Require(!string.IsNullOrWhiteSpace(endpoint), "Missing selected-window audio endpoint.");
        return new(WindowArgumentsHash(canvas), ReplayReferenceModel.Hash(endpoint)) { Canvas = canvas };
    }

    static void BindWindowPlayback(Settings settings, string endpoint, WindowReplayProfile profile)
    {
        Require(settings.SystemAudio && profile != null && WindowBinding(endpoint, profile.Canvas) == profile,
            "The reviewed playback endpoint must match the selected-window profile.");
        settings.PlaybackEndpointId = endpoint;
    }

    static object WindowEffects(CalibrationPlan plan, object effects)
    {
        var result = JsonSerializer.SerializeToNode(effects).AsObject();
        result["selectedFixtureWindow"] = true;
        result["fixture"] = JsonSerializer.SerializeToNode(new {
            executable = Path.GetFileName(WindowFixtureHost), topmost = true,
            playback = "Quiet chirps loop from window display, before readiness and capture release, until fixture shutdown.",
            lifetimeSecondsPerSource = FixtureSeconds(plan),
            foregroundHandoffs = plan.Order.Length, handoffSecondsPerSource = CalibrationForeground.UserHandoffSeconds,
            release = "Require matching case, nonce, process and window plus verified foreground before every capture.",
            onLoss = "Stop the trial and retain evidence. No automatic retry."
        });
        if (MeasurementCanvas(plan) == WindowCanvas.Native900)
        {
            result["fullScreenControlledFixture"] = false;
            result["fixture"]["clientWidth"] = 1600;
            result["fixture"]["clientHeight"] = 900;
            result["fixture"]["selector"] = NativeFixtureSelector;
        }
        return result;
    }

    static object WindowStorageCell(int minutes, string kind)
    {
        var plan = DurationPreview(kind, minutes);
        Require(DurationEnvelopeValid(plan), "Invalid selected-window duration envelope.");
        var disk = RecordingFootprint.Declare(plan.Root, plan.BudgetBytes, plan.StopBytes, plan.FloorBytes);
        long output = QualificationFreeRequirement(plan);
        const long owner = 1_000_000_000L;
        long ownerFree = checked(plan.FloorBytes + plan.BudgetBytes + owner);
        return new { minutes, effects = Effects(plan), plan.Order, plan.StopBytes,
            initialFreeBytes = new {
                sharedVolume = Math.Max(ownerFree, checked(output + disk.ScratchBudget)),
                separateVolumes = new { output = Math.Max(ownerFree, output), launcherScratch = checked(disk.MinimumFree + disk.ScratchBudget) }
            },
            ownerOnOutputVolumeBytes = owner, rawChildByteLimit = Math.Min(768L << 20, 4L * (2L * plan.DeadlineSeconds + 2) * 4096),
            launcherScratchBytes = disk.ScratchBudget, launcherScratchShutdownBytes = disk.ScratchShutdown,
            newCohortBytes = NewCohortBytes(plan), newCohortFiles = QualificationFileForecast(plan),
            plan.SourceComponentBytes, plan.OutputComponentBytes, plan.CopyFallbackReserveBytes,
            exportScratchBytes = QualificationScratchBytes(plan), traceBytes = QualificationTraceBytes(plan) };
    }

    internal static int WindowStoragePlan(WindowCanvas canvas = WindowCanvas.FullHd)
    {
        string kind = canvas == WindowCanvas.Native900 ? NativeWindowAdmission : WindowAdmission;
        var cells = new[] { 1, 5, 30 }.Select(minutes => WindowStorageCell(minutes, kind));
        Console.WriteLine(JsonSerializer.Serialize(new {
            kind, controllerKind = WindowController, previewOnly = true, captureStarted = false, cells,
            recipeHash = ReplayCalibrationCatalog.RecipeFor(canvas), exporterRecipe = ReplaySaveExport.PolicyIdentity,
            observationMilliseconds = ReplayCapacityPolicy.CoverageMilliseconds,
            captureArguments = WindowTemplate("<window>", canvas), argumentsHash = WindowArgumentsHash(canvas),
            approval = "Each duration needs a separate reviewed final plan and recording grant. No activation.",
            outputs = "Paired packet and exact exports from each of three training and three held-out sources."
        }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    static void CheckWindowPlan(CalibrationPlan plan, JsonElement root, string host)
    {
        var environment = root.GetProperty("environment");
        _ = WindowBinding(environment.GetProperty("EndpointId").GetString(), MeasurementCanvas(plan));
        Require(WindowQualification(plan) && DurationEnvelopeValid(plan) && plan.Files.ContainsKey(WindowFixtureHost)
            && string.Equals(Path.GetFileName(host), "dotnet.exe", StringComparison.OrdinalIgnoreCase)
            && environment.GetProperty("FfmpegFormat").GetString() == "f32le"
            && JsonElement.DeepEquals(root.GetProperty("effects"), JsonSerializer.SerializeToElement(Effects(plan)))
            && JsonElement.DeepEquals(root.GetProperty("recipe"), JsonSerializer.SerializeToElement(Recipe(plan))),
            "The reviewed fixture host, audio or selected-window capture recipe changed.");
    }

    static void CheckWindowCommand(IReadOnlyList<string> arguments, string root, long handle,
        WindowCanvas canvas = WindowCanvas.FullHd)
    {
        Require(handle != 0 && ReplayCalibrationStartup.NormalizeCaptureArguments(arguments, root)
            .SequenceEqual(WindowTemplate(handle.ToString(CultureInfo.InvariantCulture), canvas)),
            "Capture must use only the selected fixture window and the frozen recording recipe.");
    }

    sealed class CalibrationWindow : IDisposable
    {
        readonly WindowCaptureTarget _target;
        readonly WindowCanvas _canvas;
        internal readonly WindowTargetSnapshot Original;

        internal CalibrationWindow(Process fixture, IntPtr hwnd, Settings settings, WindowCanvas canvas)
        {
            _canvas = canvas;
            var choice = WindowCaptureTarget.Inspect(hwnd);
            Require(choice != null && choice.ProcessId == fixture.Id
                && choice.ProcessStartedUtcTicks == fixture.StartTime.ToUniversalTime().Ticks
                && string.Equals(choice.Executable, WindowFixtureHost, StringComparison.OrdinalIgnoreCase),
                "The calibration window must belong to this trial's fixture.");
            settings.CaptureMode = "window";
            settings.WindowExecutable = choice.Executable;
            settings.WindowClass = choice.ClassName;
            using var picker = new WindowPickerItem(choice);
            _target = new WindowCaptureTarget(settings, picker.Selection);
            try
            {
                Original = _target.Read();
                Require(Original.Available && Original.Handle == choice.Handle && Original.ProcessId == fixture.Id
                    && WindowReplayProfile.ClientCanvas(Original) == canvas, "A unique fixture of the reviewed size is required.");
            }
            catch
            {
                _target.Dispose();
                throw;
            }
        }

        internal bool Valid() => ScreenshotCapture.SameTarget(Original, _target.Read())
            && WindowReplayProfile.ClientCanvas(Original) == _canvas;
        public void Dispose() => _target.Dispose();
    }
}
