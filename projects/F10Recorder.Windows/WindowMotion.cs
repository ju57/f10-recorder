#nullable enable

using System.Diagnostics;

namespace F10Recorder;

// One fresh gfxcapture process per attempt. Its input PTS starts at zero
// and measures WGC SystemRelativeTime relative to the first acquisition.
internal sealed class WindowMotion(WindowTargetSnapshot expected) : IDisposable
{
    internal const int Width = 160;
    internal const int Height = 90;
    internal const int FrameBytes = Width * Height * 4;
    internal const int MaximumFrames = 12;
    const int BroadFrames = 4;
    const int SmallFrames = 6;
    const int BroadChange = Width * Height / 50;
    static readonly TimeSpan s_spacing = TimeSpan.FromMilliseconds(60);
    readonly byte[] _samples = new byte[(SmallFrames - 1) * FrameBytes];
    int _count;
    long _firstQpc, _lastQpc;
    TimeSpan? _previousInput;
    TimeSpan _lastAccepted;
    bool _small, _confirmed, _invalid;

    internal bool Confirmed(WindowTargetSnapshot target, long nowQpc) =>
        _confirmed && nowQpc >= _lastQpc && Stopwatch.GetElapsedTime(_lastQpc, nowQpc) <= TimeSpan.FromSeconds(1)
        && ScreenshotCapture.SameTarget(expected, target);

    internal bool Observe(ReadOnlySpan<byte> bgra, long frameQpc, TimeSpan acquired)
    {
        if (bgra.Length != FrameBytes)
        {
            throw new InvalidDataException("A recovery picture was incomplete.");
        }
        if (_invalid || _confirmed)
        {
            return false;
        }
        if (_count == 0)
        {
            _firstQpc = frameQpc;
        }
        // Never let a queued burst, a replayed timestamp or a clock reset
        // seed a second sequence inside the same observation.
        var elapsed = Stopwatch.GetElapsedTime(_firstQpc, frameQpc);
        if ((_previousInput.HasValue ? acquired <= _previousInput.Value : acquired != TimeSpan.Zero) ||
            acquired > TimeSpan.FromSeconds(1) || elapsed > TimeSpan.FromSeconds(1) ||
            frameQpc < _lastQpc || (elapsed - acquired).Duration() > TimeSpan.FromMilliseconds(100))
        {
            _invalid = true;
            return false;
        }
        _previousInput = acquired;
        if (_count != 0 && (acquired - _lastAccepted < s_spacing ||
            Stopwatch.GetElapsedTime(_lastQpc, frameQpc) < s_spacing))
        {
            return false;
        }
        bool small = false;
        for (int i = 0; i < _count; i++)
        {
            int changes = CountChanges(bgra, _samples.AsSpan(i * FrameBytes, FrameBytes));
            if (changes == 0)
            {
                return false;
            }
            small |= changes < BroadChange;
        }
        // A small region needs a longer run of pairwise distinct pictures.
        // Four large changes retain the original fast path.
        _small |= small;
        _lastAccepted = acquired;
        _lastQpc = frameQpc;
        if (++_count == (_small ? SmallFrames : BroadFrames))
        {
            _confirmed = true;
            return true;
        }
        bgra.CopyTo(_samples.AsSpan((_count - 1) * FrameBytes, FrameBytes));
        return false;
    }

    static int CountChanges(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        int changed = 0;
        for (int p = 0; p < FrameBytes; p += 4)
        {
            if (Math.Abs(first[p] - second[p]) >= 24 || Math.Abs(first[p + 1] - second[p + 1]) >= 24 ||
                Math.Abs(first[p + 2] - second[p + 2]) >= 24)
            {
                if (++changed == BroadChange)
                {
                    break;
                }
            }
        }
        return changed;
    }

    public void Dispose()
    {
        Array.Clear(_samples);
        _invalid = true;
        _confirmed = false;
    }
}
