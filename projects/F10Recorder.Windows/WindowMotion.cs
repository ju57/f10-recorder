#nullable enable

using System.Diagnostics;

namespace F10Recorder;

// A noisy counter or a single late frame cannot release a stalled window.
internal sealed class WindowMotion(WindowTargetSnapshot expected) : IDisposable
{
    internal const int Width = 160;
    internal const int Height = 90;
    internal const int FrameBytes = Width * Height * 4;
    internal const int RequiredFrames = 4;
    internal const int MaximumFrames = 12;
    const int MinimumChangedPixels = Width * Height / 50;
    readonly byte[] _samples = new byte[(RequiredFrames - 1) * FrameBytes];
    int _count;
    long _first, _last;

    internal bool Confirmed(WindowTargetSnapshot target, long now) =>
        _count == RequiredFrames && now >= _last && Stopwatch.GetElapsedTime(_last, now) <= TimeSpan.FromSeconds(1)
        && ScreenshotCapture.SameTarget(expected, target);

    internal bool Observe(ReadOnlySpan<byte> bgra, long tick)
    {
        if (bgra.Length != FrameBytes)
        {
            throw new InvalidDataException("A recovery picture was incomplete.");
        }
        if (_count != 0 && (tick < _last || Stopwatch.GetElapsedTime(_first, tick) > TimeSpan.FromSeconds(1)))
        {
            _count = 0;
        }
        if (_count == RequiredFrames || (_count != 0 &&
            Stopwatch.GetElapsedTime(_last, tick) < TimeSpan.FromMilliseconds(60)))
        {
            return false;
        }
        for (int i = 0; i < _count; i++)
        {
            if (!Changed(bgra, _samples.AsSpan(i * FrameBytes, FrameBytes)))
            {
                return false;
            }
        }
        if (_count == 0)
        {
            _first = tick;
        }
        _last = tick;
        if (++_count == RequiredFrames)
        {
            return true;
        }
        bgra.CopyTo(_samples.AsSpan((_count - 1) * FrameBytes, FrameBytes));
        return false;
    }

    static bool Changed(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        int changed = 0;
        for (int p = 0; p < FrameBytes; p += 4)
        {
            if (Math.Abs(first[p] - second[p]) >= 24 || Math.Abs(first[p + 1] - second[p + 1]) >= 24 ||
                Math.Abs(first[p + 2] - second[p + 2]) >= 24)
            {
                if (++changed == MinimumChangedPixels)
                {
                    return true;
                }
            }
        }
        return false;
    }

    public void Dispose()
    {
        Array.Clear(_samples);
        _count = 0;
    }
}
