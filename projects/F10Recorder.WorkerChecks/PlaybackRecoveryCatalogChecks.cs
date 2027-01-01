using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static int CheckRecoveryCatalog(string root)
    {
        FreshPlaybackFolder(root);
        var cases = new AdmissionCases();
        string Folder(string label)
        {
            string path = Path.Combine(root, label);
            TrustedStorage.CreatePrivateDirectory(path);
            return path;
        }

        string source = Folder("source"), cache = Folder("buffer"), output = Folder("output");
        var key = new ReplayPlaybackKey(1, true, "Device-A");
        string Generate(ReplayPlaybackKey requested, int display = 0)
        {
            var fixture = ReplayCalibrationCatalogChecks.PlaybackFixture(source, requested, display);
            var path = Path.Combine(source, requested.FileName);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(fixture));
            return path;
        }

        string audio = Generate(key);
        string digest = HashFile(audio);
        string host = ReplayCalibrationCatalogChecks.ControlledHost;
        var original = ReplayCalibrationCatalog.LoadPlaybackFrom(source, key, host);
        Require(original.Model != null, original.Reason);
        var model = original.Model;
        string[] single = ["--playback-switch-recovery-only-preflight", "stereo.json", "sha", digest, root];
        string[] owner = ["--playback-switch-recovery-owner", .. single[1..]];
        var request = PlaybackRequest.Parse(single, false);
        cases.Check("private-owner-only", request is { NamedOnly: true } && PlaybackRequest.Parse(owner, true) == request
            && PlaybackSwitchCommand(owner) == 2 && PlaybackRequest.Parse(single, true) == null);
        var catalog = new PlaybackCatalog(request, key, Folder("recovery"), host, ReplayReferenceModel.ExporterIdentity,
            0, model.Volume, model.AllocationUnit, cache, output);
        catalog.Prepare(source);
        var receipt = catalog.Read(key).Model;
        cases.Check("named-only", receipt?.Playback?.FileHash == digest && !string.IsNullOrEmpty(receipt.Revision)
            && receipt.Revision == model.Revision
            && !File.Exists(Path.Combine(source, s_videoCell.FileName)));
        cases.Check("reject-other-keys", catalog.Read(s_videoCell).Model == null
            && catalog.Read(key with { Minutes = 5 }).Model == null
            && catalog.Read(key with { Endpoint = "device-a" }).Model == null);
        cases.Reject("wrong-host", (catalog with { Host = new string('A', 64) }).Validate);
        cases.Reject("wrong-exporter", (catalog with { Exporter = "other" }).Validate);
        cases.Reject("wrong-display", (catalog with { Display = 1 }).Validate);
        cases.Reject("wrong-volume", (catalog with { Volume = "other" }).Validate);
        cases.Reject("wrong-allocation", (catalog with { AllocationUnit = 1 }).Validate);
        cases.Reject("wrong-hash", () => (catalog with { DirectoryPath = Folder("bad-hash"),
            Request = request with { AudioHash = new string('0', 64) } }).Prepare(source));
        cases.Reject("blank-selection", () => (catalog with { Key = key with { Endpoint = "" } }).Prepare(source));

        var video = Path.Combine(source, s_videoCell.FileName);
        var paired = catalog with { DirectoryPath = Folder("missing-video"),
            Request = request with { Video = video, VideoHash = "absent" } };
        cases.Reject("switch-requires-video", () => paired.Prepare(source));
        Generate(s_videoCell);
        foreach (var command in new[] { "--playback-switch-check", "--playback-switch-prelaunch", "--playback-switch-recovery-preflight" })
        {
            string[] full = [command, .. single[1..4], video, HashFile(video), root];
            cases.Check(command, PlaybackRequest.Parse(full, false) is { NamedOnly: false }
                && PlaybackRequest.Parse(full, true) == null && PlaybackSwitchCommand([command, .. single[1..]]) == 2
                && PlaybackRequest.Parse([single[0], .. full[1..]], false) == null);
        }
        paired = paired with { DirectoryPath = Folder("pair"), Request = paired.Request with { VideoHash = HashFile(video) } };
        paired.Prepare(source);
        cases.Check("both-switch-directions", paired.Read(key).Model != null && paired.Read(s_videoCell).Model != null);
        cases.Check("recovery-off-independent-of-paired-catalog", catalog.Read(s_videoCell).Model == null);
        File.Copy(video, Path.Combine(catalog.DirectoryPath, s_videoCell.FileName));
        cases.Check("off-denied-even-if-injected", catalog.Read(s_videoCell).Model == null);
        cases.Reject("reject-extra-receipt", catalog.Validate);

        string copy = Path.Combine(catalog.DirectoryPath, key.FileName);
        File.Copy(Generate(key, 1), copy, true);
        cases.Check("valid-replacement-refused", ReplayCalibrationCatalog.LoadPlaybackFrom(catalog.DirectoryPath, key, host).Model != null
            && catalog.Read(key).Model == null);
        File.WriteAllText(copy, "{}");
        cases.Check("withdrawal", catalog.Read(key).Model == null);
        CheckRecoveryProof(Folder("preflight"), Folder("copied"), cases);
        Write(Path.Combine(root, "controls.json"), new { cases.Passed, capture = false, activated = false });
        Console.WriteLine($"Passed {cases.Passed.Count} recovery catalog checks. Controlled metadata only.");
        return 0;
    }

    static void CheckRecoveryProof(string root, string copied, AdmissionCases cases)
    {
        string report = Path.Combine(root, "prelaunch.json");
        string proof = Path.Combine(root, RecoveryProof.FileName);
        string attempt = Path.Combine(root, "simulated");
        var result = new { sha = "plan", digest = "audio", revision = "r", IdHash = "id", Scope = "scope",
            Host = "host", Exporter = "exporter", helper = "helper", starts = 1, capture = false,
            activated = false, failure = (string)null, recovery = true, namedOnly = true };
        Write(report, result);
        var binding = new RecoveryProof(RecoveryProof.Version, "plan", "audio", "r", "id", "scope",
            "host", "exporter", "volume", "helper", "view", "desktop", "cards", root, HashFile(report));
        cases.Reject("preflight-wrong-endpoint", (binding with { Endpoint = "other" }).Publish);
        cases.Reject("preflight-wrong-scope", (binding with { Scope = "other" }).Publish);
        cases.Reject("preflight-wrong-audio", (binding with { Audio = "other" }).Publish);
        foreach (var invalid in new[] { result with { namedOnly = false }, result with { recovery = false },
            result with { capture = true }, result with { activated = true }, result with { starts = 2 },
            result with { failure = "incomplete" } })
        {
            string directory = Path.Combine(root, "refused-" + cases.Passed.Count);
            TrustedStorage.CreatePrivateDirectory(directory);
            string alternate = Path.Combine(directory, "prelaunch.json");
            Write(alternate, invalid);
            cases.Reject("refused-report-" + cases.Passed.Count,
                (binding with { PreflightDirectory = directory, ReportHash = HashFile(alternate) }).Publish);
        }
        binding.Publish();
        string digest = HashFile(proof);
        cases.Reject("preflight-wrong-hash", () => binding.Consume(proof, "other", attempt));
        cases.Reject("preflight-wrong-revision", () => (binding with { Revision = "new" }).Consume(proof, digest, attempt));
        cases.Reject("preflight-changed-card", () => (binding with { Templates = "new" }).Consume(proof, digest, attempt));
        cases.Reject("preflight-changed-build", () => (binding with { Desktop = "new" }).Consume(proof, digest, attempt));
        string moved = Path.Combine(copied, RecoveryProof.FileName);
        File.Copy(proof, moved);
        File.Copy(report, Path.Combine(copied, "prelaunch.json"));
        cases.Reject("preflight-replayed-elsewhere", () =>
            (binding with { PreflightDirectory = copied }).Consume(moved, digest, attempt));
        cases.Check("invalid-inputs-never-spent", !File.Exists(proof + ".spent"));
        binding.Consume(proof, digest, attempt);
        cases.Check("preflight-consumed", File.Exists(proof + ".spent"));
        cases.Reject("preflight-already-spent", () => binding.Consume(proof, digest, attempt));
    }
}
