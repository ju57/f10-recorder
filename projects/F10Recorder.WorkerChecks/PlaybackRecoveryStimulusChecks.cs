using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Phase = F10Recorder.PlaybackRecoveryController.Phase;
using Monitor = F10Recorder.PlaybackRecoveryMonitor;
using Stimulus = F10Recorder.PlaybackRecoveryStimulus;

namespace F10Recorder;

internal static partial class PlaybackRecoveryChecks
{
    static List<string> CheckStimulusFailures()
    {
        var cases = new List<string>();
        void Reject(string name, Action test)
        {
            try { test(); }
            catch (InvalidDataException) { cases.Add(name); return; }
            throw new InvalidOperationException("Accepted " + name);
        }
        var focus = new Stimulus.Focus(7);
        if (focus.Observe(0, 7, 8, true) || focus.Observe(350, 7, 7, false)
            || !focus.Observe(7999, 7, 7, true))
        {
            throw new InvalidOperationException("Natural focus handoff");
        }
        Reject("focus loss", () => focus.Observe(8001, 7, 8, true));
        Reject("focus regained", () => focus.Observe(8002, 7, 7, true));
        Reject("focus timeout", () => new Stimulus.Focus(7).Observe(8000, 7, 7, true));
        Reject("wrong window", () => new Stimulus.Focus(7).Observe(0, 9, 9, true));
        Stimulus Started(Stimulus.Playback result = default)
        {
            var s = new Stimulus(s_fixture.Endpoint, 7, (_, _, _, _) => result);
            if (!s.Picture(0, 7, 7, true, (_, _) => true))
            {
                throw new InvalidOperationException("Immediate focus");
            }
            return s;
        }
        var lost = Started();
        lost.Deactivated();
        Reject("cue after deactivation", () => lost.Play(Phase.Baseline, default));
        Reject("transient deactivation", () => lost.Picture(1, 7, 7, true, (_, _) => true));
        Reject("obscured", () => Started().Picture(1, 7, 7, false, (_, _) => true));
        Reject("missing receipt", () => Started().Picture(1, 7, 7, true, (_, _) => false));
        Reject("wrong binding", () => Started().RequireReady("opaque-a"));
        Reject("early prompt", () => Started().Show(Phase.Disconnect, default));
        Reject("early recovery", () => Started().Play(Phase.Restored, default));
        Reject("incomplete", () => Started().RequireComplete());
        var ok = new Stimulus.Playback(s_fixture.Endpoint, 48000, true);
        Reject("wrong output", () => Started(ok with { Endpoint = "opaque-a" }).Play(Phase.Baseline, default));
        Reject("short cue", () => Started(ok with { Frames = 47999 }).Play(Phase.Baseline, default));
        Reject("unclosed cue", () => Started(ok with { Closed = false }).Play(Phase.Baseline, default));
        var repeat = Started(ok);
        repeat.Play(Phase.Baseline, default);
        Reject("duplicate cue", () => repeat.Play(Phase.Baseline, default));
        var noPaint = Started(ok);
        noPaint.Play(Phase.Baseline, default);
        try
        {
            noPaint.Show(Phase.Disconnect, default);
            throw new InvalidOperationException("Accepted unpainted instruction");
        }
        catch (TimeoutException) { cases.Add("missing prompt"); }
        Reject("late receipt", () => noPaint.Picture(450, 7, 7, true, (_, _) => true));
        using var stop = new CancellationTokenSource();
        var painting = Started(ok);
        bool submitted = false;
        try
        {
            painting.Picture(1, 7, 7, true, (_, _) =>
            {
                stop.Cancel();
                painting.BeforePresent(stop.Token);
                return submitted = true;
            });
            throw new InvalidOperationException("Submitted a canceled picture");
        }
        catch (OperationCanceledException) when (!submitted) { cases.Add("canceled paint"); }
        var wave = NamedCalibrationTone.Chirp();
        var stereo = new float[132000];
        Array.Fill(stereo, float.NaN);
        for (int i = 0; i < stereo.Length; i += 1538)
        {
            PlaybackSignalPort.FillRecovery(wave, i / 2, stereo.AsSpan(i, Math.Min(1538, stereo.Length - i)));
        }
        if (!stereo.AsSpan(19200, wave.Length).SequenceEqual(wave)
            || stereo.Take(19200).Any(v => v != 0) || stereo.Skip(19200 + wave.Length).Any(v => v != 0))
        {
            throw new InvalidOperationException("Cue prefix, signal or final silence changed");
        }
        return cases;
    }

    static int CheckStimulus(string root, string single, string wide)
    {
        foreach (var path in new[] { root, single, wide })
        {
            if (!path.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Use private artifacts");
            }
        }
        if (Directory.Exists(root) || File.Exists(root))
        {
            throw new IOException("Fresh folder required");
        }
        Directory.CreateDirectory(root);
        using var log = new StreamWriter(File.Open(Path.Combine(root, "sequence.jsonl"), FileMode.CreateNew, FileAccess.Write))
            { AutoFlush = true };
        void Record(object e) { lock (log) log.WriteLine(JsonSerializer.Serialize(e)); }
        Record(new { simulated = true, liveAdmission = false, Stopwatch.Frequency, cases = CheckStimulusFailures() });
        Bitmap Card(string folder, string name)
        {
            string file = Path.Combine(folder, name + "-824.png");
            if (new FileInfo(file).Length is <= 0 or > 131072)
            {
                throw new InvalidDataException("Card bounds");
            }
            return new Bitmap(file);
        }
        using var baseline = Card(single, "before");
        using var absent = Card(single, "absent");
        using var clear = Card(wide, "before");
        using var warning = Card(wide, "absent");
        using var waiting = Card(wide, "waiting");
        using var restored = Card(wide, "restored");
        var panel = new PlaybackRecoveryPanel();
        panel.Add(baseline, absent);
        panel.Add(clear, warning);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var first = new ManualResetEventSlim();
        int frames = 0, current = -1;
        var seen = new List<Phase>();
        Stimulus.Playback Simulate(string endpoint, Phase phase, ReadOnlyMemory<float> samples, CancellationToken token)
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA || endpoint != s_fixture.Endpoint
                || samples.Length != 96000 || Volatile.Read(ref current) != (int)phase)
            {
                throw new InvalidDataException("Incorrect cue dispatch");
            }
            long begin = Stopwatch.GetTimestamp();
            string sha = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(samples.Span)));
            if (token.WaitHandle.WaitOne(phase == Phase.Baseline ? 1182 : 1174))
            {
                token.ThrowIfCancellationRequested();
            }
            Record(new { kind = "simulated-cue", phase = phase.ToString(), begin, end = Stopwatch.GetTimestamp(), sha });
            return new(endpoint, samples.Length / 2, true);
        }

        var stimulus = new Stimulus(s_fixture.Endpoint, 7, Simulate);
        Exception fault = null;
        void Render()
        {
            try
            {
                using var image = new Bitmap(1000, 180);
                using var g = Graphics.FromImage(image);
                using var font = new Font(FontFamily.GenericSansSerif, 32, FontStyle.Bold, GraphicsUnit.Pixel);
                bool Present(int id, Phase phase)
                {
                    Stimulus.Draw(g, font, id, phase);
                    g.Flush();
                    int decoded = 0;
                    for (int bit = 0; bit < 12; bit++)
                    {
                        int diff = image.GetPixel(8 + bit * 16, 16).R - image.GetPixel(8 + bit * 16, 48).R;
                        if (Math.Abs(diff) <= 100)
                        {
                            return false;
                        }
                        if (diff > 0)
                        {
                            decoded |= 1 << bit;
                        }
                    }
                    if (decoded != frames++)
                    {
                        return false;
                    }
                    if ((int)phase != current)
                    {
                        var text = Stimulus.Instruction(phase);
                        var size = g.MeasureString(text, font);
                        if (size.Width + 24 > image.Width || size.Height + 84 > image.Height
                            || !Enumerable.Range(24, image.Width - 24).Any(x => image.GetPixel(x, 105).R > 100))
                        {
                            return false;
                        }
                        seen.Add(phase);
                        Volatile.Write(ref current, (int)phase);
                        Record(new { kind = "instruction", text, phase = phase.ToString(), decoded, at = Stopwatch.GetTimestamp() });
                    }
                    Record(new { kind = "picture", decoded, at = Stopwatch.GetTimestamp() });
                    return true;
                }
                using var timer = new PlaybackWait();
                var clock = Stopwatch.StartNew();
                long due = 0;
                while (!stop.IsCancellationRequested)
                {
                    if (clock.Elapsed.Ticks < due)
                    {
                        timer.Pause(due - clock.Elapsed.Ticks);
                        continue;
                    }
                    if (stimulus.Picture(clock.ElapsedMilliseconds, 7, 7, true, Present))
                    {
                        first.Set();
                    }
                    // Bound the schedule to one picture per target slot. Never
                    // manufacture a missing sample or issue catch-up bursts.
                    due += TimeSpan.TicksPerSecond / 60;
                    long now = clock.Elapsed.Ticks;
                    if (now >= due)
                    {
                        Record(new { kind = "late-picture", frames, lateTicks = now - due });
                        due = now + TimeSpan.TicksPerSecond / 60;
                    }
                }
            }
            catch (Exception ex) { fault = ex; stop.Cancel(); }
        }

        var thread = new Thread(Render) { IsBackground = true, Name = "Software recovery surface" };
        thread.Start();
        try
        {
            first.Wait(stop.Token);
            stimulus.RequireReady(s_fixture.Endpoint);
            long ready = Stopwatch.GetTimestamp();
            bool wasAway = false;
            Monitor.Sample Read(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                int ms = (int)Stopwatch.GetElapsedTime(ready).TotalMilliseconds;
                var stage = (Phase)Volatile.Read(ref current);
                bool away = stage is Phase.Disconnect or Phase.Hold;
                bool missing = wasAway;
                wasAway = away;
                var image = !missing ? (stage == Phase.Baseline ? baseline : restored)
                    : !away ? waiting : stage == Phase.Disconnect ? absent : warning;
                var w = PlaybackRecoveryInputs.ReadWitness(panel, new(Stopwatch.GetTimestamp(), true, image),
                    new(s_fixture.Endpoint, !away, !away), true);
                return new(Snapshot(new(ms, !away, missing)), new(s_fixture.Session, s_fixture.Epoch, s_fixture.StorageRevision), w);
            }
            Monitor.Run(s_fixture, ready, Read, stimulus.Play, stimulus.Show, Record, stop.Token);
            stimulus.RequireComplete();
        }
        finally
        {
            stop.Cancel();
            if (!thread.Join(2000))
            {
                throw new TimeoutException("Software surface did not close");
            }
            if (fault != null)
            {
                throw new IOException("Software rendering failed", fault);
            }
        }
        if (!seen.SequenceEqual(new[] { Phase.Baseline, Phase.Disconnect, Phase.Hold, Phase.Reconnect, Phase.Restored }))
        {
            throw new InvalidDataException("Wrong instructions");
        }
        Record(new { passed = true, simulated = true, frames, joined = true });
        Console.WriteLine($"Passed {frames} numbered software pictures, five instructions and two simulated cues.");
        return 0;
    }
}
