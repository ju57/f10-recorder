using System.Diagnostics;
using System.Text.Json;
using Phase = F10Recorder.PlaybackRecoveryController.Phase;
using Monitor = F10Recorder.PlaybackRecoveryMonitor;
using Panel = F10Recorder.PlaybackRecoveryMonitor.Panel;

namespace F10Recorder;

internal static partial class PlaybackRecoveryChecks
{
    static int CheckMonitor(string folder)
    {
        string root = Path.GetFullPath(folder);
        if (Directory.Exists(root) || File.Exists(root))
        {
            throw new IOException("Fresh monitor directory required.");
        }
        Directory.CreateDirectory(root);
        using var output = new StreamWriter(new FileStream(Path.Combine(root, "polls.jsonl"),
            FileMode.CreateNew, FileAccess.Write)) { AutoFlush = true };
        void Record(object entry) => output.WriteLine(JsonSerializer.Serialize(entry));
        Record(new { simulated = true, liveAdmission = false, Stopwatch.Frequency });
        CheckResponseLimits();
        var cases = CheckFailures();
        Record(new { stimulusFailures = CheckStimulusFailures() });

        var source = new Monitor.Capture(s_fixture.Session, s_fixture.Epoch, s_fixture.StorageRevision);
        var witness = new Monitor.Witness(10, s_fixture.Endpoint, true, true, Panel.Clear, true);
        void Reject(string name, Monitor.Witness invalid)
        {
            try { Monitor.Validate(s_fixture.Endpoint, new(Snapshot(new(0, true, false)), source, invalid), 10, 20); }
            catch (InvalidDataException) { cases.Add(name); return; }
            throw new InvalidOperationException("Accepted " + name);
        }
        Reject("stale panel", witness with { Timestamp = 9 });
        Reject("future panel", witness with { Timestamp = 21 });
        Reject("hidden panel", witness with { Visible = Panel.Unknown });
        Reject("wrong observed ID", witness with { Endpoint = "opaque-a" });
        Reject("returned mix changed", witness with { Compatible = false });

        // A 250 ms read followed by a 151 ms interval is unsafe even though
        // neither the read nor the completion-to-completion gap exceeds 400 ms.
        foreach (int end in new[] { 400, 401 })
        {
            var c = new PlaybackRecoveryController(s_fixture);
            var observation = new PlaybackRecoveryController.Observation(s_fixture.Session, s_fixture.Epoch,
                s_fixture.StorageRevision, true, false, true);
            c.Observe(0, 250, Snapshot(new(250, true, false)), observation);
            try
            {
                c.Observe(350, end, Snapshot(new(end, true, false)), observation);
                if (end != 400)
                {
                    throw new InvalidOperationException("Accepted long poll");
                }
            }
            catch (InvalidDataException ex) when (end == 401 && ex.Message == "Poll deadline")
            { cases.Add("poll span"); }
        }

        foreach (bool picture in new[] { false, true })
        {
            foreach (int end in new[] { 1500, 1501 })
            {
                var c = new PlaybackRecoveryController(s_fixture);
                var observation = new PlaybackRecoveryController.Observation(s_fixture.Session, s_fixture.Epoch,
                    s_fixture.StorageRevision, true, false, true);
                for (int tick = 0; tick <= 1200; tick += 300)
                {
                    var sample = Snapshot(new(tick, true, false));
                    if (picture)
                    {
                        sample.Metrics.EncodedFrames = 60;
                    }
                    else
                    {
                        sample.Metrics.CaptureProgressSeconds = 1;
                    }
                    c.Observe(tick, tick + 20, sample, observation);
                }
                try
                {
                    c.Observe(1490, end, Snapshot(new(end, true, false)), observation);
                    if (end != 1500)
                    {
                        throw new InvalidOperationException("Accepted late counter return");
                    }
                }
                catch (InvalidDataException ex) when (end == 1501 && ex.Message == "Video stalled")
                { cases.Add(picture ? "late picture return" : "late clock return"); }
            }
        }

        // Real elapsed time and threads, including the two blocking durations
        // measured during the earlier audio-only run. No interpolated polls.
        foreach (string scenario in new[] { "stop", "cue fault", "missing observation",
            "stop before prompt", "stale prompt", "success" })
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            int active = 0, closed = 0, polls = 0, maxSpan = 0, previous = 0;
            int[] during = [0, 0];
            var prompts = new List<Phase>();
            Record(new { scenario });
            bool transition = false;
            void Trace(object entry)
            {
                Record(entry);
                if (scenario is not ("stop before prompt" or "stale prompt")
                    || JsonSerializer.SerializeToElement(entry).GetProperty("kind").GetString() != "transition")
                {
                    return;
                }
                transition = true;
                if (scenario == "stop before prompt")
                {
                    stop.Cancel();
                }
                else
                {
                    Thread.Sleep(410);
                }
            }
            bool lastAway = false;
            long ready = Stopwatch.GetTimestamp();
            int Now() => (int)Stopwatch.GetElapsedTime(ready).TotalMilliseconds;
            Monitor.Sample Read(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                int at = Now();
                int cue = Volatile.Read(ref active);
                if (cue != 0)
                {
                    during[cue - 1]++;
                    if (scenario == "stop")
                    {
                        stop.Cancel();
                    }
                }
                bool away = prompts.Count is 1 or 2;
                // The device inventory leads the worker by one sample.
                bool missing = lastAway;
                lastAway = away;
                polls++;
                var view = scenario == "missing observation" ? Panel.Unknown : missing ? Panel.Unavailable : Panel.Clear;
                var status = Snapshot(new(at, !away, missing));
                var w = new Monitor.Witness(Stopwatch.GetTimestamp(), s_fixture.Endpoint, !away, true,
                    view, !away && !missing);
                maxSpan = Math.Max(maxSpan, Now() - previous);
                previous = at;
                return new(status, source, w);
            }
            void Play(Phase phase, CancellationToken token)
            {
                if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                {
                    throw new InvalidOperationException("Cue requires STA");
                }
                int which = phase == Phase.Baseline ? 1 : 2;
                Volatile.Write(ref active, which);
                try
                {
                    if (scenario == "cue fault")
                    {
                        throw new IOException("Injected cue fault");
                    }
                    if (NamedCalibrationTone.Chirp().Length != 96000)
                    {
                        throw new InvalidOperationException("Cue size");
                    }
                    if (token.WaitHandle.WaitOne(which == 1 ? 1182 : 1174))
                    {
                        token.ThrowIfCancellationRequested();
                    }
                }
                finally
                {
                    Volatile.Write(ref active, 0);
                    Interlocked.Increment(ref closed);
                }
            }

            try
            {
                Monitor.Run(s_fixture, ready, Read, Play, (p, _) => prompts.Add(p), Trace, stop.Token);
                if (scenario != "success" || !prompts.SequenceEqual(new[] { Phase.Disconnect, Phase.Hold, Phase.Reconnect, Phase.Restored })
                    || during.Min() < 2 || closed != 2 || active != 0)
                {
                    throw new InvalidOperationException("Missing concurrent observations or cue closure");
                }
                Record(new { polls, during, closed, maxSpan, elapsed = Now() });
                Console.WriteLine($"Observed {polls} polls including {during[0]} and {during[1]} during cues.");
            }
            catch (OperationCanceledException) when (scenario == "stop" && during[0] > 0) { cases.Add(scenario); }
            catch (OperationCanceledException) when (scenario == "stop before prompt" && transition) { cases.Add(scenario); }
            catch (TimeoutException ex) when (scenario == "stale prompt" && transition
                && ex.Message == "Expired observation") { cases.Add(scenario); }
            catch (IOException ex) when (scenario == "cue fault" && ex.InnerException?.Message == "Injected cue fault")
            { cases.Add(scenario); }
            catch (InvalidDataException ex) when (scenario == "missing observation"
                && ex.Message == "Missing, stale or incompatible observation") { cases.Add(scenario); }
            if (active != 0 || scenario != "success" && (prompts.Count != 0 || closed != (scenario == "missing observation" ? 0 : 1)))
            {
                throw new InvalidOperationException("Cue cleanup or unexpected operator prompt");
            }
        }
        Record(new { simulated = true, passed = true, cases });
        Console.WriteLine($"Passed {cases.Count} rejection checks. Synthetic observations only.");
        return 0;
    }
}
