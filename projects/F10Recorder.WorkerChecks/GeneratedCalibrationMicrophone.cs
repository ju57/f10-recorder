#nullable enable
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Private to calibration. A fixture is never an endpoint
    // identity, a microphone permission or a measured calibration source.
    const string GeneratedRevision = ReplayCalibrationCatalog.GeneratorRevision;
    const int GeneratedRate = ReferenceToneWindow.Rate, GeneratedFrames = 60 * GeneratedRate;
    sealed record GeneratedSignal(string Case, string Revision, uint Seed, int Frames, string MonoFloatSha256);

    static void RequireGeneratedBytes(string leasedPath, string expected) =>
        Require(HashFile(leasedPath) == expected, "Generated PCM changed before the input lease was acquired.");

    static uint SignalSeed(string label) => ReplayCalibrationCatalog.HybridSignal(label).Seed;

    // Absolute position keeps the acoustic marker and noise independent of
    // callback size, overlap trimming and gaps in the playback clock.
    static void FillSignal(Span<float> samples, long start, uint seed)
    {
        Require(start >= 0 && start <= ReplayCalibrationCatalog.HybridFrameLimit - samples.Length,
            "Outside the bounded calibration acquisition.");
        for (int i = 0; i < samples.Length; i++)
        {
            long frame = start + i;
            double time = frame / (double)GeneratedRate;
            double marker = Math.Sin(Math.Tau * 997 * (frame % GeneratedRate) / GeneratedRate);
            uint bits = unchecked((uint)frame + seed);
            bits = unchecked((bits ^ (bits >> 16)) * 0x7feb352d);
            bits = unchecked((bits ^ (bits >> 15)) * 0x846ca68b);
            double noise = 2 * ((bits ^ (bits >> 16)) / (double)uint.MaxValue) - 1;
            double envelope = .5 + .5 * Math.Sin(Math.Tau * 3.7 * time);
            samples[i] = (float)(.045 * marker + envelope * (.032 * noise + .018 * Math.Sin(Math.Tau * 1994 * time)));
        }
    }

    // Commit the expected mono samples before any rehearsal or encoding.
    static GeneratedSignal ExpectedSignal(string label)
    {
        uint seed = SignalSeed(label);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var second = new float[GeneratedRate];
        for (int at = 0; at < GeneratedFrames; at += second.Length)
        {
            FillSignal(second, at, seed);
            hash.AppendData(MemoryMarshal.AsBytes(second.AsSpan()));
        }
        string digest = Convert.ToHexString(hash.GetHashAndReset());
        Require(digest == ReplayCalibrationCatalog.HybridSignal(label).Hash, "Reference generator changed.");
        return new(label, GeneratedRevision, seed, GeneratedFrames, digest);
    }

    sealed class GeneratedMixer(WorkerMicrophone control, uint seed, IncrementalHash observed)
    {
        readonly float[] _mono = new float[4800];
        internal long Cursor
        {
            get; private set;
        }
        internal long Frames
        {
            get; private set;
        }

        internal void Mix(byte[] data, int offset, int count, long start)
        {
            Require(start >= 0 && count > 0 && count % 8 == 0 &&
                start <= ReplayCalibrationCatalog.HybridFrameLimit - count / 8, "Invalid virtual microphone block.");
            var stereo = MemoryMarshal.Cast<byte, float>(data.AsSpan(offset, count));
            int overlap = (int)Math.Clamp(Cursor - start, 0, stereo.Length / 2);
            start += overlap;
            stereo = stereo[(2 * overlap)..];
            while (!stereo.IsEmpty)
            {
                int n = Math.Min(stereo.Length / 2, _mono.Length);
                var input = _mono.AsSpan(0, n);
                FillSignal(input, start, seed);
                Require(control.TryAcquire(out var lease, out var id) && id == s_controlledDualMic.Id,
                    "Expected the offline virtual microphone.");
                control.Mix(stereo[..(2 * n)], start, input, start, lease);
                for (int i = 0; i < n; i++)
                {
                    Require(stereo[2 * i] == input[i] && stereo[2 * i + 1] == input[i], "Virtual microphone mix changed.");
                }
                observed.AppendData(MemoryMarshal.AsBytes(input));
                Frames += n;
                Cursor = start += n;
                stereo = stereo[(2 * n)..];
            }
        }
    }

    static void WriteDualSignal(string root, Stream output, GeneratedSignal signal, Action check)
    {
        const int frames = 480, stride = 8;
        var stereo = NamedCalibrationTone.StereoMarkers();
        var packet = new byte[frames * stride];
        using var input = new DualInput(root, ControlledDualHash, () => [s_controlledDualMic], true, signal);
        Require(input.Control.Attach(true), "Virtual microphone could not attach.");
        try
        {
            var mixer = input.Control.SelectCalibrationMixer(true, AudioTrackLayout.Separate);
            var transport = new AudioPacketBuffer(output, GeneratedRate, 2, "f32le", 0, mixer, AudioTrackLayout.Separate);
            for (int start = 0; start < GeneratedFrames; start += frames)
            {
                if (start % GeneratedRate == 0)
                {
                    check();
                    input.Check();
                }
                var system = MemoryMarshal.AsBytes(stereo.AsSpan(start % GeneratedRate * 2, frames * 2));
                system.CopyTo(packet);
                transport.Add(packet, (ulong)start, start, 0, true);
                transport.Advance(start + frames);
                Require(packet.AsSpan().SequenceEqual(system), "Generated input changed playback.");
            }
        }
        finally { input.Control.Detach(); }
        input.Finish();
        Require(input.Cursor == GeneratedFrames && input.Observed == signal.Frames &&
            input.GeneratedHash == signal.MonoFloatSha256 &&
            !input.Control.TryAcquire(out _, out _) &&
            RecordingProfile.Load(Path.Combine(root, "input-profile")).Settings.MicrophoneMode == "disabled",
            "Generated signal or private microphone closure differed from plan.");
    }
}
