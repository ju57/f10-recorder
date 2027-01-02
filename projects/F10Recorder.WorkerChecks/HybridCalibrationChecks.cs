#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void CheckHybridProofs(DualLivePlan plan, string sha, PlaybackPlan schedule, ReplayPlaybackReceipt fixture,
        Action<string, Action> reject)
    {
        string path = Path.Combine(schedule.Root, "controlled.json");
        var data = ReplayCalibrationCatalog.ReadEvidence<PlaybackEvidence>(File.ReadAllBytes(path));
        var samples = data.Packet.Concat(data.Exact).ToArray();
        for (int i = 0; i < samples.Length; i++)
        {
            var source = samples[i].Separate.Hybrid;
            string label = s_order[i % 6];
            Require(source is { Simulated: true } && source.PlanHash == sha && source.HelperHash == schedule.Helper &&
                source.Label == label && source.ClosureHash == HashFile(Path.Combine(schedule.Root, label, "dual-input.json")) &&
                (label == "H02" ? source.InputHash == plan.InputHash && source.ObservedInputHash == ControlledDualHash :
                    source.Frames == 66 * GeneratedRate && source.InputHash == null),
                "Missing, mislabeled or unbound rehearsal closure.");
        }
        void Review(PlaybackEvidence changed)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(changed);
            ReviewSeparateEvidence(bytes, ReplayCalibrationCatalog.ByteHash(bytes), schedule.Host);
        }
        Review(data);
        PlaybackOutput[] ExcessGrowth(PlaybackOutput[] lane) => lane.Select(o => o.Sample.Label != "H02" ? o :
            o with
            {
                Sample = o.Sample with
                {
                    CapturePollGrowthBytes = data.Frozen.CaptureHeadroom.PollGrowthBytes + 1
                }
            }).ToArray();
        reject("H02-above-frozen-growth", () => Review(data with
        {
            Packet = ExcessGrowth(data.Packet),
            Exact = ExcessGrowth(data.Exact)
        }));
        // Replace every proof with its original valid decoder sidecar.
        // The source measurements and T03 freeze must prevent a downgrade.
        PlaybackOutput[] Strip(PlaybackOutput[] lane, int offset) =>
            lane.Select((o, i) => o with { Separate = fixture.Separate.Proofs[i + offset] }).ToArray();
        var legacy = data with
        {
            Packet = Strip(data.Packet, 0),
            Exact = Strip(data.Exact, 6)
        };
        reject("v3-proof-downgrade", () => Review(legacy));
        reject("v3-output-downgrade", () => Review(legacy with
        {
            Packet = legacy.Packet.Select(o => o with { Sample = o.Sample with { HybridHash = null } }).ToArray(),
            Exact = legacy.Exact.Select(o => o with { Sample = o.Sample with { HybridHash = null } }).ToArray()
        }));
        var h02 = data.Packet[3];
        var t01 = data.Packet[0];
        void Validate(PlaybackOutput output, HybridSource source)
        {
            var proof = output.Separate with
            {
                Hybrid = source,
                Digest = null
            };
            ReplayCalibrationCatalog.RequireSeparateOutput(
                output.Sample with
                {
                    HybridHash = ReplayReferenceModel.Hash(source)
                }, output.Inventory,
                proof with
                {
                    Digest = ReplayReferenceModel.Hash(proof)
                });
        }
        var physical = h02.Separate.Hybrid ?? throw new IOException("Missing physical proof.");
        var generated = t01.Separate.Hybrid ?? throw new IOException("Missing generated proof.");
        reject("wrong-acquisition", () => Validate(h02, physical with { Acquisition = generated.Acquisition }));
        reject("generated-as-physical", () => Validate(h02, generated with { Label = "H02", Acquisition = physical.Acquisition }));
        reject("virtual-as-selected", () => Validate(h02, physical with { Simulated = false }));
        reject("late-cut", () => Validate(t01 with { Sample = t01.Sample with { OutputEnd = 67 } }, generated));
        reject("truncated-delivery", () => Validate(t01, generated with { Frames = GeneratedFrames - 1 }));
        reject("missing-closure", () => Validate(t01, generated with { ClosureHash = null }));
        reject("wrong-generator-reference", () => Validate(t01, generated with { ReferenceHash = generated.DeliveredHash }));
    }
}
