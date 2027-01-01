using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    const string WindowRecoveryAdmission = "issue19-selected-window-h03-recovery-v1";
    const string WindowRecoveryRole = "window-recovery";
    static bool WindowRecovery(CalibrationPlan plan) => plan?.FreshCandidateAdmission == WindowRecoveryAdmission;
    static string WindowRecoveryRoot(CalibrationPlan p) => Path.Combine(p.RetainedRoots.Single(), "capture");
    static bool WindowRecoveryEnvelope(CalibrationPlan p) => p.ReplayMinutes == 30
        && p.RetainedRoots is [var prior] && CanonicalOwnedPath(prior)
        && p.MetadataHandleRoots is [var lease] && lease == prior
        && p.RetainedElapsedSeconds > 0 && p.RetainedElapsedSeconds < p.DeadlineSeconds
        && p.RetainedOfflineSeconds is > 0 && p.RetainedOfflineSeconds < p.OfflineDeadlineSeconds
        && p.RetainedOfflineSeconds <= p.RetainedElapsedSeconds
        && p.EvidenceRoles?.ContainsKey(WindowRecoveryRole) == true;

    // One reviewed failure, one destination. A normal build has no recovery authority.
    // The local test build pins a private descriptor outside version control.
    static JsonElement RecoveryJson(string file, string sha, long limit = 131072)
    {
        long length = new FileInfo(file).Length;
        Require(length > 0 && length <= limit, "Recovery evidence exceeds its bound.");
        byte[] bytes = File.ReadAllBytes(file);
        Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) == sha, "Recovery evidence changed: " + file);
        using var doc = JsonDocument.Parse(bytes);
        RequireUniqueJsonMembers(doc.RootElement);
        return doc.RootElement.Clone();
    }

    static Dictionary<string, string> RecoveryInventory(CalibrationPlan plan, out JsonElement descriptor, Action health)
    {
        var pin = typeof(ReplayCalibrationRun).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(a => a.Key == "F10.WindowRecovery")?.Value;
        var path = EvidenceRole(plan, WindowRecoveryRole);
        Require(pin?.Length == 64 && pin == plan.Files[path], "An independently reviewed recovery binding is required.");
        descriptor = RecoveryJson(path, pin);
        string prior = plan.RetainedRoots.Single();
        Require(descriptor.GetProperty("priorRoot").GetString() == prior
            && descriptor.GetProperty("destination").GetString() == plan.Root
            && descriptor.GetProperty("kind").GetString() == WindowRecoveryAdmission, "Wrong recovery attempt.");
        var inventory = RecoveryJson(descriptor.GetProperty("inventory").GetString(),
            descriptor.GetProperty("inventorySha256").GetString(), 16_777_216);
        // The build pin authenticates the exact inventory digest. Check the
        // physical limits separately from those trial-specific observations.
        long bytes = inventory.GetProperty("uniqueBytes").GetInt64();
        int fileCount = inventory.GetProperty("files").GetArrayLength();
        Require(inventory.GetProperty("skippedLinks").GetArrayLength() == 0
            && bytes > 0 && bytes <= plan.RetainedBudgetBytes
            && fileCount > 0 && fileCount <= plan.FileLimit - QualificationFileForecast(plan),
            "Original inventory is incomplete or exceeds the admitted bounds.");
        var bound = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in inventory.GetProperty("files").EnumerateArray())
        {
            string file = item.GetProperty("path").GetString();
            string sha = item.GetProperty("sha256").GetString().ToUpperInvariant();
            Require(file.StartsWith(prior + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && Path.GetFullPath(file) == file && bound.TryAdd(file, sha), "Aliased recovery evidence.");
        }
        // Under the collector's frozen-history leases verify all payloads before any
        // controls or capture. Preflight checks metadata and media lengths only.
        foreach (string file in Directory.EnumerateFiles(prior, "*", SearchOption.AllDirectories))
        {
            Require(bound.ContainsKey(file), "Unexpected file in retained history.");
        }
        foreach (var item in inventory.GetProperty("files").EnumerateArray())
        {
            string file = item.GetProperty("path").GetString();
            var info = new FileInfo(file);
            Require(!info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.Length == item.GetProperty("bytes").GetInt64(),
                "Changed recovery file: " + file);
            if (health == null && info.Extension is ".ts" or ".mp4")
            {
                continue;
            }
            health?.Invoke();
            Require(HashFile(file) == bound[file], "Retained bytes changed: " + file);
        }
        return bound;
    }

    static void CheckWindowDisposition(CalibrationPlan plan, JsonElement d, Dictionary<string,string> bound)
    {
        string prior = plan.RetainedRoots.Single(), root = WindowRecoveryRoot(plan);
        JsonElement Read(string file) => RecoveryJson(file, bound[file]);
        string final = Path.Combine(prior, "admission", "final.json");
        var old = Read(final).GetProperty("plan").Deserialize<CalibrationPlan>();
        Require(bound[final] == d.GetProperty("originalPlanSha256").GetString()
            && old.FreshCandidateAdmission == WindowAdmission && DurationEnvelopeValid(old) && old.Root == root
            && old.ReplayMinutes == 30 && old.EngineRoot == plan.EngineRoot
            && old.Files.Any(f => Path.GetFileName(f.Key) == "F10Recorder.Windows.dll" && f.Value == ReplayReferenceModel.AssemblyHash)
            && old.Files.Any(f => Path.GetFileName(f.Key) == "F10Recorder.Core.dll" && f.Value == ReplayReferenceModel.CoreHash)
            && old.Files.GetValueOrDefault(MediaDependency.ResolveExecutable()) == HashFile(MediaDependency.ResolveExecutable()),
            "Previous window recipe, product or plan changed.");
        var c = Read(Path.Combine(prior, "admission", "controller.json"));
        var failure = Read(Path.Combine(root, "failure.json"));
        var writer = Read(Path.Combine(root, "storage-writer.json"));
        var proof = RecoveryJson(d.GetProperty("proof").GetString(), d.GetProperty("proofSha256").GetString());
        Require(c.GetProperty("planHash").GetString() == bound[final] && c.GetProperty("exitCode").GetInt32() == 1
            && c.GetProperty("absent").GetBoolean() && c.GetProperty("pendingCreatorProofCount").GetInt32() == 1
            && c.GetProperty("pendingControlProofCount").GetInt32() == 0 && c.GetProperty("rawReport").GetProperty("complete").GetBoolean()
            && c.GetProperty("seconds").GetDouble() == plan.RetainedElapsedSeconds
            && c.GetProperty("cumulativeManagedRows").GetInt32() == plan.RetainedChildren
            && c.GetProperty("handoffs").EnumerateArray().Select(h => h.GetProperty("label").GetString()).SequenceEqual(s_order.Take(5))
            && proof.GetProperty("archivedPlan").GetString() == bound[final] && proof.GetProperty("label").GetString() == "H01"
            && proof.GetProperty("resolved").GetBoolean() && !proof.GetProperty("liveDeadlineVerified").GetBoolean()
            && failure.GetProperty("result").GetString() == "failed-no-retry"
            && failure.GetProperty("offlineSeconds").GetDouble() == plan.RetainedOfflineSeconds
            && failure.GetProperty("MaximumActiveGap").GetDouble() is > 0 and <= 2000
            && writer.GetProperty("writerAbsent").GetBoolean() && writer.GetProperty("failure").ValueKind == JsonValueKind.Null
            && writer.GetProperty("written").GetInt32() == writer.GetProperty("enqueued").GetInt32()
            && writer.GetProperty("persistedBytes").GetInt64() == new FileInfo(Path.Combine(root, "storage.csv")).Length,
            "Unreviewed controller, storage trace or failure disposition.");
        var roles = File.ReadLines(Path.Combine(root, "child-admissions.jsonl")).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Require(roles.Length == plan.RetainedChildren && roles.Select(r => r.GetProperty("ordinal").GetInt32()).SequenceEqual(Enumerable.Range(1, roles.Length))
            && roles.Where(r => r.GetProperty("role").GetString().EndsWith(":H03", StringComparison.Ordinal)).SequenceEqual(roles.TakeLast(1))
            && roles[^1].GetProperty("role").GetString() == "fixture:H03"
            && bound.ContainsKey(Path.Combine(root, "H03", "foreground-handoff-ready.json"))
            && !bound.ContainsKey(Path.Combine(root, "H03", "foreground-handoff-release.json"))
            && !bound.ContainsKey(Path.Combine(root, "H03", "capture-arguments.json")), "H03 must have remained disarmed.");
    }

    static CapacityTraining ReadWindowRecovery(CalibrationPlan plan, WindowReplayProfile profile, Action health)
    {
        Require(WindowRecovery(plan) && DurationEnvelopeValid(plan), "Expected one controlled H03 continuation.");
        var bound = RecoveryInventory(plan, out var descriptor, health);
        CheckWindowDisposition(plan, descriptor, bound);
        string root = WindowRecoveryRoot(plan);
        void Bound(string file) => Require(bound.ContainsKey(file), "Missing retained evidence: " + file);
        var commands = new HashSet<string>();
        // Five acquisitions are retained, but only the three training pairs determine the model.
        var target = ReplayStorage.ObserveCapacity(Path.GetDirectoryName(plan.Root));
        var samples = new List<Sample>(); var primary = new List<ReplayCalibrationSourceReceipt>(); var legacy = new List<ReplayCalibrationSourceReceipt>();
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string label in s_order.Take(5))
        {
            string cell = Path.Combine(root, label), other = Path.Combine(cell, "legacy");
            string sampleFile = Path.Combine(cell, "sample.json"), pairedFile = Path.Combine(other, "sample.json"); Bound(sampleFile); Bound(pairedFile);
            var sample = JsonSerializer.Deserialize<Sample>(File.ReadAllText(sampleFile), s_json);
            var paired = JsonSerializer.Deserialize<Sample>(File.ReadAllText(pairedFile), s_json);
            var q = ReadBoundCompositeVariant(sample, cell, label, bound, target.Volume, target.AllocationUnit, 1800);
            var lq = ReadBoundCompositeVariant(paired, other, label, bound, target.Volume, target.AllocationUnit, 1800);
            RequireCompositePair(sample, paired, q, lq, 1800, ReplayCapacityPolicy.CoverageMilliseconds);
            string captureFile = Path.Combine(cell, "capture-exit.json"), fixtureFile = Path.Combine(cell, "fixture-exit.json"); Bound(captureFile); Bound(fixtureFile);
            Require(q.Capture.EvidenceHash == bound[captureFile] && q.Source.EvidenceHash == bound[fixtureFile]
                && q.Capture == lq.Capture && q.Source == lq.Source && q.CaptureObservationMilliseconds == 2000
                && q.MaximumCapacityGapMs is > 0 and <= 2000, "Original capture/growth ownership changed.");
            string args = Path.Combine(cell, "capture-arguments.json");
            var release = RecoveryJson(Path.Combine(cell, "foreground-handoff-release.json"), bound[Path.Combine(cell, "foreground-handoff-release.json")]);
            Require(commands.Add(bound[args]) && release.GetProperty("Label").GetString() == label
                && sample.Scope == profile.Scope(30) && sample.Label == label && paired.Label == label,
                "Wrong window release, acquisition or endpoint.");
            CheckWindowCommand(JsonSerializer.Deserialize<string[]>(File.ReadAllText(args)), cell, release.GetProperty("Hwnd").GetInt64());
            health?.Invoke();
            using var capture = JsonDocument.Parse(File.ReadAllText(captureFile));
            string session = capture.RootElement.GetProperty("sessionDirectory").GetString(), manifest = Path.Combine(session, "segments.csv"); Bound(manifest);
            var calls = ReadCompositeClockCalls(root, session, bound, 20, 41_943_040);
            Require(calls.Length > 100 && calls.Select(call => (call.epoch, call.frequency)).Distinct().Count() == 1
                && calls[0].frequency > 0 && sample.Timing?.CompletionReady > calls[0].qpc
                && sample.Timing.CompletionReady < calls[0].epoch + 1920L * calls[0].frequency
                && double.Parse(File.ReadLines(manifest).Last().Split(',')[2], CultureInfo.InvariantCulture) >= sample.Interval.End,
                "The original live acquisition/completion clock exceeds its actual1920s contract.");
            string selection = Path.Combine(cell, "selection.jsonl"); Bound(selection); int count = 0;
            foreach (string line in File.ReadLines(selection))
            {
                using var row = JsonDocument.Parse(line); var value = row.RootElement;
                var expected = value.GetProperty("Extent").Deserialize<ReplayFileExtent>();
                var current = ReplayStorage.Observe(value.GetProperty("Path").GetString());
                Require(current.Volume == expected.Volume && current.Identity == expected.Identity && current.Length == expected.Length
                    && current.AllocationUnit == expected.AllocationUnit && identities.Add(current.Volume + "/" + current.Identity),
                    "Retained selected source native identity/EOF changed or acquisitions overlap."); count++;
            }
            Require(count == q.SegmentCount, "Incomplete retained protected source set.");
            samples.Add(sample); primary.Add(q); legacy.Add(lq);
        }
        Require(primary.Select(q => q.AcquisitionIdentity).Distinct().Count() == 5, "Retained acquisitions overlap.");
        string modelFile = Path.Combine(root, "frozen-training-model.json");
        Require(bound[modelFile] == descriptor.GetProperty("modelSha256").GetString(), "Frozen model bytes changed.");
        var model = JsonSerializer.Deserialize<ReplayReferenceModel>(File.ReadAllText(modelFile));
        var all = samples.Take(3).SelectMany(s => new[] { s, s.LegacyOutput }).ToArray();
        long residual = Math.Max(0, all.Max(s => s.FinalBytes - s.InputBytes));
        long extra = Math.Max(0, all.Max(s => s.PeakAllocation - ReplayReferenceModel.Round(s.FinalBytes, target.AllocationUnit)));
        var receipts = Enumerable.Range(0, 3).Select(i => ReplayCalibrationCatalog.PairHash(primary[i], legacy[i])).ToArray();
        var headroom = new ReplayCaptureHeadroom(samples[0].Scope, target.Volume, target.AllocationUnit,
            ReplayReferenceModel.CaptureAllowance(primary.Take(3).Max(q => q.CapturePollGrowthBytes.Value), target.AllocationUnit),
            ReplayReferenceModel.CaptureAllowance(primary.Take(3).Max(q => q.CaptureStopGrowthBytes.Value), target.AllocationUnit), 2000);
        string revision = ReplayCalibrationCatalog.ModelRevision(samples[0].Scope, target.Volume, target.AllocationUnit, residual, extra, receipts,
            captureHeadroom: headroom, replayMinutes: 30);
        var reconstructed = new ReplayReferenceModel(revision, samples[0].Scope, target.Volume, target.AllocationUnit, residual, extra, receipts, headroom, 30);
        Require(ReplayReferenceModel.Hash(model) == ReplayReferenceModel.Hash(reconstructed), "Frozen model disagrees with its unchanged original three pairs.");
        foreach (int i in new[] { 3, 4 })
        {
            var q = primary[i];
            Require(q.CaptureVolume == model.Volume && q.CapturePollGrowthBytes <= headroom.PollGrowthBytes
                && q.CaptureStopGrowthBytes <= headroom.StopGrowthBytes, "Retained held-out growth exceeded the original headroom.");
            foreach (var s in new[] { samples[i], samples[i].LegacyOutput })
            {
                Require(s.Demand.Kind == ReplayOutputEvidenceKind.CalibratedEstimate && s.Demand.Revision == model.Revision
                    && model.CoversObservations(s.InputBytes, s.FinalBytes, s.FinalAllocation, s.CombinedPeakAllocation)
                    && s.WorkPeakAllocation <= ReplaySaveExport.WorkDemand(s.InputBytes, model.AllocationUnit).Total,
                    "Retained held-out evidence does not fit the frozen model.");
            }
        }
        return new(samples.ToArray(), primary.ToArray(), legacy.ToArray(), model with { WindowProfile = profile });
    }
}
