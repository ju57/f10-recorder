#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

// Only the generated eleven-second, 60 fps fixture. The explicit worker
// route uses closed history. No physical input or media process.
internal static class ReplayAudioTrackChecks
{
    internal static int Run(string[] args)
    {
        if (args is ["--audio-tracks-worker-plan"])
        {
            Console.WriteLine("Read eleven generated chunks and a scored MP4 digest. One private worker Save " +
                "using the current-user pipe, a hidden message window and closed-source storage. Allow 60 MiB " +
                "and 45 s plus shutdown. No acquisition, device access, registered shortcuts or activation.");
            return 0;
        }
        if (args is ["--audio-tracks-worker", var prepared, var expected, var fresh, "mixed" or "separate"])
        {
            return ReplayCalibrationRun.CheckRecoverySave(Path.GetFullPath(prepared), expected,
                Path.GetFullPath(fresh), args[4]);
        }
        if (args is ["--audio-tracks-plan"])
        {
            Console.WriteLine("Read eleven generated TS chunks and concat list. Exercise completed history, bounded pipeline and checked reads. Write isolated replay cache, reservations, snapshot, two packet MP4s and exact command plan per layout. Separate mode also stops one private cached fallback at encoder entry. Optional --audio-tracks-stage takes one pre-encoded three-picture video-only TS, simulates the child and publishes one non-keyframe replay. No external process, activation or capture.");
            return 0;
        }
        var interval = new ReplayInterval(1, 11, 10);
        if (args is ["--audio-tracks-decode", var folder])
        {
            string Read(string name)
            {
                string log = Path.Combine(folder, name);
                if (new FileInfo(log).Length > 2097152)
                {
                    throw new IOException("Oversized decode report.");
                }
                return File.ReadAllText(log);
            }
            // The Python caller checks process exit and supplies the real streams.
            // Exercise the receipt parser separately from process ownership.
            var receipt = new ReplayExportProcessReceipt
            {
                StandardOutput = Read("progress.txt"),
                StandardError = Read("decode.txt"),
                ExitCode = 0,
                ActualExitObserved = true,
                CaptureComplete = true
            };
            var result = ReplayExactExport.ReadValidation(receipt, interval, 60, true);
            Console.WriteLine($"Separate decode receipt accepted {result.Frames} video frames.");
            return 0;
        }
        string? boundary = null;
        if (args is ["--audio-tracks-stage", var chunks, var trial, var fixture])
        {
            boundary = Path.GetFullPath(fixture);
            if (new FileInfo(boundary).Length is <= 0 or > 65536)
            {
                throw new IOException("Unexpected staged fixture size.");
            }
            args = ["--audio-tracks-check", chunks, trial, "separate"];
        }
        if (args is not ["--audio-tracks-check", var source, var output, var layout] ||
            layout is not ("mixed" or "separate"))
        {
            throw new ArgumentException("Expected generated input, new output and layout.");
        }
        source = Path.GetFullPath(source);
        output = Path.GetFullPath(output);
        if (Path.Exists(output))
        {
            throw new IOException("Fresh output directory required.");
        }
        bool separate = layout == "separate";
        CheckProfiles(output);
        var info = new ReplaySessionInfo(source, "", 60, 20, 60, "h264_nvenc", ".ts", false, true)
        {
            TrackLayout = separate ? AudioTrackLayout.Separate : AudioTrackLayout.Mixed
        };
        var inputs = Enumerable.Range(0, 11).Select(n =>
        {
            string path = Path.Combine(source, $"{n:D6}.ts");
            return new ReplayOutputInput(path, n, n + 1, ReplayStorage.Observe(path));
        }).ToArray();
        if (inputs.Sum(i => i.Extent.Length) > 8000000)
        {
            throw new IOException("Generated TS input exceeds 8 MB.");
        }
        Directory.CreateDirectory(output);
        var clock = Stopwatch.StartNew();
        void Guard()
        {
            if (clock.Elapsed.TotalSeconds > 30)
            {
                throw new TimeoutException("Generated replay deadline.");
            }
        }
        ReplayExportRequest Request(string name) => new(info, interval, inputs, Path.Combine(source, "concat.txt"),
            Path.Combine(output, name), new()
            {
                Frequency = Stopwatch.Frequency,
                Requested = Stopwatch.GetTimestamp()
            });
        if (boundary != null)
        {
            var (staged, evidence) = PublishFixture(output, info, inputs, Guard, File.ReadAllBytes(boundary));
            File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
            {
                layout,
                pipeline = evidence,
                published = staged.File,
                staged.Validation.PublicationIdentityBound,
                staged.Interval.Start,
                staged.Interval.End,
                staged.Validation.CodedPictures,
                staged.Validation.AudioPackets,
                simulatedBoundaryEncoder = true
            }));
            Console.WriteLine("Passed staged separate replay with generated video boundary and original protected AAC lanes.");
            return 0;
        }
        // Even when exact construction bypasses packet planning, it must
        // reject an inconsistent declaration before any encoder is invoked.
        var mismatch = Request("mismatch.mp4") with
        {
            Info = info with
            {
                TrackLayout = separate ? AudioTrackLayout.Mixed : AudioTrackLayout.Separate
            }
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
            if (!mismatch.FallbackIndexReaders.Joined)
            {
                throw;
            }
        }
        var packet = Request("packet.mp4");
        ReplaySaveExport.Run(packet, (_, _) => throw new IOException("Unexpected child or fallback."), Guard,
            ReplaySaveExport.Construction.PacketCopyBatchCancellable);
        if (packet.ManagedMux is not { Closed: true, InputHashesComplete: true, State: "Completed" } ||
            packet.IndexBatch?.FinishedSources != 11 || !packet.IndexReaders.Joined)
        {
            throw new IOException("Incomplete packet construction.");
        }
        var proof = ReplayOutputIntegrity.Read(packet, Guard);
        if (proof.CodedPictures != 600 || proof.AudioPackets == 0)
        {
            throw new IOException("Unexpected packet proof.");
        }
        var (saved, pipeline) = PublishFixture(output, info, inputs, Guard);
        if (saved.Validation.SourceProofHash != packet.Integrity.Fingerprint ||
            !System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(saved.File)).AsSpan().SequenceEqual(
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(packet.Partial))))
        {
            throw new IOException("Replay cache publication changed the verified packet export.");
        }
        var exact = Request("exact.mp4");
        string[]? command = null;
        ReplaySaveExport.Run(exact, (arguments, _) => command = arguments.ToArray(), Guard, ReplaySaveExport.Construction.ExactFallback);
        if (command == null || !exact.FallbackIndexReaders.Joined)
        {
            throw new IOException("Missing exact plan.");
        }
        if (separate)
        {
            PublishFixture(Path.Combine(output, "cached-fallback"), info, inputs, Guard, stopBeforeEncoder: true);
        }
        File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
        {
            layout,
            proof,
            pipeline,
            packet.Integrity.Fingerprint,
            command,
            published = saved.File,
            saved.Validation.PublicationIdentityBound,
            decode = ReplayExactExport.DecodeArguments(exact.Partial, true, 60, separate ? interval : null)
        }));
        Console.WriteLine($"Passed {layout} packet export, {proof.CodedPictures} pictures, {proof.AudioPackets} AAC packets and exact argument planning.");
        return 0;
    }

    static (ReplaySaveResult, object?) PublishFixture(string root, ReplaySessionInfo info, ReplayOutputInput[] inputs, Action guard,
        byte[]? boundary = null, bool stopBeforeEncoder = false)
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
        var source = new GeneratedSource(info with
        {
            Directory = session,
            Manifest = manifest,
            ReplaySeconds = 10
        },
            output, boundary, stopBeforeEncoder);
        var id = cache.RegisterSession(source);
        // Simulate ordinary maintenance until every closed input has a
        // protected index. No fixture stream is modified after registration.
        do
        {
            guard();
            cache.Maintain(id);
            Thread.Sleep(5);
        } while (cache.CompletedHistoryStatusForChecks(id) is not { PreparedSources: 11, Parsing: false });
        var submission = cache.TrySave(id, Stopwatch.GetTimestamp(), output);
        if (!submission.Accepted)
        {
            throw new IOException("Synthetic save rejected: " + submission.Rejection);
        }
        var saved = submission.Completion.GetAwaiter().GetResult();
        if (stopBeforeEncoder)
        {
            guard();
            // PreserveEvidence may retain the empty, request-owned scratch
            // created before encoder entry. It must never become a final MP4.
            var remaining = Directory.GetFiles(output);
            bool emptyScratch = remaining.Length == 1 && remaining[0] == source.Partial &&
                source.Partial.EndsWith(".partial.mp4", StringComparison.Ordinal) && new FileInfo(source.Partial).Length == 0;
            if (saved.Succeeded || saved.Error?.Contains(GeneratedSource.ExpectedStop) != true ||
                !source.FallbackClosed || saved.Timing.PreparedFallbackInputs != inputs.Length ||
                saved.Timing.SourceHandlesClosed != true || cache.Status.Saving || remaining.Length != 0 && !emptyScratch)
            {
                throw new IOException("Cached exact fallback did not close at the simulated encoder. " + saved.Error);
            }
            File.WriteAllText(Path.Combine(root, "check.json"), JsonSerializer.Serialize(new
            {
                saved.Error,
                saved.Timing.PreparedFallbackInputs,
                saved.Timing.SourceHandlesClosed,
                source.FallbackClosed,
                emptyScratch
            }));
            return (saved, null);
        }
        if (!saved.Succeeded || saved.Validation?.PublicationIdentityBound != true || cache.Status.Saving ||
            Math.Abs(saved.Interval.Start - (boundary == null ? 1 : .95)) > 1e-8 ||
            saved.Interval.End != source.SaveCutoffAt(0))
        {
            throw new IOException("Synthetic publication failed: " + saved.Error);
        }
        guard();
        return (saved, source.Pipeline ?? throw new IOException("Missing verified pipeline evidence."));
    }

    static void CheckProfiles(string missing)
    {
        var old = JsonSerializer.Deserialize<Settings>("{}", WorkerProtocol.Json);
        if (old?.AudioTracks != "mixed")
        {
            throw new IOException("Old profile lost the mixed default.");
        }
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
        {
            throw new IOException("Separate playback did not require a distinct capture scope.");
        }
        old.SystemAudio = next.SystemAudio = false;
        if (RecorderHost.RequiresPlaybackCheck(old, next) || ReplayPlaybackKey.From(next) != ReplayPlaybackKey.From(old) ||
            !CaptureSession.ReferenceRecipe(ReplayPlaybackKey.From(next), 0).Arguments.Contains("-an"))
        {
            throw new IOException("Video-only profile activated a remembered layout.");
        }
        static byte[] Probe(int count) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            streams = Enumerable.Range(0, count + 1).Select(index => new
            {
                index,
                codec_type = index == 0 ? "video" : "audio",
                codec_name = index == 0 ? "h264" : "aac"
            })
        });
        foreach (var layout in new[] { AudioTrackLayout.Mixed, AudioTrackLayout.Separate })
        {
            for (int count = 0; count <= 3; count++)
            {
                bool matches = count == (layout == AudioTrackLayout.Mixed ? 1 : 2);
                try
                {
                    ReplayCalibrationCatalog.ValidatePlaybackStreams(Probe(count), true, layout);
                }
                catch (IOException) when (!matches) { continue; }
                if (!matches)
                {
                    throw new IOException("Mismatched playback inventory accepted.");
                }
            }
        }
    }

    // Closed generated input. Its test allowance cannot supply calibration.
    internal sealed class GeneratedSource(ReplaySessionInfo info, string output, byte[]? boundary, bool stopBeforeEncoder,
        Action? beforeExport = null) : IReplaySessionSource
    {
        internal object? Pipeline
        {
            get; private set;
        }
        internal const string ExpectedStop = "Controlled stop before exact encoder.";
        internal bool FallbackClosed
        {
            get; private set;
        }
        internal string? Partial
        {
            get; private set;
        }
        ReplaySavePreparation? _stage;
        public bool SupportsStagedPreparation => boundary != null;
        sealed class Feed : MemoryStream
        {
            internal readonly TaskCompletionSource Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                Closed.TrySetResult();
            }
        }
        public ReplaySavePreparation BeginPreparation(ReplayRootedFiles files, ReplayInterval interval, Segment candidate,
            string partial, Action accepted, Action<ReplayProducerProof> changed, Action check, Action<ReplaySavePreparation> take)
        {
            accepted();
            _stage = new(files, info, interval, candidate, partial, check);
            take(_stage);
            _stage.Start((arguments, retained) =>
            {
                if (!arguments.Contains("-an") || !arguments.Contains("pipe:0") ||
                    !arguments.Contains("trim=start_frame=57:end_frame=60,setpts=PTS-STARTPTS"))
                {
                    throw new IOException("Unexpected generated boundary recipe.");
                }
                // Only the encoder is simulated. The production feed must
                // close and match the original before returning the fixture.
                return new ReplayStagedProcess((guard, ready, _) =>
                {
                    using var sink = new Feed();
                    ready(sink, sink.Dispose);
                    while (!sink.Closed.Task.IsCompleted)
                    {
                        guard();
                        Thread.Sleep(1);
                    }
                    guard();
                    if (!sink.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(candidate.Path)))
                    {
                        throw new IOException("Staged feed changed the protected TS.");
                    }
                    using (var file = new FileStream(_stage.Boundary, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        file.Write(boundary);
                        file.Flush(true);
                    }
                    return new()
                    {
                        ProducerAbsent = true,
                        ActualExitObserved = true,
                        ExitCode = 0,
                        CaptureComplete = true,
                        ResourcesFinal = true
                    };
                }, accepted, check, 5000, retained);
            });
            return _stage;
        }
        readonly ReplayExportLifetime _lifetime = new();
        public ReplaySessionInfo ReplayInfo => info;
        public bool Stopped => true;
        public bool SupportsOwnedExport => true;
        public bool PreserveEvidence => true;
        public bool OutputProducerStopped => _lifetime.Stopped && (_stage?.Joined ?? true);
        public string Diagnostics => "Generated two-layout export test";
        public string OutputDemandIdentity => "TEST-generated-audio-layout";
        public double InputPrerollSeconds => ReplaySaveExport.Preroll(info);
        public double SaveCutoffAt(long timestamp) => boundary == null ? 11 : 10.95;
        public void FreezeAt(long timestamp)
        {
        }
        public void StopCapture()
        {
        }
        public void CheckCaptureHealth(double end)
        {
        }
        internal bool Released
        {
            get; private set;
        }
        public void Dispose() => Released = true;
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
            using var activity = _lifetime.Begin();
            try
            {
                beforeExport?.Invoke();
                if (stopBeforeEncoder)
                {
                    Partial = request.Partial;
                    request.ExternalProducersAbsent = () => true;
                    ReplaySaveExport.Run(request, (args, guard) =>
                    {
                        if (args[^1] != request.Partial || request.PreparedInputs?.Count != 11 ||
                            !request.FallbackIndexReaders.Started || !request.FallbackIndexReaders.Joined ||
                            !args.Where(a => a.StartsWith("0:a:")).SequenceEqual(new[] { "0:a:0", "0:a:1" }) ||
                            request.SourceProtection.Inputs.Count != 23)
                        {
                            throw new IOException("Incomplete prepared exact fallback.");
                        }
                        for (int n = 0; n < 11; n++)
                        {
                            guard();
                            string alias = Path.Combine(snapshot, $"{n:D6}.ts");
                            if (!File.ReadAllBytes(alias).AsSpan().SequenceEqual(File.ReadAllBytes(request.Inputs[n].Path)))
                            {
                                throw new IOException("Materialized fallback changed a protected input.");
                            }
                            try
                            {
                                using var writer = new FileStream(alias, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                            }
                            catch (IOException) { continue; }
                            throw new IOException("Unprotected fallback alias.");
                        }
                        throw new IOException(ExpectedStop);
                    }, check, ReplaySaveExport.Construction.ExactFallback);
                    throw new IOException("Unexpected exact publication.");
                }
                ReplaySaveExport.Run(request, (_, _) => throw new IOException("Unexpected generated source encoder."),
                    check, ReplaySaveExport.DefaultConstruction);
            }
            finally
            {
                FallbackClosed = request.SourceProtection?.DependenciesClosed == true;
                _lifetime.ObserveRequest(request);
            }
        }
        public ReplayValidation ValidateOutput(ReplayExportRequest request, Action<ReplayProducerProof> changed, Action check)
        {
            using var activity = _lifetime.Begin();
            try
            {
                var proof = ReplayOutputIntegrity.Read(request, check, true);
                if (!request.PacketPipelineSelected || request.PacketPipelineBufferBytes is <= 0 or > 167772160 ||
                    !request.PacketReaders.Started || !request.PacketReaders.Joined ||
                    request.PreparedAcquisition is not { Complete: true, Hits: 11, Misses: 0 } ||
                    request.IndexReaders.Started || request.PacketRead is not { Used: true, Joined: true })
                {
                    throw new IOException("Expected all-hit packet pipeline and joined checked reads.");
                }
                if (boundary != null && (_stage is not { Joined: true, Timing: { FeedJoined: true, Aborted: false, FedBytes: > 0 } }
                    || request.Preparation != _stage || proof.CodedPictures != 600))
                {
                    throw new IOException("Missing joined staged boundary evidence.");
                }
                Pipeline = new
                {
                    request.PacketPipelineSelected,
                    request.PacketPipelineBufferBytes,
                    feedBytes = _stage?.Timing.FedBytes,
                    feedHash = _stage?.Timing.FeedSha256,
                    feedJoined = _stage?.Timing.FeedJoined,
                    request.PreparedAcquisition.Hits,
                    request.PreparedAcquisition.Misses,
                    request.PacketReaders.Joined,
                    CheckedReads = request.PacketRead.Report()
                };
                return new(ReplayOutputIntegrity.Kind, 0, 0, proof.CodedPictures, proof.AudioPackets,
                    request.Recipe, request.Integrity.Fingerprint, request.ValidatedOutput.CheckedIdentity);
            }
            finally { _lifetime.ObserveRequest(request); }
        }
    }
}
