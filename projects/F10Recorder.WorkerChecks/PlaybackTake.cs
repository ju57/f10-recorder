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
        Func<long> now100ns, Func<byte, long> present, Action advance, Action check, CancellationToken token,
        Action atCutoff = null)
    {
        long origin = 0, last = 0, nextCheck = 0;
        var cues = new List<PlaybackSignal.Presentation>();
        PlaybackWitnessStartup first = null, second = null;
        byte visible = 0;
        (IPlaybackPacketSink, IPlaybackPacketSink) Begin()
        {
            check();
            origin = now100ns();
            return (first = new(a, false, origin), second = new(b, true, origin));
        }
        bool Step()
        {
            token.ThrowIfCancellationRequested();
            long now = now100ns();
            Require(now >= origin && now >= last && (last == 0 || now - last < 1500000), "Signal controller stalled.");
            last = now;
            if (cues.Count == 0)
            {
                first.Check(now);
                second.Check(now);
            }
            if (now - origin >= 600000000)
            {
                Require(now - origin <= 600500000, "Missed the Save boundary.");
                atCutoff?.Invoke();
                return false;
            }
            if (now >= nextCheck)
            {
                check();
                nextCheck = now + 2500000;
            }
            byte next = PlaybackSignal.Marker(now - origin);
            if (next != visible)
            {
                long observed = present(next);
                Require(observed >= now && observed <= now100ns(), "Invalid display observation.");
                if (next != 0) cues.Add(new(next, observed));
                visible = next;
            }
            advance();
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
        Action check, CancellationToken token)
    {
        void Health()
        {
            pump();
            check();
            var current = status();
            controller.CheckStatus(current);
            Require(current.Ready && current.Metrics.CaptureProcessId > 0 && !current.Saving, "Capture lost readiness.");
        }
        var before = status();
        controller.CheckStatus(before);
        long originQpc = Stopwatch.GetTimestamp();
        WorkerRequest request = null;
        var take = RunSignalTake(a, b, (id, other) => new PlaybackSignalPort(id, other),
            () => SignalTime(Stopwatch.GetTimestamp()), marker => SignalTime(surface.PresentPlaybackMarker(marker)),
            () => { pump(); Thread.Sleep(2); }, Health, token,
            () => request = new WorkerRequest { Command = "save", AfterEvent = before.Sequence }.ForDispatch());
        Health();
        Require(take.Origin >= SignalTime(originQpc) && request != null, "Unexpected signal clock.");
        PlaybackSignal.CheckTimeline(take.Origin, take.Timeline, SignalTime(request.ReplayTriggerQpc));
        var saved = controller.Save(before.Sequence, pump, request);
        PlaybackSignal.CheckTimeline(take.Origin, take.Timeline, SignalTime(saved.Requested));
        CheckPlaybackClock(Path.Combine(data, "worker.log"), sessionDirectory, saved);
        return (take, saved);
    }
}
