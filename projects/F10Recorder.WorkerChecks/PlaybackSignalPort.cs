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
        {
            throw new IOException("Distinct named outputs required.");
        }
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
    readonly bool _competitor;
    readonly string _observedId;
    readonly uint _capacity;
    readonly float[] _scratch;
    readonly ReadOnlyMemory<float> _recovery;
    IAudioClient _output, _input;
    IAudioRenderClient _writer;
    IAudioCaptureClient _reader;
    int _submitted;
    bool _observing, _playing;

    internal PlaybackSignalPort(string id, bool competitor, ReadOnlyMemory<float> recovery = default)
    {
        if (!recovery.IsEmpty && (competitor || recovery.Length != 96000))
        {
            throw new InvalidDataException("Expected one second on the selected endpoint");
        }
        this._recovery = recovery;
        this._competitor = competitor;
        try
        {
            _output = OpenClient(id, false, out _capacity, out _);
            _input = OpenClient(id, true, out uint bound, out _observedId);
            _scratch = new float[Math.Max(_capacity, bound) * 2];
            Guid iid = typeof(IAudioRenderClient).GUID;
            Check(_output.GetService(ref iid, out object render));
            _writer = (IAudioRenderClient)render;
            iid = typeof(IAudioCaptureClient).GUID;
            Check(_input.GetService(ref iid, out object capture));
            _reader = (IAudioCaptureClient)capture;
            Fill();
        }
        catch { Dispose(); throw; }
    }

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    public void Observe()
    {
        Check(_input.Start());
        _observing = true;
    }

    public void Play()
    {
        if (!_observing || _playing)
        {
            throw new IOException("Observer must start before playback.");
        }
        Check(_output.Start());
        _playing = true;
    }

    void Fill()
    {
        Check(_output.GetCurrentPadding(out uint queued));
        if (_playing && queued == 0)
        {
            throw new IOException("Signal render underrun.");
        }
        uint count = checked(_capacity - queued);
        if (count == 0)
        {
            return;
        }
        int length = (int)count * 2;
        if (_recovery.IsEmpty)
        {
            PlaybackSignal.Fill(_competitor, _submitted, _scratch.AsSpan(0, length));
        }
        else
        {
            FillRecovery(_recovery.Span, _submitted, _scratch.AsSpan(0, length));
        }
        Check(_writer.GetBuffer(count, out IntPtr target));
        bool filled = false;
        try { Marshal.Copy(_scratch, 0, target, length); filled = true; }
        finally { Check(_writer.ReleaseBuffer(count, filled ? 0u : 2u)); }
        _submitted = checked(_submitted + (int)count);
    }

    internal static void FillRecovery(ReadOnlySpan<float> samples, int firstFrame, Span<float> target)
    {
        // Two hundred milliseconds of silence for the independent loopback
        // clock to stabilize. Keep the existing 2 ms packet tolerance.
        int offset = checked((firstFrame - 9600) * 2);
        target.Clear();
        int start = Math.Max(0, offset), skip = Math.Max(0, -offset);
        if (start < samples.Length && skip < target.Length)
        {
            samples.Slice(start, Math.Min(target.Length - skip, samples.Length - start)).CopyTo(target[skip..]);
        }
    }

    public void Pump(IPlaybackPacketSink witness)
    {
        if (!_playing || _submitted > 62 * PlaybackSignal.Rate)
        {
            throw new IOException("Outside signal playback window.");
        }
        Fill();
        for (int i = 0; i < 128; i++)
        {
            Check(_reader.GetNextPacketSize(out uint frames));
            if (frames == 0)
            {
                return;
            }
            Check(_reader.GetBuffer(out IntPtr data, out frames, out uint flags, out ulong position, out ulong time));
            try
            {
                if (frames == 0 || frames > _scratch.Length / 2)
                {
                    throw new IOException("Unexpected loopback packet.");
                }
                int length = (int)frames * 2;
                if ((flags & 2) == 0)
                {
                    Marshal.Copy(data, _scratch, 0, length);
                }
                witness.Packet(_observedId, position, checked((long)time), flags, _scratch.AsSpan(0, length));
            }
            finally
            {
                Array.Clear(_scratch);
                Check(_reader.ReleaseBuffer(frames));
            }
        }
        throw new IOException("Signal observer fell behind.");
    }

    public void Dispose()
    {
        try
        {
            if (_playing)
            {
                Check(_output.Stop());
            }
        }
        finally
        {
            try
            {
                if (_observing)
                {
                    Check(_input.Stop());
                }
            }
            finally
            {
                _playing = _observing = false;
                if (_scratch != null)
                {
                    Array.Clear(_scratch);
                }
                if (_reader != null)
                {
                    Marshal.ReleaseComObject(_reader);
                }
                if (_writer != null)
                {
                    Marshal.ReleaseComObject(_writer);
                }
                if (_input != null)
                {
                    Marshal.ReleaseComObject(_input);
                }
                if (_output != null)
                {
                    Marshal.ReleaseComObject(_output);
                }
                _reader = null;
                _writer = null;
                _input = _output = null;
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
