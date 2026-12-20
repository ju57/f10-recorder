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

        var selected = Read().Model;
        Require(Applicable(selected, catalog), "The verified window measurement did not apply to its original volume.");
        File.AppendAllText(file, " ");
        Require(Read().Model?.Revision == model.Revision, "The replacement must be valid on its own.");
        Require(!Applicable(selected, catalog), "A different window receipt stayed applicable to the selected session.");
        WriteWindow(new(profile, measurement));
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            Require(!Applicable(selected, catalog), "An active writer kept window evidence applicable.");
        }
        File.Move(file, file + ".withdrawn");
        Require(!Applicable(selected, catalog), "Withdrawn window evidence stayed applicable.");
        File.Move(file + ".withdrawn", file);
        Require(Applicable(selected, catalog), "Restoring the original window bytes failed.");
        cases.Add("window-withdrawal-invalidates-loaded-model");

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
        CheckMeasuredClient(profile, key, root, security, cases);
        CheckPrivateWindow(root, cases);
        CheckNativeWindow(root, cases);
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

        WriteWindow(new(profile, measurement));
        stopped = false;
        storage.RequireResume(root, root, key, window: true);
        storage.BeginCapture(scope, root, root, () => stopped = true, explicitResume: true, playback: key,
            expectedRevision: model.Revision, window: true);
        File.AppendAllText(file, " ");
        Require(Read().Model?.Revision == model.Revision, "The envelope changed its numerical terms.");
        Require(SpinWait.SpinUntil(() => storage.Poll(), 3000) && stopped && storage.Stopped
            && storage.Hold.Reason.Contains("withdrawn"), "A replacement window receipt silently took over an armed capture.");
        storage.CompleteCapture(true);
        cases.Add("window-same-model-replacement-stops-capture");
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

    // Nonmedia experiment only. No account catalog reader or issuer accepts this format.
    sealed record ClientObservation(string Acquisition, string Command, int Width, int Height);
    sealed record ClientFixture(ClientObservation[] Observations, ReplayCalibrationReceipt Measurement);

    static bool MatchesClient(ClientFixture candidate, WindowReplayProfile profile, ReplayPlaybackKey key, int width, int height)
    {
        var observed = candidate.Observations;
        var receipt = candidate.Measurement;
        if (observed is not { Length: 6 } || receipt.Sources is not { Length: 6 }
            || receipt.Model.CaptureHeadroom == null || receipt.Model.ReplayMinutes != key.Minutes
            || receipt.Model.Scope != profile.ScopeForClient(key.Minutes, width, height)
            || receipt.ObservationHash != ReplayReferenceModel.Hash(observed)
            || observed.Select(s => s.Command).Distinct().Count() != 6)
        {
            return false;
        }
        for (int i = 0; i < observed.Length; i++)
        {
            var sample = observed[i];
            var source = receipt.Sources[i];
            if (sample.Width != width || sample.Height != height || sample.Acquisition != source.AcquisitionIdentity
                || sample.Command != source.CaptureArgumentsHash)
            {
                return false;
            }
        }
        return true;
    }

    static (ClientObservation[] observations, Func<ClientObservation[], ReplayCalibrationReceipt> measure) ClientMeasurement(
        string directory, WindowReplayProfile profile, ReplayPlaybackKey key, int width, int height)
    {
        string scope = profile.ScopeForClient(key.Minutes, width, height);
        var fixture = Fixture(directory, key.Minutes);
        var observations = fixture.Sources.Select(s => new ClientObservation(
            Hash("client acquisition " + s.Label), Hash("client command " + s.Label), width, height)).ToArray();
        ReplayCalibrationSourceReceipt Sample(ReplayCalibrationSourceReceipt s, int index) => s with
        {
            Scope = scope, AcquisitionIdentity = observations[index].Acquisition,
            CaptureArgumentsHash = observations[index].Command, SampleHash = Hash("client sample " + s.SampleHash),
            VideoWidth = profile.Canvas.Size().Width, VideoHeight = profile.Canvas.Size().Height,
            WindowLaunch = profile.Canvas == WindowCanvas.Native900
                ? new(observations[index].Acquisition, observations[index].Command, width, height) : null,
            CapturePollGrowthBytes = 8192, CaptureStopGrowthBytes = 12288,
            CaptureVolume = s.Volume, CaptureObservationMilliseconds = ReplayCapacityPolicy.CoverageMilliseconds,
            MaximumCapacityGapMs = 100
        };
        var packet = fixture.Sources.Select(Sample).ToArray();
        var exact = fixture.LegacyOutputs.Select(Sample).ToArray();
        var training = Enumerable.Range(0, 3).Select(i => ReplayCalibrationCatalog.PairHash(packet[i], exact[i])).ToArray();
        var model = fixture.Model;
        var headroom = new ReplayCaptureHeadroom(scope, model.Volume, model.AllocationUnit,
            ReplayReferenceModel.CaptureAllowance(8192, model.AllocationUnit),
            ReplayReferenceModel.CaptureAllowance(12288, model.AllocationUnit), ReplayCapacityPolicy.CoverageMilliseconds);
        model = model with { Scope = scope, CaptureHeadroom = headroom, TrainingReceipts = training,
            Revision = ReplayCalibrationCatalog.ModelRevision(scope, model.Volume, model.AllocationUnit, model.FinalResidual,
                model.SampledFinalizationExtra, training, ControlledHost, headroom, key.Minutes, profile.Canvas) };
        ReplayCalibrationReceipt Measure(ClientObservation[] observed) => ReplayCalibrationCatalog.CreateReceipt(
            model, packet, 100, ReplayReferenceModel.Hash(observed), Hash("controlled client admission"),
            ControlledHost, exact, ControlledHostFacts, canvas: profile.Canvas);
        return (observations, Measure);
    }

    static void CheckNativeWindow(string root, List<string> cases)
    {
        const WindowCanvas NativeSize = WindowCanvas.Native900;
        var key = new ReplayPlaybackKey(1, true, "controlled") { Canvas = NativeSize };
        var hd = key with { Canvas = WindowCanvas.FullHd };
        var recipe = CaptureSession.WindowReferenceRecipe(key);
        var profile = WindowReplayProfile.FromContext(recipe);
        var reference = WindowReplayProfile.FromContext(CaptureSession.WindowReferenceRecipe(hd));
        Require(!recipe.Valid && recipe.ValidWindow && profile?.Canvas == NativeSize &&
            recipe.Arguments.Any(a => a.Contains("gfxcapture=hwnd=<window>") && a.Contains("width=1600:height=900")) &&
            profile.ArgumentsHash != reference.ArgumentsHash && profile.Scope(1) != reference.ScopeForClient(1, 1600, 900),
            "Native must have its own window-only acquisition recipe.");
        Require(WindowReplayProfile.FromContext(recipe with { Width = 1920, Height = 1080 }) == null &&
            WindowReplayProfile.FromContext(recipe with { Width = 900, Height = 1600 }) == null &&
            WindowReplayProfile.FromContext(recipe with { Width = 1600, Height = 901 }) == null,
            "The normalized graph must agree with the exact native dimensions.");
        string directory = Path.Combine(root, "native-window");
        TrustedStorage.CreatePrivateDirectory(directory);
        string session = Path.Combine(directory, "session");
        var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 123 };
        var args = recipe.Arguments.Select(a => a == "<audio-pipe>" ? @"\\.\pipe\F10Recorder-" + Guid.NewGuid().ToString("N")
            : a == "<session>/chunk-%09d.ts" ? Path.Combine(session, "chunk-%09d.ts")
            : a.Replace("<window>", "123").Replace("<common-clock-filter>", "clock-123")).ToArray();
        WindowReplayProfile Bind(WindowCanvas size) =>
            WindowReplayProfile.Bind(args, target, session, "clock-123", key.Endpoint, 48000, 2, "f32le", size);
        Require(Bind(NativeSize) == profile && Bind(WindowCanvas.FullHd) == null, "The wrong live graph entered Native.");
        cases.Add("native-canvas-cross-checks-client-recipe-and-output");

        var (observations, measure) = ClientMeasurement(directory, profile, key, 1600, 900);
        var receipt = measure(observations);
        void Refuse(Action action)
        {
            try
            {
                action();
            }
            catch (IOException)
            {
                return;
            }
            throw new InvalidOperationException("Incompatible Native window evidence was accepted.");
        }
        ReplayCalibrationReceipt Reissue(ReplayCalibrationSourceReceipt[] packet, ReplayCalibrationSourceReceipt[] exact,
            WindowCanvas size) => ReplayCalibrationCatalog.CreateReceipt(receipt.Model, packet, receipt.MaximumActiveGapMs,
                receipt.ObservationHash, receipt.AdmissionHash, ControlledHost, exact, ControlledHostFacts, canvas: size);
        Refuse(() => Reissue(receipt.Sources, receipt.LegacyOutputs, WindowCanvas.FullHd));
        foreach (bool exact in new[] { false, true })
        {
            for (int i = 0; i < 6; i++)
            {
                var samples = (exact ? receipt.LegacyOutputs : receipt.Sources).ToArray();
                var sample = samples[i];
                var launch = sample.WindowLaunch;
                foreach (var other in new[]
                {
                    sample with { VideoWidth = 1920, VideoHeight = 1080 },
                    sample with { WindowLaunch = null },
                    sample with { WindowLaunch = launch with { Width = 1920 } },
                    sample with { WindowLaunch = launch with { Height = 1080 } },
                    sample with { WindowLaunch = launch with { Acquisition = observations[(i + 1) % 6].Acquisition } },
                    sample with { WindowLaunch = launch with { Command = observations[(i + 1) % 6].Command } }
                })
                {
                    samples[i] = other;
                    Refuse(() => Reissue(exact ? receipt.Sources : samples, exact ? samples : receipt.LegacyOutputs, NativeSize));
                }
            }
        }
        cases.Add("native-both-outputs-bind-all-six-launches");

        string nativeFile = Path.Combine(directory, "window-native-1600x900-1m-v2.json");
        string normalFile = Path.Combine(directory, "window-1m-v1.json");
        var (fullSamples, fullMeasurement) = ClientMeasurement(directory, reference, hd, 1920, 1080);
        var fullReceipt = fullMeasurement(fullSamples);
        // Keep these expectations independent of both creation and admission.
        Require(fullReceipt.Revision == "reference-measurement-qualification-v9" &&
            fullReceipt.RecipeHash == "7C20BDD32495AB813E495134FEBB091A503E2728F630352B444D490106A4E253",
            "The original 1080p measurement identity changed.");
        Require(receipt.Revision == "selected-window-native-measurement-v2" &&
            receipt.RecipeHash == "0CDCFCDA3BAD18CA84678C598B9DD4DBAC97F41FD5D00024108AD1ECBF63F80A",
            "The independent 1600x900 measurement identity changed.");
        cases.Add("window-measurement-identities-match-the-reviewed-recipes");
        var fullBytes = JsonSerializer.SerializeToUtf8Bytes(new WindowReplayReceipt(reference, fullReceipt));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new WindowReplayReceipt(profile, receipt));
        ReplayCalibrationAvailability LoadWindow(WindowCanvas size) =>
            ReplayCalibrationCatalog.LoadFrom(directory, ControlledHost, 1, window: true, canvas: size);
        File.WriteAllBytes(normalFile, fullBytes);
        Require(LoadWindow(NativeSize).Model == null && LoadWindow(WindowCanvas.FullHd).Model != null, "Missing Native fell back.");
        File.WriteAllBytes(nativeFile, fullBytes);
        File.WriteAllBytes(normalFile, bytes);
        Require(LoadWindow(NativeSize).Model == null && LoadWindow(WindowCanvas.FullHd).Model == null,
            "Changing a filename transferred a receipt.");
        File.WriteAllBytes(normalFile, fullBytes);
        File.WriteAllBytes(nativeFile, JsonSerializer.SerializeToUtf8Bytes(new WindowReplayReceipt(
            reference with { Canvas = NativeSize }, receipt)));
        Require(LoadWindow(NativeSize).Model == null, "Native label transferred a 1080p command.");
        File.WriteAllBytes(nativeFile, bytes);
        var loaded = LoadWindow(NativeSize);
        var pin = new WindowReceiptBinding(directory, 1, ReplayCalibrationCatalog.ByteHash(bytes)) { Canvas = NativeSize };
        var selected = loaded.Model;
        Require(selected?.WindowReceipt == pin && Applicable(selected, directory) &&
            ReplayCalibrationCatalog.LoadPrivateWindow(pin, key, ControlledHost).Model?.WindowReceipt == pin,
            "Native source and measurements failed admission. " + loaded.Reason);
        Require(ReplayCalibrationCatalog.LoadPrivateWindow(pin, hd, ControlledHost).Model == null &&
            ReplayCalibrationCatalog.LoadPrivateWindow(pin, key with { Minutes = 5 }, ControlledHost).Model == null &&
            ReplayCalibrationCatalog.LoadPrivateWindow(pin, key with { Endpoint = "another" }, ControlledHost).Model == null &&
            ReplayCalibrationCatalog.LoadForSource(key, false, pin).Model == null &&
            ReplayCalibrationCatalog.LoadForSource(key, true, pin).Model == null &&
            !selected.SameMeasurement(LoadWindow(WindowCanvas.FullHd).Model), "Native evidence escaped its scope.");
        cases.Add("native-reader-rejects-cross-file-host-profile-and-source");

        string security = Path.Combine(root, "native-security");
        using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(directory, security),
            new ReplayVolumeReservations(security), catalog: () => LoadWindow(NativeSize), applicable: Applicable);
        var settings = new Settings
        {
            CaptureMode = "window", WindowExecutable = Path.Combine(root, "fixture.exe"), WindowClass = "fixture",
            ReplayMinutes = 1, SystemAudio = true, PlaybackEndpointId = key.Endpoint
        };
        void CheckTraining(ReplayCalibrationReceipt measurement, WindowReplayProfile binding)
        {
            var training = measurement.Model with { WindowProfile = binding };
            using var collector = new ReplayStorageCoordinator(new ReplayStorageStopLatch(directory, security),
                new ReplayVolumeReservations(security), catalog: () => new(training, null), applicable: Applicable);
            ReplayCalibrationRun.CheckWindowCollection(directory, collector, settings, binding.Canvas);
            Require(!collector.CapturePending && !collector.Hold.Held, "Preflight started or stopped a capture.");
        }
        CheckTraining(receipt, profile);
        CheckTraining(fullMeasurement(fullSamples), reference);
        cases.Add("window-cohort-and-held-out-use-the-same-native-or-reference-recipe");

        Refuse(() => storage.RequireAdmission(directory, directory, settings));
        Refuse(() => storage.RequireResume(directory, directory, hd, window: true));
        Refuse(() => storage.RequirePlaybackModel(recipe, settings, false));
        storage.RequireAdmission(directory, directory, settings, NativeSize);
        storage.RequireResume(directory, directory, key, window: true);
        Require(storage.RequirePlaybackModel(recipe, settings, false, NativeSize).WindowReceipt == pin,
            "The admission model changed.");
        bool stopped = false;
        storage.BeginCapture(profile.Scope(1), directory, directory, () => stopped = true, replayMinutes: 1,
            playback: key, expectedRevision: selected.Revision, window: true);
        Require(storage.CapturePending && !stopped, "The matching Native model could not hold a capture guard.");
        File.AppendAllText(nativeFile, " ");
        Require(!Applicable(selected, directory) && LoadWindow(NativeSize).Model?.Revision == selected.Revision &&
            ReplayCalibrationCatalog.LoadPrivateWindow(pin, key, ControlledHost).Model == null,
            "Replacement did not invalidate the original pin.");
        Require(SpinWait.SpinUntil(() => storage.Poll(), 3000) && stopped && storage.Stopped &&
            storage.Hold.Reason.Contains("withdrawn"), "Withdrawal of Native evidence did not stop the guard.");
        storage.CompleteCapture(true);
        File.Move(nativeFile, nativeFile + ".withdrawn");
        Refuse(() => storage.RequireResume(directory, directory, key, window: true));
        Require(LoadWindow(WindowCanvas.FullHd).Model != null && !storage.CapturePending && storage.Hold.Held,
            "The valid 1080p receipt cleared a Native hold.");
        cases.Add("native-guard-refuses-substitution-with-another-available-measurement");
    }

    static void CheckPrivateWindow(string root, List<string> cases)
    {
        // This synthetic host can never authorize a real worker.
        string directory = Path.Combine(root, "private-window");
        TrustedStorage.CreatePrivateDirectory(directory);
        var key = new ReplayPlaybackKey(1, true, "controlled");
        var profile = WindowReplayProfile.FromContext(CaptureSession.WindowReferenceRecipe(key));
        var (observations, measure) = ClientMeasurement(directory, profile, key, 1920, 1080);
        string file = Path.Combine(directory, "window-1m-v1.json");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new WindowReplayReceipt(profile, measure(observations)));
        File.WriteAllBytes(file, bytes);
        var pin = new WindowReceiptBinding(directory, key.Minutes, ReplayCalibrationCatalog.ByteHash(bytes));
        ReplayCalibrationAvailability Read() => ReplayCalibrationCatalog.LoadPrivateWindow(pin, key, ControlledHost);
        var selected = Read();
        Require(selected.Model?.WindowReceipt == pin && Applicable(selected.Model, directory),
            "Expected the matching private one-minute window receipt. " + selected.Reason);
        foreach (var other in new[] { key with { Minutes = 5 }, key with { Audio = false }, key with { Endpoint = "" },
            key with { Endpoint = "Controlled" }, key with { TrackLayout = AudioTrackLayout.Separate } })
        {
            Require(ReplayCalibrationCatalog.LoadPrivateWindow(pin, other, ControlledHost).Model == null,
                "The isolated window measurement transferred to another profile.");
        }
        Require(ReplayCalibrationCatalog.LoadForSource(key, false, pin).Model == null
            && ReplayCalibrationCatalog.LoadForSource(key, true, pin).Model == null,
            "The controlled window measurement must not admit a monitor or a different host.");
        File.AppendAllText(file, " ");
        Require(Read().Model == null, "A new private reader accepted a different receipt at the same path.");
        File.WriteAllText(file, "{");
        Require(Read().Model == null, "Malformed private window evidence was accepted.");
        File.Move(file, file + ".withdrawn");
        Require(Read().Model == null, "Missing private window evidence was accepted.");
        File.WriteAllBytes(file, bytes);
        Require(Read().Model?.WindowReceipt == pin, "Restoring the same private receipt was ineffective.");
        cases.Add("window-private-pins-original-bytes");
    }

    static void CheckMeasuredClient(WindowReplayProfile profile, ReplayPlaybackKey key,
        string root, string security, List<string> cases)
    {
        string directory = Path.Combine(root, "client-1600x900");
        TrustedStorage.CreatePrivateDirectory(directory);
        string scope = profile.ScopeForClient(key.Minutes, 1600, 900);
        var (observations, measure) = ClientMeasurement(directory, profile, key, 1600, 900);
        var candidate = new ClientFixture(observations, measure(observations));
        bool Matches(ClientFixture value) => MatchesClient(value, profile, key, 1600, 900);
        Require(Matches(candidate) && !MatchesClient(candidate, profile, key, 1920, 1080)
            && !MatchesClient(candidate, profile, key, 900, 1600), "Controlled client did not require its exact dimensions.");
        for (int i = 0; i < observations.Length; i++)
        {
            var changed = observations.ToArray();
            changed[i] = changed[i] with { Width = 1920, Height = 1080 };
            Require(!Matches(new(changed, measure(changed))), "Rehashing an inconsistent client size was accepted.");
            changed[i] = observations[i] with { Acquisition = observations[(i + 1) % 6].Acquisition };
            Require(!Matches(new(changed, measure(changed))), "Another acquisition supplied the client size.");
            changed[i] = observations[i] with { Command = Hash("different command") };
            Require(!Matches(new(changed, measure(changed))), "Another capture command supplied the client size.");
        }
        Require(!Matches(new(observations[..5], measure(observations[..5]))), "Missing client observation was accepted.");
        Require(!Matches(new(observations, measure(observations.Reverse().ToArray()))),
            "The receipt did not bind the supplied client observations.");
        cases.Add("window-client-rejects-mixed-geometry-and-foreign-observations");

        // The shipping reader must never admit a different client under the v1 filename.
        string file = Path.Combine(directory, "window-5m-v1.json");
        File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(new WindowReplayReceipt(profile, candidate.Measurement)));
        var ordinary = ReplayCalibrationCatalog.LoadFrom(directory, ControlledHost, key.Minutes, window: true);
        Require(ordinary.Model == null && ordinary.Reason?.Contains("Selected-window evidence does not match the capture profile") == true,
            "Expected the ordinary catalog to reject the experimental client scope. " + ordinary.Reason);
        cases.Add("window-client-cannot-enter-v1");

        // Use the fixture seam only after validation. The storage coordinator still owns
        // the volume claim, guard, revision checks and response to withdrawal.
        ReplayCalibrationAvailability Read() => Matches(candidate)
            ? new(candidate.Measurement.Model with { WindowProfile = profile }, null)
            : new(null, "Missing client evidence.");
        using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(directory, security),
            new ReplayVolumeReservations(security), catalog: Read, applicable: Applicable);
        bool stopped = false;
        storage.BeginCapture(scope, directory, directory, () => stopped = true, playback: key,
            expectedRevision: candidate.Measurement.Model.Revision, window: true);
        Require(storage.CapturePending && !stopped, "The measured fixture failed storage admission.");
        candidate = candidate with { Observations = observations[..5] };
        Require(SpinWait.SpinUntil(() => storage.Poll(), 3000) && stopped && storage.Stopped
            && storage.Hold.Reason.Contains("withdrawn"), "Withdrawal of client evidence did not stop capture.");
        storage.CompleteCapture(true);
        cases.Add("window-client-controlled-admission-and-withdrawal");
    }
}
