#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal sealed record CalibrationAssessment(string Decision, string Next, string? Profile = null,
    string? Scope = null, string? Revision = null, ReplayMeasurementOrigin? Origin = null)
{
    const string Direct = "First seek retained evidence. If a direct model is necessary for this profile alone, " +
        "preserve T01/T02/T03 training and H02/H01/H03 held-out, each paired packet/exact, without refitting.";

    internal static int Run(string[] args)
    {
        try
        {
            var result = Select(args);
            Console.WriteLine(JsonSerializer.Serialize(result));
            return result.Decision == "Invalid" ? 2 : 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            Console.WriteLine(JsonSerializer.Serialize(new CalibrationAssessment("Unavailable", error.Message)));
            return 1;
        }
    }

    internal static CalibrationAssessment Select(string[] args, string? host = null,
        ReplayVolumeCapacity? observed = null) => args switch
        {
            ["existing"] => new("ReuseEvidence", "Cite the applicable result and its limits. Recheck affected claims."),
            ["offline"] => new("Offline", "Use generated or retained inputs. Keep live claims open."),
            ["bounded"] => new("BoundedFunctional", "Use only a supported isolated scenario with verified limits."),
            ["qualification"] => new("InspectCatalog", "Keep mandatory qualification. Check the target storage profile."),
            ["qualification", var catalog, var destination, var source, var duration, var audio, var endpoint]
                when source is "monitor" or "window" or "native900" && int.TryParse(duration, out int minutes)
                    && ReplayReferenceModel.SupportedMinutes(minutes) && !string.IsNullOrWhiteSpace(destination)
                    && (audio == "video" && endpoint == "-" || audio is "mixed" or "separate" && endpoint != "-"
                        && !string.IsNullOrWhiteSpace(endpoint)) =>
                Inspect(catalog, destination, source, new(minutes, audio != "video", audio == "video" ? "" : endpoint)
                {
                    Canvas = source == "native900" ? WindowCanvas.Native900 : WindowCanvas.FullHd,
                    TrackLayout = audio == "separate" ? AudioTrackLayout.Separate : AudioTrackLayout.Mixed
                }, host, observed),
            _ => new("Invalid", "Specify existing, offline, bounded or qualification.")
        };

    static CalibrationAssessment Inspect(string catalog, string destination, string source, ReplayPlaybackKey key,
        string? host, ReplayVolumeCapacity? observed)
    {
        bool window = source != "monitor";
        string receipt = window ? ReplayCalibrationCatalog.WindowReceiptName(key.Minutes, key.Canvas) : key.FileName;
        string profile = $"{source} {key.Minutes}m {receipt}";
        if (window && (!key.Audio || key.TrackLayout != AudioTrackLayout.Mixed))
        {
            return new("IncompatibleSettings", "Window storage requires mixed audio and a measured endpoint.", profile);
        }
        if (!Directory.Exists(catalog))
        {
            return new("LocateCatalog", "Locate the original protected catalog and retry.", profile);
        }
        var space = observed ?? ReplayStorage.ObserveCapacity(destination);
        if (space.AvailableBytes <= ReplayStorageSafety.MinimumBytes)
        {
            return new("InsufficientCapacity", "Restore space above the capture floor before reassessing.", profile);
        }
        var result = window
            ? ReplayCalibrationCatalog.LoadFrom(catalog, host, key.Minutes, window: true, canvas: key.Canvas)
            : ReplayCalibrationCatalog.LoadPlaybackFrom(catalog, key, host);
        if (result.Model is not { } model)
        {
            switch (result.BuildProblem)
            {
                case ReplayBuildProblem.MissingPackage:
                    return new("RepairPackage", result.Reason, profile);
                case ReplayBuildProblem.MissingProof:
                    return new("RecoverProof", result.Reason +
                        " Run --storage-build-proof with the original package and measured exporter, " +
                        "restore the verified archive under existing controls and retry.", profile);
                case ReplayBuildProblem.Incompatible:
                    // The catalog rejects cross-build reuse but cannot attribute the change to export alone.
                    string review = !window && key is { Minutes: 1, Audio: true, TrackLayout: AudioTrackLayout.Mixed }
                        ? " For an original v9 reference pair, preview --storage-revalidate-export-plan and " +
                            "verify each reviewed selection with --storage-revalidate-export-check <plan> <sha256>."
                        : " The retained one-minute mixed monitor diagnostic does not cover this profile.";
                    return new("ReviewCompatibility", result.Reason +
                        " Check archived bytes and respect exact-build restrictions. Before proposing acquisition, " +
                        "prove export independence from capture growth and shutdown. If only export changed, " +
                        "remeasure packet and exact exports from verified retained inputs for each training and " +
                        "held-out pair, preserving roles. Otherwise identify the affected measurement first." +
                        review + " Diagnostic results cannot authorize reuse.", profile);
            }
            using var lease = TrustedStorage.Acquire(catalog);
            bool legacy = !window && key.Audio && key.TrackLayout == AudioTrackLayout.Mixed;
            if (Absent(catalog, receipt)
                && (!legacy || Absent(catalog, ReplayCalibrationCatalog.EvidenceFileName(catalog, key.Minutes))))
            {
                return new("MissingMeasurement", result.Reason + " " + Direct, profile);
            }
            return new("Rejected", result.Reason, profile);
        }
        if (window && model.WindowProfile != WindowReplayProfile.FromContext(CaptureSession.WindowReferenceRecipe(key)))
        {
            return new("IncompatibleSettings", "Match the measured window recipe and playback endpoint.", profile);
        }
        if (!ReplayCalibrationCatalog.IsApplicableToDestination(model, destination, host))
        {
            return new("Rejected", "Recheck the original binding, destination volume and allocation unit.", profile);
        }
        // Caller-visible space is only an upper bound on unreserved space. This can rule out admission,
        // never grant it. The live worker still owns its ledger, growth, closure and Save checks.
        var safety = ReplayStorageSafety.Assess(new(space.Volume, space.AllocationUnit, space.AvailableBytes),
            model.CaptureHeadroom);
        if (!safety.SafeToResume)
        {
            return new(safety.HeadroomKnown ? "InsufficientCapacity" : "Rejected", safety.Reason,
                profile, model.Scope, model.Revision, model.Measurement);
        }
        return new("ReuseCalibration", "Keep mandatory qualification and all runtime storage checks.",
            profile, model.Scope, model.Revision, model.Measurement);
    }

    // File.Exists also returns false for access failures and directories occupying a receipt path.
    static bool Absent(string catalog, string receipt)
    {
        try
        {
            File.GetAttributes(Path.Combine(catalog, receipt));
            return false;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
    }
}
