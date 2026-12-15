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
        volatile bool ready, failed;
        long last = -1;
        internal bool Observe(long milliseconds, nint window, nint foreground, bool visibleAndUncovered)
        {
            if (failed || owned == 0 || window != owned || milliseconds < 0 || milliseconds < last
                || (!ready && milliseconds >= 8000) || (ready && (!visibleAndUncovered || foreground != owned)))
            {
                failed = true;
                throw new InvalidDataException("Recovery surface unavailable");
            }
            last = milliseconds;
            return ready = visibleAndUncovered && foreground == owned;
        }

        // Latch deactivation even if focus returns between frames.
        internal void Deactivated() { if (ready) failed = true; }
        internal bool Active => ready && !failed;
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
        if ((uint)frame >= 4096) throw new InvalidDataException("Picture counter exhausted");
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
    readonly Output output;
    readonly Focus focus;
    readonly string endpoint;
    readonly object sync = new();
    Phase requested, shown;
    int next, cues;
    long last;
    TaskCompletionSource<int> pending;
    CancellationToken instruction;
    bool failed, playing;

    internal PlaybackRecoveryStimulus(string endpoint, nint window, Output output)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || output == null) throw new ArgumentException("Missing named output");
        this.endpoint = endpoint;
        focus = new(window);
        this.output = output;
    }

    internal void Deactivated() => focus.Deactivated();

    // Called at the last possible point before a prepared picture becomes
    // visible. The monitor may have withdrawn a prompt while it was drawn.
    internal void BeforePresent(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        lock (sync)
        {
            Require(true);
            if (pending != null) instruction.ThrowIfCancellationRequested();
        }
    }

    void Require(bool good)
    {
        if (!failed && focus.Active && good) return;
        failed = true;
        throw new InvalidDataException("Invalid recovery stimulus sequence");
    }

    void Fresh() => Require(last > 0 && Stopwatch.GetElapsedTime(last).TotalMilliseconds <= 400);

    // One surface thread only. The callback must confirm the specific picture
    // and instruction. A queued paint or scheduled timestamp is insufficient.
    internal bool Picture(long elapsedMs, nint window, nint foreground, bool visibleAndUncovered,
        Func<int, Phase, bool> present)
    {
        if (!focus.Observe(elapsedMs, window, foreground, visibleAndUncovered)) return false;
        Phase phase;
        lock (sync)
        {
            if (next != 0) Fresh();
            Require(next < 4096);
            phase = requested;
        }
        bool observed = present(next, phase);
        lock (sync)
        {
            if (next != 0) Fresh();
            Require(observed);
            last = Stopwatch.GetTimestamp();
            shown = phase;
            if (shown == requested && pending != null)
            {
                pending.TrySetResult(next);
                pending = null;
            }
            next++;
        }
        return true;
    }

    internal void RequireReady(string selected)
    {
        lock (sync)
        {
            Fresh();
            Require(selected == endpoint && shown == Phase.Baseline && requested == shown && cues == 0 && !playing);
        }
    }

    internal void Show(Phase phase, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TaskCompletionSource<int> ack = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (sync)
        {
            Fresh();
            Require(cues == 1 && requested == shown && (shown, phase) is
                (Phase.Baseline, Phase.Disconnect) or (Phase.Disconnect, Phase.Hold)
                or (Phase.Hold, Phase.Reconnect) or (Phase.Reconnect, Phase.Restored));
            pending = ack;
            instruction = token;
            requested = phase;
        }
        try { ack.Task.WaitAsync(TimeSpan.FromMilliseconds(400), token).GetAwaiter().GetResult(); }
        catch
        {
            lock (sync) failed = true;
            throw;
        }
    }

    internal void Play(Phase phase, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (sync)
        {
            Fresh();
            Require(!playing && shown == phase && requested == shown && (cues, phase) is (0, Phase.Baseline) or (1, Phase.Restored));
            playing = true;
        }
        var result = output(endpoint, phase, NamedCalibrationTone.Chirp(), token);
        token.ThrowIfCancellationRequested();
        lock (sync)
        {
            Fresh();
            Require(result.Endpoint == endpoint && result.Frames == 48000 && result.Closed);
            playing = false;
            cues++;
        }
    }

    internal void RequireComplete()
    {
        lock (sync)
        {
            Fresh();
            Require(shown == Phase.Restored && requested == shown && cues == 2);
        }
    }
}
