using System.Text.Json;

namespace F10Recorder;

// Metadata and storage only. None of these commands can start a worker,
// initialize a WASAPI stream, play a signal or publish a catalog entry.
internal static partial class ReplayCalibrationRun
{
    const int NamedDeviceLimit = 16;
    sealed record NamedEndpoint(string Id, string Name, string IdHash, string FileName, string Scope,
        int Rate, int Channels, string Format, bool Eligible, string Reason);
    sealed record NamedPlan(string Revision, string Helper, string Exporter, string Host, int DisplayOutput,
        string Volume, long AllocationUnit, NamedEndpoint[] Devices);
    sealed record NamedInput(string IdHash, string Receipt, string Digest);

    internal static int NamedPlaybackCommand(string[] args)
    {
        if (args is ["--playback-named-plan"])
        {
            Console.WriteLine("Offline one-minute named audio. --playback-named-prepare <fresh-folder> reads active render IDs, " +
                "names and mix formats, primary display, host and volume. --playback-named-check <named.json> <SHA256> " +
                "<fresh-scratch> checks the account baseline and isolated controlled-host receipts. " +
                "--playback-named-verify <named.json> <SHA256> <ID-hash> <private-receipt> <file-SHA256> <fresh-scratch> " +
                "requires real host evidence. Up to 16 devices, 25 MB per check. Private claims and hold, no stream, " +
                "meter, playback, recording, worker, account installation or settings changes.");
            return 0;
        }
        if (args is ["--playback-named-prepare", var folder])
        {
            return PrepareNamed(Path.GetFullPath(folder));
        }
        if (args is ["--playback-named-check", var plan, var sha, var scratch])
        {
            return CheckNamed(Path.GetFullPath(plan), sha, Path.GetFullPath(scratch), null);
        }
        if (args is ["--playback-named-verify", var file, var digest, var id, var receipt, var hash, var target])
        {
            return CheckNamed(Path.GetFullPath(file), digest, Path.GetFullPath(target), new(id, Path.GetFullPath(receipt), hash));
        }
        return 2;
    }

    static NamedPlan NamedEnvironment(string root, NamedEndpoint[] devices)
    {
        var capacity = ReplayStorage.ObserveCapacity(root);
        Require(Native.DisplayBounds(IntPtr.Zero) is { Width: 1920, Height: 1080 }, "Expected the reference primary display.");
        return new("issue22-named-1m-offline-v1", HashFile(typeof(ReplayCalibrationRun).Assembly.Location),
            ReplayReferenceModel.ExporterIdentity, ReplayCalibrationCatalog.HostIdentity, Native.PrimaryOutputIndex(),
            capacity.Volume, capacity.AllocationUnit, devices);
    }

    static NamedEndpoint InspectEndpoint(PlaybackDevice device, NamedPlan plan)
    {
        Require(!string.IsNullOrWhiteSpace(device.Id), "An explicit render ID is required.");
        var key = new ReplayPlaybackKey(1, true, device.Id);
        var recipe = CaptureSession.ReferenceRecipe(key, plan.DisplayOutput);
        var row = new NamedEndpoint(device.Id, device.Name, ReplayReferenceModel.Hash(device.Id), key.FileName,
            recipe.Scope(plan.Exporter, 1), 0, 0, "", false, null);
        try
        {
            // The ordinary missing-device silence fallback must never qualify
            // an absent device as a real 48 kHz stereo endpoint.
            using var audio = new LoopbackAudio(device.Id, requireDevice: true);
            bool matches = audio.EndpointId == device.Id && !audio.Unavailable && !audio.Incompatible
                && audio.MatchesStream(recipe.SampleRate, recipe.Channels, 8, recipe.FfmpegFormat);
            return row with { Rate = audio.SampleRate, Channels = audio.Channels, Format = audio.FfmpegFormat,
                Eligible = matches, Reason = matches ? null : "Requires stereo 48 kHz float32 with 8-byte alignment." };
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException)
        {
            return row with { Reason = "Mix format unavailable: " + ex.GetType().Name };
        }
    }

    static int PrepareNamed(string root)
    {
        FreshPlaybackFolder(root);
        var plan = NamedEnvironment(root, []);
        var devices = LoopbackAudio.PlaybackDevices();
        Require(devices.Length is > 0 and <= NamedDeviceLimit && devices.Select(d => d.Id).Distinct().Count() == devices.Length,
            "Expected one to sixteen distinct active Windows render devices.");
        var endpoints = devices.Select(d => InspectEndpoint(d, plan)).ToArray();
        string file = Path.Combine(root, "named.json");
        Write(file, plan with { Devices = endpoints });
        TrustedStorage.ValidateFile(file);
        int eligible = endpoints.Count(d => d.Eligible);
        Console.WriteLine($"Prepared {eligible} of {devices.Length} render endpoints for offline admission. SHA256 " + HashFile(file));
        Require(eligible > 0, "No active endpoint matches the named audio reference format.");
        return 0;
    }

    static void CheckEndpoint(NamedEndpoint device, NamedPlan plan)
    {
        // The display label, enumeration order and Windows default are not identity.
        var current = InspectEndpoint(new(device.Id, device.Name, false), plan);
        Require(device.Eligible && current == device, "Selected endpoint or its actual mix format changed.");
    }

    static int CheckNamed(string file, string sha, string scratch, NamedInput input)
    {
        string folder = Path.GetDirectoryName(file);
        string artifacts = PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar;
        Require(file.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(file) == "named.json"
            && !scratch.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Use a reviewed plan and a separate fresh scratch directory under artifacts.");
        using var owner = TrustedStorage.Acquire(folder);
        TrustedStorage.ValidateFile(file);
        var plan = ReplayCalibrationCatalog.ReadEvidence<NamedPlan>(AdmissionInput(file, sha, 131072));
        Require(plan.Devices is { Length: > 0 and <= NamedDeviceLimit }
            && plan.Devices.Select(d => d.IdHash).Distinct().Count() == plan.Devices.Length
            && plan == NamedEnvironment(folder, plan.Devices), "Named plan, helper, host or destination changed.");
        var eligible = plan.Devices.Where(d => d.Eligible && (input == null || d.IdHash == input.IdHash)).ToArray();
        Require(eligible.Length > 0, "No reviewed endpoint matches the requested ID hash.");
        if (input != null)
        {
            Require(input.Receipt.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(input.Receipt) == eligible.Single().FileName
                && !scratch.StartsWith(Path.GetDirectoryName(input.Receipt) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "Expected a separate private receipt for the exact endpoint.");
        }
        FreshPlaybackFolder(scratch);
        Require(plan == NamedEnvironment(scratch, plan.Devices), "Scratch volume or current environment changed.");
        foreach (var endpoint in eligible)
        {
            CheckEndpoint(endpoint, plan);
            string root = Path.Combine(scratch, endpoint.IdHash);
            TrustedStorage.CreatePrivateDirectory(root);
            ExerciseNamed(plan, endpoint, sha, root, input);
        }
        Write(Path.Combine(scratch, "result.json"), new { sha, controlled = input == null, capture = false, activated = false,
            passed = eligible.Select(d => d.IdHash), skipped = plan.Devices.Where(d => !d.Eligible).Select(d => new { d.IdHash, d.Reason }) });
        Console.WriteLine($"Passed {eligible.Length} named admission routes. " +
            (input == null ? "Controlled receipts only." : "Real private receipt.") + " No capture or activation.");
        return 0;
    }

    static void ExerciseNamed(NamedPlan plan, NamedEndpoint endpoint, string sha, string root, NamedInput input)
    {
        var controls = new AdmissionCases();
        var check = controls.Check;
        var reject = controls.Reject;
        string profile = Path.Combine(root, "profile"), output = Path.Combine(root, "output"),
            catalog = Path.Combine(root, "catalog"), authority = Path.Combine(root, "authority");
        TrustedStorage.CreatePrivateDirectory(catalog);
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(output);
        var settings = new Settings { ReplayMinutes = 1, SystemAudio = true, PlaybackEndpointId = endpoint.Id,
            PlaybackEndpointName = endpoint.Name, OutputDirectory = output, CaptureMode = "monitor", DisplayIndex = -1,
            VideoCodec = "h264_nvenc", BitrateMbps = 20, FramesPerSecond = 60 };
        settings.Validate();
        var key = ReplayPlaybackKey.From(settings);
        string cache = ReplayCacheLocations.Current(settings, profile);
        Directory.CreateDirectory(cache);
        var recipe = CaptureSession.ReferenceRecipe(key, plan.DisplayOutput);
        check("explicit-id-and-scope", key.Audio && key.Endpoint == endpoint.Id && key.FileName == endpoint.FileName
            && recipe.Scope(plan.Exporter, key.Minutes) == endpoint.Scope);
        var account = ReplayCalibrationCatalog.LoadPlayback(key);
        string accountReason = null;
        string baselineRoot = Path.Combine(root, "baseline-authority");
        using (var baseline = new ReplayStorageCoordinator(new(profile, baselineRoot), new(baselineRoot, ReplayStorageSafety.MinimumBytes)))
        {
            try
            {
                baseline.RequireAdmission(cache, output, settings);
                baseline.RequirePlaybackChange(recipe, settings);
            }
            catch (IOException error) { accountReason = error.Message; }
        }
        bool accountScope = account.Model?.Scope == endpoint.Scope;
        check("account-preflight", accountReason != null || accountScope);
        Write(Path.Combine(root, "account.json"), new { sha, endpoint.IdHash, endpoint.Scope, accountScope,
            available = account.Model != null, direct = account.Model?.Playback != null, catalogReason = account.Reason,
            admitted = accountReason == null, accountReason });

        bool controlled = input == null;
        string host = controlled ? ReplayCalibrationCatalogChecks.ControlledHost : null;
        string copy = Path.Combine(catalog, key.FileName);
        if (controlled)
        {
            var fixture = ReplayCalibrationCatalogChecks.PlaybackFixture(root, key, plan.DisplayOutput);
            using (var stream = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                JsonSerializer.Serialize(stream, fixture);
            check("real-host-refuses-fixture", ReplayCalibrationCatalog.LoadPlaybackFrom(catalog, key).Model == null);
        }
        else
        {
            string original = Path.GetDirectoryName(input.Receipt);
            using var owner = TrustedStorage.Acquire(original);
            using var lease = File.OpenRead(input.Receipt);
            TrustedStorage.ValidateFile(input.Receipt);
            var bytes = AdmissionInput(input.Receipt, input.Digest, ReplayCalibrationCatalog.MaximumBytes);
            var measured = ReplayCalibrationCatalog.LoadPlaybackFrom(original, key);
            Require(measured.Model?.Playback?.FileHash == input.Digest && measured.Model.Scope == endpoint.Scope,
                measured.Reason ?? "The original receipt is for a different endpoint, display or build.");
            using var stream = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            stream.Write(bytes);
        }
        ReplayCalibrationAvailability Read(ReplayPlaybackKey request) => ReplayCalibrationCatalog.LoadPlaybackFrom(catalog, request, host);
        var loaded = Read(key);
        var model = loaded.Model;
        Require(model != null, loaded.Reason);
        check("direct-binding", model.Playback?.Key == key && model.Scope == endpoint.Scope && model.Volume == plan.Volume
            && model.Playback.FileHash == HashFile(copy) && (controlled || model.Playback.FileHash == input.Digest));
        using var guard = new ReplayStorageCoordinator(new(profile, authority), new(authority, ReplayStorageSafety.MinimumBytes),
            applicable: (m, path) => ReplayCalibrationCatalog.IsApplicableToDestination(m, path, host), playbackCatalog: Read);
        guard.RequireAdmission(cache, output, settings);
        guard.RequireResume(cache, output, key);
        guard.RequirePlaybackChange(CaptureSession.ReferenceRecipe(s_videoCell, plan.DisplayOutput), settings);
        controls.Passed.AddRange(["admission", "resume", "apply-from-video-only"]);
        settings.PlaybackEndpointName = "Renamed";
        guard.RequireAdmission(cache, output, settings);
        check("rename-keeps-key", ReplayPlaybackKey.From(settings) == key);
        settings.PlaybackEndpointName = endpoint.Name;
        // Prefer a real same-name sibling. Also challenge the loader with
        // valid bytes filed under the other key, independently of absence.
        var sibling = plan.Devices.Where(d => d.Id != endpoint.Id)
            .OrderByDescending(d => d.Name == endpoint.Name).FirstOrDefault();
        settings.PlaybackEndpointId = sibling?.Id ?? "different-" + endpoint.IdHash;
        var other = ReplayPlaybackKey.From(settings);
        reject("same-name-other-id", () => guard.RequireAdmission(cache, output, settings));
        string swapped = Path.Combine(root, "wrong-key");
        TrustedStorage.CreatePrivateDirectory(swapped);
        string wrongFile = Path.Combine(swapped, other.FileName);
        File.Copy(copy, wrongFile);
        check("wrong-key-rejects-identical-bytes", other.FileName != key.FileName && HashFile(wrongFile) == model.Playback.FileHash
            && ReplayCalibrationCatalog.LoadPlaybackFrom(swapped, other, host).Model == null);
        settings.PlaybackEndpointId = endpoint.Id;
        settings.SystemAudio = false;
        reject("no-video-only-reuse", () => guard.RequireAdmission(cache, output, settings));
        settings.SystemAudio = true;
        foreach (int duration in new[] { 5, 30 })
        {
            reject("wrong-duration-" + duration, () => guard.RequireResume(cache, output, key with { Minutes = duration }));
        }
        if (ReplayStorage.ObserveCapacity(Environment.SystemDirectory).Volume != model.Volume)
        {
            reject("other-cache-volume", () => guard.RequireAdmission(Environment.SystemDirectory, output, settings));
            reject("other-output-volume", () => guard.RequireAdmission(cache, Environment.SystemDirectory, settings));
        }
        string path = Path.Combine(cache, "placeholder.ts");
        File.WriteAllBytes(path, [0]);
        var selection = new ReplayOutputSelection(ReplayReferenceModel.Hash(endpoint.IdHash), plan.Exporter, output, 1, true,
            [new(path, 0, 1, ReplayStorage.Observe(path))]);
        ReplayOutputEvidenceKind Estimate(string scope) => loaded.Estimate(selection, scope, cache, host).Kind;
        check("named-demand", Estimate(endpoint.Scope) == ReplayOutputEvidenceKind.CalibratedEstimate);
        check("no-other-endpoint-demand", Estimate(CaptureSession.ReferenceRecipe(other, plan.DisplayOutput)
            .Scope(plan.Exporter, 1)) == ReplayOutputEvidenceKind.Unmeasured);
        check("no-cross-scope-demand", Estimate(CaptureSession.ReferenceRecipe(s_videoCell, plan.DisplayOutput)
            .Scope(plan.Exporter, 1)) == ReplayOutputEvidenceKind.Unmeasured);
        var (stops, stopReason) = controls.ExerciseGuard(guard, settings, cache, copy, recipe, model,
            () => Estimate(endpoint.Scope) == ReplayOutputEvidenceKind.Unmeasured);
        CheckEndpoint(endpoint, plan);
        check("closed-with-original-binding", HashFile(copy) == model.Playback.FileHash && NamedEnvironment(root, plan.Devices) == plan);
        Write(Path.Combine(root, "checks.json"), new { sha, controlled, capture = false, activated = false,
            endpoint.IdHash, key.FileName, endpoint.Scope, model.Revision, model.Playback.FileHash,
            otherIdHash = ReplayReferenceModel.Hash(other.Endpoint), sameLabel = sibling?.Name == endpoint.Name,
            controls.Passed, stops, stopReason });
        Console.WriteLine($"{endpoint.IdHash[..12]} passed {controls.Passed.Count} checks. Account admitted: {accountReason == null}.");
    }
}
