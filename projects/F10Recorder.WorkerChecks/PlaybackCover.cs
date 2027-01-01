using System.Diagnostics;
using System.Drawing;
using Forms = System.Windows.Forms;

namespace F10Recorder;

// One bounded record per cover, retained even if the first Present never
// receives a matching display timestamp. These observations never admit a frame.
internal sealed class CoverTransition : PlaybackPresentation
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PlaybackWarmup Warmup { get; set; }
    public long? FirstPromptPaint { get; private set; }
    public long? Click { get; set; }
    public long? FocusAdmitted { get; private set; }
    public long? RefreshBegin { get; private set; }
    public long? RefreshEnd { get; private set; }
    public long? LastPaintBeforeSurface { get; private set; }
    public long? SurfaceBegin { get; private set; }
    public long? SurfaceEnd { get; private set; }
    public long? FirstPaintAfterSurfaceBegin { get; private set; }
    public long? FirstPaintAfterSubmit { get; private set; }
    public int PaintsAfterSubmit { get; private set; }
    public long? Accepted { get; set; }

    internal void Painted(bool prompt)
    {
        if (Accepted.HasValue)
        {
            return;
        }
        long now = Stopwatch.GetTimestamp();
        if (prompt)
        {
            FirstPromptPaint ??= now;
        }
        if (SurfaceBegin == null)
        {
            LastPaintBeforeSurface = now;
        }
        else
        {
            FirstPaintAfterSurfaceBegin ??= now;
        }
        if (Submit == null)
        {
            return;
        }
        FirstPaintAfterSubmit ??= now;
        PaintsAfterSubmit++;
    }

    internal void Initialize(bool prompted, Action refresh, Action createSurface)
    {
        FocusAdmitted = Stopwatch.GetTimestamp();
        if (prompted)
        {
            RefreshBegin = Stopwatch.GetTimestamp();
            refresh();
            RefreshEnd = Stopwatch.GetTimestamp();
        }
        SurfaceBegin = Stopwatch.GetTimestamp();
        createSurface();
        SurfaceEnd = Stopwatch.GetTimestamp();
    }
}

internal static partial class ReplayCalibrationRun
{
    // Permit a short initial focus handoff only before the presentation
    // surface, audio clients and worker exist. A later loss always aborts.
    sealed class CoverGate
    {
        internal bool Prompt { get; private set; }
        internal bool Ready { get; private set; }
        volatile bool _lostFocus;
        internal void Deactivated()
        {
            if (Ready)
            {
                _lostFocus = true;
            }
        }
        internal bool HasFocus(bool foreground) => foreground && !_lostFocus;

        internal bool Observe(long elapsedMs, bool foreground, bool clicked, bool visible, bool disposed,
            Rectangle bounds, Rectangle primary, Size client, bool escape, bool close, bool stopFile)
        {
            if (escape)
            {
                throw new OperationCanceledException("Escape pressed on the test screen.");
            }
            if (close)
            {
                throw new OperationCanceledException("Test screen close requested.");
            }
            if (stopFile)
            {
                throw new OperationCanceledException("Test directory stop.request found.");
            }
            if (disposed)
            {
                throw new IOException("Test screen was disposed.");
            }
            if (!visible)
            {
                throw new IOException("Test screen is not visible.");
            }
            if (bounds != primary)
            {
                throw new IOException($"Screen coverage mismatch. Window {bounds}, primary {primary}.");
            }
            if (client != new Size(1920, 1080))
            {
                throw new IOException($"Unexpected client size {client}.");
            }
            if (Ready)
            {
                if (!HasFocus(foreground))
                {
                    throw new OperationCanceledException("Test screen lost foreground after admission.");
                }
                return true;
            }
            if (elapsedMs >= 8000)
            {
                throw new TimeoutException($"Initial focus timed out. Foreground={foreground}, focused click={clicked}.");
            }
            if (foreground && (!Prompt || clicked))
            {
                return Ready = true;
            }
            if (elapsedMs >= 300)
            {
                Prompt = true;
            }
            return false;
        }
    }

    sealed class PlaybackCover : IDisposable
    {
        readonly Forms.Form _form;
        readonly string _root;
        readonly CancellationToken _token;
        readonly CoverGate _gate = new();
        readonly CoverTransition _transition = new();
        readonly Stopwatch _elapsed = new();
        readonly IntPtr _handle;
        readonly List<object> _trace;
        bool _escape, _close, _clicked;
        internal GpuPacingSource Surface { get; private set; }
        internal CoverTransition Startup => _transition;

        internal PlaybackCover(string root, List<object> trace, CancellationToken token, bool warmup)
        {
            if (warmup)
            {
                _transition.Warmup = new();
            }
            this._root = root;
            this._trace = trace;
            this._token = token;
            CalibrationDesktop.RequireLocalDesktop();
            _form = new Forms.Form { FormBorderStyle = Forms.FormBorderStyle.None, TopMost = true,
                StartPosition = Forms.FormStartPosition.Manual, Bounds = Forms.Screen.PrimaryScreen.Bounds,
                BackColor = Color.Black, KeyPreview = true };
            try
            {
                _form.KeyDown += (_, e) =>
                {
                    if (e.KeyCode == Forms.Keys.Escape)
                    {
                        _escape = true;
                    }
                };
                _form.FormClosing += (_, e) => { _close = true; e.Cancel = true; };
                _form.MouseClick += (_, e) =>
                {
                    _clicked = _gate.Prompt && e.Button == Forms.MouseButtons.Left && _form.ContainsFocus;
                    if (_clicked && !_gate.Ready)
                    {
                        _transition.Click = Stopwatch.GetTimestamp();
                    }
                };
                _form.Deactivate += (_, _) => { _clicked = false; _gate.Deactivated(); };
                _form.Paint += (_, e) =>
                {
                    bool prompt = _gate.Prompt && !_gate.Ready;
                    if (prompt)
                    {
                        Forms.TextRenderer.DrawText(e.Graphics, "F10 test  ·  Click to focus  ·  Esc to stop",
                            _form.Font, _form.ClientRectangle, Color.White,
                            Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.VerticalCenter);
                    }
                    _transition.Painted(prompt);
                };
                _form.Show();
                _form.Activate();
                _handle = _form.Handle;
                _elapsed.Start();
                while (!Check())
                {
                    Thread.Sleep(10);
                }
                _transition.Initialize(_gate.Prompt, _form.Refresh,
                    () => Surface = new GpuPacingSource(_handle, 1920, 1080, 60, root, _transition));
                Surface.PreparePlaybackCover(Pump);
                Pump();
            }
            catch { Dispose(); throw; }
        }

        bool Check()
        {
            _token.ThrowIfCancellationRequested();
            Forms.Application.DoEvents();
            bool foreground = GetForegroundWindow() == _handle;
            bool waiting = !_gate.Ready, prompt = _gate.Prompt;
            bool ready = _gate.Observe(_elapsed.ElapsedMilliseconds, foreground, _clicked, _form.Visible, _form.IsDisposed,
                _form.Bounds, Forms.Screen.PrimaryScreen.Bounds, _form.ClientSize, _escape, _close,
                File.Exists(Path.Combine(_root, "stop.request")));
            if (waiting && (ready || prompt != _gate.Prompt))
            {
                // Attach once, including when a prompt times out before admission.
                _trace.Add(new { cover = ready ? "focused" : "waiting-for-click", foreground, clicked = _clicked,
                    ElapsedMilliseconds = _elapsed.ElapsedMilliseconds, startup = !prompt ? _transition : null });
                if (!ready)
                {
                    _form.Refresh();
                }
            }
            return ready;
        }

        internal void Pump() => Require(Check(), "Test screen not admitted.");
        internal void VerifyForeground() =>
            Require(_handle != IntPtr.Zero && _gate.HasFocus(GetForegroundWindow() == _handle), "Primary cover lost before launch.");
        public void Dispose()
        {
            try { Surface?.Dispose(); }
            finally { _form.Dispose(); }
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
        {
            Reject(reason, () => Step(new(), 0, true, fault: reason));
        }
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
                () => { flushed++; return 0; }, startup ? () => pumped++ : null, () => pauses++);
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
            () => 0, () => throw new OperationCanceledException("Startup interrupted."), () => pauses++));
        Reject("late-stop", () => GpuPacingSource.AwaitDisplay(0, 1, start, _ => Stale(polls), () => 0,
            () =>
            {
                if (++polls == 990)
                {
                    throw new OperationCanceledException("Stop during polling.");
                }
            }, () => { }));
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
        var transitions = new List<object>();
        foreach (bool prompted in new[] { false, true })
        {
            foreach (bool matched in new[] { false, true })
            {
                var gate = new CoverGate();
                var startup = new CoverTransition();
                int refreshes = 0, surfaces = 0;
                if (prompted)
                {
                    Require(!Step(gate, 301, false) && gate.Prompt, "Missing prompt.");
                    startup.Painted(true);
                    startup.Click = Stopwatch.GetTimestamp();
                    startup.Painted(true); // A later repaint must not replace the first prompt timestamp.
                }
                Require(Step(gate, prompted ? 1530 : 10, true, prompted), "Focus missing.");
                startup.Initialize(gate.Prompt, () =>
                {
                    Require(gate.Ready && surfaces == 0, "Unexpected prompt refresh order.");
                    refreshes++;
                    startup.Painted(false);
                }, () => surfaces++);
                Require(refreshes == (prompted ? 1 : 0) && surfaces == 1 && startup.SurfaceBegin <= startup.SurfaceEnd &&
                    (!prompted || (startup.FirstPromptPaint <= startup.Click && startup.Click <= startup.FocusAdmitted &&
                        startup.RefreshBegin <= startup.LastPaintBeforeSurface && startup.LastPaintBeforeSurface <= startup.RefreshEnd &&
                        startup.RefreshEnd <= startup.SurfaceBegin)), "Incorrect focus to surface transition.");
                // Hold the statistics sequence constant across both focus routes.
                int reads = 0;
                startup.Submit = Stopwatch.GetTimestamp();
                long submit = startup.Submit.Value;
                long sync = submit + Stopwatch.Frequency / 50;
                void Acknowledge()
                {
                    startup.Displayed = GpuPacingSource.AwaitDisplay(0, 1, submit, _ =>
                    {
                        if (++reads == 1)
                        {
                            return new(0, 0, 0, 0, 0, submit);
                        }
                        return matched ? new(0, 1, 42, 42, sync, sync + 1) : new(0, 0, 0, 0, 0, submit + Stopwatch.Frequency);
                    }, () => 0, () =>
                    {
                        if (reads == 1)
                        {
                            startup.Painted(false);
                        }
                    }, () => { });
                }
                if (matched)
                {
                    Acknowledge();
                }
                else
                {
                    Reject(prompted ? "prompt-zero" : "auto-zero", Acknowledge);
                }
                Require(reads == 2 && startup.PaintsAfterSubmit == 1 && startup.FirstPaintAfterSubmit >= submit &&
                    startup.Displayed == (matched ? sync : (long?)null), "Paint supplied display evidence.");
                transitions.Add(new { prompted, refreshes, surfaces, reads, matched, startup.PaintsAfterSubmit });
            }
        }
        CheckDisplayPolls(root);
        CheckCoverSchedules();
        CheckIdleSchedules(root);
        CheckPlaybackWarmup(root);
        CheckPlaybackEvents(root);
        Write(Path.Combine(root, "controls.json"), new { observed, direct = true, delayed = true, focusedClick = true,
            transientLoss = true, transitions, simulatedStartupMs = new[] { 36, 160, 275, 999 } });
        Console.WriteLine("Passed focus, stop conditions, simulated display startup and timed marker checks. No window opened.");
        return 0;
    }

    // Display-only probe. No worker, media executable, calibration or audio
    // entry point is reachable here. Never chain a take on success.
    static int CheckPlaybackCover(string root, bool includeGap, bool warmup = false)
    {
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        return RunPlaybackCover(root, includeGap, warmup, null);
    }

    static int RunPlaybackCover(string root, bool includeGap, bool warmup, PlaybackEventObserver observer)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(includeGap ? 40 : 12));
        var trace = new List<object>();
        var transitions = observer?.Transitions ?? new List<(byte, PlaybackPresentation)>(10);
        PlaybackPresentation Enter(byte id)
        {
            var timing = new PlaybackPresentation();
            transitions.Add((id, timing));
            return timing;
        }
        string failure = null;
        try
        {
            using var cover = new PlaybackCover(root, trace, limit.Token, warmup);
            using var timer = new PlaybackWait();
            long start = Stopwatch.GetTimestamp();
            trace.Add(new { start, Stopwatch.Frequency });
            void WaitUntil(int ms)
            {
                long due = SignalTime(start) + ms * 10000L;
                while (SignalTime(Stopwatch.GetTimestamp()) < due)
                {
                    cover.Pump();
                    timer.Pause(due - SignalTime(Stopwatch.GetTimestamp()));
                }
                cover.Pump();
            }
            if (warmup)
            {
                long Now() => SignalTime(Stopwatch.GetTimestamp());
                Action pump = cover.Pump;
                if (observer != null)
                {
                    observer.Swap = cover.Surface.PlaybackSwapAddress;
                    observer.Origin100ns = SignalTime(start);
                    pump = () => { cover.Pump(); observer.Stream.Drain(); };
                }
                RunWarmupMarkers(start, Now, TimedMarkers(cover.Surface), pump, timer.Pause, transitions, trace);
                // Give the final clear its own observation window even when
                // statistics returned immediately. Never extend its deadline.
                if (observer != null)
                {
                    long last = transitions[^1].Item2.Submit.Value;
                    while (Stopwatch.GetElapsedTime(last).TotalMilliseconds < PlaybackWait.DisplayDeadlineMs)
                    {
                        pump();
                        timer.PauseForDisplay(last);
                    }
                }
            }
            else
            {
                RunCoverSequence(includeGap, start, WaitUntil,
                id => cover.Surface.PresentPlaybackMarker(id, Enter(id), timer), trace);
            }
            cover.Pump();
            return 0;
        }
        catch (Exception e) { failure = e.ToString(); throw; }
        finally
        {
            Write(Path.Combine(root, "cover.json"), new { trace, failure, includeGap, capture = false, playback = false });
            WriteDisplayPolls(root, transitions);
        }
    }

    // Exercise the same submission and observation loop as the take without
    // opening either audio endpoint. Keep partial polls even on a failed cue.
    static void RunWarmupMarkers(long start, Func<long> now, SubmitMarker submit, Action pump, Action<long> pause,
        List<(byte, PlaybackPresentation)> transitions, List<object> trace)
    {
        var schedule = new PlaybackSchedule(now);
        var markers = new PlaybackMarkers(SignalTime(start), now, submit, schedule);
        try
        {
            DriveCoverMarkers(markers, 4, now, pump, pause);
        }
        finally
        {
            foreach (var row in schedule.Transitions)
            {
                transitions.Add((row.Id, row));
            }
        }
        for (int i = 0; i < 4; i++)
        {
            var cue = schedule.Transitions[2 * i];
            long first = cue.Displayed.Value;
            long black = schedule.Transitions[2 * i + 1].Displayed.Value;
            double offsetMs = Stopwatch.GetElapsedTime(start, first).TotalMilliseconds - PlaybackSignal.CueMs[i];
            double visibleMs = Stopwatch.GetElapsedTime(first, black).TotalMilliseconds;
            trace.Add(new { marker = cue.Id, first, offsetMs });
            trace.Add(new { black, visibleMs });
            Require(Math.Abs(offsetMs) <= 20 && visibleMs is >= (4000.0 / 60) and <= (8000.0 / 60),
                "Marker timing outside the scoring window.");
        }
    }

    static void DriveCoverMarkers(PlaybackMarkers markers, int count, Func<long> now, Action pump, Action<long> pause)
    {
        while (true)
        {
            pump();
            long due = markers.Step(now());
            if (markers.Cues.Count == count && markers.Settled)
            {
                return;
            }
            pause(Math.Max(0, due - now()));
        }
    }

    // The optional fifth cue follows the same idle interval as the full take.
    // Keep pumping during the wait without presenting extra frames.
    static void RunCoverSequence(bool includeGap, long start, Action<int> waitUntil,
        Func<byte, long> present, List<object> trace)
    {
        int count = includeGap ? 5 : 4;
        for (int i = 0; i < count; ++i)
        {
            int due = PlaybackSignal.CueMs[i];
            waitUntil(due);
            byte marker = PlaybackSignal.Marker(due * 10000L);
            long first = present(marker);
            double offsetMs = Stopwatch.GetElapsedTime(start, first).TotalMilliseconds - due;
            trace.Add(new { marker, first, offsetMs });
            Require(marker == 17 + i && Math.Abs(offsetMs) <= 20, "Marker outside the take timing window.");
            waitUntil(due + 100);
            long black = present(0);
            double visibleMs = Stopwatch.GetElapsedTime(first, black).TotalMilliseconds;
            trace.Add(new { black, visibleMs });
            Require(visibleMs is >= (4000.0 / 60) and <= (8000.0 / 60), "Marker duration outside the scoring window.");
        }
    }
}
