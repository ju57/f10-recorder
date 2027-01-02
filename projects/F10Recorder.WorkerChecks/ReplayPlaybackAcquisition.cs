using System.Security.Cryptography;
using System.Text.Json;

namespace F10Recorder;

// Separate from every launchable CalibrationPlan. This document describes a
// single cell. Neither its hash nor a successful rehearsal authorizes capture.
internal static partial class ReplayCalibrationRun
{
    static readonly ReplayPlaybackKey s_videoCell = new(1, false, "");
    const int PairCount = 6, ProbeCount = PairCount * 2, ProbeAllowanceSeconds = 20;
    const long InventoryAllowance = ProbeCount * 1_000_000L;
    const long PlaybackFloor = 64_500_000_000L, SystemFloor = 150_000_000_000L;

    sealed record PlaybackLimits(int WholeSeconds, int OfflineSeconds, int HandoffSeconds, int AcquisitionSeconds,
        int FixtureSeconds, int ExportSeconds, int InspectionSeconds, int ProbeSeconds, int DecodeSeconds,
        int Children, int ValidationChildren, int Probes, int Files, int Directories, int ForecastFiles,
        long SourceBytes, long PairedOutputBytes, long SnapshotBytes, long ScratchBytes, long TraceBytes,
        long ProbeEvidenceBytes, long ExistingBytes, long BuildBytes, long StopBytes, long BudgetBytes,
        long OutputReserve, long SystemReserve, long RequiredFree);

    sealed record PlaybackPlan(string Revision, string Root, string EngineRoot, string Helper, string Exporter,
        string EngineHash, string ProbeHash, string Host, string Volume, string SystemVolume, long AllocationUnit, int DisplayOutput,
        ReplayPlaybackKey Key, ReplayQualificationContext Context, string Fixture, string[] Labels,
        string[] ExactExport, string[] ExactValidation, string[] Inspection, string[] Inventory,
        PlaybackLimits Limits, bool CaptureAuthorized = false);

    static PlaybackLimits PlaybackBounds(bool shared = false)
    {
        const int minutes = 1;
        const int whole = 7200 + ProbeCount * ProbeAllowanceSeconds, offline = 1800 + ProbeCount * ProbeAllowanceSeconds;
        const int acquire = 60 + 120;
        long source = DurationSourceBytes(minutes), output = DurationOutputBytes(minutes), copy = DurationCopyBytes(minutes);
        long scratch = checked(ReplaySaveExport.WorkDemand(ReplayReferenceModel.InputLimit(minutes), 65536).Total + 256_000_000L);
        long trace = checked((whole * 10L + 2) * 8192);
        var commitments = new QualificationCommitments(s_order, source, output, copy, scratch, trace, InventoryAllowance);
        long stop = DurationStopBytes(minutes), budget = stop + 1_000_000_000L;
        const long existing = 8_000_000_000L, build = 2_000_000_000L;
        Require(checked(commitments.RemainingBytes + existing + build) < stop, "Playback commitments exceed the stop limit.");
        // Preserve the reserve even if the entire run budget is materialized.
        long floor = shared ? SystemFloor : PlaybackFloor;
        long free = Math.Max(checked(floor + budget), commitments.InitialRequiredFreeBytes(floor + budget - stop));
        int files = PairCount * (acquire + 2 * ReplayReferenceModel.InputCountLimit(minutes) + 512) + 1288 + ProbeCount * 8;
        return new(whole, offline, CalibrationForeground.UserHandoffSeconds, acquire,
            CalibrationForeground.UserHandoffSeconds + acquire + 15, 130, MainInspectionSeconds + ProbeAllowanceSeconds,
            10, MainInspectionSeconds - InspectionCleanupSeconds, 61 + ProbeCount, 18 + ProbeCount, ProbeCount,
            49152, 4096, files, source, output, copy, scratch, trace, InventoryAllowance, existing, build,
            stop, budget, floor, SystemFloor, free);
    }

    static PlaybackPlan PlaybackTemplate(string root, string engineRoot, int output, string host, ReplayVolumeCapacity capacity,
        string systemVolume, ReplayPlaybackKey? requested = null)
    {
        Require(output is >= 0 and <= 31 && capacity.AllocationUnit is > 0 and <= 65536, "Unsupported primary output or allocation unit.");
        var key = requested ?? s_videoCell;
        var context = CaptureSession.ReferenceRecipe(key, output);
        var info = new ReplaySessionInfo("<session>", "<manifest>", 60, 20, 60, "h264_nvenc", ".ts", true, key.Audio)
            { TrackLayout = key.TrackLayout };
        var interval = new ReplayInterval(3.25, 63.25, 60);
        bool separate = key.TrackLayout == AudioTrackLayout.Separate;
        return new(separate ? DualPlanRevision : key.Audio ? "issue22-named-acquisition-v1" : "issue22-video-only-offline-v1",
            root, engineRoot, HashFile(typeof(ReplayCalibrationRun).Assembly.Location),
            ReplayReferenceModel.ExporterIdentity, MediaDependency.ExecutableSha256, MediaDependency.ProbeSha256,
            host, capacity.Volume, systemVolume, capacity.AllocationUnit, output, key, context,
            separate ? DualFixture : key.Audio ? NamedCalibrationTone.Recipe : CalibrationPattern.VideoOnlyRecipe,
            s_order.ToArray(), ReplayExactExport.Arguments(info, interval, 3,
                "<owned-concat>", "<owned-partial>").ToArray(),
            ReplayExactExport.DecodeArguments("<owned-partial>", key.Audio, 60, separate ? interval : null).ToArray(),
            InspectionArguments("<evidence-root>", "<owned-final>", 60, key.Audio, key.TrackLayout),
            PlaybackProbeArguments("<owned-final>"), PlaybackBounds(string.Equals(capacity.Volume, systemVolume, StringComparison.OrdinalIgnoreCase)));
    }

    static void CheckPlaybackPlan(PlaybackPlan plan, PlaybackPlan expected, long free, long systemFree)
    {
        Require(plan != null && !plan.CaptureAuthorized && ReplayReferenceModel.Hash(plan) == ReplayReferenceModel.Hash(expected),
            "Playback plan differs from the current host, binary, recipe or finite schedule.");
        Require(free >= expected.Limits.RequiredFree && systemFree >= expected.Limits.SystemReserve
            + (expected.Limits.OutputReserve == SystemFloor ? expected.Limits.BudgetBytes : expected.Limits.BuildBytes),
            "The complete playback budget and free-space reserves must fit.");
        Require(!Directory.Exists(plan.Root) && !File.Exists(plan.Root), "The future acquisition directory is already occupied.");
    }

    static PlaybackPlan CurrentPlaybackPlan(string folder, string engineRoot, ReplayPlaybackKey? requested = null)
    {
        string previous = MediaDependency.RootDirectory;
        try
        {
            MediaDependency.RootDirectory = engineRoot;
            string engine = MediaDependency.ResolveExecutable();
            using var probe = MediaDependency.OpenVerifiedExecutable(Path.Combine(Path.GetDirectoryName(engine), "ffprobe.exe"));
            Require(Native.DisplayBounds(IntPtr.Zero) is { Width: 1920, Height: 1080 }, "Primary monitor must be 1920x1080.");
            return PlaybackTemplate(Path.Combine(folder, "acquisition"), engineRoot, Native.PrimaryOutputIndex(),
                ReplayCalibrationCatalog.HostIdentity, ReplayStorage.ObserveCapacity(folder),
                ReplayStorage.ObserveCapacity(Environment.SystemDirectory).Volume, requested);
        }
        finally { MediaDependency.RootDirectory = previous; }
    }

    static void FreshPlaybackFolder(string folder)
    {
        Require(folder.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !Directory.Exists(folder) && !File.Exists(folder), "Use a fresh private directory under artifacts.");
        TrustedStorage.CreatePrivateDirectory(folder);
    }

    internal static int PlaybackAcquisitionPreview()
    {
        Console.WriteLine("Capture disabled. --playback-acquisition-prepare <fresh-artifacts-folder> <approved-engine-root> " +
            "reads host/display and volume metadata and verifies both executable hashes. --playback-acquisition-validate <plan> <SHA256> " +
            "rechecks the same facts. --playback-acquisition-checks <fresh-artifacts-folder> uses controlled receipts, NTFS and private " +
            "storage guards. No tool children, UI, signal generation, endpoint access, acquisition or account registration. " +
            "Planning writes under 4 MB. Separately, --playback-acquisition-rehearse <plan> <SHA256> <generated-MP4> <source-SHA256> <fresh-folder> " +
            "copies a one-second synthetic clip 60 times, probes and decodes once. Three managed children, 15s remux plus closure, " +
            "80s inspection, 10 MB private output, no live sources or playback. Proposed single video-only cell follows.");
        Console.WriteLine(JsonSerializer.Serialize(PlaybackBounds()));
        return 0;
    }

    internal static int PreparePlaybackAcquisition(string folder, string engineRoot)
    {
        FreshPlaybackFolder(folder);
        var plan = CurrentPlaybackPlan(folder, engineRoot);
        CheckPlaybackPlan(plan, plan, ReplayStorage.ObserveCapacity(folder).AvailableBytes,
            ReplayStorage.ObserveCapacity(Environment.SystemDirectory).AvailableBytes);
        string file = Path.Combine(folder, "plan.json");
        Write(file, plan);
        Console.WriteLine("Prepared capture-disabled video-only plan. SHA256 " + HashFile(file));
        return 0;
    }

    internal static int ValidatePlaybackAcquisition(string file, string digest)
    {
        var plan = ReadPlaybackPlan(file, digest);
        Console.WriteLine($"Verified offline plan for {plan.Labels.Length} pairs, {plan.Limits.Probes} inventories. " +
            $"Available {ReplayStorage.ObserveCapacity(Path.GetDirectoryName(file)).AvailableBytes} bytes, required {plan.Limits.RequiredFree}. No capture authorization.");
        return 0;
    }

    static PlaybackPlan ReadPlaybackPlan(string file, string digest)
    {
        using var input = File.OpenRead(file);
        Require(input.Length is > 0 and <= 131072, "Playback plan size is invalid.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        Require(Convert.ToHexString(SHA256.HashData(bytes)) == digest, "Reviewed plan bytes changed.");
        var plan = ReplayCalibrationCatalog.ReadEvidence<PlaybackPlan>(bytes);
        string folder = Path.GetDirectoryName(file);
        Require(folder.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Playback review is limited to private artifacts.");
        var expected = CurrentPlaybackPlan(folder, plan.EngineRoot);
        var free = ReplayStorage.ObserveCapacity(folder).AvailableBytes;
        CheckPlaybackPlan(plan, expected, free, ReplayStorage.ObserveCapacity(Environment.SystemDirectory).AvailableBytes);
        return plan;
    }
}
