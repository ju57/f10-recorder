using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    internal static int PlaybackAdmissionCommand(string[] args)
    {
        if (args is ["--playback-admission-plan"])
        {
            Console.WriteLine("--playback-admission-check <completed-continuation> <receipt-SHA256> <H03-manifest-SHA256> <fresh-artifacts-folder>. " +
                "Read host, primary display, account video-only lookup, volume facts and retained H03 inputs (up to 200 MB). " +
                "Use a private copy, isolated storage guard, reservations and hold. Withdraw only that copy. " +
                "Allow 10 MB in scratch. No recorder, media tools, endpoint access, capture, activation or settings changes.");
            return 0;
        }
        if (args is not ["--playback-admission-check", var source, var receipt, var index, var scratch])
        {
            return 2;
        }
        return CheckPlaybackAdmission(Path.GetFullPath(source), receipt, index, Path.GetFullPath(scratch));
    }

    static byte[] AdmissionInput(string path, string digest, int limit)
    {
        using var input = File.OpenRead(path);
        Require(input.Length > 0 && input.Length <= limit, "Unexpected admission evidence size.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        Require(Convert.ToHexString(SHA256.HashData(bytes)) == digest, "Changed evidence " + Path.GetFileName(path));
        return bytes;
    }

    // Rebuild H03 from its retained native inputs. No encoder or decoder runs.
    static (ReplayOutputSelection Open, ReplayOutputSelection Closed, ReplayOutputDemand Press, ReplayOutputDemand Final) AdmissionSelection(
        string source, string indexHash, ReplayCalibrationSourceReceipt sample)
    {
        string cell = Path.Combine(source, "H03");
        using var owner = TrustedStorage.PinDirectories(cell);
        var index = JsonSerializer.Deserialize<JsonElement>(AdmissionInput(Path.Combine(source, "H03-manifest.json"), indexHash, 4_000_000));
        Require(index.GetProperty("label").GetString() == sample.Label && sample.Label == "H03", "Expected H03 inputs.");
        var entries = index.GetProperty("entries").EnumerateArray().ToDictionary(x => x.GetProperty("path").GetString());
        byte[] Read(string name, int maximum = 131072) =>
            AdmissionInput(Path.Combine(cell, name), entries[name].GetProperty("sha256").GetString(), maximum);
        var inputs = System.Text.Encoding.UTF8.GetString(Read("selection.jsonl"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonSerializer.Deserialize<ReplayOutputInput>(line)).ToArray();
        Require(inputs.Length == sample.SegmentCount && inputs.Length > 1 && inputs.Sum(i => i.Extent.Length) == sample.InputBytes
            && sample.InputBytes is > 0 and <= 200_000_000, "H03 source selection changed.");
        string session = Path.GetDirectoryName(Path.GetFullPath(inputs[0].Path));
        Require(Path.GetDirectoryName(session) == Path.Combine(cell, "buffer"), "Unexpected session directory.");
        foreach (var input in inputs)
        {
            string path = Path.GetFullPath(input.Path);
            Require(path.StartsWith(session + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase), "Input outside H03.");
            using var pins = TrustedStorage.PinDirectories(Path.GetDirectoryName(path));
            Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) && input.Extent.Length is > 0 and <= 8_388_608
                && Read(Path.GetRelativePath(cell, path), (int)input.Extent.Length).Length == input.Extent.Length,
                "Invalid retained segment.");
        }
        var info = new ReplaySessionInfo(session, Path.Combine(session, "segments.csv"), 60, 20, 60, "h264_nvenc", ".ts", true, false);
        var segments = inputs.Select(i => new Segment { Path = i.Path, Start = i.Start, End = i.End }).ToArray();
        var selection = ReplayOutputSelection.Create(info, ReplayReferenceModel.ExporterIdentity, cell, sample.OutputEnd, true,
            segments, new ReplayFiles(), sample.OutputStart);
        Require(selection.Inputs.SequenceEqual(inputs) && selection.Identity == sample.RequestSelectionHash,
            "H03 native identity or selection changed.");
        var press = JsonSerializer.Deserialize<ReplayOutputDemand>(Read("acceptance-demand.json"));
        var final = JsonSerializer.Deserialize<JsonElement>(Read("sample.json")).GetProperty("Demand").Deserialize<ReplayOutputDemand>();
        var open = ReplayOutputSelection.Create(info, ReplayReferenceModel.ExporterIdentity, cell, sample.OutputEnd, false,
            segments[..^1], new ReplayFiles(), sample.OutputStart);
        Require(open.Identity == press.SelectionIdentity, "H03 press selection changed.");
        return (open, selection, press, final);
    }

    sealed class AdmissionCases
    {
        internal readonly List<string> Passed = [];
        internal void Check(string name, bool pass)
        {
            Require(pass, "Playback admission check failed: " + name);
            Passed.Add(name);
        }
        internal void Reject(string name, Action operation)
        {
            try { operation(); }
            catch (IOException) { Passed.Add(name); return; }
            throw new IOException("Unexpected admission: " + name);
        }

        // BeginCapture here arms only the storage guard. No source exists and
        // all claims, hold files and the withdrawn copy belong to this check.
        internal (int stops, string stopReason) ExerciseGuard(ReplayStorageCoordinator guard, Settings settings,
            string cache, string copy, ReplayQualificationContext recipe, ReplayReferenceModel model, Func<bool> invalidated)
        {
            string scope = model.Scope, output = settings.OutputDirectory;
            var key = ReplayPlaybackKey.From(settings);
            int stops = 0;
            void Begin(bool resume = false) => guard.BeginCapture(scope, cache, output, () => Interlocked.Increment(ref stops),
                explicitResume: resume, replayMinutes: key.Minutes, playback: key, expectedRevision: model.Revision);
            Begin();
            Check("armed-without-producer", guard.CapturePending && !guard.Stopped && stops == 0);
            guard.CompleteCapture(true);
            Check("normal-close", !guard.CapturePending && !guard.Hold.Held && stops == 0);
            Begin();
            string withdrawn = copy + ".withdrawn";
            string stopReason;
            File.Move(copy, withdrawn);
            try
            {
                var wait = Stopwatch.StartNew();
                while (!guard.Stopped && wait.Elapsed.TotalSeconds < 5) { guard.Poll(); Thread.Sleep(5); }
                stopReason = guard.Hold.Reason;
                Check("withdrawal-stops", guard.Stopped && guard.Hold is { Durable: true, Held: true } && stops == 1
                    && stopReason == "Qualified capture headroom changed or was withdrawn during capture.");
                Check("withdrawal-invalidates-demand", invalidated());
                guard.CompleteCapture(true);
                Reject("missing-receipt", () => guard.RequireAdmission(cache, output, settings));
                Reject("missing-apply", () => guard.RequirePlaybackChange(recipe, settings));
            }
            finally { File.Move(withdrawn, copy); }
            Reject("no-automatic-resume", () => Begin());
            guard.RequireResume(cache, output, key);
            Begin(true);
            guard.CompleteCapture(true);
            Check("explicit-resume-and-close", !guard.CapturePending && !guard.Stopped && !guard.Hold.Held && stops == 1);
            return (stops, stopReason);
        }
    }

    static int CheckPlaybackAdmission(string source, string receiptHash, string indexHash, string scratch)
    {
        Require(source.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !scratch.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Use separate source and scratch under artifacts.");
        var controls = new AdmissionCases();
        var cases = controls.Passed;
        var Check = controls.Check;
        var Reject = controls.Reject;

        string original = Path.Combine(source, "private-readback");
        using var owner = TrustedStorage.Acquire(original);
        string file = Path.Combine(original, s_videoCell.FileName);
        using var lease = File.OpenRead(file);
        TrustedStorage.ValidateFile(file);
        var bytes = AdmissionInput(file, receiptHash, ReplayCalibrationCatalog.MaximumBytes);
        var receipt = ReplayCalibrationCatalog.ReadEvidence<ReplayPlaybackReceipt>(bytes);
        var measured = receipt.Measurement.Model;
        var prior = ReplayCalibrationCatalog.LoadPlaybackFrom(original, s_videoCell);
        Require(prior.Model != null, prior.Reason);
        var host = ReplayCalibrationCatalog.HostIdentity;
        var recipe = CaptureSession.ReferenceRecipe(s_videoCell, Native.PrimaryOutputIndex());
        string scope = recipe.Scope(ReplayReferenceModel.ExporterIdentity, 1);
        Check("current-display-host-exporter", Native.DisplayBounds(IntPtr.Zero) is { Width: 1920, Height: 1080 }
            && receipt.Measurement.HostIdentity == host && prior.Model.Scope == scope && measured.Scope == scope);
        var (open, closed, press, final) = AdmissionSelection(source, indexHash, receipt.Measurement.Sources[^1]);
        string session = Path.GetDirectoryName(closed.Inputs[0].Path);
        var account = ReplayCalibrationCatalog.LoadPlayback(s_videoCell);
        FreshPlaybackFolder(scratch);
        string profile = Path.Combine(scratch, "profile"), output = Path.Combine(scratch, "output"),
            authority = Path.Combine(scratch, "authority"), catalog = Path.Combine(scratch, "catalog");
        TrustedStorage.CreatePrivateDirectory(catalog);
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(output);
        var settings = new Settings { ReplayMinutes = 1, SystemAudio = false, PlaybackEndpointId = "remembered-device",
            OutputDirectory = output, CaptureMode = "monitor", DisplayIndex = -1, VideoCodec = "h264_nvenc",
            BitrateMbps = 20, FramesPerSecond = 60 };
        string cache = ReplayCacheLocations.Current(settings, profile);
        Directory.CreateDirectory(cache);
        var key = ReplayPlaybackKey.From(settings);
        Check("disabled-ignores-remembered-id", key == s_videoCell && settings.PlaybackEndpointId == "remembered-device");
        // Check the unmodified account route first. Keep even its ledger and
        // any durable hold inside scratch. Never install a receipt to make it pass.
        string accountAuthority = Path.Combine(scratch, "baseline-authority");
        bool accountAdmitted = false;
        string accountReason = null;
        using (var baseline = new ReplayStorageCoordinator(new(profile, accountAuthority),
            new(accountAuthority, ReplayStorageSafety.MinimumBytes)))
        {
            try { baseline.RequireAdmission(cache, output, settings); accountAdmitted = true; }
            catch (IOException error) { accountReason = error.Message; }
            Check("account-baseline", !accountAdmitted || account.Model != null);
        }
        string copy = Path.Combine(catalog, key.FileName);
        using (var stream = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) stream.Write(bytes);
        var binding = new ReplayPlaybackBinding(catalog, key, receiptHash, receipt.Revision);
        ReplayCalibrationAvailability Read(ReplayPlaybackKey requested) => ReplayCalibrationCatalog.LoadForSource(requested, false, binding);
        var loaded = Read(key);
        var model = loaded.Model;
        Require(model != null, loaded.Reason);
        Check("live-receipt-binding", model.Playback?.Key == key && model.Playback.FileHash == receiptHash
            && model.Training == null && model.Revision == prior.Model.Revision && model.Revision != measured.Revision);
        using var guard = new ReplayStorageCoordinator(new(profile, authority), new(authority, ReplayStorageSafety.MinimumBytes),
            qualification: binding);
        Check("same-pinned-receipt", guard.SourceQualification == binding && model.Playback == binding);
        Check("reject-replaced-binding", ReplayCalibrationCatalog.LoadForSource(key, false,
            binding with { FileHash = new string('0', 64) }).Model == null);
        Check("reject-window", ReplayCalibrationCatalog.LoadForSource(key, true, binding).Model == null);
        guard.RequireAdmission(cache, output, settings);
        guard.RequireResume(cache, output, key);
        guard.RequirePlaybackChange(recipe, settings);
        cases.AddRange(["admission", "resume", "video-only-apply-preflight"]);
        Reject("no-active-context", () => guard.RequirePlaybackChange(null, settings));
        foreach (int minutes in new[] { 5, 30 })
        {
            Reject("no-" + minutes + "-minute-reuse", () => guard.RequireResume(cache, output, key with { Minutes = minutes }));
        }
        settings.SystemAudio = true;
        Reject("no-named-audio-reuse", () => guard.RequireAdmission(cache, output, settings));
        settings.SystemAudio = false;
        settings.BitrateMbps = 21;
        Reject("wrong-video-profile", () => guard.RequireAdmission(cache, output, settings));
        settings.BitrateMbps = 20;
        if (ReplayStorage.ObserveCapacity(Environment.SystemDirectory).Volume != model.Volume)
        {
            Reject("other-cache-volume", () => guard.RequireAdmission(Environment.SystemDirectory, output, settings));
            Reject("other-output-volume", () => guard.RequireAdmission(cache, Environment.SystemDirectory, settings));
        }

        var openDemand = loaded.Estimate(open, scope, session);
        var closedDemand = loaded.Estimate(closed, scope, session);
        // The live guard used the training revision. A catalog-bound runtime
        // model has a distinct revision and corresponding readiness identity.
        bool Matches(ReplayOutputDemand now, ReplayOutputDemand recorded) =>
            now.Kind == ReplayOutputEvidenceKind.CalibratedEstimate && now.Revision == model.Revision
            && now.Readiness?.ModelIdentity == ReplayReferenceModel.Hash(model)
            && recorded.Readiness?.ModelIdentity == ReplayReferenceModel.Hash(measured)
            && now.Readiness.AwaitingCompletedTail == recorded.Readiness.AwaitingCompletedTail
            && recorded.Revision == measured.Revision && now == (recorded with { Revision = now.Revision, Readiness = now.Readiness });
        Check("press-demand", openDemand.CoversOpenTail && openDemand.SnapshotPeakAllocatedBytes > 0 && Matches(openDemand, press));
        Check("closed-demand", !closedDemand.CoversOpenTail && Matches(closedDemand, final));
        Check("wrong-scope", loaded.Estimate(closed, "wrong", session).Kind == ReplayOutputEvidenceKind.Unmeasured);
        var (stops, stopReason) = controls.ExerciseGuard(guard, settings, cache, copy, recipe, model,
            () => Read(key).Model == null && loaded.Estimate(closed, scope, session).Kind == ReplayOutputEvidenceKind.Unmeasured);
        Check("receipt-preserved", HashFile(file) == receiptHash && HashFile(copy) == receiptHash);
        Write(Path.Combine(scratch, "admission.json"), new {
            capture = false, activated = false, cases, key, host, scope, model.Volume, model.AllocationUnit,
            fileSha256 = receiptHash, indexHash, receipt.ReceiptHash, measuredRevision = measured.Revision, runtimeRevision = model.Revision,
            accountModelAvailable = account.Model != null, accountMatches = account.Model?.Revision == model.Revision,
            accountAdmitted, accountReason, stopReason, cache, output, closed.Identity, inputs = closed.Inputs.Count, openDemand, closedDemand, stops
        });
        Console.WriteLine($"Passed {cases.Count} admission checks with the measured receipt and {closed.Inputs.Count} retained inputs. " +
            $"Account matches: {account.Model?.Revision == model.Revision}. No capture or activation.");
        return 0;
    }
}
