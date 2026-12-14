using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    sealed record SignalTake(long Origin, PlaybackSignal.Presentation[] Timeline,
        PlaybackSignalWitness.Observation[] A, PlaybackSignalWitness.Observation[] B, double[] SpreadMs,
        PlaybackWitnessStartup.Evidence StartupA, PlaybackWitnessStartup.Evidence StartupB);

    // Time and packet delivery are injected together, so exercising this loop
    // with a virtual clock never needs a display or an initialized audio client.
    static SignalTake RunSignalTake(string a, string b, Func<string, bool, IPlaybackSignalPort> open,
        Func<long> now100ns, Func<byte, PlaybackPresentation, long> present, Action<long> advance, Action check,
        CancellationToken token, Action atCutoff = null, PlaybackSchedule schedule = null)
    {
        long origin = 0, last = 0, nextCheck = 0;
        var cues = new List<PlaybackSignal.Presentation>();
        PlaybackWitnessStartup first = null, second = null;
        byte visible = 0;
        (IPlaybackPacketSink, IPlaybackPacketSink) Begin()
        {
            check();
            origin = now100ns();
            // Cues start on 250 ms boundaries and return to black 100 ms
            // later. Place health checks midway through the remaining gap.
            nextCheck = origin + 1750000;
            if (schedule != null) schedule.Origin100ns = origin;
            return (first = new(a, false, origin), second = new(b, true, origin));
        }
        bool Step()
        {
            token.ThrowIfCancellationRequested();
            long now = now100ns();
            if (schedule != null) schedule.LastLoop100ns = now;
            Require(now >= origin && now >= last && (last == 0 || now - last < 1500000), "Signal controller stalled.");
            last = now;
            if (cues.Count == 0)
            {
                first.Check(now);
                second.Check(now);
            }
            // A late wake can skip even the entire visible interval. Do not
            // submit a different marker or prepare a Save for a missed cue.
            if (cues.Count < PlaybackSignal.CueMs.Length &&
                now - origin > PlaybackSignal.CueMs[cues.Count] * 10000L + PlaybackSignal.CueTolerance)
                throw new IOException("Missing, late or reordered visual cue.");
            if (now - origin >= 600000000)
            {
                if (schedule != null) schedule.Cutoff100ns = now;
                Require(now - origin <= 600500000, "Missed the Save boundary.");
                atCutoff?.Invoke();
                return false;
            }
            if (now >= nextCheck)
            {
                check();
                nextCheck += 2500000; // Keep the original phase across late wake-ups.
            }
            byte next = PlaybackSignal.Marker(now - origin);
            if (next != visible)
            {
                var transition = schedule?.Enter(next, now);
                long observed = present(next, transition);
                if (transition != null) transition.Observed100ns = observed;
                Require(observed >= now && observed <= now100ns(), "Invalid display observation.");
                if (next != 0)
                {
                    var cue = new PlaybackSignal.Presentation(next, observed);
                    PlaybackSignal.CheckCue(origin, cues.Count, cue);
                    cues.Add(cue);
                }
                visible = next;
            }
            long due = visible != 0 ? PlaybackSignal.CueMs[cues.Count - 1] * 10000L + PlaybackSignal.MarkerDuration
                : cues.Count < PlaybackSignal.CueMs.Length ? PlaybackSignal.CueMs[cues.Count] * 10000L : 600000000;
            advance(origin + due);
            return true;
        }
        try
        {
            PlaybackSignalPair.Run(a, b, open, Begin, Step, token);
            // Validate the completed schedule before issuing the only request.
            // The returned trigger is checked separately against this same origin.
            long finished = last;
            var left = first.Verify(cues, finished);
            var right = second.Verify(cues, finished);
            return new(origin, cues.ToArray(), left, right, PlaybackSignalWitness.VerifyOverlap(left, right),
                first.Ready, second.Ready);
        }
        finally { first?.Dispose(); second?.Dispose(); }
    }

    // The covered surface stays up until the enclosing worker has joined.
    static (SignalTake Take, PlaybackPublication Saved) MeasurePlaybackTake(GpuPacingSource surface, Action pump, string data,
        string sessionDirectory, string a, string b, PlaybackSaveController controller, Func<WorkerStatus> status,
        Action check, CancellationToken token, PlaybackSchedule schedule)
    {
        void ValidateStatus()
        {
            var current = status();
            controller.CheckStatus(current);
            Require(current.Ready && current.Metrics.CaptureProcessId > 0 && !current.Saving, "Capture lost readiness.");
        }
        void Health() => schedule.Health(pump, check, ValidateStatus);
        using var timer = new PlaybackWait();
        Action<long> pause = timer.Pause;
        void Advance(long deadline) => schedule.Wait(pump, deadline, pause);
        var before = status();
        controller.CheckStatus(before);
        long originQpc = Stopwatch.GetTimestamp();
        WorkerRequest request = null;
        var take = RunSignalTake(a, b, (id, other) => new PlaybackSignalPort(id, other),
            () => SignalTime(Stopwatch.GetTimestamp()), (id, timing) => SignalTime(surface.PresentPlaybackMarker(id, timing, timer)),
            Advance, Health, token,
            () => request = new WorkerRequest { Command = "save", AfterEvent = before.Sequence }.ForDispatch(), schedule);
        Health();
        Require(take.Origin >= SignalTime(originQpc) && request != null, "Unexpected signal clock.");
        PlaybackSignal.CheckTimeline(take.Origin, take.Timeline, SignalTime(request.ReplayTriggerQpc));
        var saved = controller.Save(before.Sequence, pump, request);
        PlaybackSignal.CheckTimeline(take.Origin, take.Timeline, SignalTime(saved.Requested));
        CheckPlaybackClock(Path.Combine(data, "worker.log"), sessionDirectory, saved);
        return (take, saved);
    }
}
