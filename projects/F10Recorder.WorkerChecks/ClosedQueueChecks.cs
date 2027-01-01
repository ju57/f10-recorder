using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace F10Recorder;

internal static class ClosedQueueChecks
{
    // SHA-256 over the concatenated uppercase file digests, in numeric order then segments.csv.
    const string Fixture = "57B953D319C4E2231406D6ECE41494FDC5A6743198F11E83859E8540A0AA2EF8";
    static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
    static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new IOException(message);
        }
    }
    static WorkerReply Call(string data, WorkerRequest request)
    {
        var reply = WorkerProtocol.CallAsync(data, request).GetAwaiter().GetResult();
        Check(reply.Version == 10, "Closed worker protocol changed.");
        Check(reply.Error == null, reply.Error);
        return reply;
    }
    internal static int Attach(string data)
    {
        var status = Call(data, new() { AttachUi = true }).Status;
        Console.WriteLine(JsonSerializer.Serialize(status.ReplayRequests, WorkerProtocol.Json));
        return 0;
    }
    static void Disconnect(string data, ReplayRequestStatus[] expected)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(ClosedQueueChecks).Assembly.Location);
        }
        start.ArgumentList.Add("--closed-queue-attach");
        start.ArgumentList.Add(data);
        using var child = Process.Start(start);
        Check(child.WaitForExit(12000) && child.ExitCode == 0, "Attach client failed.");
        var seen = JsonSerializer.Deserialize<ReplayRequestStatus[]>(child.StandardOutput.ReadToEnd(), WorkerProtocol.Json);
        Check(expected.SequenceEqual(seen), "Different requests on independent client.");
    }
    internal static int Run(string root, string fixture, bool newFootage = false, bool cancellation = false)
    {
        Check(!Directory.Exists(root) && !File.Exists(root), "Fresh test root required.");
        const long budget = 2_200_000_000, stop = 2_000_000_000, floor = 64_500_000_000;
        var footprint = RecordingFootprint.Declare(root, budget, stop, floor);
        using var disk = footprint.Begin(root, budget, stop, floor, budget);
        TrustedStorage.CreatePrivateDirectory(root);
        var copies = new TrialCopies(root);
        var watch = Stopwatch.StartNew();
        var trace = new List<object>();
        void Poll()
        {
            disk.PollOutput();
            Check(watch.Elapsed < TimeSpan.FromSeconds(150)
                && new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace > 150_000_000_000,
                "Time or storage limit.");
        }
        void Report(string file, object value)
        {
            using var output = File.Open(Path.Combine(root, file), FileMode.CreateNew);
            JsonSerializer.Serialize(output, value, WorkerProtocol.Json);
        }
        try
        {
            Report("recording-footprint.json", new { footprint, fixture = Fixture,
                build = typeof(ClosedQueueChecks).Assembly.ManifestModule.ModuleVersionId,
                disposable = "Only the verified staged engine copy after worker and decoder closure" });
            RunCase(root, fixture, copies, Poll, trace, newFootage, cancellation);
            copies.Finish(true, Poll);
            Report("passed.json", new { trace, fixture = Fixture, newFootage, cancellation, capture = false, calibration = false });
            disk.Completed = true;
            return 0;
        }
        catch (Exception error)
        {
            Report("failed.json", new { trace, error = error.ToString() });
            copies.Finish(false, Poll);
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    static void RunCase(string root, string fixture, TrialCopies copies, Action poll, List<object> trace, bool newFootage, bool cancellation)
    {
        poll();
        string Dir(string name)
        {
            string path = Path.Combine(root, name);
            TrustedStorage.CreatePrivateDirectory(path);
            return path;
        }
        string data = Dir("profile"), before = Dir("original"), after = Dir("edited");
        ProfileOwnership.RootDirectory = Dir("authority");
        MediaDependency.RootDirectory = Dir("media");
        RecorderRuntime.CaptureArgumentProbe = _ => throw new IOException("No acquisition.");
        CaptureSession.StartingForChecks = _ => throw new IOException("No acquisition.");
        var pin = Path.Combine(AppContext.BaseDirectory, "engine", "ffmpeg-queue.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(MediaDependency.ExecutablePath));
        using var lease = TrialCopies.OpenFixture(pin, MediaDependency.ExecutableSha256.ToUpperInvariant());
        copies.Create(pin, MediaDependency.ExecutablePath, 0, lease.Length, poll);
        var settings = new Settings { ReplayMinutes = 1, OutputDirectory = before, ScreenshotDirectory = Dir("screenshots") };
        RecordingProfile.Load(data).Commit(settings, false, false, false);
        var buffer = Dir(Path.Combine("profile", "buffer"));
        var names = Enumerable.Range(0, 62).Select(i => $"chunk-{i:D9}.ts").Append("segments.csv").ToArray();
        var hashes = names.Select(n => Hash(Path.Combine(fixture, n))).ToArray();
        Check(Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Concat(hashes)))) == Fixture, "Wrong fixture.");
        QueueFixtureSource Source(string name, params double[] ends)
        {
            var directory = Path.Combine(buffer, name);
            TrustedStorage.CreatePrivateDirectory(directory);
            for (int i = 0; i < names.Length; i++)
            {
                poll();
                string output = Path.Combine(directory, names[i]);
                using var input = TrialCopies.OpenFixture(Path.Combine(fixture, names[i]), hashes[i]);
                using (var stream = File.Open(output, FileMode.CreateNew)) input.CopyTo(stream);
                Check(Hash(output) == hashes[i], "Fixture copy mismatch.");
            }
            var info = new ReplaySessionInfo(directory, Path.Combine(directory, "segments.csv"), 60, 2, 60, "h264_nvenc", ".ts", false, true);
            return new(CaptureSession.OpenRetainedForQualification(info, "generated-queue", 60.75), ends, newFootage ? 10 : 30);
        }
        var original = cancellation
            ? Source("initial", 4.75, 5.25, 5.75, 6.75, 7.25, 7.5, 7.75, 8.75, 9.75, 11.75, 24.75, 25.75, 27.75)
            : newFootage
            ? Source("initial", 4.75, 5.25, 5.75, 7.75, 9.75, 11.75, 24.75, 25.75, 27.75)
            : Source("initial", 8.75, 10.75, 14.75);
        var replacement = newFootage ? Source("replacement", 13.75, 14.25, 16.75) : Source("replacement", 6.75, 7.25, 9.75, 9.75);
        var sources = new Queue<QueueFixtureSource>([original, replacement]);
        using var hold = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var replace = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        using var invalidated = new ManualResetEventSlim();
        using var detach = new ManualResetEventSlim();
        var exports = new List<(double Start, double End)>();
        original.OnStop = stopped.Set;
        var exporters = new List<string>();
        original.BeforeExport = request => Observe("initial", request);
        replacement.BeforeExport = request => Observe("replacement", request);
        void Observe(string source, ReplayExportRequest request)
        {
            bool injectFailure = newFootage && request.Interval.End == 7.75;
            if (!injectFailure && !(cancellation && request.Interval.End is 6.75 or 7.25 or 7.5))
            {
                lock (exports)
            {
                exporters.Add(source);
                exports.Add((request.Interval.Start, request.Interval.End));
            }
            }
            entered.Set();
            Check(hold.Wait(TimeSpan.FromSeconds(30)), "Export gate timeout.");
            if (injectFailure)
            {
                Check(request.Preparation is { Joined: false }, "Failure did not exercise a live staged encoder.");
                if (!cancellation)
                {
                    throw new IOException("Controlled predecessor failure.");
                }
            }
        }
        // Closed inputs have no live acquisition cost. This model never enters a catalog.
        var volume = ReplayStorage.ObserveCapacity(root);
        string scope = new('A', 64);
        var headroom = new ReplayCaptureHeadroom(scope, volume.Volume, volume.AllocationUnit, 65536, 32768, ReplayCapacityPolicy.CoverageMilliseconds);
        var model = new ReplayReferenceModel("closed-only", scope, volume.Volume, volume.AllocationUnit, 0, 0, [], headroom, 1);
        var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(data),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes),
            catalog: () => new(model, null), applicable: (_, path) => ReplayStorage.ObserveCapacity(path).Volume == volume.Volume);
        var ready = new TaskCompletionSource<(ReplayCache Cache, ReplaySessionId Id)>();
        var next = new TaskCompletionSource<ReplaySessionId>();
        var check = new ClosedReplayCheck(storage, () => sources.TryDequeue(out var source) ? source : null, (cache, id, closing) =>
        {
            bool first = ready.TrySetResult((cache, id));
            if (!first)
            {
                next.SetResult(id);
            }
            while (!closing() && !(first && replace.IsSet))
            {
                Thread.Sleep(10);
            }
            if (newFootage && first)
            {
                invalidated.Set();
                detach.Wait(TimeSpan.FromSeconds(10));
            }
        });
        var exit = new TaskCompletionSource<int>();
        var worker = new Thread(() =>
        {
            try
            {
                exit.SetResult(RecorderWorker.Run(data, false, synthetic: true, closed: check,
                    setStartup: _ => throw new IOException("Startup prohibited."),
                    screenshotSource: (_, _) => throw new IOException("Screenshots prohibited."),
                    repairEngine: () => throw new IOException("Installation prohibited.")));
            }
            catch (Exception e) { exit.SetException(e); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        WorkerStatus Status() => Call(data, new() { AttachUi = true, AfterEvent = 0 }).Status;
        var admissions = new List<WorkerReply>();
        WorkerReply Press()
        {
            long start = Stopwatch.GetTimestamp();
            var reply = Call(data, new() { Command = "save", AttachUi = true });
            trace.Add(new { reply.ReplayAccepted, reply.ReplayQueued, reply.ReplayRejection, reply.ReplayRequestId,
                reply.ReplaySessionId, reply.ReplayRequestedQpc, reply.ReplayRequestEnd, elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds });
            if (reply.ReplayAccepted == true)
            {
                admissions.Add(reply);
            }
            return reply;
        }
        int Owners()
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(ProfileOwnership.RootDirectory, "replay-volume-reservations.json")));
            return doc.RootElement.GetProperty("Owners").GetArrayLength();
        }
        var outcomes = new List<WorkerEvent>();
        WorkerReply skipped = null, failed = null;
        WorkerReply discarded = null;
        var canceled = new HashSet<Guid>();
        var cancelTargets = new List<WorkerReply>();
        ReplayStagedProcessTiming boundary = null;
        WorkerReply Cancel(Guid? request) => WorkerProtocol.CallAsync(data,
            new() { Command = "cancelReplay", ReplayRequestId = request }).GetAwaiter().GetResult();
        bool skipConfirmed = false, failureConfirmed = false;
        var notices = new List<string>();
        long cursor = 0;
        void WaitFor(int count)
        {
            while (outcomes.Count < count || (skipped != null && !skipConfirmed) || (failed != null && !failureConfirmed)
                || canceled.Count < cancelTargets.Count)
            {
                poll();
                var status = Call(data, new() { AttachUi = true, AfterEvent = cursor }).Status;
                var rows = status.ReplayRequests;
                Check(status.Saving == (rows.Length > 0) && status.Saving == (status.Metrics.ReplaySaveState == "Accepted")
                    && rows.All(r => r.RequestId != status.Metrics.LastSaveRequestId)
                    && rows.Length <= 3 && rows.Skip(1).All(r => r.State == "Queued")
                    && (rows.Length == 0 || rows[0].State != "Queued"),
                    "Polling split the outstanding work, metrics and FIFO rows.");
                if (!newFootage)
                {
                    bool hasHistory = status.Metrics.BufferedSeconds >= 1;
                    Check(status.CanSave == (hasHistory && rows.Length < 3)
                        && (count != 3 || rows.Select(r => r.RequestId).SequenceEqual(
                            admissions.Take(3).TakeLast(rows.Length).Select(a => a.ReplayRequestId.Value))),
                        "Completion or promotion exposed inconsistent availability or request identity.");
                }
                foreach (var item in status.Events)
                {
                    cursor = item.Sequence;
                    if (item.Kind == "notification")
                    {
                        notices.Add(item.Message);
                        trace.Add(new { item.Title, item.Message });
                    }
                    if (item.Kind != "saved" || item.ReplayRequestId == null)
                    {
                        continue;
                    }
                    trace.Add(new { item.ReplayRequestId, item.ReplayRequestedQpc, item.ReplayRequestedUtc, item.Message, item.ReplayOutcome });
                    if (cancellation && item.ReplayOutcome == "Canceled")
                    {
                        var target = cancelTargets.SingleOrDefault(r => r.ReplayRequestId == item.ReplayRequestId);
                        Check(target != null && !item.Success && item.ReplayRequestId == target.ReplayRequestId
                            && item.ReplayRequestedQpc == target.ReplayRequestedQpc && canceled.Add(item.ReplayRequestId.Value),
                            "Wrong cancellation identity or duplicate terminal event.");
                        if (target == failed)
                        {
                            failureConfirmed = true;
                        }
                        continue;
                    }
                    if (cancellation && cancelTargets.Any(r => r.ReplayRequestId == item.ReplayRequestId))
                    {
                        throw new IOException("Unexpected cancellation outcome: " + item.ReplayOutcome + " " + item.Message);
                    }
                    if (failed != null && item.ReplayRequestId == failed.ReplayRequestId)
                    {
                        Check(!failureConfirmed && !item.Success && item.ReplayOutcome == "Failed"
                            && item.Message.Contains("Controlled predecessor failure"), "Wrong failure outcome.");
                        failureConfirmed = true;
                        continue;
                    }
                    if (skipped != null && item.ReplayRequestId == skipped.ReplayRequestId)
                    {
                        Check(!skipConfirmed && !item.Success && item.ReplayOutcome == "Skipped"
                            && item.ReplayRequestedQpc == skipped.ReplayRequestedQpc
                            && item.ReplayRequestedUtc == skipped.Status.ReplayRequests.Last().RequestedUtc,
                            "Skipped replay lost its timestamp or published a file.");
                        skipConfirmed = true;
                        continue;
                    }
                    var accepted = admissions[outcomes.Count];
                    Check(item.ReplayRequestId == accepted.ReplayRequestId && item.ReplayRequestedQpc == accepted.ReplayRequestedQpc
                        && item.Success && item.ReplayOutcome == "Saved" && item.ReplayRequestedUtc != null, "Terminal event: " + item.Message);
                    outcomes.Add(item);
                }
                Thread.Sleep(50);
            }
        }
        WorkerStatus CheckStatusRead(QueueFixtureSource source)
        {
            // Periodic status files also consume a revision. Bracket the count
            // with adjacent replies so neither a timer nor a concurrent read can skew it.
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var before = Status();
                int start = source.SegmentReads;
                var current = Status();
                int reads = source.SegmentReads - start;
                if (Status().Revision == before.Revision + 2)
                {
                    trace.Add(new { current.Revision, reads, current.CanSave, current.Saving, current.Metrics.BufferedSeconds });
                    Check(reads == 1, $"Expected one segment read per worker status, observed {reads}.");
                    return current;
                }
            }
            throw new IOException("Could not isolate a status response between periodic revisions.");
        }
        void ExerciseQueue(ReplayCache cache, ReplaySessionId id)
        {
            original.VisibleSegments = 0;
            Check(CheckStatusRead(original) is { CanSave: false, Saving: false, Metrics.BufferedSeconds: 0 },
                "Warm-up advertised a save.");
            original.VisibleSegments = 1;
            Check(CheckStatusRead(original) is { CanSave: true, Saving: false, Metrics.BufferedSeconds: 1 },
                "The first complete second did not enable saving.");
            original.VisibleSegments = int.MaxValue;
            var idle = CheckStatusRead(original);
            Check(idle.CanSave && !idle.Saving && idle.ReplayRequests.Length == 0, "Eligible idle footage unavailable.");
            var one = Press();
            var two = Press();
            var three = Press();
            var four = Press();
            Check(one.ReplayAccepted == true && one.ReplayQueued == false && two.ReplayQueued == true && three.ReplayQueued == true
                && four.ReplayAccepted == false && four.ReplayRejection == "The replay queue is full.", "Unexpected admissions.");
            Check(one.Status is { CanSave: true, Saving: true, ReplayRequests.Length: 1 }
                && two.Status is { CanSave: true, Saving: true, ReplayRequests.Length: 2 }
                && three.Status is { CanSave: false, Saving: true, ReplayRequests.Length: 3 }
                && four.Status is { CanSave: false, Saving: true }
                && three.Status.ReplayRequests.SequenceEqual(four.Status.ReplayRequests),
                "Save availability disagreed with the active export and its two waiting slots.");
            var expected = four.Status.ReplayRequests;
            Check(entered.Wait(10000) && Owners() == 3 && exports.Count == 1 && expected.Length == 3 &&
                expected.Select(r => r.State).SequenceEqual(["Exporting", "Queued", "Queued"]) &&
                expected.Select((r, i) => r.RequestId == admissions[i].ReplayRequestId && r.RequestedUtc.HasValue
                    && r.RequestedQpc == admissions[i].ReplayRequestedQpc && r.SessionId == id.Value).All(x => x), "Queue identity or owner mismatch.");
            Disconnect(data, expected);
            var reattached = Status();
            Check(reattached.Instance == four.Status.Instance && !reattached.CanSave && reattached.Saving &&
                expected.SequenceEqual(reattached.ReplayRequests), "Queue lost on reconnect.");
            var edited = reattached.Config;
            edited.OnlyNewFootage = true;
            edited.OutputDirectory = after;
            var applied = Call(data, new() { Command = "apply", Settings = edited, Value = WindowsStartup.Enabled });
            Check(applied.Status.Config.OnlyNewFootage && applied.Status.Config.OutputDirectory == after, "Preference edit failed.");
            cache.Maintain(id);
            bool Exists(int i) => File.Exists(Path.Combine(original.ReplayInfo.Directory, names[i]));
            Check(Exists(13) && !Exists(19), "Pruning did not distinguish queued and unclaimed segments.");
            replace.Set();
            Check(stopped.Wait(5000) && !next.Task.IsCompleted && !original.Released && Owners() == 3 && exports.Count == 1,
                "Retiring source released too early.");
            var retired = Status();
            Check(!retired.CanSave && retired.Saving && retired.Metrics.BufferedSeconds == 0
                && expected.SequenceEqual(retired.ReplayRequests), "Retirement hid outstanding replay work.");
            trace.Add(new { reattached = expected, retiredWhileBusy = true, protectedChunk = 13, prunedChunk = 19 });
            hold.Set();
            WaitFor(3);
            var newId = next.Task.WaitAsync(TimeSpan.FromSeconds(10)).Result;
            Check(original.Released && newId != id && Owners() == 0, "Old source did not retire.");
            hold.Reset();
            Check(Press().ReplaySessionId == newId.Value, "Replacement did not receive request.");
            skipped = Press();
            Check(skipped.ReplayQueued == true && admissions.Remove(skipped), "Expected a queued short interval.");
            hold.Set();
            WaitFor(4);
            Check(Press().ReplaySessionId == newId.Value, "Replacement checkpoint missing.");
            WaitFor(5);

            cache.StopWindowAcquisitionAsync(newId, Stopwatch.GetTimestamp()).WaitAsync(TimeSpan.FromSeconds(5))
                .GetAwaiter().GetResult();
            Check(cache.ConfirmStoppedHistory(newId) == ReplayHistoryConfirmation.Available,
                "The stopped window did not confirm its retained tail.");
            var retained = CheckStatusRead(replacement);
            Check(retained is { Ready: false, CanSave: false, Saving: false, Metrics.BufferedSeconds: 9.75 },
                "Already published retained footage was eligible again.");
            retained.Config.OnlyNewFootage = false;
            Call(data, new() { Command = "apply", Settings = retained.Config, Value = WindowsStartup.Enabled });
            Check(CheckStatusRead(replacement) is { Ready: false, CanSave: true, Saving: false, Metrics.BufferedSeconds: 9.75 },
                "Lost window hid eligible retained footage.");
        }
        void ExerciseNewFootage(ReplayCache cache, ReplaySessionId id)
        {
            void Policy(bool enabled)
            {
                var config = Status().Config;
                config.OnlyNewFootage = enabled;
                var reply = Call(data, new() { Command = "apply", Settings = config, Value = WindowsStartup.Enabled });
                Check(reply.Status.Config.OnlyNewFootage == enabled && !original.Released, "Policy edit restarted capture.");
            }
            void Save(int count, double start, double end, bool pauseDuringExport = false)
            {
                var reply = Press();
                Check(reply.ReplaySessionId == id.Value && reply.ReplayRequestStart == start && reply.ReplayRequestEnd == end,
                    $"Expected [{start},{end}] on the same session. {reply.ReplayRejection}");
                if (pauseDuringExport)
                {
                    var paused = Call(data, new() { Command = "pause", Value = true }).Status;
                    Check(paused.Paused && !paused.CanSave && paused.Saving &&
                        paused.ReplayRequests.Single().RequestId == reply.ReplayRequestId, "Pause lost the active request.");
                    hold.Set();
                }
                WaitFor(count);
                var metrics = Status().Metrics;
                Check(metrics.LastSaveRequestId == reply.ReplayRequestId && metrics.LastSaveSucceeded
                    && metrics.LastSaveStart == start && metrics.LastSaveEnd == end, "Incorrect published interval.");
            }
            Check(!Status().Config.OnlyNewFootage, "Full replay must be the default.");
            if (cancellation)
            {
                Check(Cancel(null).Error != null && Cancel(Guid.NewGuid()).Error != null
                && Status().ReplayRequests.Length == 0, "Cancellation before admission succeeded.");
            }
            hold.Set();
            Save(1, 0, 4.75);
            Policy(true);
            var shortPress = Press();
            Check(shortPress.ReplayAccepted == false && shortPress.ReplayRejection.Contains("one second")
                && Owners() == 0, "Short interval was admitted or left a reservation.");
            ReplayRootedFiles native = null;
            bool lateRejected = false, beforeRename = false, duringMux = false;
            if (cancellation)
            {
                cache.OwnedRequestCreatedForChecks = files => native = files;
                original.AfterValidation = request =>
                {
                    if (request.Interval.End is not (5.75 or 6.75))
                    {
                        return;
                    }
                    var directory = native.DirectoryOwner(Path.GetDirectoryName(request.Partial)).Native;
                    var requestId = cache.GetRequests().Single().RequestId;
                    if (request.Interval.End == 5.75)
                    {
                        directory.AfterNativeMutationForChecks = () =>
                        {
                            directory.AfterNativeMutationForChecks = null;
                            lateRejected = cache.Cancel(requestId) != null;
                        };
                    }
                    else
                    {
                        directory.BeforeNativeMutationForChecks = () =>
                        {
                            directory.BeforeNativeMutationForChecks = null;
                            beforeRename = cache.Cancel(requestId) == null;
                        };
                    }
                };
            }
            Save(2, 4.75, 5.75);
            if (cancellation)
            {
                Check(lateRejected, "Committed rename accepted cancellation.");
                void ExpectCanceled()
                {
                    var target = Press();
                    Check(admissions.Remove(target), "Race fixture was not admitted.");
                    cancelTargets.Add(target);
                    WaitFor(2);
                    Check(Owners() == 0 && !Status().Saving, "Cancellation kept its claim.");
                }
                ExpectCanceled();
                Check(beforeRename, "Missing pre-rename cancellation.");
                original.AfterValidation = null;
                cache.OwnedRequestCreatedForChecks = null;
                original.DuringExport = request =>
                {
                    if (!duringMux && request.Closure.PacketStarted && request.ManagedMux == null && File.Exists(request.Partial))
                    {
                        duringMux = cache.Cancel(cache.GetRequests().Single().RequestId) == null;
                    }
                };
                ExpectCanceled();
                Check(duringMux, "Missing active packet mux cancellation.");
                bool duringClosure = false;
                original.DuringExport = request =>
                {
                    if (!duringClosure && request.ClosingProducers && request.Closure.PacketStarted && request.ManagedMux == null)
                    {
                        duringClosure = cache.Cancel(cache.GetRequests().Single().RequestId) == null;
                    }
                };
                ExpectCanceled();
                Check(duringClosure, "Missing cancellation during final mux observation.");
                trace.Add(new { lateRejected, beforeRename, duringMux, duringClosure });
                original.DuringExport = null;
            }

            hold.Reset();
            entered.Reset();
            failed = Press();
            Check(failed.ReplaySessionId == id.Value && admissions.Remove(failed) && entered.Wait(10000), "Failure gate.");
            if (cancellation)
            {
                discarded = Press();
                Check(discarded.ReplayQueued == true && admissions.Remove(discarded), "Missing cancellation waiter.");
                cancelTargets.Add(failed);
                cancelTargets.Add(discarded);
            }
            var recovery = Press();
            if (cancellation)
            {
                Check(Owners() == 3 && Cancel(discarded.ReplayRequestId).Error == null && Owners() == 2
                    && Cancel(discarded.ReplayRequestId).Error != null
                    && Status().ReplayRequests.Select(x => x.RequestId).SequenceEqual(
                        [failed.ReplayRequestId.Value, recovery.ReplayRequestId.Value]), "Cancel removed another owner's claim.");
                original.DuringExport = request =>
                {
                    if (request.Interval.End != 7.75 || boundary != null ||
                        request.Preparation is not { Joined: false, Timing.FeedAuthorized: > 0 } stage)
                    {
                        return;
                    }
                    boundary = stage.Timing;
                    var reply = Cancel(failed.ReplayRequestId);
                    Check(reply.Error == null && reply.Status.ReplayRequests[0].State == "Canceling",
                        "Active cancellation was not acknowledged.");
                };
            }
            var following = Press();
            Check(recovery.ReplayQueued == true && following.ReplayQueued == true && Owners() == 3
                && recovery.ReplaySessionId == id.Value && following.ReplaySessionId == id.Value
                && recovery.ReplayRequestStart == 5.75 && following.ReplayRequestStart == 5.75, "Failed predecessor coverage.");
            hold.Set();
            WaitFor(4);
            if (cancellation)
            {
                Check(boundary is { FeedStarted: > 0, FeedJoined: true, Joined: > 0, Aborted: true } && canceled.Count == 5
                    && Owners() == 0 && Cancel(following.ReplayRequestId).Error != null
                    && notices.Count(n => n.StartsWith("Replay canceled. · requested at ")) == 5,
                    "Boundary cleanup, notices or late cancel failed.");
                trace.Add(new { boundary, retainedClaims = Owners(), rejectedAfterPublication = following.ReplayRequestId });
            }
            Save(5, 14.75, 24.75);
            Check(Status().Metrics.LastSaveEarlierFootageExpired, "Expired history was hidden.");
            Policy(false);
            Save(6, 15.75, 25.75);
            Policy(true);
            hold.Reset();
            Save(7, 25.75, 27.75, pauseDuringExport: true);

            // Hold the invalidated session attached across Resume. Neither
            // the command nor the UI may treat it as the fresh session.
            Check(Call(data, new() { Command = "pause", Value = true }).Status.Paused && invalidated.Wait(5000), "Pause failed.");
            var resume = Call(data, new() { Command = "pause", Value = false }).Status;
            Check(!resume.Paused && !resume.CanSave && Press().ReplayAccepted == false, "Resumed the retired timeline.");
            detach.Set();
            var resumed = next.Task.WaitAsync(TimeSpan.FromSeconds(10)).Result;
            Check(original.Released && resumed != id && Status().Config.OnlyNewFootage, "Resume lost policy or session isolation.");
            id = resumed;
            hold.Reset();
            Check(Press().ReplaySessionId == resumed.Value, "Fresh session did not accept replay.");
            skipped = Press();
            Check(skipped.ReplayQueued == true && admissions.Remove(skipped), "Expected a queued skip.");
            hold.Set();
            WaitFor(8);
            Save(9, 13.75, 16.75);
            Check(notices.Contains("Saved 4.75 s of 10 s. Earlier history unavailable.")
                && notices.Contains("Saved 1 s of new footage.")
                && notices.Contains("Saved 10 s of 13 s. Earlier unsaved footage expired.")
                && notices.Contains("Saved 10 s of 13.75 s. Earlier unsaved footage expired.")
                && notices.Contains("Saved 3 s of new footage.")
                && notices.Any(n => n.StartsWith("Skipped: no new footage · requested at ")), "Incorrect duration or history feedback.");
        }
        try
        {
            Check(Task.WaitAny([ready.Task, exit.Task], 10000) == 0, "Worker failed to arm the closed source.");
            var (cache, id) = ready.Task.Result;
            if (newFootage)
            {
                ExerciseNewFootage(cache, id);
            }
            else
            {
                ExerciseQueue(cache, id);
            }
            Check(Status().ReplayRequests.Length == 0 && Owners() == 0, "Queue or claims remained.");
            if (cancellation)
            {
                Check(!Directory.Exists(original.ReplayInfo.Directory), "Canceled replay retained its retired session.");
            }
            else if (newFootage)
            {
                string retained = $"save-{failed.ReplayRequestId:N}";
                var snapshots = Directory.GetDirectories(Path.Combine(buffer, "initial"), "save-*").Select(Path.GetFileName).ToArray();
                Check(snapshots.SequenceEqual([retained]), "Expected only the failed request's snapshot.");
                trace.Add(new { retainedFailure = retained, successfulSnapshots = 0 });
            }
        }
        finally
        {
            hold.Set();
            detach.Set();
            if (!exit.Task.IsCompleted)
            {
                for (int i = 0; i < 300 && Status().Saving; i++)
                {
                    Thread.Sleep(100);
                }
                Call(data, new() { Command = "quit" });
            }
            Check(worker.Join(10000) && exit.Task.Result == 0, "Worker did not exit cleanly.");
        }
        (double Start, double End)[] expected = newFootage
            ? [(0, 4.75), (4.75, 5.75), (5.75, 9.75), (9.75, 11.75), (14.75, 24.75), (15.75, 25.75), (25.75, 27.75), (3.75, 13.75), (13.75, 16.75)]
            : [(0, 8.75), (0, 10.75), (0, 14.75), (0, 6.75), (6.75, 9.75)];
        Check(replacement.Released && exporters.SequenceEqual(Enumerable.Repeat("initial", expected.Length - 2).Concat(["replacement", "replacement"]))
            && exports.SequenceEqual(expected) && outcomes.Count == expected.Length,
            "Export count, order or shutdown changed.");
        int originalFolder = newFootage ? expected.Length : 3;
        Check(Directory.GetFiles(before, "*.mp4", SearchOption.AllDirectories).Length == originalFolder
            && Directory.GetFiles(after, "*.mp4", SearchOption.AllDirectories).Length == expected.Length - originalFolder, "Wrong outputs.");
        using var job = new Native.ProcessJob();
        for (int i = 0; i < outcomes.Count; i++)
        {
            var path = outcomes[i].Message;
            Check(path.StartsWith((i < originalFolder ? before : after) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Wrong destination.");
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var decoded = ReplayExportProcess.Run(MediaDependency.ExecutablePath,
                ["-nostdin", "-hide_banner", "-xerror", "-copyts", "-i", path, "-map", "0:a:0", "-af", "ashowinfo", "-f", "null", "-"],
                root, job, timeoutMilliseconds: 12000, checkStorage: poll);
            Check(decoded.Success && decoded.ProducerAbsent, "Audio decode failed: " + decoded.Error);
            long samples = 0;
            foreach (Match frame in Regex.Matches(decoded.StandardError, @"\bpts:(-?\d+) pts_time:.*?channels:2 .*?rate:48000 nb_samples:(\d+)"))
            {
                Check(long.Parse(frame.Groups[1].Value) == samples, $"Audio gap at sample {samples}.");
                samples += int.Parse(frame.Groups[2].Value);
            }
            Check(samples == (exports[i].End - exports[i].Start) * 48000, $"Wrong decoded audio length: {samples}.");
            trace.Add(new { File = path, Source = exporters[i], StereoSamples = samples, Bytes = file.Length, sha256 = Convert.ToHexString(SHA256.HashData(file)),
                Interval = new { exports[i].Start, exports[i].End } });
        }
    }
}

// Only the short generated fixture's numeric output promise is supplied here.
// The pinned product owns the export, preparation, validation, and publication.
sealed class QueueFixtureSource(IReplaySessionSource session, double[] cutoffs, int window) : IReplaySessionSource
{
    public ReplaySessionInfo ReplayInfo => session.ReplayInfo with { ReplaySeconds = window };
    // A shortened rolling window lets maintenance prune real files from a 62s fixture.
    int _next;
    public Action OnStop;
    public bool Released;
    public bool SupportsOwnedExport => session.SupportsOwnedExport;
    public bool SupportsStagedPreparation => session.SupportsStagedPreparation;
    public bool PreserveEvidence => false;
    public Action<ReplayExportRequest> BeforeExport;
    public Action<ReplayExportRequest> DuringExport;
    public Action<ReplayExportRequest> AfterValidation;
    public bool Stopped => session.Stopped;
    public string Diagnostics => "Closed generated color bars and sine wave";
    public double InputPrerollSeconds => session.InputPrerollSeconds;
    public string OutputDemandIdentity => ReplayReferenceModel.ExporterIdentity;
    public ReplayProducerProof ProducerProof => session.ProducerProof;
    public bool OutputProducerStopped => session.OutputProducerStopped;
    public ReplayOutputDemand EstimateOutput(ReplayOutputSelection s)
    {
        if (s.ExporterIdentity != OutputDemandIdentity || ReplayInfo.ReplaySeconds is not (10 or 30) ||
            Directory.GetFiles(ReplayInfo.Directory, "chunk-*.ts").Sum(x => new FileInfo(x).Length) > 32L << 20)
        {
            throw new IOException("Outside generated input envelope.");
        }
        var capacity = ReplayStorage.ObserveCapacity(s.Destination);
        return new(ReplayOutputEvidenceKind.SourceBound, "generated-queue-only", s.Identity, OutputDemandIdentity,
            capacity.Volume, capacity.AllocationUnit, 192L << 20, true, null, 192L << 20, new(48L << 20, 16L << 20));
    }
    public void Dispose() { session.Dispose(); Released = true; }
    public void StopCapture() { session.StopCapture(); OnStop?.Invoke(); }
    public void FreezeAt(long t) => session.FreezeAt(t);
    public double SaveCutoffAt(long t) => cutoffs[_next++];
    public void CheckCaptureHealth(double end) => session.CheckCaptureHealth(end);
    internal volatile int VisibleSegments = int.MaxValue;
    private int _segmentReads;
    internal int SegmentReads => Volatile.Read(ref _segmentReads);
    public List<Segment> ReadSegments()
    {
        Interlocked.Increment(ref _segmentReads);
        var segments = session.ReadSegments();
        int visible = VisibleSegments;
        return visible < segments.Count ? segments.GetRange(0, visible) : segments;
    }
    public ReplaySavePreparation BeginPreparation(ReplayRootedFiles files, ReplayInterval interval, Segment candidate,
        string partial, Action accepted, Action<ReplayProducerProof> changed, Action check, Action<ReplaySavePreparation> take)
        => session.BeginPreparation(files, interval, candidate, partial, accepted, changed, check, take);
    public void Export(IReadOnlyList<string> args, string snapshot) => throw new IOException("Request-aware route required.");
    public void Export(ReplayExportRequest request, string snapshot, Action<ReplayProducerProof> changed, Action check)
    {
        BeforeExport?.Invoke(request);
        session.Export(request, snapshot, changed, DuringExport == null ? check : () => { DuringExport(request); check(); });
    }
    public ReplayValidation ValidateOutput(ReplayExportRequest request, Action<ReplayProducerProof> changed, Action check)
    {
        var result = session.ValidateOutput(request, changed, check);
        AfterValidation?.Invoke(request);
        return result;
    }
}
