#nullable enable

using System.Diagnostics;

namespace F10Recorder;

// A fresh HWND reader receives WGC SystemRelativeTime in 100 ns units.
// Historical engines only reported relative time. They can provide the
// original broad-motion proof, never the new small-region proof.
internal sealed class WindowMotion(WindowTargetSnapshot expected, long? startedQpc = null) : IDisposable
{
    readonly long? _startedQpc = startedQpc;
    internal const int Width = 160;
    internal const int Height = 90;
    internal const int FrameBytes = Width * Height * 4;
    internal const int MaximumFrames = 12;
    const int BroadFrames = 4;
    const int SmallFrames = 6;
    const int BroadChange = Width * Height / 50;
    static readonly TimeSpan s_spacing = TimeSpan.FromMilliseconds(60);
    readonly byte[] _samples = new byte[(SmallFrames - 1) * FrameBytes];
    int _count, _lastPicture;
    long _firstQpc, _lastQpc;
    TimeSpan? _nativeOrigin;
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
        if (_startedQpc is long start)
        {
            // The compositor can label a frame with its upcoming refresh.
            // Reject old frames even when their relative cadence looks live.
            TimeSpan read = Stopwatch.GetElapsedTime(0, frameQpc);
            if (acquired < Stopwatch.GetElapsedTime(0, start) ||
                acquired < read - TimeSpan.FromMilliseconds(100) || acquired > read + TimeSpan.FromMilliseconds(50))
            {
                _invalid = true;
                return false;
            }
            _nativeOrigin ??= acquired;
            acquired -= _nativeOrigin.Value;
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
        int repeat = -1;
        for (int i = 0; i < _count; i++)
        {
            var change = Compare(bgra, _samples.AsSpan(i * FrameBytes, FrameBytes));
            if (i == _lastPicture && change is Change.Same or Change.Subtle)
            {
                return false;
            }
            if (change == Change.Same)
            {
                repeat = i;
            }
            small |= change != Change.Broad;
        }
        // A small region needs a longer run of pairwise distinct pictures.
        // Four large changes retain the original fast path.
        if (small && !_startedQpc.HasValue)
        {
            return false;
        }
        _lastAccepted = acquired;
        _lastQpc = frameQpc;
        // A blinking indicator can return to the same background between
        // new readings. It establishes movement, never another distinct ID.
        if (repeat >= 0)
        {
            _lastPicture = repeat;
            return false;
        }
        _lastPicture = _count;
        _small |= small;
        if (++_count == (_small ? SmallFrames : BroadFrames))
        {
            _confirmed = true;
            return true;
        }
        bgra.CopyTo(_samples.AsSpan((_count - 1) * FrameBytes, FrameBytes));
        return false;
    }

    enum Change
    {
        Same,
        Subtle,
        Small,
        Broad
    }

    static Change Compare(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        int changed = 0;
        bool distinct = false;
        for (int p = 0; p < FrameBytes; p += 4)
        {
            int blue = Math.Abs(first[p] - second[p]);
            int green = Math.Abs(first[p + 1] - second[p + 1]);
            int red = Math.Abs(first[p + 2] - second[p + 2]);
            distinct |= (blue | green | red) != 0;
            if ((blue >= 24 || green >= 24 || red >= 24) && ++changed == BroadChange)
            {
                return Change.Broad;
            }
        }
        return changed > 0 ? Change.Small : distinct ? Change.Subtle : Change.Same;
    }

    public void Dispose()
    {
        Array.Clear(_samples);
        _invalid = true;
        _confirmed = false;
    }
}
