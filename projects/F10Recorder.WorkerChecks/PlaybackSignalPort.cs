using System.Runtime.InteropServices;
using static F10Recorder.NamedCalibrationTone;

namespace F10Recorder;

internal interface IPlaybackPacketSink
{
    void Packet(string actual, ulong position, long qpc100ns, uint flags, ReadOnlySpan<float> samples);
}

internal interface IPlaybackSignalPort : IDisposable
{
    void Observe();
    void Play();
    void Pump(IPlaybackPacketSink witness);
}

internal static class PlaybackSignalPair
{
    // Both observers must be ready before either signal starts. The host
    // supplies the clock, bounded pump cadence, cancellation and cue display.
    internal static void Run(string a, string b, Func<string, bool, IPlaybackSignalPort> open,
        PlaybackSignalWitness selected, PlaybackSignalWitness other, Func<bool> advance, CancellationToken token)
        => Run(a, b, open, () => (selected, other), advance, token);

    internal static void Run(string a, string b, Func<string, bool, IPlaybackSignalPort> open,
        Func<(IPlaybackPacketSink, IPlaybackPacketSink)> begin, Func<bool> advance, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) || a == b)
            throw new IOException("Distinct named outputs required.");
        token.ThrowIfCancellationRequested();
        using var first = open(a, false);
        using var second = open(b, true);
        token.ThrowIfCancellationRequested();
        first.Observe();
        second.Observe();
        token.ThrowIfCancellationRequested();
        var (selected, other) = begin();
        token.ThrowIfCancellationRequested();
        first.Play();
        token.ThrowIfCancellationRequested();
        second.Play();
        while (advance())
        {
            token.ThrowIfCancellationRequested();
            first.Pump(selected);
            second.Pump(other);
        }
        token.ThrowIfCancellationRequested();
    }
}

// One explicit render endpoint, two independent clients. The single take and
// audio-only diagnostic open these on the STA. Offline checks use simulated ports.
internal sealed class PlaybackSignalPort : IPlaybackSignalPort
{
    readonly bool competitor;
    readonly string observedId;
    readonly uint capacity;
    readonly float[] scratch;
    readonly ReadOnlyMemory<float> recovery;
    IAudioClient output, input;
    IAudioRenderClient writer;
    IAudioCaptureClient reader;
    int submitted;
    bool observing, playing;

    internal PlaybackSignalPort(string id, bool competitor, ReadOnlyMemory<float> recovery = default)
    {
        if (!recovery.IsEmpty && (competitor || recovery.Length != 96000))
            throw new InvalidDataException("Expected one second on the selected endpoint");
        this.recovery = recovery;
        this.competitor = competitor;
        try
        {
            output = OpenClient(id, false, out capacity, out _);
            input = OpenClient(id, true, out uint bound, out observedId);
            scratch = new float[Math.Max(capacity, bound) * 2];
            Guid iid = typeof(IAudioRenderClient).GUID;
            Check(output.GetService(ref iid, out object render));
            writer = (IAudioRenderClient)render;
            iid = typeof(IAudioCaptureClient).GUID;
            Check(input.GetService(ref iid, out object capture));
            reader = (IAudioCaptureClient)capture;
            Fill();
        }
        catch { Dispose(); throw; }
    }

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    public void Observe()
    {
        Check(input.Start());
        observing = true;
    }

    public void Play()
    {
        if (!observing || playing) throw new IOException("Observer must start before playback.");
        Check(output.Start());
        playing = true;
    }

    void Fill()
    {
        Check(output.GetCurrentPadding(out uint queued));
        if (playing && queued == 0) throw new IOException("Signal render underrun.");
        uint count = checked(capacity - queued);
        if (count == 0) return;
        int length = (int)count * 2;
        if (recovery.IsEmpty) PlaybackSignal.Fill(competitor, submitted, scratch.AsSpan(0, length));
        else FillRecovery(recovery.Span, submitted, scratch.AsSpan(0, length));
        Check(writer.GetBuffer(count, out IntPtr target));
        bool filled = false;
        try { Marshal.Copy(scratch, 0, target, length); filled = true; }
        finally { Check(writer.ReleaseBuffer(count, filled ? 0u : 2u)); }
        submitted = checked(submitted + (int)count);
    }

    internal static void FillRecovery(ReadOnlySpan<float> samples, int firstFrame, Span<float> target)
    {
        // Two hundred milliseconds of silence for the independent loopback
        // clock to stabilize. Keep the existing 2 ms packet tolerance.
        int offset = checked((firstFrame - 9600) * 2);
        target.Clear();
        int start = Math.Max(0, offset), skip = Math.Max(0, -offset);
        if (start < samples.Length && skip < target.Length)
            samples.Slice(start, Math.Min(target.Length - skip, samples.Length - start)).CopyTo(target[skip..]);
    }

    public void Pump(IPlaybackPacketSink witness)
    {
        if (!playing || submitted > 62 * PlaybackSignal.Rate) throw new IOException("Outside signal playback window.");
        Fill();
        for (int i = 0; i < 128; i++)
        {
            Check(reader.GetNextPacketSize(out uint frames));
            if (frames == 0) return;
            Check(reader.GetBuffer(out IntPtr data, out frames, out uint flags, out ulong position, out ulong time));
            try
            {
                if (frames == 0 || frames > scratch.Length / 2) throw new IOException("Unexpected loopback packet.");
                int length = (int)frames * 2;
                if ((flags & 2) == 0) Marshal.Copy(data, scratch, 0, length);
                witness.Packet(observedId, position, checked((long)time), flags, scratch.AsSpan(0, length));
            }
            finally
            {
                Array.Clear(scratch);
                Check(reader.ReleaseBuffer(frames));
            }
        }
        throw new IOException("Signal observer fell behind.");
    }

    public void Dispose()
    {
        try { if (playing) Check(output.Stop()); }
        finally
        {
            try { if (observing) Check(input.Stop()); }
            finally
            {
                playing = observing = false;
                if (scratch != null) Array.Clear(scratch);
                if (reader != null) Marshal.ReleaseComObject(reader);
                if (writer != null) Marshal.ReleaseComObject(writer);
                if (input != null) Marshal.ReleaseComObject(input);
                if (output != null) Marshal.ReleaseComObject(output);
                reader = null;
                writer = null;
                input = output = null;
            }
        }
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong qpc);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
