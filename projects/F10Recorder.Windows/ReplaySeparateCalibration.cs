namespace F10Recorder;

internal sealed record ChannelProof(int Hz, double FullRmsDb, double WindowRmsDb, double Sin, double Cos);
internal sealed record LaneProof(int Stream, long Samples, ChannelProof Left, ChannelProof Right)
{
    internal double PeakChannelRmsDb => Math.Max(Left.FullRmsDb, Right.FullRmsDb);
}
internal sealed record SeparateProof(string Revision, ReplayFileExtent Output, string ProbeHash,
    string ProbeReceiptHash, string DecodeHash, string LogHash, string ArgumentsHash,
    LaneProof System, LaneProof Microphone, string Digest);

internal sealed record SeparatePlaybackEvidence(string InputHash, string FrozenHash, SeparateProof[] Proofs);

internal static partial class ReplayCalibrationCatalog
{
    internal const string SeparatePlaybackRevision = "reference-playback-separate-v2";
    const string SeparateMeasurementRevision = "reference-separate-measurement-v2";
    // Positive calibration fixture only. Ordinary recordings have no tone or
    // level requirement. Silent microphone output is tested independently.
    internal const string SeparateRevision = "offline-separate-440-660-997-v2";
    static string SeparateRecipeHash => ReplayReferenceModel.Hash(new {
        baseRecipe = RecipeHash, revision = SeparateMeasurementRevision, reference = SeparateRevision,
        layout = "system then microphone, 48 kHz stereo AAC-LC", probe = MediaDependency.ProbeSha256
    });

    static void ValidateSeparateBatch(SeparatePlaybackEvidence evidence, ReplayCalibrationReceipt measurement)
    {
        Require(evidence != null && Hash(evidence.InputHash) && evidence.FrozenHash == ReplayReferenceModel.Hash(measurement.Model)
            && evidence.Proofs?.Length == 12 && evidence.Proofs.All(p => p != null),
            "Missing separate audio evidence or changed training freeze.");
        var proofs = evidence.Proofs;
        Require(proofs.Select(p => p.ProbeReceiptHash).Distinct().Count() == 12 &&
            proofs.Select(p => p.ArgumentsHash).Distinct().Count() == 12,
            "Reused separate playback process evidence.");
    }

    internal static void RequireLane(LaneProof lane, int stream, long length)
    {
        Require(lane != null && lane.Stream == stream && lane.Samples >= length && lane.Samples < length + 1024,
            "Incomplete separate audio coverage.");
        void Channel(ChannelProof channel, int frequency)
        {
            Require(channel != null && channel.Hz == frequency && double.IsFinite(channel.FullRmsDb) && channel.FullRmsDb <= 0
                && double.IsFinite(channel.WindowRmsDb) && channel.WindowRmsDb is >= -60 and <= 0,
                "Invalid separate reference channel.");
            double energy = 2 * (channel.Sin * channel.Sin + channel.Cos * channel.Cos);
            double fraction = energy / Math.Pow(10, channel.WindowRmsDb / 10);
            Require(fraction is >= .98 and <= 1.02, "Separate reference tone missing or on the wrong channel.");
        }
        Channel(lane.Left, stream == 1 ? 440 : 997);
        Channel(lane.Right, stream == 1 ? 660 : 997);
    }

    internal static void RequireSeparateOutput(ReplayCalibrationSourceReceipt sample, ReplayStreamInventory inventory, SeparateProof proof)
    {
        Require(proof?.Revision == SeparateRevision && proof.Output == sample.QualificationOutput &&
            proof.ProbeHash == ReplayCalibrationCatalog.ByteHash(inventory.Probe) &&
            proof.DecodeHash == sample.Decode.EvidenceHash && Hash(proof.LogHash) && Hash(proof.ArgumentsHash)
            && Hash(proof.ProbeReceiptHash) && proof.Digest == ReplayReferenceModel.Hash(proof with { Digest = null }),
            "Substituted separate audio evidence.");
        long length = checked((long)Math.Round(sample.ExportSeconds * 48000));
        RequireLane(proof.System, 1, length);
        RequireLane(proof.Microphone, 2, length);
        Require(sample.AudioRmsDb == proof.System.PeakChannelRmsDb && proof.System.Samples == proof.Microphone.Samples,
            "Different system level or track endpoints.");
        if (sample.NormalValidation.ExportRecipe == ReplaySaveExport.PacketRecipe)
        {
            long packets = sample.NormalValidation.AudioPackets;
            long minimum = (length + 1023) / 1024;
            Require(packets % 2 == 0 && packets / 2 >= minimum + 2 && packets / 2 <= minimum + 3,
                "Packet evidence does not cover both AAC tracks.");
        }
    }
}
