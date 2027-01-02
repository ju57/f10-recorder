using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void CheckControllerFaults(string root, Settings settings, PlaybackPublication saved,
        PlaybackSaveController completed)
    {
        var faults = new Dictionary<string, string>();
        void Reject<T>(string name, Action action) where T : Exception
        {
            try { action(); }
            catch (T e) { faults.Add(name, e.Message); return; }
            throw new IOException("Unexpected acceptance of " + name);
        }
        Reject<IOException>("second-request", () => completed.Save(0));
        Require(PlaybackSwitchCommand(["--playback-switch-take", "a", "b", "c", "d", "e", "f", "g", "h", "i", "j"]) == 2,
            "An unarmed take was accepted.");
        Reject<IOException>("stale-refresh", () => GpuPacingSource.MarkerTimestamp(3, 3, 30, 31, 100, 105, 110));
        Reject<IOException>("wrong-present", () => GpuPacingSource.MarkerTimestamp(3, 2, 30, 30, 100, 105, 110));
        Reject<IOException>("future-presentation", () => GpuPacingSource.MarkerTimestamp(3, 3, 30, 30, 100, 120, 110));
        Reject<IOException>("foreign-output", () => CheckPublishedFile(settings.OutputDirectory, Path.Combine(root, "other.mp4")));
        var ack = new WorkerReply { ReplayAccepted = true, ReplayQueued = false, ReplayRequestId = saved.Request,
            ReplaySessionId = saved.Session, ReplayRequestedQpc = saved.Requested, ReplayRequestedSeconds = 60,
            ReplayRequestStart = saved.Start, ReplayRequestEnd = saved.End };
        CheckAdmission(ack, saved.Requested, saved.Observed);
        ack.ReplayRequestStart += .2;
        Reject<IOException>("short-history", () => CheckAdmission(ack, saved.Requested, saved.Observed));
        ack.ReplayRequestStart = saved.Start;
        Reject<IOException>("stale-trigger", () => CheckAdmission(ack, saved.Requested + 1, saved.Observed));
        var done = new WorkerEvent { Kind = "saved", Sequence = 2, Success = true, ReplayOutcome = "Saved",
            ReplayRequestId = saved.Request, ReplayRequestedQpc = saved.Requested, CreatedQpc = saved.Created };
        CheckSaved(ack, done, saved.Observed, 1);
        Reject<IOException>("stale-event", () => CheckSaved(ack, done, saved.Observed, 2));
        done.ReplayRequestId = Guid.NewGuid();
        Reject<IOException>("foreign-request", () => CheckSaved(ack, done, saved.Observed, 1));
        done.ReplayRequestId = saved.Request;
        done.ReplayRequestedQpc++;
        Reject<IOException>("wrong-cutoff", () => CheckSaved(ack, done, saved.Observed, 1));
        done.ReplayRequestedQpc = saved.Requested;
        done.Success = false;
        Reject<IOException>("failed-publication", () => CheckSaved(ack, done, saved.Observed, 1));

        // A retained source uses reported progress. Exercise media-clock parsing
        // separately with a synthetic epoch, never classify it as a live log.
        string path = Path.Combine(root, "synthetic-clock.log");
        long epoch = saved.Requested - checked((long)(saved.End * saved.Frequency));
        string entry = FormattableString.Invariant($"Replay save trigger: QPC={saved.Requested}; session={root}; cutoff={saved.End:R}; timeline=media-clock; epoch={epoch}; frequency={saved.Frequency}");
        File.WriteAllText(path, entry);
        CheckPlaybackClock(path, root, saved);
        Reject<IOException>("clock-drift", () => CheckPlaybackClock(path, root, saved with { End = saved.End + .01 }));
        Reject<IOException>("wrong-session", () => CheckPlaybackClock(path, root + "-other", saved));

        long time = saved.Requested;
        int calls = 0, cancels = 0, drains = 0;
        bool pending = false, lost = false;
        using var stopped = new CancellationTokenSource();
        WorkerReply Fake(WorkerRequest request, CancellationToken delivery)
        {
            delivery.ThrowIfCancellationRequested();
            if (request.Command == "status")
            {
                if (!pending)
                {
                    drains++;
                }
                return new() { Status = new() { Instance = saved.Instance, Metrics = new() { WorkerProcessId = Environment.ProcessId },
                    Saving = pending || drains == 1, ReplayRequests = pending
                        ? [new(saved.Request, saved.Session, saved.Requested, saved.End, "Saving")] : [] } };
            }
            if (request.Command == "cancelReplay" && request.ReplayRequestId == saved.Request)
            {
                cancels++;
                pending = false;
                return new();
            }
            Require(request.Command == "save", "Unexpected simulated call.");
            calls++;
            pending = true;
            if (lost)
            {
                stopped.Cancel();
                delivery.ThrowIfCancellationRequested();
            }
            time += Stopwatch.Frequency * 61;
            return ack;
        }
        PlaybackSaveController FakeController(long start, CancellationToken token) =>
            new(Fake, settings, saved.Instance, start, () => { }, token, () => time);
        Reject<TimeoutException>("before-save", () => FakeController(time - 91 * Stopwatch.Frequency, default).Save(0));
        Reject<OperationCanceledException>("operator-stop", () => FakeController(time, new(true)).Save(0));
        Require(calls == 0 && cancels == 0, "Request after stop.");
        Reject<TimeoutException>("result-timeout", () => FakeController(time, default).Save(0));
        Require(calls == 1 && cancels == 1 && drains == 3, "Timeout did not settle exactly one owned request.");
        time = saved.Requested;
        lost = true;
        drains = 0;
        Reject<OperationCanceledException>("lost-ack", () => FakeController(time, stopped.Token).Save(0));
        Require(calls == 2 && cancels == 2 && drains == 3 && !pending, "Unconfirmed admission cleanup failed.");
        Reject<TimeoutException>("shutdown-timeout", () => PlaybackSaveController.Deadline(time, time + 31 * Stopwatch.Frequency, 30));
        Write(Path.Combine(root, "controls.json"), new { faults, simulatedCalls = calls, simulatedCancellations = cancels, drains });
    }
}
