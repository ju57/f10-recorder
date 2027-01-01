#nullable enable
using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static readonly MicrophoneDevice s_controlledDualMic = new("controlled-mic", "Offline input", MicrophoneAccess.Available);
    static string ControlledDualHash => ReplayReferenceModel.Hash(s_controlledDualMic.Id);

    // Drive the real microphone state machine and its meter with virtual
    // normalized packets. No native input, tone output or clock waits.
    static void DualPackets(WorkerMicrophone control, int start, int blocks, int frequency, int gap = 0)
    {
        float[] mono = new float[480], output = new float[960];
        Require(control.TryAcquire(out var lease, out var id) && id == s_controlledDualMic.Id, "Virtual mic missing.");
        for (int n = 0; n < blocks; n++)
        {
            for (int i = 0; i < mono.Length; i++)
            {
                mono[i] = (float)(0.04 * Math.Sin(2 * Math.PI * frequency * (start + i) / 48000));
            }
            Array.Clear(output);
            control.Mix(output, start, mono, start, lease);
            start += mono.Length + gap;
        }
    }

    static void SimulateDualInput(string root, DualCase source)
    {
        using var input = source.Open(root);
        Require(input.Control.Attach(true), "Virtual microphone could not attach.");
        try
        {
            input.Check();
            var mixer = input.Control.SelectCalibrationMixer(true, AudioTrackLayout.Separate);
            Require((mixer == null) == source.Physical, "Unexpected calibration input route.");
            if (source.Physical)
            {
                DualPackets(input.Control, 0, 80, 0);
                DualPackets(input.Control, 38400, 6000, 997, gap: 1);
            }
            else
            {
                // Include startup, a partial-second trigger, and continued
                // capture after the cut. Exercise a nonzero first PTS.
                var transport = new AudioPacketBuffer(Stream.Null, GeneratedRate, 2, "f32le", 120, mixer, AudioTrackLayout.Separate);
                for (int frame = 0; frame < 66 * GeneratedRate; frame += 480)
                {
                    if (frame % GeneratedRate == 0)
                    {
                        CheckT01Stop(Path.GetDirectoryName(root));
                    }
                    transport.Advance(120 + frame + 480);
                }
                Require(input.Cursor == 120 + 66 * GeneratedRate && input.Observed == 66 * GeneratedRate,
                    "Generated input stopped at the cut or lost its initial timestamp.");
            }
            input.Check();
        }
        finally { input.Control.Detach(); }
        source.Finish(root);
        Require(!input.Control.TryAcquire(out _, out _)
            && RecordingProfile.Load(Path.Combine(root, "input-profile")).Settings.MicrophoneMode == "disabled",
            "A microphone grant survived the case.");
    }

    static int CheckDualController(DualLivePlan plan, string sha, string scratch, Stopwatch wall)
    {
        var p = plan.Schedule;
        var cases = new List<string>();
        void Reject(string name, Action operation)
        {
            try
            {
                operation();
            }
            catch (IOException) { cases.Add(name); return; }
            throw new IOException("Unexpected controller acceptance: " + name);
        }
        void Scenario(string name, Action<DualInput> exercise)
        {
            string root = Path.Combine(scratch, name);
            FreshPlaybackFolder(root);
            using var input = new DualInput(root, ControlledDualHash, () => [s_controlledDualMic], true);
            Require(input.Control.Attach(true), "Test microphone attachment failed.");
            try
            {
                exercise(input);
            }
            finally
            {
                if (input.Control.Attached)
                {
                    input.Control.Detach();
                }
            }
        }
        CheckDualContract(plan, p, plan.Endpoint, false, DualConsent);
        Reject("obsolete-consent", () => CheckDualContract(plan, p, plan.Endpoint, false,
            "--record-six-primary-playback-and-microphone-with-stereo-tones"));
        void ChangeSignal(int index, GeneratedSignal? replacement)
        {
            var changed = plan.Signals.ToArray();
            if (replacement == null)
            {
                Array.Clear(changed, index, 1);
            }
            else
            {
                changed[index] = replacement;
            }
            CheckDualContract(plan with
            {
                Signals = changed
            }, p, plan.Endpoint, false, DualConsent);
        }
        Reject("generated-H02", () => ChangeSignal(3, plan.Signals[3] with { Case = "H02" }));
        Reject("missing-source", () => ChangeSignal(1, null));
        Reject("swapped-source", () => ChangeSignal(2, plan.Signals[1]));
        Reject("wrong-seed", () => ChangeSignal(0, plan.Signals[0] with { Seed = 1 }));
        Reject("stale-generator", () => ChangeSignal(4, plan.Signals[4] with { Revision = "obsolete" }));
        Reject("altered-reference", () => ChangeSignal(3, plan.Signals[3] with { MonoFloatSha256 = p.Helper }));
        Reject("generator-deadline", () => FillSignal(new float[1], ReplayCalibrationCatalog.HybridFrameLimit, 1));
        Reject("missing-consent", () => CheckDualContract(plan, p, plan.Endpoint, false, null));
        Reject("playback-only-consent", () => CheckDualContract(plan, p, plan.Endpoint, false, StereoConsent));
        Reject("offline-schedule", () => CheckDualContract(plan, p with { Revision = DualPlanRevision }, plan.Endpoint, false, DualConsent));
        Reject("old-chirp", () => CheckDualContract(plan, p with { Fixture = NamedCalibrationTone.Recipe }, plan.Endpoint, false, DualConsent));
        Reject("other-render", () => CheckDualContract(plan, p, plan.Endpoint with { Id = "other" }, false, DualConsent));
        Reject("missing-input", () => SelectMic([], ControlledDualHash));
        Reject("same-name-other-input", () => SelectMic([s_controlledDualMic with { Id = "other" }], ControlledDualHash));
        Reject("denied", () => SelectMic([s_controlledDualMic with { Access = MicrophoneAccess.Denied }], ControlledDualHash));
        string handoff = Path.Combine(scratch, "handoff");
        FreshPlaybackFolder(handoff);
        CheckT01Handoff(handoff, audio: true, microphone: true, hybridCase: "H02");
        string generated = Path.Combine(scratch, "generated-handoff");
        FreshPlaybackFolder(generated);
        CheckT01Handoff(generated, audio: true, microphone: true, hybridCase: "T01");
        File.WriteAllText(Path.Combine(handoff, "stop.request"), "Escape");
        Reject("operator-stop", () => CheckT01Stop(handoff));
        void Tone(string name, string recipe, int underruns = 0, int frames = 60 * 48000)
        {
            string root = Path.Combine(scratch, name);
            FreshPlaybackFolder(root);
            Write(Path.Combine(root, "named-tone.json"), new
            {
                Recipe = recipe,
                EndpointHash = plan.Endpoint.IdHash,
                Frames = frames,
                Queued = 0,
                Underruns = underruns,
                Stopped = true
            });
            NamedCalibrationTone.VerifyClosure(root, plan.Endpoint.Id, stereoMarkers: true);
        }
        Tone("complete", NamedCalibrationTone.StereoRecipe);
        Reject("chirp-closure", () => Tone("chirp", NamedCalibrationTone.Recipe));
        Reject("underflow", () => Tone("underflow", NamedCalibrationTone.StereoRecipe, underruns: 1));
        Reject("short-render", () => Tone("short-render", NamedCalibrationTone.StereoRecipe, frames: 60 * 48000 - 1));
        Scenario("wrong-tone", input =>
        {
            input.Check();
            DualPackets(input.Control, 0, 160, 660);
            Reject("startup-timeout", () => input.Check(Stopwatch.GetTimestamp() + 6 * Stopwatch.Frequency));
            input.Control.Detach();
            Reject("no-stable-window", input.Finish);
        });
        Scenario("interrupted", input =>
        {
            DualPackets(input.Control, 0, 80, 997);
            input.Check();
            Reject("stalled-input", () => input.Check(Stopwatch.GetTimestamp() + 4 * Stopwatch.Frequency));
            DualPackets(input.Control, 38400, 320, 0);
            Reject("sustained-loss", () => input.Check());
        });
        Scenario("gapped", input =>
        {
            DualPackets(input.Control, 0, 80, 997);
            input.Check();
            DualPackets(input.Control, 38401, 330, 0, gap: 1);
            Reject("gapped-silence", () => input.Check());
        });
        Scenario("incomplete", input =>
        {
            DualPackets(input.Control, 0, 80, 997);
            input.Control.Detach();
            Reject("short-input", input.Finish);
        });
        Scenario("revoked", input =>
        {
            var control = input.Control;
            control.Lost(control.State.Revision, s_controlledDualMic.Id, MicrophoneAccess.Denied, "controlled");
            Reject("permission-revoked", () => input.Check());
        });
        Scenario("shutdown", input =>
        {
            DualPackets(input.Control, 0, 6000, 997);
            Reject("still-attached", input.Finish);
        });
        var simulated = p with
        {
            Root = Path.Combine(scratch, "controlled"),
            Host = ReplayCalibrationCatalogChecks.ControlledHost
        };
        var fixture = ReplayCalibrationCatalogChecks.SeparateFixtureReceipt(scratch, p.Key, p.DisplayOutput);
        int result = RunPlaybackBatch(simulated, plan, sha, null, wall, fixture, plan.Endpoint);
        if (result != 0)
        {
            return result;
        }
        string folder = Path.Combine(simulated.Root, "private-readback");
        Require(ReplayCalibrationCatalog.LoadPlaybackFrom(folder, p.Key, simulated.Host).Model?.Scope == plan.Endpoint.Scope
            && ReplayCalibrationCatalog.LoadPlaybackFrom(folder, p.Key, p.Host).Model == null && !Path.Exists(p.Root),
            "Rehearsal receipt isolation failed.");
        CheckHybridProofs(plan, sha, simulated, fixture, Reject);
        string proof = Path.Combine(scratch, "controller-check.json");
        Write(proof, new DualCheck(sha, p.Helper, plan.InputHash, plan.Endpoint.IdHash,
            HashFile(Path.Combine(simulated.Root, "result.json")), HashFile(Path.Combine(simulated.Root, "controlled.json")), false));
        string hash = HashFile(proof);
        VerifyDualCheck(plan, sha, proof, hash);
        Reject("wrong-proof-binding", () => VerifyDualCheck(plan with { InputHash = "other" }, sha, proof, hash));
        Write(Path.Combine(scratch, "negative-controls.json"), new
        {
            cases,
            capture = false,
            playback = false
        });
        Console.WriteLine($"Passed {cases.Count} rejection checks, five generated inputs and simulated H02. No recording. Check SHA256 {hash}");
        return 0;
    }
}
