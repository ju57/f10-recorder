using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationCatalogChecks
{
    static void CheckWindowBinding(string catalog, ReplayCalibrationReceipt fixture, List<string> cases)
    {
        WindowReplayProfile Bind(long handle, string endpoint = "controlled", string codec = "h264_nvenc",
            bool reference = true, int rate = 48000)
        {
            var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = handle };
            var directory = Path.Combine(catalog, "session-" + handle);
            string clock = "clock-" + handle;
            string graph = CaptureSession.WindowVideoSource(target, 120, reference) + "," + clock + ",fps=fps=60:round=near";
            return WindowReplayProfile.Bind([@"\\.\pipe\F10Recorder-" + Guid.NewGuid().ToString("N"), graph,
                "-c:v", codec, Path.Combine(directory, "chunk-%09d.ts")], target, directory, clock, endpoint, rate, 2, "f32le");
        }
        var bound = Bind(123);
        Require(bound != null && Bind(456) == bound && Bind(123, reference: false) == null && Bind(123, rate: 44100) == null
            && Bind(123, codec: "hevc_nvenc") != bound && Bind(123, "other") != bound && bound.Scope(1) != bound.Scope(5),
            "Only session-specific values may vary in a fixed selected-window recipe.");
        cases.Add("window-normalized-source-audio-and-canvas");

        var key = new ReplayPlaybackKey(5, true, "controlled");
        var recipe = CaptureSession.WindowReferenceRecipe(key);
        var profile = WindowReplayProfile.FromContext(recipe);
        var live = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 123 };
        var path = Path.Combine(catalog, "session-123");
        var args = recipe.Arguments.Select(a => a == "<audio-pipe>" ? @"\\.\pipe\F10Recorder-" + Guid.NewGuid().ToString("N")
            : a == "<session>/chunk-%09d.ts" ? Path.Combine(path, "chunk-%09d.ts")
            : a.Replace("<window>", "123").Replace("<common-clock-filter>", "clock-123")).ToArray();
        Require(profile != null && WindowReplayProfile.Bind(args, live, path, "clock-123", key.Endpoint, 48000, 2, "f32le") == profile
            && profile.Scope(5) != CaptureSession.ReferenceRecipe(key, 0).Scope(ReplayReferenceModel.ExporterIdentity, 5),
            "The normalized window launch must match its own preflight only.");
        cases.Add("window-playback-recipe-round-trip");

        var file = Path.Combine(catalog, "window-5m-v1.json");
        ReplayCalibrationAvailability Read(int minutes = 5) => ReplayCalibrationCatalog.LoadFrom(catalog, ControlledHost, minutes, window: true);
        void WriteWindow(WindowReplayReceipt value) => File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(value));
        Require(Read().Model == null, "A monitor receipt cannot admit a window.");
        WriteWindow(new(profile, fixture));
        Require(Read().Model == null, "Wrapping a monitor receipt cannot change the measured scope.");
        cases.Add("window-rejects-monitor-receipt");

        // Synthetic metadata only. Keep the paired evidence checks in the real loader.
        string scope = profile.Scope(5);
        var model = fixture.Model;
        var headroom = model.CaptureHeadroom with { Scope = scope };
        model = model with { Scope = scope, CaptureHeadroom = headroom,
            Revision = ReplayCalibrationCatalog.ModelRevision(scope, model.Volume, model.AllocationUnit, model.FinalResidual,
                model.SampledFinalizationExtra, model.TrainingReceipts, ControlledHost, headroom) };
        ReplayCalibrationSourceReceipt Sample(ReplayCalibrationSourceReceipt s) => s with {
            Scope = scope, CaptureArgumentsHash = Hash("controlled window command " + s.Label) };
        var reused = ReplayCalibrationCatalog.CreateReceipt(model, fixture.Sources.Select(s => s with { Scope = scope }).ToArray(),
            fixture.MaximumActiveGapMs, fixture.ObservationHash, fixture.AdmissionHash, ControlledHost,
            fixture.LegacyOutputs.Select(s => s with { Scope = scope }).ToArray(), ControlledHostFacts);
        WriteWindow(new(profile, reused));
        Require(Read().Model == null, "Reusing a single capture command cannot demonstrate independent acquisitions.");
        cases.Add("window-rejects-reused-commands");
        var measurement = ReplayCalibrationCatalog.CreateReceipt(model, fixture.Sources.Select(Sample).ToArray(),
            fixture.MaximumActiveGapMs, fixture.ObservationHash, fixture.AdmissionHash, ControlledHost,
            fixture.LegacyOutputs.Select(Sample).ToArray(), ControlledHostFacts);
        WriteWindow(new(Bind(456, "other"), measurement));
        Require(Read().Model == null, "A different audio endpoint must invalidate the binding.");
        WriteWindow(new(profile, measurement));
        Require(Read().Model?.WindowProfile == profile && Read(1).Model == null && Read(4).Model == null
            && Load(catalog).Model?.Revision == fixture.Model.Revision, "Only the measured source and duration may load.");
        cases.Add("window-isolated-duration-and-scope");

        var root = Path.GetDirectoryName(catalog);
        var security = Path.Combine(root, "window-security");
        var settings = new Settings { CaptureMode = "window", WindowExecutable = Path.Combine(root, "fixture.exe"),
            WindowClass = "fixture", PlaybackEndpointId = key.Endpoint };
        var monitor = new Settings { PlaybackEndpointId = key.Endpoint };
        Require(RecorderHost.RequiresPlaybackCheck(monitor, settings) && RecorderHost.RequiresPlaybackCheck(settings, monitor)
            && !RecorderHost.RequiresPlaybackCheck(settings, settings), "Source-only changes must recheck the proposed playback mix.");
        cases.Add("window-source-only-change-rechecks-playback");
        using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(root, security),
            new ReplayVolumeReservations(security), catalog: () => Read(), applicable: Applicable);
        void Reject(Action action)
        {
            try { action(); }
            catch (IOException) { return; }
            throw new IOException("Unexpected capture admission.");
        }
        Reject(() => storage.RequireAdmission(root, root, new Settings()));
        Reject(() => storage.RequireResume(root, root));
        settings.SystemAudio = false;
        Reject(() => storage.RequireAdmission(root, root, settings));
        settings.SystemAudio = true;
        settings.PlaybackEndpointId = "Controlled";
        Reject(() => storage.RequireAdmission(root, root, settings));
        Reject(() => storage.RequireResume(root, root, ReplayPlaybackKey.From(settings), window: true));
        Reject(() => storage.RequirePlaybackChange(recipe, settings));
        Reject(() => storage.RequirePlaybackChange(null, settings, waitingForWindow: true));
        settings.PlaybackEndpointId = "";
        Reject(() => storage.RequireAdmission(root, root, settings));
        settings.PlaybackEndpointId = key.Endpoint;
        Require(storage.RequirePlaybackModel(null, settings, waitingForWindow: true).Revision == model.Revision,
            "A restored profile may select a measured window before the first capture.");
        cases.Add("waiting-window-can-select-measured-window");
        Reject(() => storage.RequireResume(root, root, key, window: false));
        Reject(() => storage.RequireResume(root, root, key with { Audio = false, Endpoint = "" }, window: true));
        using (var desktop = new ReplayStorageCoordinator(new ReplayStorageStopLatch(root, security),
            new ReplayVolumeReservations(security), catalog: () => Load(catalog), applicable: Applicable))
        {
            Reject(() => desktop.RequireAdmission(root, root, settings));
            Reject(() => desktop.RequireResume(root, root, key, window: true));
        }
        cases.Add("window-rejects-monitor-off-empty-and-different-endpoint");
        storage.RequireAdmission(root, root, settings);
        storage.RequireResume(root, root, key, window: true);
        CheckWindowClientScope(profile, model, key, root, security, () => Read(), cases);
        Reject(() => storage.BeginCapture(Bind(456, "other").Scope(5), root, root, () => { }, playback: key, window: true));
        Require(!storage.CapturePending && storage.Hold.Held, "A mismatched window must stop retries before acquiring a capture guard.");
        cases.Add("window-admission-resume-and-prelaunch-recheck");

        bool stopped = false;
        storage.RequireResume(root, root, key, window: true);
        storage.BeginCapture(scope, root, root, () => stopped = true, explicitResume: true, playback: key,
            expectedRevision: model.Revision, window: true);
        File.WriteAllText(file, "{}");
        Require(Read().Model == null, "Invalidated evidence must be unavailable.");
        Require(SpinWait.SpinUntil(() => storage.Poll(), 3000) && stopped && storage.Stopped
            && storage.Hold.Reason.Contains("withdrawn"), "Withdrawal must stop the bound capture.");
        storage.CompleteCapture(true);
        cases.Add("window-withdrawal-stops-capture");
    }

    static void CheckWindowClientScope(WindowReplayProfile profile, ReplayReferenceModel model, ReplayPlaybackKey key,
        string root, string security, Func<ReplayCalibrationAvailability> read, List<string> cases)
    {
        string reference = profile.ScopeForClient(key.Minutes, 1920, 1080);
        string smaller = profile.ScopeForClient(key.Minutes, 1600, 900);
        Require(reference == model.Scope && smaller != reference,
            "The same output canvas must not transfer a 1920x1080 measurement to a 1600x900 client.");
        Require(smaller != profile.ScopeForClient(key.Minutes, 900, 1600)
            && smaller != profile.ScopeForClient(key.Minutes, 1600, 901)
            && smaller != profile.ScopeForClient(1, 1600, 900)
            && smaller != (profile with { EndpointHash = Hash("different") }).ScopeForClient(key.Minutes, 1600, 900)
            && smaller != (profile with { ArgumentsHash = Hash("different") }).ScopeForClient(key.Minutes, 1600, 900),
            "Client geometry must bind both dimensions and preserve the original recipe and duration.");
        Require(profile.ScopeForClient(key.Minutes, 0, 900) == null
            && profile.ScopeForClient(key.Minutes, 1600, -1) == null, "Invalid client dimensions produced a scope.");
        string directory = Directory.CreateDirectory(Path.Combine(root, "smaller-client")).FullName;
        using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(directory, security),
            new ReplayVolumeReservations(security), catalog: read, applicable: Applicable);
        try
        {
            storage.BeginCapture(smaller, root, root, () => { }, playback: key, expectedRevision: model.Revision, window: true);
            throw new InvalidOperationException("The reference receipt admitted another client size.");
        }
        catch (IOException)
        {
            Require(!storage.CapturePending && storage.Hold.Held && storage.Hold.Reason.Contains("Selected-window"),
                "A different client must fail the scope check before acquiring a capture guard.");
        }
        cases.Add("window-fixed-canvas-does-not-transfer-client-size");
    }
}
