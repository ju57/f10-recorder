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
        if (!condition) throw new IOException(message);
    }
    static WorkerReply Call(string data, WorkerRequest request)
    {
        var reply = WorkerProtocol.CallAsync(data, request).GetAwaiter().GetResult();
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
            start.ArgumentList.Add(typeof(ClosedQueueChecks).Assembly.Location);
        start.ArgumentList.Add("--closed-queue-attach");
        start.ArgumentList.Add(data);
        using var child = Process.Start(start);
        Check(child.WaitForExit(12000) && child.ExitCode == 0, "Attach client failed.");
        var seen = JsonSerializer.Deserialize<ReplayRequestStatus[]>(child.StandardOutput.ReadToEnd(), WorkerProtocol.Json);
        Check(expected.SequenceEqual(seen), "Different requests on independent client.");
    }
    internal static int Run(string root, string fixture)
    {
        Check(!Directory.Exists(root) && !File.Exists(root), "Fresh test root required.");
        TrustedStorage.CreatePrivateDirectory(root);
        var copies = new TrialCopies(root);
        var watch = Stopwatch.StartNew();
        var trace = new List<object>();
        void Poll()
        {
            Check(watch.Elapsed < TimeSpan.FromSeconds(150)
                && new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace > 64_500_000_000
                && new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace > 150_000_000_000
                && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Sum(p => { var f = new FileInfo(p); return f.Exists ? f.Length : 0L; }) < 2_000_000_000,
                "Time or storage limit.");
        }
        void Report(string file, object value)
        {
            using var output = File.Open(Path.Combine(root, file), FileMode.CreateNew);
            JsonSerializer.Serialize(output, value, WorkerProtocol.Json);
        }
        try
        {
            RunCase(root, fixture, copies, Poll, trace);
            copies.Finish(true, Poll);
            Report("passed.json", new { trace, fixture = Fixture, capture = false, calibration = false });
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

    static void RunCase(string root, string fixture, TrialCopies copies, Action poll, List<object> trace)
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
                string output = Path.Combine(directory, names[i]);
                using var input = TrialCopies.OpenFixture(Path.Combine(fixture, names[i]), hashes[i]);
                using (var stream = File.Open(output, FileMode.CreateNew)) input.CopyTo(stream);
                Check(Hash(output) == hashes[i], "Fixture copy mismatch.");
            }
            var info = new ReplaySessionInfo(directory, Path.Combine(directory, "segments.csv"), 60, 2, 60, "h264_nvenc", ".ts", false, true);
            return new(CaptureSession.OpenRetainedForQualification(info, "generated-queue", 60.75), ends);
        }
        var original = Source("initial", 8.75, 10.75, 14.75);
        var replacement = Source("replacement", 6.75, 7.25, 9.75);
        var sources = new Queue<QueueFixtureSource>([original, replacement]);
        using var hold = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var replace = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        var exports = new List<(double Start, double End)>();
        original.OnStop = stopped.Set;
        var exporters = new List<string>();
        original.BeforeExport = request => Observe("initial", request);
        replacement.BeforeExport = request => Observe("replacement", request);
        void Observe(string source, ReplayExportRequest request)
        {
            lock (exports)
            {
                exporters.Add(source);
                exports.Add((request.Interval.Start, request.Interval.End));
            }
            entered.Set();
            Check(hold.Wait(TimeSpan.FromSeconds(30)), "Export gate timeout.");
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
        var check = new ClosedReplayCheck(storage, () => sources.Dequeue(), (cache, id, closing) =>
        {
            bool first = ready.TrySetResult((cache, id));
            if (!first) next.SetResult(id);
            while (!closing() && !(first && replace.IsSet)) Thread.Sleep(10);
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
            if (reply.ReplayAccepted == true) admissions.Add(reply);
            return reply;
        }
        int Owners()
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(ProfileOwnership.RootDirectory, "replay-volume-reservations.json")));
            return doc.RootElement.GetProperty("Owners").GetArrayLength();
        }
        var outcomes = new List<WorkerEvent>();
        WorkerReply skipped = null;
        bool skipConfirmed = false;
        long cursor = 0;
        void WaitFor(int count)
        {
            while (outcomes.Count < count || (skipped != null && !skipConfirmed))
            {
                poll();
                var status = Call(data, new() { AttachUi = true, AfterEvent = cursor }).Status;
                foreach (var item in status.Events)
                {
                    cursor = item.Sequence;
                    if (item.Kind != "saved" || item.ReplayRequestId == null) continue;
                    trace.Add(new { item.ReplayRequestId, item.ReplayRequestedQpc, item.ReplayRequestedUtc, item.Message, item.ReplayOutcome });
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
        try
        {
            Check(Task.WaitAny([ready.Task, exit.Task], 10000) == 0, "Worker failed to arm the closed source.");
            var (cache, id) = ready.Task.Result;
            var one = Press();
            var two = Press();
            var three = Press();
            var four = Press();
            Check(one.ReplayAccepted == true && one.ReplayQueued == false && two.ReplayQueued == true && three.ReplayQueued == true
                && four.ReplayAccepted == false && four.ReplayRejection == "The replay queue is full.", "Unexpected admissions.");
            var expected = four.Status.ReplayRequests;
            Check(entered.Wait(10000) && Owners() == 3 && exports.Count == 1 && expected.Length == 3 &&
                expected.Select(r => r.State).SequenceEqual(["Exporting", "Queued", "Queued"]) &&
                expected.Select((r, i) => r.RequestId == admissions[i].ReplayRequestId && r.RequestedUtc.HasValue
                    && r.RequestedQpc == admissions[i].ReplayRequestedQpc && r.SessionId == id.Value).All(x => x), "Queue identity or owner mismatch.");
            Disconnect(data, expected);
            var reattached = Status();
            Check(reattached.Instance == four.Status.Instance && expected.SequenceEqual(reattached.ReplayRequests), "Queue lost on reconnect.");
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
            Check(Status().ReplayRequests.Length == 0 && Owners() == 0, "Queue or claims remained.");
        }
        finally
        {
            hold.Set();
            if (!exit.Task.IsCompleted)
            {
                for (int i = 0; i < 300 && Status().Saving; i++) Thread.Sleep(100);
                Call(data, new() { Command = "quit" });
            }
            Check(worker.Join(10000) && exit.Task.Result == 0, "Worker did not exit cleanly.");
        }
        Check(replacement.Released && exporters.SequenceEqual(["initial", "initial", "initial", "replacement", "replacement"])
            && exports.SequenceEqual([(0d, 8.75), (0d, 10.75), (0d, 14.75), (0d, 6.75), (6.75, 9.75)]) && outcomes.Count == 5,
            "Export count, order or shutdown changed.");
        Check(Directory.GetFiles(before, "*.mp4", SearchOption.AllDirectories).Length == 3
            && Directory.GetFiles(after, "*.mp4", SearchOption.AllDirectories).Length == 2, "Wrong outputs.");
        using var job = new Native.ProcessJob();
        for (int i = 0; i < outcomes.Count; i++)
        {
            var path = outcomes[i].Message;
            Check(path.StartsWith((i < 3 ? before : after) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Wrong destination.");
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
sealed class QueueFixtureSource(IReplaySessionSource session, double[] cutoffs) : IReplaySessionSource
{
    public ReplaySessionInfo ReplayInfo => session.ReplayInfo with { ReplaySeconds = 30 };
    // A shortened rolling window lets maintenance prune real files from a 62s fixture.
    int next;
    public Action OnStop;
    public bool Released;
    public bool SupportsOwnedExport => session.SupportsOwnedExport;
    public bool SupportsStagedPreparation => session.SupportsStagedPreparation;
    public bool PreserveEvidence => false;
    public Action<ReplayExportRequest> BeforeExport;
    public bool Stopped => session.Stopped;
    public string Diagnostics => "Closed generated color bars and sine wave";
    public double InputPrerollSeconds => session.InputPrerollSeconds;
    public string OutputDemandIdentity => ReplayReferenceModel.ExporterIdentity;
    public ReplayProducerProof ProducerProof => session.ProducerProof;
    public bool OutputProducerStopped => session.OutputProducerStopped;
    public ReplayOutputDemand EstimateOutput(ReplayOutputSelection s)
    {
        if (s.ExporterIdentity != OutputDemandIdentity || ReplayInfo.ReplaySeconds != 30 ||
            Directory.GetFiles(ReplayInfo.Directory, "chunk-*.ts").Sum(x => new FileInfo(x).Length) > 32L << 20)
            throw new IOException("Outside generated input envelope.");
        var capacity = ReplayStorage.ObserveCapacity(s.Destination);
        return new(ReplayOutputEvidenceKind.SourceBound, "generated-queue-only", s.Identity, OutputDemandIdentity,
            capacity.Volume, capacity.AllocationUnit, 192L << 20, true, null, 192L << 20, new(48L << 20, 16L << 20));
    }
    public void Dispose() { session.Dispose(); Released = true; }
    public void StopCapture() { session.StopCapture(); OnStop?.Invoke(); }
    public void FreezeAt(long t) => session.FreezeAt(t);
    public double SaveCutoffAt(long t) => cutoffs[next++];
    public void CheckCaptureHealth(double end) => session.CheckCaptureHealth(end);
    public List<Segment> ReadSegments() => session.ReadSegments();
    public ReplaySavePreparation BeginPreparation(ReplayRootedFiles files, ReplayInterval interval, Segment candidate,
        string partial, Action accepted, Action<ReplayProducerProof> changed, Action check, Action<ReplaySavePreparation> take)
        => session.BeginPreparation(files, interval, candidate, partial, accepted, changed, check, take);
    public void Export(IReadOnlyList<string> args, string snapshot) => throw new IOException("Request-aware route required.");
    public void Export(ReplayExportRequest request, string snapshot, Action<ReplayProducerProof> changed, Action check)
        { BeforeExport?.Invoke(request); session.Export(request, snapshot, changed, check); }
    public ReplayValidation ValidateOutput(ReplayExportRequest request, Action<ReplayProducerProof> changed, Action check)
        => session.ValidateOutput(request, changed, check);
}
