using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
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
