using System.Diagnostics;
using System.Drawing;
using Phase = F10Recorder.PlaybackRecoveryController.Phase;

namespace F10Recorder;

// A separate owner pumps the numbered surface. The polling thread may only
// acknowledge a phase after a new, checked frame has completed.
internal sealed class PlaybackRecoveryStimulus
{
    internal sealed class Focus(nint owned)
    {
        volatile bool _ready, _failed;
        long _last = -1;
        internal bool Observe(long milliseconds, nint window, nint foreground, bool visibleAndUncovered)
        {
            if (_failed || owned == 0 || window != owned || milliseconds < 0 || milliseconds < _last
                || (!_ready && milliseconds >= 8000) || (_ready && (!visibleAndUncovered || foreground != owned)))
            {
                _failed = true;
                throw new InvalidDataException("Recovery surface unavailable");
            }
            _last = milliseconds;
            return _ready = visibleAndUncovered && foreground == owned;
        }

        // Latch deactivation even if focus returns between frames.
        internal void Deactivated()
        {
            if (_ready)
            {
                _failed = true;
            }
        }
        internal bool Active => _ready && !_failed;
    }

    internal static string Instruction(Phase phase) => phase switch
    {
        Phase.Baseline => "Keep the headset connected",
        Phase.Disconnect => "Unplug the headset USB receiver now",
        Phase.Hold => "Leave the receiver unplugged",
        Phase.Reconnect => "Plug the same receiver back in now",
        Phase.Restored => "Keep the receiver connected",
        _ => throw new InvalidDataException("Unknown instruction")
    };

    // Same 192 x 64 counter and complement as tests/playback_recovery.py.
    internal static void Draw(Graphics g, Font font, int frame, Phase phase)
    {
        if ((uint)frame >= 4096)
        {
            throw new InvalidDataException("Picture counter exhausted");
        }
        g.Clear(Color.Black);
        using var high = new SolidBrush(Color.FromArgb(224, 224, 224));
        using var low = new SolidBrush(Color.FromArgb(32, 32, 32));
        for (int bit = 0; bit < 12; bit++)
        {
            bool set = (frame & (1 << bit)) != 0;
            g.FillRectangle(set ? high : low, bit * 16, 0, 16, 32);
            g.FillRectangle(set ? low : high, bit * 16, 32, 16, 32);
        }
        g.DrawString(Instruction(phase), font, Brushes.White, 24, 84);
    }

    internal readonly record struct Playback(string Endpoint, int Frames, bool Closed);
    internal delegate Playback Output(string endpoint, Phase phase, ReadOnlyMemory<float> samples, CancellationToken token);
    readonly Output _output;
    readonly Focus _focus;
    readonly string _endpoint;
    readonly object _sync = new();
    Phase _requested, _shown;
    int _next, _cues;
    long _last;
    TaskCompletionSource<int> _pending;
    CancellationToken _instruction;
    bool _failed, _playing;

    internal PlaybackRecoveryStimulus(string endpoint, nint window, Output output)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || output == null)
        {
            throw new ArgumentException("Missing named output");
        }
        this._endpoint = endpoint;
        _focus = new(window);
        this._output = output;
    }

    internal void Deactivated() => _focus.Deactivated();

    // Called at the last possible point before a prepared picture becomes
    // visible. The monitor may have withdrawn a prompt while it was drawn.
    internal void BeforePresent(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        lock (_sync)
        {
            Require(true);
            if (_pending != null)
            {
                _instruction.ThrowIfCancellationRequested();
            }
        }
    }

    void Require(bool good)
    {
        if (!_failed && _focus.Active && good)
        {
            return;
        }
        _failed = true;
        throw new InvalidDataException("Invalid recovery stimulus sequence");
    }

    void Fresh() => Require(_last > 0 && Stopwatch.GetElapsedTime(_last).TotalMilliseconds <= 400);

    // One surface thread only. The callback must confirm the specific picture
    // and instruction. A queued paint or scheduled timestamp is insufficient.
    internal bool Picture(long elapsedMs, nint window, nint foreground, bool visibleAndUncovered,
        Func<int, Phase, bool> present)
    {
        if (!_focus.Observe(elapsedMs, window, foreground, visibleAndUncovered))
        {
            return false;
        }
        Phase phase;
        lock (_sync)
        {
            if (_next != 0)
            {
                Fresh();
            }
            Require(_next < 4096);
            phase = _requested;
        }
        bool observed = present(_next, phase);
        lock (_sync)
        {
            if (_next != 0)
            {
                Fresh();
            }
            Require(observed);
            _last = Stopwatch.GetTimestamp();
            _shown = phase;
            if (_shown == _requested && _pending != null)
            {
                _pending.TrySetResult(_next);
                _pending = null;
            }
            _next++;
        }
        return true;
    }

    internal void RequireReady(string selected)
    {
        lock (_sync)
        {
            Fresh();
            Require(selected == _endpoint && _shown == Phase.Baseline && _requested == _shown && _cues == 0 && !_playing);
        }
    }

    internal void Show(Phase phase, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TaskCompletionSource<int> ack = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            Fresh();
            Require(_cues == 1 && _requested == _shown && (shown: _shown, phase) is
                (Phase.Baseline, Phase.Disconnect) or (Phase.Disconnect, Phase.Hold)
                or (Phase.Hold, Phase.Reconnect) or (Phase.Reconnect, Phase.Restored));
            _pending = ack;
            _instruction = token;
            _requested = phase;
        }
        try { ack.Task.WaitAsync(TimeSpan.FromMilliseconds(400), token).GetAwaiter().GetResult(); }
        catch
        {
            lock (_sync) _failed = true;
            throw;
        }
    }

    internal void Play(Phase phase, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_sync)
        {
            Fresh();
            Require(!_playing && _shown == phase && _requested == _shown && (cues: _cues, phase) is (0, Phase.Baseline) or (1, Phase.Restored));
            _playing = true;
        }
        var result = _output(_endpoint, phase, NamedCalibrationTone.Chirp(), token);
        token.ThrowIfCancellationRequested();
        lock (_sync)
        {
            Fresh();
            Require(result.Endpoint == _endpoint && result.Frames == 48000 && result.Closed);
            _playing = false;
            _cues++;
        }
    }

    internal void RequireComplete()
    {
        lock (_sync)
        {
            Fresh();
            Require(_shown == Phase.Restored && _requested == _shown && _cues == 2);
        }
    }
}
