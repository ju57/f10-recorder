using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace F10Recorder;

// Only for private closed window and display fixtures.
// Supplies a closed-input reservation in the test process, never a catalog.
internal static class WindowRetainedChecks
{
    internal const string Plan = """
        --window-retained-checks <fresh-root> <one-session> <csv-sha256,chunk0-sha256,...>
        Stage a verified video-only 30 FPS H.264 sample and the pinned engine.
        --window-retained-av-checks takes a closed 60 FPS sample with AAC instead
        (up to 32 MiB for coded window measurements, 16 MiB for video only).
        --display-retained-checks uses a silent 60 FPS monitor sample up to
        20 seconds and 48 MiB. Supply CSV and chunk 1 onward, excluding warmup.
        Display input copies are retained for independent frame comparison.
        One closed ReplayCache save and normal validation, possible NVENC use.
        No acquisition, UI, playback, startup, settings, worker or catalog changes.
        512 MiB output, stop at 384 MiB. Sibling scratch 64 MiB with 32 MiB for
        shutdown. Keep 100 GiB free. 60 s controller plus producer cleanup.
        Retain results and failures. Only verified private copies are disposable.
        """;

    static void Require(bool ok, string error)
    {
        if (!ok)
        {
            throw new IOException(error);
        }
    }

    internal enum Sample
    {
        Window,
        WindowWithPlayback,
        Display
    }

    internal static int Run(string root, string source, string digests, Sample sample)
    {
        Require(!Path.Exists(root), "Use a fresh output directory.");
        const long budget = 512L << 20, stop = 384L << 20, floor = 100L << 30;
        var footprint = RecordingFootprint.Declare(root, budget, stop, floor);
        using var disk = footprint.Begin(root, budget, stop, floor, budget);
        TrustedStorage.CreatePrivateDirectory(root);
        var copies = new TrialCopies(root);
        var clock = Stopwatch.StartNew();
        void Poll()
        {
            disk.PollOutput();
            Require(clock.Elapsed.TotalSeconds < 60, "Retained replay check timed out.");
        }
        try
        {
            var result = Export(root, source, digests.Split(','), sample, copies, Poll);
            copies.Finish(true, Poll);
            File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(result));
            disk.Completed = true;
            Console.WriteLine(JsonSerializer.Serialize(result));
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(root, "failed.txt"), ex.ToString());
            copies.Finish(false, Poll);
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    internal static ReplaySessionInfo SampleInfo(string directory, Sample sample, double end)
    {
        bool display = sample == Sample.Display;
        bool audio = sample == Sample.WindowWithPlayback;
        Require(Enum.IsDefined(sample) && double.IsFinite(end) && end > 0 && end <= (display ? 21 : 12),
            "Invalid closed fixture cutoff.");
        return new ReplaySessionInfo(directory, Path.Combine(directory, "segments.csv"), 60,
            display || audio ? 20 : 5, display || audio ? 60 : 30, "h264_nvenc", ".ts", true, audio);
    }

    static object Export(string root, string source, string[] hashes, Sample sample, TrialCopies copies, Action poll)
    {
        string Dir(string name)
        {
            string path = Path.Combine(root, name);
            TrustedStorage.CreatePrivateDirectory(path);
            return path;
        }
        Log.DirectoryPath = root;
        string buffer = Dir("buffer"), directory = Dir(Path.Combine("buffer", "session-window")), clips = Dir("clips");
        MediaDependency.RootDirectory = Dir("media");
        Directory.CreateDirectory(Path.GetDirectoryName(MediaDependency.ExecutablePath));
        string engine = Path.Combine(AppContext.BaseDirectory, "engine", "ffmpeg-queue.exe");
        using var pin = TrialCopies.OpenFixture(engine, MediaDependency.ExecutableSha256);
        copies.Create(engine, MediaDependency.ExecutablePath, 0, pin.Length, poll);
        MediaDependency.ResolveExecutable();
        var limits = sample switch
        {
            Sample.Window => SampleLimits.VideoOnly,
            Sample.WindowWithPlayback => SampleLimits.ShortAudio,
            Sample.Display => SampleLimits.Display,
            _ => throw new ArgumentOutOfRangeException(nameof(sample))
        };
        bool display = sample == Sample.Display;
        bool audio = sample == Sample.WindowWithPlayback;
        int skip = display ? 1 : 0;
        Require(hashes.Length >= 3 && hashes.Length <= limits.Segments + 2 - skip, "Unexpected closed segment count.");
        long total = 0;
        for (int i = 0; i < hashes.Length; i++)
        {
            string name = i == 0 ? "segments.csv" : $"chunk-{i - 1 + skip:D9}.ts";
            string path = Path.Combine(source, name);
            using var input = TrialCopies.OpenFixture(path, hashes[i]);
            total = checked(total + input.Length);
            Require(total <= limits.InputBytes && (i != 0 || input.Length <= 4096), "Oversized sample.");
            string staged = Path.Combine(directory, name);
            if (display)
            {
                // Keep the entire monitor selection alongside the output.
                // It is evidence, outside the disposable trial-copy journal.
                poll();
                using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                }
                using var verified = TrialCopies.OpenFixture(staged, hashes[i]);
                poll();
            }
            else
            {
                copies.Create(path, staged, 0, input.Length, poll);
            }
        }
        var segments = ReplaySelection.Read(Path.Combine(directory, "segments.csv"), directory);
        Require(segments.Count == hashes.Length - 1 + skip && segments[^1].End <= limits.Seconds &&
            segments.Select((s, i) => s.Path == Path.Combine(directory, $"chunk-{i:D9}.ts")
                && s.Start == (i == 0 ? 0 : segments[i - 1].End)).All(v => v), "Invalid closed replay fixture.");

        // Simulate noticing loss 250 ms after the last complete segment.
        // Never alter the timestamps or add frames to the actual retained files.
        double end = segments[^1].End, frozen = end + .25;
        using var session = CaptureSession.OpenClosedForChecks(SampleInfo(directory, sample, frozen), frozen);
        var ledger = new ReplayVolumeReservations(Dir("authority"), ReplayStorageSafety.MinimumBytes);
        using var cache = new ReplayCache(cacheDirectory: buffer, volumeReservations: ledger);
        var id = cache.RegisterSession(new ClosedReplay(session, limits));
        var lossKind = display ? ReplaySourceLoss.Display : ReplaySourceLoss.Window;
        try
        {
            long loss = Stopwatch.GetTimestamp();
            cache.StopSourceAcquisitionAsync(id, loss, lossKind).GetAwaiter().GetResult();
            Require(session.CaptureProducerAbsent, "Unexpected live producer.");
            cache.ConfirmStoppedHistory(id);
            var save = cache.TrySave(id, Stopwatch.GetTimestamp(), clips);
            Require(save.Accepted, save.Rejection);
            try
            {
                while (!save.Completion.Wait(100))
                {
                    poll();
                }
            }
            catch { cache.Cancel(save.Request.RequestId); throw; }
            var result = save.Completion.GetAwaiter().GetResult();
            Require(result.Succeeded, result.Error);
            double first = audio || display ? ReplayHybridPlan.RetainedStart(segments[1].Start, 60) : segments[1].Start;
            double expectedEnd = display ? Math.Min(end, Math.Round(end * 60) / 60) : end;
            Require(result.Request.AfterSourceLoss == lossKind && result.Interval.Start == first && result.Interval.End <= end &&
                (audio || result.Interval.End == expectedEnd) &&
                result.Validation is { PublicationIdentityBound: true } &&
                (result.Validation.Frames > 0 || result.Validation.CodedPictures > 0) &&
                session.CaptureProducerAbsent && ((IReplaySessionSource)session).OutputProducerStopped,
                "Invalid retained selection, publication identity or producer closure.");
            cache.PreserveSession(id);
            cache.RetireSessionAsync(id).GetAwaiter().GetResult();
            Require(!cache.TrySave(id, Stopwatch.GetTimestamp(), clips).Accepted, "Retired replay session accepted another save.");
            using var file = File.OpenRead(result.File);
            return new { source = Path.GetFileName(source), hashes, frozen, result.Interval.Start, end, savedEnd = result.Interval.End,
                audio, result.Validation.Frames, result.Validation.CodedPictures, result.Validation.AudioPackets,
                result.Validation.PublicationIdentityBound, result.Validation.ExportRecipe,
                file = Path.GetFileName(result.File), sha256 = Convert.ToHexString(SHA256.HashData(file)), bytes = file.Length };
        }
        finally { cache.PreserveSession(id); }
    }

    internal sealed record SampleLimits
    {
        internal static readonly SampleLimits VideoOnly = new(16, 9, 11, 64);
        internal static readonly SampleLimits ShortAudio = new(32, 9, 11, 64);
        internal static readonly SampleLimits Display = new(48, 20, 20, 64);
        internal static readonly SampleLimits Minute = new(192, 65, 68, 256);

        internal readonly long InputBytes, FinalizationBytes;
        internal readonly int Segments, Seconds;

        SampleLimits(int inputMiB, int segments, int seconds, int finalizationMiB)
        {
            InputBytes = (long)inputMiB << 20;
            FinalizationBytes = (long)finalizationMiB << 20;
            Segments = segments;
            Seconds = seconds;
        }
    }

    internal sealed class ClosedReplay(IReplaySessionSource session, SampleLimits limits) : IReplaySessionSource
    {
        public ReplaySessionInfo ReplayInfo => session.ReplayInfo;
        public bool Stopped => session.Stopped;
        public bool SupportsOwnedExport => true;
        public double InputPrerollSeconds => session.InputPrerollSeconds;
        public ReplayProducerProof ProducerProof => session.ProducerProof;
        public bool OutputProducerStopped => session.OutputProducerStopped;
        public string Diagnostics => session.Diagnostics;
        public string OutputDemandIdentity => ReplayReferenceModel.ExporterIdentity;
        public ReplayOutputDemand EstimateOutput(ReplayOutputSelection s)
        {
            Require(Stopped && s.Closed && s.ExporterIdentity == OutputDemandIdentity &&
                s.Inputs.Count >= 1 && s.Inputs.Count <= limits.Segments &&
                s.End <= limits.Seconds && s.Inputs.Sum(i => i.Extent.Length) <= limits.InputBytes,
                "Outside closed sample bounds.");
            var target = ReplayStorage.ObserveCapacity(s.Destination);
            // Full scratch plus finalization and rounding above nominal
            // 20 Mbps video (under 27 MiB short or 144 MiB for one minute).
            var work = ReplaySaveExport.WorkDemand(limits.InputBytes, target.AllocationUnit);
            return new(ReplayOutputEvidenceKind.SourceBound, "closed-replay-check", s.Identity, OutputDemandIdentity,
                target.Volume, target.AllocationUnit, work.Total + limits.FinalizationBytes, false, null, Scratch: work);
        }
        public List<Segment> ReadSegments() => session.ReadSegments();
        public void StopCapture() => session.StopCapture();
        public void FreezeAt(long time) => session.FreezeAt(time);
        public double SaveCutoffAt(long time) => session.SaveCutoffAt(time);
        public void CheckCaptureHealth(double end) => session.CheckCaptureHealth(end);
        public void Export(IReadOnlyList<string> args, string snapshot) => throw new NotSupportedException();
        public void Export(ReplayExportRequest request, string snapshot, Action<ReplayProducerProof> changed, Action check)
            => session.Export(request, snapshot, changed, check);
        public ReplayValidation ValidateOutput(ReplayExportRequest request, Action<ReplayProducerProof> changed, Action check)
            => session.ValidateOutput(request, changed, check);
        public void Dispose() => session.Dispose();
    }
}
