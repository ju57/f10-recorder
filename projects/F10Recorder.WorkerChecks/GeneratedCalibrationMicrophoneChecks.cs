#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void RequireGeneratedMinute(PlaybackPlan plan, GeneratedSignal? signal)
    {
        Require(plan.Revision == DualPlanRevision && plan.Fixture == DualFixture && !plan.CaptureAuthorized
            && plan.Key is { Minutes: 1, TrackLayout: AudioTrackLayout.Separate, Audio: true }
            && signal?.Case == "T01" && signal == ExpectedSignal("T01"),
            "Expected the offline T01 signal and schedule.");
    }

    static void CheckGeneratedSignals(DualPlan plan, string digest, string scratch, Action<Action> refuse)
    {
        var clock = Stopwatch.StartNew();
        var p = plan.Schedule;
        var first = plan.Signals.First();
        RequireGeneratedMinute(p, first);
        refuse(() => RequireGeneratedMinute(p with { Fixture = DualLiveFixture }, first));
        refuse(() => RequireGeneratedMinute(p with { CaptureAuthorized = true }, first));
        refuse(() => RequireGeneratedMinute(p, null));
        refuse(() => RequireGeneratedMinute(p, first with { Revision = "physical" }));
        refuse(() => RequireGeneratedMinute(p, first with { Seed = first.Seed + 1 }));
        refuse(() => RequireGeneratedMinute(p, first with { Frames = first.Frames - 1 }));
        refuse(() => RequireGeneratedMinute(p, first with { MonoFloatSha256 = plan.Signals[1].MonoFloatSha256 }));
        refuse(() => RequireGeneratedMinute(p, plan.Signals[1]));
        refuse(() => SignalSeed("H02"));
        refuse(() => SignalSeed("other"));
        Require(plan.Signals.Select(s => s.Case).SequenceEqual(["T01", "T02", "T03", "H01", "H03"])
            && plan.Signals.Select(s => s.MonoFloatSha256).Distinct().Count() == 5,
            "Repeated generated signal or incorrect hold-out.");
        string root = Path.Combine(scratch, "signals");
        FreshPlaybackFolder(root);
        string changed = Path.Combine(root, "substitution.bin");
        File.WriteAllBytes(changed, [1, 2, 3]);
        string initial = HashFile(changed);
        File.WriteAllBytes(changed, [1, 2, 4]);
        using (var lease = new ReplayDecodeLease(changed))
        {
            RequireGeneratedBytes(changed, HashFile(changed));
            refuse(() => RequireGeneratedBytes(changed, initial));
        }
        foreach (var signal in plan.Signals)
        {
            string cell = Path.Combine(root, signal.Case);
            FreshPlaybackFolder(cell);
            WriteDualSignal(cell, Stream.Null, signal, () =>
                Require(clock.Elapsed.TotalSeconds < 30, "Generated microphone checks timed out."));
        }
        CheckGeneratedClock(root, first.Seed);
        Write(Path.Combine(root, "signals.json"), new
        {
            digest,
            p.Helper,
            p.Fixture,
            plan.Signals,
            synthetic = true,
            qualified = false,
            physicalCaseSkipped = "H02",
            overlapAndGapChecked = true
        });
    }

    static void CheckGeneratedClock(string root, uint seed)
    {
        string cell = Path.Combine(root, "clock");
        FreshPlaybackFolder(cell);
        using var input = new DualInput(cell, ControlledDualHash, () => [s_controlledDualMic], true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var mixer = new GeneratedMixer(input.Control, seed, hash);
        Require(input.Control.Attach(true), "Clock control could not attach.");
        try
        {
            var expected = new float[6030];
            FillSignal(expected, 0, seed);
            void Packet(int start, int count, int overlap)
            {
                var bytes = new byte[count * 8];
                mixer.Mix(bytes, 0, bytes.Length, start);
                var actual = MemoryMarshal.Cast<byte, float>(bytes);
                for (int i = 0; i < count; i++)
                {
                    float sample = i < overlap ? 0 : expected[start + i];
                    Require(actual[2 * i] == sample && actual[2 * i + 1] == sample, "Generated microphone clock changed.");
                }
            }
            Packet(0, 5100, 0);
            Packet(5000, 50, 50);
            Packet(5090, 410, 10);
            Packet(5510, 520, 0);
            Require(mixer.Cursor == 6030 && mixer.Frames == 6020, "Generated microphone reused or invented samples.");
        }
        finally { input.Control.Detach(); }
    }
}
