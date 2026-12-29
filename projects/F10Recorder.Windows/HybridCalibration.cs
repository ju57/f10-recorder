#nullable enable
namespace F10Recorder;

// Storage evidence only. Never used as microphone consent or as evidence
// of physical input quality. Each source is shared by its two decoded saves.
internal sealed record HybridSource(string Label, string Kind, string PlanHash, string HelperHash, string? Acquisition,
    string? InputHash, string? ObservedInputHash, uint Seed, string? ReferenceHash, string? DeliveredHash, long Frames,
    long Cursor,
    string? ClosureHash, bool Simulated);

internal static partial class ReplayCalibrationCatalog
{
    internal const string HybridPlaybackRevision = "reference-playback-hybrid-v4";
    internal const string HybridProofRevision = "separate-440-660-997-hybrid-v4";
    internal const string GeneratorRevision = "offline-997-harmonic-noise-v1";
    internal const string PhysicalMarker = "selected-microphone-997-v1";
    internal const int HybridFrameLimit = 180 * 48000;

    // SHA-256 of the first minute of mono float samples. Pinned to the
    // reviewed generator, distinct from the actual variable-length delivery.
    internal static (uint Seed, string Hash) HybridSignal(string label) => label switch
    {
        "T01" => (0x9E3779B9, "FC19295920B840B5F177CD8BA4980877A62C20148FDD624FA0CE0F586862FD0F"),
        "T02" => (0x243F6A88, "9A18539FD6373B2D61E3D8B3209419CBC424A69C464E8730ABB2EA88D46ADD3E"),
        "T03" => (0xB7E15162, "F01E8CE7525B55CF31CFFAFE6DDA70F3E361C262ADF45F487AD58CC965E281F7"),
        "H01" => (0xA4093822, "3A1B96C6169D6799DF0886CD618FEA091E5E93F0B664B0D177CD2C0EE09A69B7"),
        "H03" => (0x299F31D0, "5EDC6E55B6A055B2A79517F6CED2247F9FC1437B53248C22C5B4525611D25BDB"),
        _ => throw new IOException("No generated input for the physical hold-out or an unknown case.")
    };

    static void CheckHybridSource(ReplayCalibrationSourceReceipt sample, HybridSource source)
    {
        Require(source.Label == sample.Label && source.Acquisition == sample.AcquisitionIdentity &&
            Hash(source.PlanHash) && Hash(source.HelperHash) && Hash(source.ClosureHash) &&
            source.Frames >= 60 * 48000 && source.Cursor >= source.Frames && source.Cursor <= HybridFrameLimit &&
            source.Cursor >= Math.Round(sample.OutputEnd * 48000),
            "Incomplete or substituted calibration microphone source.");
        if (sample.Label == "H02")
        {
            Require(source.Kind == PhysicalMarker && Hash(source.InputHash) && Hash(source.ObservedInputHash) &&
                source.Simulated == (source.ObservedInputHash != source.InputHash) && source.Seed == 0 &&
                source.ReferenceHash == null && source.DeliveredHash == null,
                "H02 requires the selected physical microphone.");
            return;
        }
        var signal = HybridSignal(sample.Label);
        Require(source.Kind == GeneratorRevision && source.InputHash == null && source.ObservedInputHash == null &&
            source.Seed == signal.Seed &&
            source.ReferenceHash == signal.Hash && Hash(source.DeliveredHash),
            "Wrong generated calibration microphone.");
    }

    static void CheckHybridBatch(SeparateProof[] proofs, ReplayCalibrationReceipt measurement)
    {
        if (proofs.All(p => p.Hybrid == null))
        {
            return;
        }
        var sources = proofs.Select(p => p.Hybrid ??
            throw new IOException("Missing hybrid microphone source.")).ToArray();
        var first = sources[0];
        Require(measurement.Model.ReplayMinutes == 1 &&
            sources.All(h => h.PlanHash == first.PlanHash && h.HelperHash == first.HelperHash &&
                h.Simulated == first.Simulated) &&
            sources.Take(6).SequenceEqual(sources.Skip(6)) &&
            sources.Take(6).Select(h => h.ClosureHash).Distinct().Count() == 6 &&
            sources.Take(6).Where(h => h.Label != "H02").Select(h => h.DeliveredHash).Distinct().Count() == 5,
            "Mixed or reused calibration microphone sources.");
        Require(!first.Simulated || measurement.HostIdentity != HostIdentity,
            "A simulated microphone rehearsal cannot qualify this machine.");
    }
}
