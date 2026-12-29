#nullable enable
namespace F10Recorder;

// A missing projection must never be treated as measured silence.
internal sealed record MarkerProjection(double? Sin, double? Cos)
{
    internal double Power => Sin is double s && Cos is double c ? 2 * (s * s + c * c) : double.NaN;
}
internal sealed record ChannelProof(int Hz, double FullRmsDb, double WindowRmsDb,
    MarkerProjection Hz440, MarkerProjection Hz660, MarkerProjection Hz997);
internal sealed record LaneProof(int Stream, long Samples, ChannelProof Left, ChannelProof Right)
{
    internal double PeakChannelRmsDb => Math.Max(Left.FullRmsDb, Right.FullRmsDb);
}
internal sealed record SeparateProof(string Revision, ReplayFileExtent Output, string ProbeHash,
    string ProbeReceiptHash, string DecodeHash, string LogHash, string ArgumentsHash,
    LaneProof System, LaneProof Microphone, string? Digest)
{
    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HybridSource? Hybrid
    {
        get; init;
    }
}

internal sealed record SeparatePlaybackEvidence(string? InputHash, string FrozenHash, SeparateProof[] Proofs);

internal static partial class ReplayCalibrationCatalog
{
    internal const string SeparatePlaybackRevision = "reference-playback-separate-v3";
    const string SeparateMeasurementRevision = "reference-separate-measurement-v3";
    // Positive calibration fixture only. Ordinary recordings have no tone or
    // level requirement. Silent microphone output is tested independently.
    internal const string SeparateRevision = "separate-440-660-997-isolation-v3";
    static string SeparateRecipeHash => ReplayReferenceModel.Hash(new
    {
        baseRecipe = RecipeHash,
        revision = SeparateMeasurementRevision,
        reference = SeparateRevision,
        layout = "system then microphone, 48 kHz stereo AAC-LC",
        probe = MediaDependency.ProbeSha256
    });

    static void ValidateSeparateBatch(SeparatePlaybackEvidence evidence, ReplayCalibrationReceipt measurement)
    {
        Require(evidence != null && Hash(evidence.InputHash) &&
            evidence.FrozenHash == ReplayReferenceModel.Hash(measurement.Model)
            && evidence.Proofs?.Length == 12 && evidence.Proofs.All(p => p != null),
            "Missing separate audio evidence or changed training freeze.");
        var proofs = evidence.Proofs;
        CheckHybridBatch(proofs, measurement);
        Require(proofs.Select(p => p.ProbeReceiptHash).Distinct().Count() == 12 &&
            proofs.Select(p => p.ArgumentsHash).Distinct().Count() == 12,
            "Reused separate playback process evidence.");
    }

    // The phone and microphone have independent clocks. Identify the
    // acoustic marker separately from the digitally generated system pair.
    internal static bool MicrophoneMarker(double power, double fraction) =>
        double.IsFinite(power) && power >= 1e-6 && fraction is >= .10 and <= 1.02;

    internal static bool MarkerIsolated(double unwanted, double reference) =>
        unwanted is >= 0 and <= 1e-5 && unwanted <= .01 * reference;

    static void RequireLane(LaneProof lane, int stream, long length)
    {
        Require(lane != null && lane.Stream == stream && lane.Samples >= length && lane.Samples < length + 1024,
            "Incomplete separate audio coverage.");
        void Channel(ChannelProof channel, int frequency)
        {
            Require(channel != null && channel.Hz == frequency && double.IsFinite(channel.FullRmsDb) &&
                channel.FullRmsDb <= 0
                && double.IsFinite(channel.WindowRmsDb) && channel.WindowRmsDb is >= -60 and <= 0,
                "Invalid separate reference channel.");
            Require(channel.Hz440 != null && channel.Hz660 != null && channel.Hz997 != null,
                "Missing separate marker measurement.");
            double energy = frequency switch
            {
                440 => channel.Hz440.Power,
                660 => channel.Hz660.Power,
                _ => channel.Hz997.Power
            };
            double fraction = energy / Math.Pow(10, channel.WindowRmsDb / 10);
            Require(stream == 1 ? fraction is >= .98 and <= 1.02 : MicrophoneMarker(energy, fraction),
                "Separate reference tone missing or on the wrong channel.");
        }
        Channel(lane.Left, stream == 1 ? 440 : 997);
        Channel(lane.Right, stream == 1 ? 660 : 997);
    }

    internal static void RequireIsolatedMarkers(LaneProof system, LaneProof mic, long length)
    {
        RequireLane(system, 1, length);
        RequireLane(mic, 2, length);
        Require(system.Samples == mic.Samples, "Different separate audio endpoints.");
        // Bound unwanted tones relative to BOTH the intended source and
        // the receiving channel, even if one of them is much quieter.
        static void RejectLeak(double unwanted, double source, double target) =>
            Require(MarkerIsolated(unwanted, Math.Min(source, target)),
                "Separate marker leakage exceeds isolation limits.");
        double left = system.Left.Hz440.Power, right = system.Right.Hz660.Power;
        double voice = Math.Min(mic.Left.Hz997.Power, mic.Right.Hz997.Power);
        RejectLeak(system.Left.Hz660.Power, right, left);
        RejectLeak(system.Right.Hz440.Power, left, right);
        RejectLeak(system.Left.Hz997.Power, voice, left);
        RejectLeak(system.Right.Hz997.Power, voice, right);
        foreach (var channel in new[] { mic.Left, mic.Right })
        {
            RejectLeak(channel.Hz440.Power, left, channel.Hz997.Power);
            RejectLeak(channel.Hz660.Power, right, channel.Hz997.Power);
        }
    }

    internal static void RequireSeparateOutput(ReplayCalibrationSourceReceipt sample, ReplayStreamInventory inventory,
        SeparateProof proof)
    {
        Require(proof != null && proof.Revision == (proof.Hybrid == null ? SeparateRevision : HybridProofRevision)
            && proof.Output == sample.QualificationOutput &&
            proof.ProbeHash == ReplayCalibrationCatalog.ByteHash(inventory.Probe) &&
            proof.DecodeHash == sample.Decode.EvidenceHash && Hash(proof.LogHash) && Hash(proof.ArgumentsHash)
            && Hash(proof.ProbeReceiptHash) && proof.Digest == ReplayReferenceModel.Hash(proof with
            {
                Digest = null
            }),
            "Substituted separate audio evidence.");
        Require(sample.HybridHash == (proof.Hybrid == null ? null : ReplayReferenceModel.Hash(proof.Hybrid)),
            "The measurement and microphone method differ.");
        if (proof.Hybrid != null)
        {
            CheckHybridSource(sample, proof.Hybrid);
        }
        long length = checked((long)Math.Round(sample.ExportSeconds * 48000));
        RequireIsolatedMarkers(proof.System, proof.Microphone, length);
        Require(sample.AudioRmsDb == proof.System.PeakChannelRmsDb, "Different system level.");
        if (sample.NormalValidation.ExportRecipe == ReplaySaveExport.PacketRecipe)
        {
            long packets = sample.NormalValidation.AudioPackets;
            long minimum = (length + 1023) / 1024;
            Require(packets % 2 == 0 && packets / 2 >= minimum + 2 && packets / 2 <= minimum + 3,
                "Packet evidence does not cover both AAC tracks.");
        }
    }
}
