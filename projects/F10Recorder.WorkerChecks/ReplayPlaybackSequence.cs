using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static T BoundedInspection<T>(PlaybackLimits limits, Action admit, Func<Action, T> inspect)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        int count = 0;
        var output = inspect(() => {
            int seconds = count == 0 ? limits.ProbeSeconds : limits.DecodeSeconds;
            Require(++count <= 2 && elapsed.Elapsed.TotalSeconds + seconds + InspectionCleanupSeconds <= limits.InspectionSeconds,
                "Inspection exceeds its bounded child or time allowance.");
            admit();
        });
        Require(count == 2 && elapsed.Elapsed.TotalSeconds <= limits.InspectionSeconds,
            "Missing probe or decode, or inspection exceeded its deadline.");
        return output;
    }

    // Both the controlled rehearsal and the live continuation use this order.
    // The separately bound diagnostic admits only T01.
    sealed class PlaybackSequence(PlaybackPlan plan, ReplayHostFacts host)
    {
        readonly PlaybackBatch batch = new(plan.Key, plan.DisplayOutput, plan.Context, host);
        readonly List<PlaybackOutput> packet = [], exact = [];
        readonly QualificationCommitments commitments = new(plan.Labels, plan.Limits.SourceBytes,
            plan.Limits.PairedOutputBytes, plan.Limits.SnapshotBytes, plan.Limits.ScratchBytes,
            plan.Limits.TraceBytes, plan.Limits.ProbeEvidenceBytes);
        bool closed, pending;
        bool resumed;
        int childrenAtStart;
        readonly Dictionary<bool, ReplayOutputSelection> selections = new();
        internal ReplayReferenceModel HeldOut { get; private set; }
        string frozenHash;

        // Separate audio and video-only use an explicit training binding.
        // Named mixed audio uses the ordinary revision with the same H checks.
        internal bool Applies(ReplayReferenceModel model, string destination, string currentHost)
        {
            if (model == null || !ReferenceEquals(model, HeldOut) || host.Identity != currentHost
                || !ReplayCalibrationCatalog.IsApplicableToDestination(model, destination, currentHost)) return false;
            if (model.Training != null)
                return model.Training.Key == plan.Key && model.Training.Root == plan.Root && model.Training.FrozenHash == frozenHash;
            string relative = Path.GetRelativePath(plan.Root, Path.GetFullPath(destination));
            if (relative.Split(Path.DirectorySeparatorChar)[0] is not ("H02" or "H01" or "H03")
                || model.Scope != plan.Context.Scope(plan.Exporter, 1) || ReplayReferenceModel.Hash(model) != frozenHash) return false;
            using var owner = TrustedStorage.Acquire(plan.Root);
            string path = Path.Combine(plan.Root, ReplayPlaybackTraining.FileName);
            TrustedStorage.ValidateFile(path);
            using var file = File.OpenRead(path);
            return file.Length is > 0 and <= 16384
                && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)) == frozenHash;
        }
        internal string Current => !closed && packet.Count < plan.Labels.Length ? plan.Labels[packet.Count] : null;
        internal string PendingLabel => pending ? plan.Labels[packet.Count] : null;

        // A retained pair enters through the same training validator as a
        // just-inspected pair. It cannot replace a failed or pending acquisition.
        internal void ImportFirst(PlaybackOutput primary, PlaybackOutput fallback)
        {
            Require(Current == "T01" && packet.Count == 0 && !pending && plan.Labels.SequenceEqual(Order)
                && host.Identity == plan.Host && plan.Key == VideoCell, "Expected a fresh video-only sequence.");
            closed = true;
            var a = primary.Sample;
            var b = fallback.Sample;
            Require(a.Volume == plan.Volume && a.AllocationUnit == plan.AllocationUnit
                && a.SegmentCount == b.SegmentCount && a.CaptureObservationMilliseconds == b.CaptureObservationMilliseconds
                && b.RequestSelectionHash != a.RequestSelectionHash && b.Decode.EvidenceHash != a.Decode.EvidenceHash
                && b.NativeExport.EvidenceHash != a.NativeExport.EvidenceHash && b.SampleHash != a.SampleHash
                && b.QualificationOutput.Identity != a.QualificationOutput.Identity,
                "Retained T01 requires two distinct outputs on the scheduled volume.");
            AddCheckedPair(primary, fallback);
            resumed = true;
        }

        internal Settings Begin(string label, long used, long free, long systemFree, int children, int files,
            int directories, double elapsed, double offline)
        {
            Require(Current != null && Current == label && packet.Count == exact.Count, "Unexpected playback acquisition.");
            closed = true;
            var l = plan.Limits;
            Require(host.Identity == plan.Host && (plan.Key.Audio
                ? plan.Key.Minutes == 1 && plan.Key.Endpoint == plan.Context.Endpoint && plan.Context.Valid
                    && (plan.Key.TrackLayout == AudioTrackLayout.Separate
                        ? !plan.CaptureAuthorized && ((plan.Revision == DualPlanRevision && plan.Fixture == DualFixture)
                            || (plan.Revision == DualLiveRevision && plan.Fixture == DualLiveFixture))
                        : plan.Key.TrackLayout == AudioTrackLayout.Mixed && plan.Fixture == NamedCalibrationTone.Recipe)
                    && plan.Labels.SequenceEqual(Order)
                : plan.Key == VideoCell && plan.Fixture == CalibrationPattern.VideoOnlyRecipe),
                "Unexpected playback host or profile.");
            // Reserve both inspections and every remaining probe before any new work.
            int remaining = plan.Labels.Length - packet.Count;
            int closing = resumed || plan.Key.Audio ? remaining * IndexSeconds + FinalizationSeconds : 0;
            long next = checked(l.SourceBytes + l.PairedOutputBytes + l.ScratchBytes);
            Require(used >= 0 && checked(used + commitments.RemainingBytes) < l.StopBytes
                && free >= commitments.RuntimeRequiredFreeBytes(l.OutputReserve, next)
                && systemFree >= l.SystemReserve + (l.OutputReserve == SystemFloor ? 0 : l.BuildBytes)
                && children >= 0 && children <= l.Children - 11 * remaining
                && CapacityFileForecastFits(files, l.Files, l.ForecastFiles) && directories is >= 0 && directories < l.Directories
                && elapsed >= 0 && elapsed + closing + remaining * (l.HandoffSeconds + l.AcquisitionSeconds + 2 * l.ExportSeconds + 2 * l.InspectionSeconds) <= l.WholeSeconds
                && offline >= 0 && offline + closing + remaining * 2 * l.InspectionSeconds <= l.OfflineSeconds,
                "Playback acquisition exceeds the available storage, time, child or namespace allowance.");
            string folder = Path.Combine(plan.Root, label);
            Require(!Directory.Exists(folder) && !File.Exists(folder), "Playback case must be fresh.");
            if (packet.Count >= 3)
                Require(Applies(HeldOut, folder, host.Identity),
                    "The original training freeze is unavailable.");
            Directory.CreateDirectory(folder);
            selections.Clear();
            childrenAtStart = children;
            pending = true;
            return new Settings { ReplayMinutes = plan.Key.Minutes, SystemAudio = plan.Key.Audio, PlaybackEndpointId = plan.Key.Endpoint,
                AudioTracks = plan.Key.TrackLayout == AudioTrackLayout.Separate ? "separate" : "mixed",
                OutputDirectory = folder, CaptureMode = "monitor", DisplayIndex = -1, VideoCodec = "h264_nvenc",
                BitrateMbps = 20, FramesPerSecond = 60 };
        }

        internal ReplayOutputDemand Demand(bool fallback, ReplayOutputSelection selection, string scope, string source)
        {
            selections.Remove(fallback);
            var demand = Recheck(selection, scope, source);
            if (selection.Closed && demand.Kind != ReplayOutputEvidenceKind.Unmeasured)
                selections[fallback] = selection;
            return demand;
        }

        // Capacity supervision can finish an older open-tail check after the
        // request has closed. Only the synchronous estimate records a selection.
        internal ReplayOutputDemand Recheck(ReplayOutputSelection selection, string scope, string source)
        {
            Require(pending && packet.Count < plan.Labels.Length && scope == plan.Context.Scope(plan.Exporter, 1),
                "Unscheduled or mismatched playback selection.");
            string cell = Path.Combine(plan.Root, plan.Labels[packet.Count]) + Path.DirectorySeparatorChar;
            Require(Path.GetFullPath(source).StartsWith(cell, StringComparison.OrdinalIgnoreCase)
                && (Path.GetFullPath(selection.Destination) + Path.DirectorySeparatorChar).StartsWith(cell, StringComparison.OrdinalIgnoreCase),
                "Playback selection escaped its private cell.");
            if (plan.Key.Audio && HeldOut != null)
                Require(Applies(HeldOut, selection.Destination, host.Identity), "Named training freeze changed.");
            return HeldOut == null
                ? UnmodelledSelectionDemand(selection, 1, plan.Limits.PairedOutputBytes, scope, source)
                : new ReplayCalibrationAvailability(HeldOut, null).Estimate(selection, scope, source, host.Identity);
        }

        internal void InspectPair(Func<bool, Action, PlaybackOutput> inspect, int launched, DualCase microphone = null)
        {
            Require((plan.Revision == DualLiveRevision) == (microphone != null), "Wrong microphone method.");
            Require(pending && packet.Count == exact.Count && packet.Count < plan.Labels.Length,
                "Playback pair was not scheduled.");
            pending = false;
            Require(launched >= childrenAtStart && launched <= plan.Limits.Children - 4
                && selections.Count == 2, "Both output commitments and four remaining child slots are required.");
            PlaybackOutput InspectOne(bool legacy)
            {
                var output = BoundedInspection(plan.Limits,
                    () => Require(++launched <= plan.Limits.Children, "Playback child ceiling exceeded."),
                    before => inspect(legacy, before));
                var s = output.Sample;
                var selection = selections[legacy];
                Require(s.Volume == plan.Volume && s.AllocationUnit == plan.AllocationUnit
                    && s.RequestSelectionHash == selection.Identity && s.InputBytes == selection.Inputs.Sum(x => x.Extent.Length)
                    && s.SegmentCount == selection.Inputs.Count && Math.Abs(selection.End - selection.Start - s.ExportSeconds) < .000001,
                    "Playback inspection differs from the scheduled selection or volume.");
                if (microphone == null) return output;
                var bound = microphone.Bind(output);
                string cell = Path.Combine(plan.Root, s.Label);
                Require(s.Label == plan.Labels[packet.Count], "Unscheduled microphone closure.");
                if (!bound.Separate.Hybrid.Simulated)
                    Write(Path.Combine(legacy ? Path.Combine(cell, "legacy") : cell, "playback-output.json"), bound);
                return bound;
            }
            var primary = InspectOne(false);
            var fallback = InspectOne(true);
            AddCheckedPair(primary, fallback);
        }

        void AddCheckedPair(PlaybackOutput primary, PlaybackOutput fallback)
        {
            batch.AddPair(primary, fallback);
            packet.Add(primary);
            exact.Add(fallback);
            if (packet.Count == 3)
            {
                // Compact canonical JSON is also the digest checked on every
                // capacity observation. Never place this in the account catalog.
                string path = Path.Combine(plan.Root, ReplayPlaybackTraining.FileName);
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    JsonSerializer.Serialize(file, batch.Frozen);
                    file.Flush(true);
                }
                frozenHash = ReplayReferenceModel.Hash(batch.Frozen);
                HeldOut = plan.Key.Audio && plan.Key.TrackLayout == AudioTrackLayout.Mixed ? batch.Frozen :
                    batch.Frozen with { Training = new(plan.Root, plan.Key, frozenHash, plan.DisplayOutput) };
            }
            commitments.Seal(primary.Sample.Label);
            closed = false;
        }

        internal PlaybackEvidence Finish(double maximumGap, string observationHash, string admissionHash)
        {
            Require(!closed && packet.Count == PairCount && HeldOut != null
                && Applies(HeldOut, Path.Combine(plan.Root, "H03"), host.Identity),
                "Incomplete acquisition or changed training evidence.");
            closed = true;
            var evidence = new PlaybackEvidence(plan.Key, plan.DisplayOutput, plan.Context, host, batch.Frozen, packet.ToArray(), exact.ToArray(),
                maximumGap, observationHash, admissionHash);
            if (plan.Key.TrackLayout == AudioTrackLayout.Separate)
                _ = batch.CompleteSeparate(maximumGap, observationHash, admissionHash, ReplayReferenceModel.Hash(evidence));
            else _ = batch.Complete(maximumGap, observationHash, admissionHash);
            return evidence;
        }
    }
}
