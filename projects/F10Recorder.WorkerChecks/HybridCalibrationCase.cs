#nullable enable
namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // One instance per admitted acquisition. Generated input and native
    // input are mutually exclusive. Never recover one by opening the other.
    sealed class DualCase(DualLivePlan plan, string label, string planHash, bool simulated)
    {
        readonly GeneratedSignal? signal = SignalFor(plan, label);
        internal bool Physical => signal == null;
        DualInput? input;
        HybridSource? closed;

        internal DualInput Open(string root)
        {
            Require(input == null, "A microphone case cannot reopen.");
            input = Physical && !simulated
                ? new DualInput(root, plan.InputHash, LoopbackAudio.MicrophoneDevices, false)
                : new DualInput(root, ControlledDualHash, () => [s_controlledDualMic], simulated, signal);
            return input;
        }

        internal void Finish(string root)
        {
            Require(input != null && closed == null, "Missing or repeated microphone closure.");
            input.Finish();
            string digest = HashFile(Path.Combine(root, "dual-input.json"));
            Require(digest == input.ClosureHash && (input.GeneratedHash != null) == !Physical,
                "Microphone closure or source changed.");
            closed = new(label, Physical ? ReplayCalibrationCatalog.PhysicalMarker : GeneratedRevision,
                planHash, plan.Schedule.Helper, null, Physical ? plan.InputHash : null,
                Physical ? input.VerifiedInputHash : null, signal?.Seed ?? 0,
                signal?.MonoFloatSha256, input.GeneratedHash, input.Observed, input.Cursor, digest, simulated);
        }

        internal PlaybackOutput Bind(PlaybackOutput output)
        {
            Require(closed != null && output.Sample.Label == label && output.Separate is
            { Revision: ReplayCalibrationCatalog.SeparateRevision, Hybrid: null },
                "Missing microphone closure or wrong calibration output.");
            ReplayCalibrationCatalog.RequireSeparateOutput(output.Sample, output.Inventory, output.Separate);
            var proof = output.Separate with
            {
                Revision = ReplayCalibrationCatalog.HybridProofRevision,
                Hybrid = closed with
                {
                    Acquisition = output.Sample.AcquisitionIdentity
                },
                Digest = null
            };
            return output with
            {
                Sample = output.Sample with
                {
                    HybridHash = ReplayReferenceModel.Hash(proof.Hybrid)
                },
                Separate = proof with
                {
                    Digest = ReplayReferenceModel.Hash(proof)
                }
            };
        }
    }

    static GeneratedSignal? SignalFor(DualLivePlan plan, string label)
    {
        Require(plan.Signals is { Length: 5 } && plan.Signals.All(s => s != null) &&
            plan.Signals.Select(s => s.Case).SequenceEqual(["T01", "T02", "T03", "H01", "H03"]),
            "Wrong hybrid source order or physical hold-out.");
        if (label == "H02")
            return null;
        var expected = ReplayCalibrationCatalog.HybridSignal(label);
        var signal = plan.Signals.Single(s => s.Case == label);
        Require(signal == new GeneratedSignal(label, GeneratedRevision, expected.Seed, GeneratedFrames, expected.Hash),
            "Generated microphone recipe mismatch.");
        return signal;
    }
}
