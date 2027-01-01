using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    internal sealed record PlaybackPublication(string Instance, Guid Session, Guid Request,
        long Frequency, long Requested, long Created, long Observed, double Start, double End,
        string File, long Bytes, string Sha256);

    static long SignalTime(long qpc) => checked((long)((Int128)qpc * 10000000 / Stopwatch.Frequency));

    // The trigger is stamped inside WorkerProtocol.ForDispatch. Never substitute
    // the local click, ack receipt, export completion or latest buffered time.
    static void CheckPlaybackClock(string log, string directory, PlaybackPublication saved)
    {
        TrustedStorage.ValidateFile(log);
        Require(new FileInfo(log).Length is > 0 and <= 4194304, "Missing or oversized worker clock evidence.");
        var calls = Regex.Matches(File.ReadAllText(log), @"Replay save trigger: QPC=(\d+); session=([^;\r\n]+); cutoff=([0-9.eE+-]+); timeline=media-clock; epoch=(\d+); frequency=(\d+)");
        Require(calls.Count == 1, "Expected exactly one media clock trigger.");
        var g = calls[0].Groups;
        long epoch = long.Parse(g[4].Value, CultureInfo.InvariantCulture);
        Require(g[2].Value == directory && long.Parse(g[1].Value, CultureInfo.InvariantCulture) == saved.Requested
            && long.Parse(g[5].Value, CultureInfo.InvariantCulture) == saved.Frequency && epoch > 0 && epoch < saved.Requested
            && double.Parse(g[3].Value, CultureInfo.InvariantCulture) == saved.End
            && Math.Abs((saved.Requested - epoch) / (double)saved.Frequency - saved.End) < .000001,
            "Wire and capture cutoffs disagree.");
    }

    static void CheckAdmission(WorkerReply ack, long before, long after)
    {
        Require(ack.Error == null && ack.ReplayAccepted == true && ack.ReplayQueued == false
            && ack.ReplayRequestId is Guid id && id != Guid.Empty && ack.ReplaySessionId is Guid session && session != Guid.Empty
            && ack.ReplayRequestedQpc >= before && ack.ReplayRequestedQpc <= after
            && ack.ReplayRequestedSeconds == 60 && ack.ReplayRequestStart is double start && start >= 0
            && ack.ReplayRequestEnd is double end && Math.Abs(end - start - 60) < .000001,
            "One complete immediate Save required. " + (ack.Error ?? ack.ReplayRejection));
    }

    static void CheckSaved(WorkerReply ack, WorkerEvent done, long observed, long sequence)
    {
        Require(done.Kind == "saved" && done.Sequence > sequence && done.ReplayRequestId == ack.ReplayRequestId
            && done.ReplayRequestedQpc == ack.ReplayRequestedQpc && done.CreatedQpc >= ack.ReplayRequestedQpc
            && done.CreatedQpc <= observed && done.Success && done.ReplayOutcome == "Saved",
            "Wrong or unsuccessful publication. " + done.Message);
    }

    static (long Bytes, string Digest) CheckPublishedFile(string output, string file)
    {
        Require(Path.IsPathFullyQualified(file) && Path.GetFullPath(file) == file
            && (Path.GetDirectoryName(file) == output || Path.GetDirectoryName(Path.GetDirectoryName(file)) == output)
            && !File.GetAttributes(Path.GetDirectoryName(file)).HasFlag(FileAttributes.ReparsePoint)
            && Regex.IsMatch(Path.GetFileName(file),
                @"^Replay-\d{4}-\d\d-\d\d-\d\d-\d\d-\d\d-\d{3}-[0-9a-f]{6}\.mp4$")
            && Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).SequenceEqual([file]),
            "Expected one private final replay.");
        TrustedStorage.ValidateFile(file);
        using var lease = File.OpenRead(file);
        Require(lease.Length is > 1000 and <= 512000000, "Replay outside size bound.");
        return (lease.Length, HashFile(file));
    }

    static Func<WorkerRequest, CancellationToken, WorkerReply> PlaybackTransport(string data) => (request, token) =>
    {
        request.AttachUi = true;
        return WorkerProtocol.SendAsync(data, request, token).GetAwaiter().GetResult();
    };

    sealed class PlaybackSaveController(Func<WorkerRequest, CancellationToken, WorkerReply> send, Settings settings,
        string instance, long launched, Action poll, CancellationToken token, Func<long> testTime = null, int capturePid = 0)
    {
        bool _issued;
        long Timestamp() => testTime?.Invoke() ?? Stopwatch.GetTimestamp();

        internal static void Deadline(long start, long now, int seconds)
        {
            if (now < start || Stopwatch.GetElapsedTime(start, now) > TimeSpan.FromSeconds(seconds))
            {
                throw new TimeoutException("Playback controller deadline exceeded.");
            }
        }

        internal void CheckStatus(WorkerStatus status)
        {
            Require(status?.Instance == instance && !string.IsNullOrEmpty(instance) && !status.Paused && !status.Applying
                && !status.Stopping && status.Config?.PlaybackEndpointId == settings.PlaybackEndpointId
                && status.Config.SystemAudio && status.Config.ReplayMinutes == 1
                && status.Config.OutputDirectory == settings.OutputDirectory
                && status.Metrics?.WorkerProcessId == Environment.ProcessId && !status.Metrics.ReplayStorageSafetyHeld
                && status.Metrics.CaptureProcessId == capturePid && status.Ready == (capturePid > 0)
                && !status.Metrics.PlaybackUnavailable && !status.Metrics.PlaybackFormatMismatch,
                "Worker, endpoint or storage state changed.");
        }

        // Even when the admission reply is lost, the exact dispatch timestamp
        // belongs to this one client. Drain only that request before Quit.
        void Settle(long trigger)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            bool canceled = false;
            int idle = 0;
            while (true)
            {
                cleanup.Token.ThrowIfCancellationRequested();
                var status = send(new(), cleanup.Token).Status;
                Require(status?.Instance == instance && status.Metrics?.WorkerProcessId == Environment.ProcessId,
                    "Cannot reconcile a different worker.");
                var request = status.ReplayRequests.SingleOrDefault(r => r.RequestedQpc == trigger);
                if (request != null && !canceled)
                {
                    canceled = true;
                    send(new() { Command = "cancelReplay", ReplayRequestId = request.RequestId }, cleanup.Token);
                }
                idle = !status.Saving && status.ReplayRequests.Length == 0 ? idle + 1 : 0;
                if (idle == 2)
                {
                    return;
                }
                cleanup.Token.WaitHandle.WaitOne(35);
            }
        }

        internal PlaybackPublication Save(long sequence, Action pump = null, WorkerRequest stamped = null,
            Action afterAdmission = null)
        {
            Require(!_issued, "A second Save is prohibited.");
            token.ThrowIfCancellationRequested();
            poll();
            token.ThrowIfCancellationRequested();
            long before = stamped?.ReplayTriggerQpc ?? Timestamp();
            Deadline(launched, before, 90);
            _issued = true;
            var outgoing = stamped ?? new WorkerRequest { Command = "save", AfterEvent = sequence }.ForDispatch();
            Require(outgoing.Command == "save" && outgoing.AfterEvent == sequence, "Unbound Save request.");
            Deadline(before, Timestamp(), 1);
            if (testTime != null)
            {
                outgoing.ReplayTriggerQpc = before;
            }
            using var resultTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            resultTimeout.CancelAfter(TimeSpan.FromSeconds(60) - Stopwatch.GetElapsedTime(before, Timestamp()));
            bool terminal = false;
            try
            {
                WorkerReply ack;
                try { ack = send(outgoing, resultTimeout.Token); }
                finally { afterAdmission?.Invoke(); }
                CheckAdmission(ack, before, Timestamp());
                long trigger = ack.ReplayRequestedQpc.Value;
                Require(trigger == outgoing.ReplayTriggerQpc, "Different request trigger.");
                Deadline(launched, trigger, 90);
                for (var reply = ack; ; reply = send(new() { AfterEvent = sequence }, resultTimeout.Token))
                {
                    long observed = Timestamp();
                    Deadline(trigger, observed, 60);
                    token.ThrowIfCancellationRequested();
                    pump?.Invoke();
                    poll();
                    Require(reply.Error == null, reply.Error);
                    var status = reply.Status;
                    CheckStatus(status);
                    foreach (var item in status.Events)
                    {
                        if (item.Sequence <= sequence)
                        {
                            continue;
                        }
                        Require(item.Sequence == sequence + 1, "Worker event gap.");
                        if (item.Kind == "saved")
                        {
                            CheckSaved(ack, item, observed, sequence);
                            terminal = true;
                            var metrics = status.Metrics;
                            Require(metrics.LastSaveRequestId == ack.ReplayRequestId && metrics.LastSaveStart == ack.ReplayRequestStart
                                && metrics.LastSaveEnd == ack.ReplayRequestEnd && !status.Events.Any(e =>
                                    e.Kind == "saved" && e.Sequence > item.Sequence), "Publication metrics mismatch.");
                            var file = CheckPublishedFile(settings.OutputDirectory, item.Message);
                            Require(file.Bytes == metrics.LastSaveBytes, "Publication length changed.");
                            return new(instance, ack.ReplaySessionId.Value, ack.ReplayRequestId.Value, Stopwatch.Frequency,
                                trigger, item.CreatedQpc, observed, ack.ReplayRequestStart.Value, ack.ReplayRequestEnd.Value,
                                item.Message, file.Bytes, file.Digest);
                        }
                        sequence = item.Sequence;
                    }
                    token.WaitHandle.WaitOne(25);
                    token.ThrowIfCancellationRequested();
                    Deadline(trigger, Timestamp(), 60);
                }
            }
            finally
            {
                if (!terminal)
                {
                    Settle(outgoing.ReplayTriggerQpc);
                }
            }
        }
    }
}
