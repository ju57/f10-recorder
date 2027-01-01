using System.Security.Cryptography;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    internal static int T01ReusePreview()
    {
        Console.WriteLine("Offline only. --playback-t01-reuse-check <t01.json> <trial-manifest> <manifest-SHA256> <fresh-folder>. " +
            "Read the reviewed schedule, diagnostic tree (up to 6 GB), native identities, approved tool hashes, host, " +
            "display and volumes. Rehearse T02 admission in private scratch. No child, UI, recording, model or catalog. " +
            "Keep original evidence in place. Allow 10 MB in scratch.");
        return 0;
    }

    sealed record RetainedEntry(string path, long bytes, string sha);
    sealed record RetainedManifest(string label, int exit, long freeC, long freeD, RetainedEntry[] files);

    // The operator supplies a separately reviewed digest. Never follow paths
    // listed by the manifest. Look up only the selected acquisition and plans.
    sealed class RetainedFiles : IDisposable
    {
        readonly Dictionary<string, FileStream> _leases = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, RetainedEntry> _entries;
        internal long Bytes { get; private set; }
        internal int Directories { get; private set; }
        internal int Count => _leases.Count;
        internal bool HasHelper(string hash) => _entries.Values.Any(e =>
            Path.GetFileName(e.path) == "F10Recorder.WorkerChecks.dll" && e.sha == hash);

        internal RetainedFiles(string path, string digest)
        {
            Require(new FileInfo(path).Length is > 0 and <= ReplayCalibrationCatalog.CoverageMaximumBytes, "Invalid manifest size.");
            var bytes = File.ReadAllBytes(path);
            Require(Convert.ToHexString(SHA256.HashData(bytes)) == digest, "Reviewed trial manifest changed.");
            var manifest = ReplayCalibrationCatalog.ReadEvidence<RetainedManifest>(bytes);
            Require(manifest.exit == 0, "A failed trial cannot supply training data.");
            _entries = manifest.files.ToDictionary(e => e.path, StringComparer.OrdinalIgnoreCase);
        }

        internal void Pin(string path)
        {
            if (!_entries.TryGetValue(path, out var item))
            {
                throw new IOException("Unlisted evidence: " + path);
            }
            Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "Unexpected evidence link.");
            var stream = File.OpenRead(path);
            _leases.Add(path, stream);
            Bytes = checked(Bytes + stream.Length);
            Require(Count <= 49152 && Bytes <= 6_000_000_000 && stream.Length == item.bytes
                && Convert.ToHexString(SHA256.HashData(stream)) == item.sha, "Retained bytes changed: " + path);
        }

        internal void PinTree(string root)
        {
            void Walk(string directory, int depth)
            {
                Require(depth <= 12 && ++Directories <= 4096 && !File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint),
                    "Unexpected evidence directory.");
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    Pin(file);
                }
                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    Walk(child, depth + 1);
                }
            }
            Walk(root, 0);
            Require(_entries.Keys.Where(p => p.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .All(_leases.ContainsKey), "Incomplete retained acquisition.");
        }

        internal string Digest(string path) => _leases.ContainsKey(path) ? _entries[path].sha :
            throw new IOException("Evidence outside reviewed acquisition: " + path);

        internal void CheckObject(string path, ReplayFileExtent expected)
        {
            var actual = ReplayStorage.ObserveInventory(_leases[path].SafeFileHandle, expected);
            Require(actual.Volume == expected.Volume && actual.Identity == expected.Identity
                && actual.Length == expected.Length && actual.AllocationUnit == expected.AllocationUnit,
                "Retained native object changed.");
        }

        public void Dispose()
        {
            foreach (var lease in _leases.Values)
            {
                lease.Dispose();
            }
        }
    }

    static JsonElement RetainedJson(string path)
    {
        Require(new FileInfo(path).Length is > 0 and <= 131072, "Unexpected evidence metadata size.");
        return JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
    }

    static PlaybackOutput RetainedOutput(RetainedFiles files, string cell, string folder, PlaybackPlan plan)
    {
        var output = ReplayCalibrationCatalog.ReadEvidence<PlaybackOutput>(File.ReadAllBytes(Path.Combine(folder, "playback-output.json")));
        var s = output.Sample;
        string samplePath = Path.Combine(folder, "sample.json");
        var sample = RetainedJson(samplePath);
        string file = sample.GetProperty("File").GetString();
        Require(Path.GetDirectoryName(file) == cell && Path.GetExtension(file) == ".mp4", "Unexpected T01 output location.");
        files.CheckObject(file, s.QualificationOutput);
        string prefix = Path.Combine(folder, Path.GetFileName(file));
        var probe = RetainedJson(prefix + ".streams.json");
        var process = probe.GetProperty("process");
        Require(s.SampleHash == files.Digest(samplePath) && s.Decode.EvidenceHash == files.Digest(prefix + ".decode.json")
            && s.SourcePicturesHash == files.Digest(prefix + ".source-pictures.json")
            && s.NativeExport.EvidenceHash == files.Digest(Path.Combine(folder, "native-export-witness.json"))
            && s.RequestSelectionHash == sample.GetProperty("SelectionIdentity").GetString()
            && s.Capture.EvidenceHash == files.Digest(Path.Combine(cell, "capture-exit.json"))
            && s.Source.EvidenceHash == files.Digest(Path.Combine(cell, "fixture-exit.json"))
            && s.CaptureArgumentsHash == files.Digest(Path.Combine(cell, "capture-arguments.json"))
            && probe.GetProperty("sha256").GetString() == plan.ProbeHash
            && probe.GetProperty("args").Deserialize<string[]>().SequenceEqual(PlaybackProbeArguments(file))
            && probe.GetProperty("CheckedIdentity").Deserialize<ReplayFileExtent>() == s.QualificationOutput
            && process.GetProperty("ExitCode").GetInt32() == 0 && process.GetProperty("ProducerAbsent").GetBoolean()
            && process.GetProperty("ActualExitObserved").GetBoolean() && !process.GetProperty("TimedOut").GetBoolean()
            && process.GetProperty("CaptureComplete").GetBoolean()
            && files.Digest(prefix + ".streams.stdout.txt") == Convert.ToHexString(SHA256.HashData(output.Inventory.Probe)),
            "T01 output, native export, inventory or decode binding changed.");
        return output;
    }

    sealed record PlaybackHistory(string Root, string ParentHelper, string ScheduleHash, string ContractHash,
        string PairHash, string AdmissionHash, string TraceHash, double Elapsed, double Offline, int Children,
        int Validations, int Probes, double ActiveGap, double CapacityGap, long Peak, long Charge, int Files, int Directories);

    sealed record VerifiedT01(PlaybackPlan Plan, PlaybackOutput Packet, PlaybackOutput Exact, PlaybackHistory History);

    static VerifiedT01 ReadRetainedT01(string contractFile, string manifest, string scratch, RetainedFiles files)
    {
        string folder = Path.GetDirectoryName(contractFile);
        string planFile = Path.Combine(folder, "plan.json");
        string root = Path.Combine(folder, "diagnostic-t01");
        string cell = Path.Combine(root, "T01");
        string artifacts = PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar;
        Require(Path.GetFileName(contractFile) == "t01.json" && folder.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase)
            && manifest.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase)
            && !scratch.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Use separate private artifacts for review.");
        files.Pin(planFile);
        files.Pin(contractFile);
        files.PinTree(root);
        var original = ReplayCalibrationCatalog.ReadEvidence<PlaybackPlan>(File.ReadAllBytes(planFile));
        var contract = ReplayCalibrationCatalog.ReadEvidence<T01Contract>(File.ReadAllBytes(contractFile));
        var current = CurrentPlaybackPlan(folder, original.EngineRoot);
        var capacity = ReplayStorage.ObserveCapacity(folder);
        var system = ReplayStorage.ObserveCapacity(Environment.SystemDirectory);
        // Keep both helper hashes. Only the controller may differ. The exporter
        // embeds the Windows, Core and encoder hashes and must still match.
        CheckPlaybackPlan(original, current with { Helper = original.Helper }, capacity.AvailableBytes, system.AvailableBytes);
        var admission = RetainedJson(Path.Combine(root, "admitted-plan.json"));
        var result = RetainedJson(Path.Combine(root, "result.json"));
        var attempt = RetainedJson(Path.Combine(root, "attempt.json"));
        string sha = files.Digest(contractFile);
        Require(files.HasHelper(original.Helper) && contract == ContractFor(original, files.Digest(planFile), contract.Automatic)
            && admission.GetProperty("contract").Deserialize<T01Contract>() == contract
            && admission.GetProperty("planHash").GetString() == sha && !admission.GetProperty("rehearsal").GetBoolean()
            && attempt.GetProperty("sha").GetString() == sha && attempt.GetProperty("Helper").GetString() == original.Helper
            && result.GetProperty("sha").GetString() == sha && result.GetProperty("result").GetString() == "diagnostic-only"
            && !File.Exists(Path.Combine(root, "failure.json")), "T01 was not completed under the retained contract.");
        var args = RetainedJson(Path.Combine(cell, "capture-arguments.json")).Deserialize<string[]>();
        CheckT01Arguments(current, ReplayCalibrationStartup.NormalizeCaptureArguments(args, cell));
        CheckT01Settings(RetainedJson(Path.Combine(cell, "settings.json")).Deserialize<Settings>(s_json), cell);
        Require(RetainedJson(Path.Combine(cell, "fixture-ready.json")).GetProperty("recipe").GetString() == current.Fixture,
            "Unexpected T01 fixture recipe.");

        var primary = RetainedOutput(files, cell, cell, current);
        var fallback = RetainedOutput(files, cell, Path.Combine(cell, "legacy"), current);
        var inputs = File.ReadLines(Path.Combine(cell, "selection.jsonl")).Take(ReplayReferenceModel.InputCountLimit(1) + 1).Select(row =>
            JsonSerializer.Deserialize<ReplayOutputInput>(row)).ToArray();
        foreach (var input in inputs)
        {
            files.CheckObject(input.Path, input.Extent);
        }
        var first = primary.Sample;
        var growth = RetainedJson(Path.Combine(cell, "capture-growth.json"));
        Require(first.CapturePollGrowthBytes == growth.GetProperty("PollGrowth").GetInt64()
            && first.CaptureStopGrowthBytes == growth.GetProperty("StopGrowth").GetInt64()
            && first.CaptureVolume == growth.GetProperty("Volume").GetString()
            && first.CaptureObservationMilliseconds == growth.GetProperty("ObservationMilliseconds").GetInt32(),
            "Retained capture growth changed.");
        Require(inputs.Length == first.SegmentCount && inputs.Length == fallback.Sample.SegmentCount
            && inputs.Sum(i => i.Extent.Length) == first.InputBytes
            && first.SelectionHash == RetainedJson(Path.Combine(cell, "paired-source-aliases.json")).GetProperty("AcquisitionSelectionHash").GetString(),
            "T01 protected source evidence changed.");

        var roles = File.ReadLines(Path.Combine(root, "child-admissions.jsonl"))
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line).GetProperty("role").GetString()).ToArray();
        int children = result.GetProperty("nativeChildren").GetInt32();
        int probes = roles.Count(r => r == "offline-playback-inventory:T01");
        int validations = probes + roles.Count(r => r is "offline-inspection:T01" or "runtime-validation:T01");
        double elapsed = result.GetProperty("ElapsedSeconds").GetDouble(), offline = result.GetProperty("OfflineSeconds").GetDouble();
        long peak = result.GetProperty("PeakUsed").GetInt64();
        double activeGap = result.GetProperty("MaximumActiveGap").GetDouble();
        double capacityGap = result.GetProperty("MaximumCapacityGap").GetDouble();
        var limits = current.Limits;
        var writer = RetainedJson(Path.Combine(root, "storage-writer.json"));
        Require(roles.Length == children && children <= contract.Limits.Children && roles.Count(r => r == "capture:T01") == 1
            && probes == 2 && validations == 5 && limits.ValidationChildren - validations >= 25 && limits.Probes - probes >= 10
            && elapsed > 0 && elapsed <= contract.Limits.WholeSeconds && offline > 0 && offline <= contract.Limits.OfflineSeconds
            && offline <= elapsed && peak > 0 && peak < contract.Limits.StopBytes
            && activeGap >= Math.Max(first.MaximumActiveGapMs, fallback.Sample.MaximumActiveGapMs)
            && capacityGap >= Math.Max(first.MaximumCapacityGapMs, fallback.Sample.MaximumCapacityGapMs)
            && Math.Max(activeGap, capacityGap) <= ReplayCapacityPolicy.CoverageMilliseconds
            && writer.GetProperty("final").GetBoolean() && writer.GetProperty("writerAbsent").GetBoolean()
            && writer.GetProperty("enqueued").GetInt32() == writer.GetProperty("written").GetInt32()
            && writer.GetProperty("persistedBytes").GetInt64() == new FileInfo(Path.Combine(root, "storage.csv")).Length,
            "Unfinished or over-budget T01 evidence.");

        return new(current, primary, fallback, new(root, original.Helper, contract.ScheduleHash, sha,
            ReplayCalibrationCatalog.PairHash(first, fallback.Sample), files.Digest(Path.Combine(root, "admitted-plan.json")),
            files.Digest(Path.Combine(root, "storage.csv")), elapsed, offline, children, validations, probes, activeGap, capacityGap,
            peak, Math.Max(peak, files.Bytes), files.Count, files.Directories));
    }

    internal static int CheckT01Reuse(string contractFile, string manifest, string manifestHash, string scratch)
    {
        using var files = new RetainedFiles(manifest, manifestHash);
        var (current, primary, fallback, past) = ReadRetainedT01(contractFile, manifest, scratch, files);
        var first = primary.Sample;
        var limits = current.Limits;
        FreshPlaybackFolder(scratch);
        var capacity = ReplayStorage.ObserveCapacity(scratch);
        var system = ReplayStorage.ObserveCapacity(Environment.SystemDirectory);
        Require(capacity.Volume == current.Volume && capacity.AllocationUnit == current.AllocationUnit
            && system.Volume == current.SystemVolume, "Continuation volumes changed.");
        var host = ReplayCalibrationCatalog.CaptureHostFacts();
        var rehearsal = current with { Root = scratch };
        var sequence = new PlaybackSequence(rehearsal, host);
        sequence.ImportFirst(primary, fallback);
        Require(sequence.Current == "T02" && sequence.HeldOut == null, "T01 must advance to T02 without fitting.");
        // Check the final allocation gate even with the smallest possible
        // margins. This bound is never fitted, saved or offered to the worker.
        var minimum = new ReplayReferenceModel(null, first.Scope, first.Volume, first.AllocationUnit, 0, 0, [], ReplayMinutes: 1);
        bool coveredAtMinimum = new[] { first, fallback.Sample }.All(s => minimum.CoversObservations(
            s.InputBytes, s.FinalBytes, s.FinalAllocation, s.CombinedPeakAllocation.Value));
        // This is a feasibility check, never a launch allowance. Carry past
        // usage once, add a new controller and reserve all remaining cases.
        sequence.Begin("T02", past.Charge, capacity.AvailableBytes, system.AvailableBytes, past.Children + 1,
            files.Count, files.Directories, past.Elapsed, past.Offline);
        Write(Path.Combine(scratch, "review.json"), new {
            result = "eligible-first-training-pair", launchAuthorized = false, next = "T02", remaining = s_order.Skip(1),
            manifestHash, scheduleHash = past.ScheduleHash, contractHash = past.ContractHash, originalHelper = past.ParentHelper,
            reviewHelper = current.Helper, current.Exporter, current.Host, current.Volume, current.Key,
            pairHash = past.PairHash, first.SelectionHash, first.InputBytes, first.SegmentCount,
            coveredAtMinimum, minimumFinalAllocationLimit = ReplayReferenceModel.Round(minimum.FinalBytes(first.InputBytes), first.AllocationUnit),
            admissionHash = past.AdmissionHash, traceHash = past.TraceHash,
            historical = new { elapsed = past.Elapsed, offline = past.Offline, children = past.Children, probes = past.Probes,
                validations = past.Validations, activeGap = past.ActiveGap, capacityGap = past.CapacityGap, peak = past.Peak,
                files.Count, files.Directories, files.Bytes, retained = past.Charge },
            remainingBeforeController = new { seconds = limits.WholeSeconds - past.Elapsed, offlineSeconds = limits.OfflineSeconds - past.Offline,
                processes = limits.Children - past.Children, validations = limits.ValidationChildren - past.Validations, probes = limits.Probes - past.Probes }
        });
        Console.WriteLine("Replayed one verified T01 pair into T02 admission without recording or fitting.");
        return 0;
    }
}
