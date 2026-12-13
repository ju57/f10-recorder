using System.Diagnostics;
using System.Drawing;
using Forms = System.Windows.Forms;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Permit a short initial focus handoff only before the presentation
    // surface, audio clients and worker exist. A later loss always aborts.
    sealed class CoverGate
    {
        internal bool Prompt { get; private set; }
        internal bool Ready { get; private set; }
        volatile bool lostFocus;
        internal void Deactivated() { if (Ready) lostFocus = true; }
        internal bool HasFocus(bool foreground) => foreground && !lostFocus;

        internal bool Observe(long elapsedMs, bool foreground, bool clicked, bool visible, bool disposed,
            Rectangle bounds, Rectangle primary, Size client, bool escape, bool close, bool stopFile)
        {
            if (escape) throw new OperationCanceledException("Escape pressed on the test screen.");
            if (close) throw new OperationCanceledException("Test screen close requested.");
            if (stopFile) throw new OperationCanceledException("Test directory stop.request found.");
            if (disposed) throw new IOException("Test screen was disposed.");
            if (!visible) throw new IOException("Test screen is not visible.");
            if (bounds != primary) throw new IOException($"Screen coverage mismatch. Window {bounds}, primary {primary}.");
            if (client != new Size(1920, 1080)) throw new IOException($"Unexpected client size {client}.");
            if (Ready)
            {
                if (!HasFocus(foreground)) throw new OperationCanceledException("Test screen lost foreground after admission.");
                return true;
            }
            if (elapsedMs >= 8000)
                throw new TimeoutException($"Initial focus timed out. Foreground={foreground}, focused click={clicked}.");
            if (foreground && (!Prompt || clicked)) return Ready = true;
            if (elapsedMs >= 300) Prompt = true;
            return false;
        }
    }

    sealed class PlaybackCover : IDisposable
    {
        readonly Forms.Form form;
        readonly string root;
        readonly CancellationToken token;
        readonly CoverGate gate = new();
        readonly Stopwatch elapsed = new();
        readonly IntPtr handle;
        readonly List<object> trace;
        bool escape, close, clicked;
        internal GpuPacingSource Surface { get; }

        internal PlaybackCover(string root, List<object> trace, CancellationToken token)
        {
            this.root = root;
            this.trace = trace;
            this.token = token;
            CalibrationDesktop.RequireLocalDesktop();
            form = new Forms.Form { FormBorderStyle = Forms.FormBorderStyle.None, TopMost = true,
                StartPosition = Forms.FormStartPosition.Manual, Bounds = Forms.Screen.PrimaryScreen.Bounds,
                BackColor = Color.Black, KeyPreview = true };
            try
            {
                form.KeyDown += (_, e) => { if (e.KeyCode == Forms.Keys.Escape) escape = true; };
                form.FormClosing += (_, e) => { close = true; e.Cancel = true; };
                form.MouseClick += (_, e) => clicked = gate.Prompt && e.Button == Forms.MouseButtons.Left && form.ContainsFocus;
                form.Deactivate += (_, _) => { clicked = false; gate.Deactivated(); };
                form.Paint += (_, e) =>
                {
                    if (gate.Prompt && !gate.Ready)
                        Forms.TextRenderer.DrawText(e.Graphics, "F10 test  ·  Click to focus  ·  Esc to stop",
                            form.Font, form.ClientRectangle, Color.White,
                            Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.VerticalCenter);
                };
                form.Show();
                form.Activate();
                handle = form.Handle;
                elapsed.Start();
                while (!Check()) Thread.Sleep(10);
                if (gate.Prompt) form.Refresh();
                Surface = new GpuPacingSource(handle, 1920, 1080, 60, root);
                Surface.PreparePlaybackCover(Pump);
                Pump();
            }
            catch { Dispose(); throw; }
        }

        bool Check()
        {
            token.ThrowIfCancellationRequested();
            Forms.Application.DoEvents();
            bool foreground = GetForegroundWindow() == handle;
            bool waiting = !gate.Ready, prompt = gate.Prompt;
            bool ready = gate.Observe(elapsed.ElapsedMilliseconds, foreground, clicked, form.Visible, form.IsDisposed,
                form.Bounds, Forms.Screen.PrimaryScreen.Bounds, form.ClientSize, escape, close,
                File.Exists(Path.Combine(root, "stop.request")));
            if (waiting && (ready || prompt != gate.Prompt))
            {
                trace.Add(new { cover = ready ? "focused" : "waiting-for-click", foreground, clicked, elapsed.ElapsedMilliseconds });
                if (!ready) form.Refresh();
            }
            return ready;
        }

        internal void Pump() => Require(Check(), "Test screen not admitted.");
        internal void VerifyForeground() =>
            Require(handle != IntPtr.Zero && gate.HasFocus(GetForegroundWindow() == handle), "Primary cover lost before launch.");
        public void Dispose()
        {
            try { Surface?.Dispose(); }
            finally { form.Dispose(); }
        }
    }

    static int CheckCoverGate(string root)
    {
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        var target = new Rectangle(0, 0, 1920, 1080);
        var observed = new Dictionary<string, string>();
        bool Step(CoverGate gate, long ms, bool active, bool click = false, string fault = "") =>
            gate.Observe(ms, active, click, fault != "hidden", fault == "disposed",
                fault == "bounds" ? Rectangle.Empty : target, target, fault == "size" ? Size.Empty : target.Size,
                fault == "escape", fault == "close", fault == "file");
        void Reject(string name, Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException)
            {
                observed.Add(name, ex.Message);
                return;
            }
            throw new IOException("Unexpected cover acceptance " + name);
        }
        var ready = new CoverGate();
        Require(Step(ready, 0, true) && Step(ready, 60000, true), "Stable cover refused.");
        Reject("focus-loss", () => Step(ready, 60001, false));
        ready.Deactivated();
        Require(!ready.HasFocus(true), "A quick return to foreground cleared the stop.");
        var delayed = new CoverGate();
        Require(!Step(delayed, 0, false) && Step(delayed, 150, true) && !delayed.Prompt, "Delayed focus failed.");
        var waiting = new CoverGate();
        Require(!Step(waiting, 300, false) && waiting.Prompt && !Step(waiting, 350, true)
            && !Step(waiting, 400, false, true) && Step(waiting, 410, true, true), "Focused click handling failed.");
        Reject("timeout", () => Step(new(), 8000, false));
        foreach (var reason in new[] { "escape", "close", "file", "disposed", "hidden", "bounds", "size" })
            Reject(reason, () => Step(new(), 0, true, fault: reason));
        Require(observed.Values.Distinct().Count() == 9, "Ambiguous stop reasons.");
        long start = Stopwatch.Frequency;
        long At(int ms) => start + ms * Stopwatch.Frequency / 1000;
        GpuPacingSource.DisplaySample Stale(int ms) => new(0, 0, 0, 0, 0, At(ms));
        GpuPacingSource.DisplaySample Match(int ms) => new(0, 1, 42, 42, At(ms - 5), At(ms));
        var disjoint = Stale(1) with { Hr = unchecked((int)0x887A000B) };
        int flushed = 0, pumped = 0, pauses = 0;
        long Replay(byte marker, bool startup, params GpuPacingSource.DisplaySample[] samples)
        {
            flushed = pumped = pauses = 0;
            int next = 0;
            return GpuPacingSource.AwaitDisplay(marker, 1, start, _ => samples[next++],
                () => flushed++, startup ? () => pumped++ : null, () => pauses++);
        }
        Require(Replay(0, true, disjoint, Stale(10), Match(36)) == At(31) && flushed == 2 && pumped == 3,
            "Typical startup statistics failed.");
        Require(Replay(0, true, disjoint, Stale(10), Stale(110), Match(160)) == At(155) && flushed == 3 && pumped == 4,
            "Delayed startup statistics failed.");
        Reject("startup-zero", () => Replay(0, true, Stale(1), Stale(1000)));
        Reject("startup-late", () => Replay(0, true, Match(1001)));
        Reject("startup-refresh", () => Replay(0, true, Match(36) with { Sampled = 43 }));
        Reject("startup-clock", () => Replay(0, true, Match(36) with { Sync = start - 1 }));
        // A 240 Hz display can return more than 60 stale readings well
        // before the deadline. Flush count must not decide the outcome.
        var fast = Enumerable.Range(1, 240).Select(i => Stale(i * 1000 / 240)).ToArray();
        Require(Replay(0, true, [.. fast.Take(61), Match(275)]) == At(270) && flushed < 20 && pumped == 62,
            "Fast refresh exhausted the startup flush budget early.");
        Reject("startup-persistent-zero", () => Replay(0, true, fast));
        Require(pumped == fast.Length && flushed <= 60 && pauses > 0, "Startup stopped before the deadline.");
        var rapid = Enumerable.Range(0, 999).Select(Stale).ToArray();
        Require(Replay(0, true, [.. rapid, Match(999)]) == At(994) && flushed == 60 &&
            pumped == 1000 && pauses == 939, "Late startup match lost after the flush limit.");
        Reject("startup-deadline", () => Replay(0, true, [.. rapid, Match(1000)]));
        Require(pumped == 1000 && flushed == 60, "Startup deadline not exercised.");
        Reject("startup-wrong-present", () => Replay(0, true, Match(999) with { Count = 2 }, Stale(1000)));
        Reject("startup-future", () => Replay(0, true, Match(999) with { Sync = At(1000) }));
        int polls = 0;
        Reject("startup-stop", () => GpuPacingSource.AwaitDisplay(0, 1, start, _ => Match(36),
            () => flushed++, () => throw new OperationCanceledException("Startup interrupted."), () => pauses++));
        Reject("late-stop", () => GpuPacingSource.AwaitDisplay(0, 1, start, _ => Stale(polls), () => { },
            () => { if (++polls == 990) throw new OperationCanceledException("Stop during polling."); }, () => { }));
        Require(polls == 990, "Late stop was not reached.");
        foreach (byte marker in new byte[] { 0, 17 })
        {
            Require(Replay(marker, false, Stale(1), Match(16)) == At(11), "Timed marker failed.");
            Require(Replay(marker, false, disjoint, Stale(10), Stale(20), Match(99)) == At(94) &&
                flushed == 2 && pumped == 0 && pauses == 1, "Timed marker polling changed.");
            Reject($"timed-{marker}", () => Replay(marker, false, disjoint, Stale(10), Stale(20), Match(100)));
            Require(flushed == 2 && pumped == 0, "Startup allowance reached the timed sequence.");
        }
        var cues = PlaybackSignal.CueMs.Select((ms, i) =>
            new PlaybackSignal.Presentation((byte)(17 + i), (long)(ms + (i % 2 == 0 ? 20 : -20)) * 10000 + 1)).ToArray();
        PlaybackSignal.CheckTimeline(1, cues, 600000001);
        cues[0] = cues[0] with { Qpc100ns = cues[0].Qpc100ns + 1 };
        Reject("late-cue", () => PlaybackSignal.CheckTimeline(1, cues, 600000001));
        Write(Path.Combine(root, "controls.json"), new { observed, direct = true, delayed = true, focusedClick = true,
            transientLoss = true, simulatedStartupMs = new[] { 36, 160, 275, 999 } });
        Console.WriteLine("Passed focus, stop conditions, simulated display startup and timed marker checks. No window opened.");
        return 0;
    }

    // Display-only probe. No worker, media executable, calibration or audio
    // entry point is reachable here. Never chain a take on success.
    static int CheckPlaybackCover(string root)
    {
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var trace = new List<object>();
        string failure = null;
        try
        {
            using var cover = new PlaybackCover(root, trace, limit.Token);
            long start = Stopwatch.GetTimestamp();
            trace.Add(new { start, Stopwatch.Frequency });
            void WaitUntil(int ms)
            {
                while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < ms) { cover.Pump(); Thread.Sleep(2); }
                cover.Pump();
            }
            // Same first group and timing limits as the full take. Never
            // submit a second id if a presentation or focus check fails.
            for (int i = 0; i < 4; ++i)
            {
                int due = PlaybackSignal.CueMs[i];
                WaitUntil(due);
                byte marker = PlaybackSignal.Marker(due * 10000L);
                long first = cover.Surface.PresentPlaybackMarker(marker);
                double offsetMs = Stopwatch.GetElapsedTime(start, first).TotalMilliseconds - due;
                trace.Add(new { marker, first, offsetMs });
                Require(marker == 17 + i && Math.Abs(offsetMs) <= 20, "Marker outside the take timing window.");
                WaitUntil(due + 100);
                long black = cover.Surface.PresentPlaybackMarker(0);
                double visibleMs = Stopwatch.GetElapsedTime(first, black).TotalMilliseconds;
                trace.Add(new { black, visibleMs });
                Require(visibleMs is >= (4000.0 / 60) and <= (8000.0 / 60), "Marker duration outside the scoring window.");
            }
            cover.Pump();
            return 0;
        }
        catch (Exception e) { failure = e.ToString(); throw; }
        finally
        {
            Write(Path.Combine(root, "cover.json"), new { trace, failure, capture = false, playback = false });
        }
    }
}
