using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

// Only the generated eleven-second, 60 fps fixture. No worker, media process,
// physical input, installed publication, calibration or automatic fallback execution.
internal static class ReplayAudioTrackChecks
{
    internal static int Run(string[] args)
    {
        if (args is ["--audio-tracks-plan"])
        {
            Console.WriteLine("Read eleven generated TS chunks and concat list. Write isolated replay cache, reservations, snapshot, two packet MP4s and exact command plan per layout. No external process, activation or capture.");
            return 0;
        }
        var interval = new ReplayInterval(1, 11, 10);
        if (args is ["--audio-tracks-decode", var folder])
        {
            string Read(string name)
            {
                string log = Path.Combine(folder, name);
                if (new FileInfo(log).Length > 2097152) throw new IOException("Oversized decode report.");
                return File.ReadAllText(log);
            }
            // The Python caller checks process exit and supplies the real streams.
            // Exercise the receipt parser separately from process ownership.
            var receipt = new ReplayExportProcessReceipt
            {
                StandardOutput = Read("progress.txt"), StandardError = Read("decode.txt"),
                ExitCode = 0, ActualExitObserved = true, CaptureComplete = true
            };
            var result = ReplayExactExport.ReadValidation(receipt, interval, 60, true);
            Console.WriteLine($"Separate decode receipt accepted {result.Frames} video frames.");
            return 0;
        }
        if (args is not ["--audio-tracks-check", var source, var output, var layout] ||
            layout is not ("mixed" or "separate")) throw new ArgumentException("Expected generated input, new output and layout.");
        source = Path.GetFullPath(source);
        output = Path.GetFullPath(output);
        if (Path.Exists(output)) throw new IOException("Fresh output directory required.");
        bool separate = layout == "separate";
        CheckProfiles(output);
        var info = new ReplaySessionInfo(source, "", 60, 20, 60, "h264_nvenc", ".ts", false, true)
            { TrackLayout = separate ? AudioTrackLayout.Separate : AudioTrackLayout.Mixed };
        var inputs = Enumerable.Range(0, 11).Select(n =>
        {
            string path = Path.Combine(source, $"{n:D6}.ts");
            return new ReplayOutputInput(path, n, n + 1, ReplayStorage.Observe(path));
        }).ToArray();
        if (inputs.Sum(i => i.Extent.Length) > 8000000) throw new IOException("Generated TS input exceeds 8 MB.");
        Directory.CreateDirectory(output);
        var clock = Stopwatch.StartNew();
        void Guard()
        {
            if (clock.Elapsed.TotalSeconds > 30) throw new TimeoutException("Generated replay deadline.");
        }
        ReplayExportRequest Request(string name) => new(info, interval, inputs, Path.Combine(source, "concat.txt"),
            Path.Combine(output, name), new() { Frequency = Stopwatch.Frequency, Requested = Stopwatch.GetTimestamp() });
        // Even when exact construction bypasses packet planning, it must
        // reject an inconsistent declaration before any encoder is invoked.
        var mismatch = Request("mismatch.mp4") with
        {
            Info = info with { TrackLayout = separate ? AudioTrackLayout.Mixed : AudioTrackLayout.Separate }
        };
        try
        {
            ReplaySaveExport.Run(mismatch, (_, _) => throw new InvalidOperationException("Mismatched fallback started."),
                Guard, ReplaySaveExport.Construction.ExactFallback);
            throw new InvalidOperationException("Mismatched fallback accepted.");
        }
        catch (IOException error) when (error.Message.Contains("Replay AAC track count or order") ||
                                        error.Message.Contains("Replay PMT stream coverage"))
        {
            if (!mismatch.FallbackIndexReaders.Joined) throw;
        }
        var packet = Request("packet.mp4");
        ReplaySaveExport.Run(packet, (_, _) => throw new IOException("Unexpected child or fallback."), Guard,
            ReplaySaveExport.Construction.PacketCopyBatchCancellable);
        if (packet.ManagedMux is not { Closed: true, InputHashesComplete: true, State: "Completed" } ||
            packet.IndexBatch?.FinishedSources != 11 || !packet.IndexReaders.Joined)
            throw new IOException("Incomplete packet construction.");
        var proof = ReplayOutputIntegrity.Read(packet, Guard);
        if (proof.CodedPictures != 600 || proof.AudioPackets == 0) throw new IOException("Unexpected packet proof.");
        var saved = PublishFixture(output, info, inputs, Guard);
        if (saved.Validation.SourceProofHash != packet.Integrity.Fingerprint ||
            !System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(saved.File)).AsSpan().SequenceEqual(
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(packet.Partial))))
            throw new IOException("Replay cache publication changed the verified packet export.");
        var exact = Request("exact.mp4");
        string[] command = null;
        ReplaySaveExport.Run(exact, (arguments, _) => command = arguments.ToArray(), Guard, ReplaySaveExport.Construction.ExactFallback);
        if (command == null || !exact.FallbackIndexReaders.Joined) throw new IOException("Missing exact plan.");
        File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
        {
            layout, proof, packet.Integrity.Fingerprint, command, published = saved.File, saved.Validation.PublicationIdentityBound,
            decode = ReplayExactExport.DecodeArguments(exact.Partial, true, 60, separate ? interval : null)
        }));
        Console.WriteLine($"Passed {layout} packet export, {proof.CodedPictures} pictures, {proof.AudioPackets} AAC packets and exact argument planning.");
        return 0;
    }

    static ReplaySaveResult PublishFixture(string root, ReplaySessionInfo info, ReplayOutputInput[] inputs, Action guard)
    {
        string buffer = Path.Combine(root, "buffer"), session = Path.Combine(buffer, "session");
        string output = Path.Combine(root, "published"), manifest = Path.Combine(session, "segments.csv");
        Directory.CreateDirectory(session);
        Directory.CreateDirectory(output);
        var rows = new List<string>();
        for (int i = 0; i < inputs.Length; i++)
        {
            guard();
            string file = $"chunk-{i:D9}.ts";
            File.Copy(inputs[i].Path, Path.Combine(session, file));
            rows.Add($"{file},{i},{i + 1}");
        }
        File.WriteAllLines(manifest, rows);
        using var cache = new ReplayCache(cacheDirectory: buffer, cacheBudgetBytes: 16 * 1024 * 1024,
            volumeReservations: new ReplayVolumeReservations(Path.Combine(root, "authority")));
        var source = new GeneratedSource(info with { Directory = session, Manifest = manifest, ReplaySeconds = 10 }, output);
        var submission = cache.TrySave(cache.RegisterSession(source), Stopwatch.GetTimestamp(), output);
        if (!submission.Accepted) throw new IOException("Synthetic save rejected: " + submission.Rejection);
        var saved = submission.Completion.GetAwaiter().GetResult();
        if (!saved.Succeeded || saved.Validation?.PublicationIdentityBound != true || cache.Status.Saving ||
            saved.Interval.Start != 1 || saved.Interval.End != 11)
            throw new IOException("Synthetic publication failed: " + saved.Error);
        guard();
        return saved;
    }

    // A closed generated source has no writer. This allowance is local to
    // the bounded test and cannot supply calibration to an ordinary worker.
    static void CheckProfiles(string missing)
    {
        var old = JsonSerializer.Deserialize<Settings>("{}", WorkerProtocol.Json);
        if (old.AudioTracks != "mixed") throw new IOException("Old profile lost the mixed default.");
        old.PlaybackEndpointId = "generated";
        var next = new Settings { PlaybackEndpointId = old.PlaybackEndpointId, AudioTracks = "separate" };
        var one = ReplayPlaybackKey.From(old);
        var two = ReplayPlaybackKey.From(next);
        var first = CaptureSession.ReferenceRecipe(one, 0);
        var second = CaptureSession.ReferenceRecipe(two, 0);
        if (!RecorderHost.RequiresPlaybackCheck(old, next) || one == two || one.FileName == two.FileName ||
            first.Arguments.Contains("0:a:1") ||
            !second.Arguments.Where(a => a.StartsWith("0:a:")).SequenceEqual(new[] { "0:a:0", "0:a:1" }) ||
            first.Scope(ReplayReferenceModel.ExporterIdentity, one.Minutes) == second.Scope(ReplayReferenceModel.ExporterIdentity, two.Minutes) ||
            ReplayCalibrationCatalog.LoadPlaybackFrom(missing, two).Model != null ||
            ReplayCalibrationCatalog.LoadForSource(two, window: true).Model != null)
            throw new IOException("Separate playback did not require a distinct capture scope.");
        old.SystemAudio = next.SystemAudio = false;
        if (RecorderHost.RequiresPlaybackCheck(old, next) || ReplayPlaybackKey.From(next) != ReplayPlaybackKey.From(old) ||
            !CaptureSession.ReferenceRecipe(ReplayPlaybackKey.From(next), 0).Arguments.Contains("-an"))
            throw new IOException("Video-only profile activated a remembered layout.");
        static byte[] Probe(int count) => JsonSerializer.SerializeToUtf8Bytes(new {
            streams = Enumerable.Range(0, count + 1).Select(index => new { index,
                codec_type = index == 0 ? "video" : "audio", codec_name = index == 0 ? "h264" : "aac" })
        });
        foreach (var layout in new[] { AudioTrackLayout.Mixed, AudioTrackLayout.Separate })
        for (int count = 0; count <= 3; count++)
        {
            bool matches = count == (layout == AudioTrackLayout.Mixed ? 1 : 2);
            try { ReplayCalibrationCatalog.ValidatePlaybackStreams(Probe(count), true, layout); }
            catch (IOException) when (!matches) { continue; }
            if (!matches) throw new IOException("Mismatched playback inventory accepted.");
        }
    }

    sealed class GeneratedSource(ReplaySessionInfo info, string output) : IReplaySessionSource
    {
        readonly ReplayExportLifetime lifetime = new();
        public ReplaySessionInfo ReplayInfo => info;
        public bool Stopped => true;
        public bool SupportsOwnedExport => true;
        public bool PreserveEvidence => true;
        public bool OutputProducerStopped => lifetime.Stopped;
        public string Diagnostics => "Generated two-layout export test";
        public string OutputDemandIdentity => "TEST-generated-audio-layout";
        public double InputPrerollSeconds => ReplaySaveExport.Preroll(info);
        public double SaveCutoffAt(long timestamp) => 11;
        public void FreezeAt(long timestamp) { }
        public void StopCapture() { }
        public void CheckCaptureHealth(double end) { }
        public void Dispose() { }
        public ReplayOutputDemand EstimateOutput(ReplayOutputSelection selection)
        {
            var capacity = ReplayStorage.ObserveCapacity(output);
            return new(ReplayOutputEvidenceKind.SourceBound, "TEST-generated-audio-only", selection.Identity,
                selection.ExporterIdentity, capacity.Volume, capacity.AllocationUnit, 12 * 1024 * 1024, false,
                "Closed generated inputs only", null, new(65536, 65536));
        }
        public void Export(IReadOnlyList<string> arguments, string snapshot) => throw new IOException("Request required.");
        public void Export(ReplayExportRequest request, string snapshot, Action<ReplayProducerProof> changed, Action check)
        {
            using var activity = lifetime.Begin();
            try
            {
                ReplaySaveExport.Run(request, (_, _) => throw new IOException("Unexpected generated source encoder."),
                    check, ReplaySaveExport.DefaultConstruction);
            }
            finally { lifetime.ObserveRequest(request); }
        }
        public ReplayValidation ValidateOutput(ReplayExportRequest request, Action<ReplayProducerProof> changed, Action check)
        {
            using var activity = lifetime.Begin();
            try
            {
                var proof = ReplayOutputIntegrity.Read(request, check, true);
                return new(ReplayOutputIntegrity.Kind, 0, 0, proof.CodedPictures, proof.AudioPackets,
                    request.Recipe, request.Integrity.Fingerprint, request.ValidatedOutput.CheckedIdentity);
            }
            finally { lifetime.ObserveRequest(request); }
        }
    }
}
