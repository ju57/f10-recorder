using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    sealed record PlaybackInspection(bool Audio, ReplayFileExtent Expected, Action BeforeChild, AudioTrackLayout Layout);
    sealed record PlaybackObservation(bool Audio, ReplayFileExtent Output, byte[] Probe, string ProbeReceiptHash, AudioTrackLayout Layout)
    {
        internal SeparateProof Separate { get; set; }
    }

    // Probe and decode borrow one continuously held publication reader and
    // one no-delete path pin. A child of uncertain lifetime keeps both.
    static PlaybackObservation ProbePlayback(string engine, string root, string file, string label,
        PlaybackInspection playback, ReplayDecodeLease input, Action<bool> producerStopped)
    {
        string probe = Path.Combine(Path.GetDirectoryName(engine), "ffprobe.exe");
        string prefix = Path.GetFileName(file) + ".streams";
        string[] args = PlaybackProbeArguments(file);
        string evidence = Path.Combine(root, prefix + ".json");
        Write(Path.Combine(root, prefix + "-arguments.json"), args);
        playback.BeforeChild();
        input.VerifyUnchanged();
        AdmitNativeChild("offline-playback-inventory:" + label);
        var receipt = ReplayExportProcess.Run(probe, args, root, null, producerStopped: producerStopped,
            timeoutMilliseconds: 10_000, outputLimitBytes: 8192, inputLease: input);
        Write(evidence, new {
            executable = probe, sha256 = MediaDependency.ProbeSha256, args, input.CheckedIdentity,
            process = SaveProcess(root, prefix, receipt)
        });
        Require(receipt.Success && receipt.ProcessId > 0 && receipt.ProcessStartedUtc > DateTime.UnixEpoch
            && string.IsNullOrWhiteSpace(receipt.StandardError), "Playback stream probe failed or produced diagnostics.");
        input.VerifyUnchanged();
        var report = Encoding.UTF8.GetBytes(receipt.StandardOutput);
        ReplayCalibrationCatalog.ValidatePlaybackStreams(report, playback.Audio, playback.Layout);
        return new(playback.Audio, input.CheckedIdentity, report, HashFile(evidence), playback.Layout);
    }

    static string[] PlaybackProbeArguments(string file) =>
        ["-v", "error", "-show_entries", "stream=index,codec_type,codec_name", "-of", "json", file];

    static void CompletePlaybackObservation(string root, string file, Inspection inspection)
    {
        var observation = inspection.Playback;
        var decode = inspection.Process;
        Require(decode.Success && decode.ProcessId > 0 && decode.ProcessStartedUtc > DateTime.UnixEpoch
            && observation.Output == inspection.CheckedOutput, "Unbound playback decode.");
        Require(Regex.IsMatch(decode.StandardError, @"Stream #0:0[^\r\n]*Video: h264[^\r\n]*\b1920x1080\b")
            && (!observation.Audio || Regex.IsMatch(decode.StandardError, @"Stream #0:1[^\r\n]*Audio: aac[^\r\n]*48000 Hz, stereo\b")),
            "The decoded reference format differs from the requested playback profile.");
        string prefix = Path.Combine(root, Path.GetFileName(file));
        string inventoryHash = Convert.ToHexString(SHA256.HashData(observation.Probe));
        Require(HashFile(prefix + ".streams.stdout.txt") == inventoryHash
            && HashFile(prefix + ".streams.json") == observation.ProbeReceiptHash,
            "The saved stream evidence changed during decode.");
        if (observation.Layout == AudioTrackLayout.Separate)
        {
            var proof = observation.Separate;
            Require(proof != null && proof.Output == observation.Output && proof.ProbeHash == inventoryHash &&
                proof.DecodeHash == HashFile(prefix + ".decode.json") &&
                proof.LogHash == HashFile(prefix + ".decode.stderr.txt") &&
                proof.ArgumentsHash == HashFile(prefix + ".decode-arguments.json"), "Separate audio evidence changed during decode.");
            Write(prefix + ".separate.json", proof);
        }
        Write(prefix + ".playback.json", new {
            observation.Audio, observation.Output, observation.ProbeReceiptHash,
            inventoryHash, probeStderrHash = HashFile(prefix + ".streams.stderr.txt"),
            decodeHash = HashFile(prefix + ".decode.json"), decodeArgumentsHash = HashFile(prefix + ".decode-arguments.json"),
            decodeStdoutHash = HashFile(prefix + ".decode.stdout.txt"), decodeStderrHash = HashFile(prefix + ".decode.stderr.txt"),
            decoder = MediaDependency.ExecutableSha256, sourceHash = HashFile(prefix + ".source-pictures.json"),
            inspection.AudioRmsDb, inspection.Ids
        });
    }

    // Consume the retained publication lease of the actual packet or exact
    // export. Never reopen an old pathname to manufacture a qualification.
    static Inspection CollectPlaybackOutput(string root, string file, string label, double seconds, bool audio,
        ReplayFileExtent expected, ReplayPublicationLease retained, int decodeSeconds, Action beforeChild,
        AudioTrackLayout layout = AudioTrackLayout.Mixed)
    {
        if (retained == null || expected != retained.CheckedIdentity || beforeChild == null)
        {
            retained?.Dispose();
            throw new IOException("Missing the checked publication owner for playback calibration.");
        }
        return Inspect(MediaDependency.ExecutablePath, root, file, seconds, label, decodeSeconds, retained,
            playback: new(audio, expected, beforeChild, layout));
    }

    internal sealed record PlaybackOutput(ReplayCalibrationSourceReceipt Sample, ReplayStreamInventory Inventory)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public SeparateProof Separate { get; init; }
        internal static PlaybackOutput Bind(ReplayCalibrationSourceReceipt sample, byte[] probe, SeparateProof separate = null) =>
            new(sample, ReplayCalibrationCatalog.PlaybackInventory(sample, probe)) { Separate = separate };
    }

    // Offline handoff for a reviewed batch. All inputs are embedded, including
    // the T03 model recorded before the held-outs. No paths from JSON are opened.
    internal sealed record PlaybackEvidence(ReplayPlaybackKey Key, int DisplayOutput, ReplayQualificationContext Context,
        ReplayHostFacts Host, ReplayReferenceModel Frozen, PlaybackOutput[] Packet, PlaybackOutput[] Exact,
        double MaximumGap, string ObservationHash, string AdmissionHash);

    internal static ReplayPlaybackReceipt AssemblePlayback(byte[] bytes, string expectedHash, string host)
    {
        var (evidence, batch) = ReadPlaybackBatch(bytes, expectedHash, host, AudioTrackLayout.Mixed);
        return batch.Complete(evidence.MaximumGap, evidence.ObservationHash, evidence.AdmissionHash);
    }

    static (PlaybackEvidence, PlaybackBatch) ReadPlaybackBatch(byte[] bytes, string expectedHash, string host,
        AudioTrackLayout layout)
    {
        Require(Convert.ToHexString(SHA256.HashData(bytes)) == expectedHash, "Reviewed playback evidence changed.");
        var evidence = ReplayCalibrationCatalog.ReadEvidence<PlaybackEvidence>(bytes);
        Require(evidence.Key.TrackLayout == layout && evidence.Host != null && evidence.Host.Identity == host && evidence.Host.Valid()
            && evidence.Context != null && evidence.Frozen != null
            && evidence.Packet?.Length == s_order.Length && evidence.Exact?.Length == s_order.Length,
            "Missing playback evidence or host mismatch.");
        var batch = new PlaybackBatch(evidence.Key, evidence.DisplayOutput, evidence.Context, evidence.Host);
        for (int i = 0; i < s_order.Length; i++)
        {
            batch.AddPair(evidence.Packet[i], evidence.Exact[i]);
            if (i == 2)
            {
                Require(ReplayReferenceModel.Hash(batch.Frozen) == ReplayReferenceModel.Hash(evidence.Frozen),
                    "The reviewed training freeze differs from the original three pairs.");
            }
        }
        return (evidence, batch);
    }

    internal static int AssemblePlaybackFile(string path, string expectedHash, string root)
    {
        Require(root.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !Directory.Exists(root) && !File.Exists(root), "Use a fresh artifacts directory.");
        WritePlaybackEvidence(path, expectedHash, root, ReplayCalibrationCatalog.HostIdentity);
        Console.WriteLine("Playback receipt assembled and verified in private artifacts. No account activation.");
        return 0;
    }

    internal static void WritePlaybackEvidence(string path, string expectedHash, string root, string host,
        AudioTrackLayout layout = AudioTrackLayout.Mixed)
    {
        Require(!Directory.Exists(root) && !File.Exists(root), "Playback output must be fresh.");
        using var input = File.OpenRead(path);
        Require(input.Length is > 0 and <= ReplayCalibrationCatalog.CoverageMaximumBytes, "Unexpected playback evidence size.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        var receipt = layout switch
        {
            AudioTrackLayout.Mixed => AssemblePlayback(bytes, expectedHash, host),
            AudioTrackLayout.Separate => AssembleSeparate(bytes, expectedHash, host),
            _ => throw new IOException("Unknown playback layout.")
        };
        TrustedStorage.CreatePrivateDirectory(root);
        var key = new ReplayPlaybackKey(receipt.Measurement.Model.ReplayMinutes, receipt.Context.Channels != 0, receipt.Context.Endpoint)
            { TrackLayout = layout };
        using (var file = new FileStream(Path.Combine(root, key.FileName), FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            JsonSerializer.Serialize(file, receipt);
        var loaded = ReplayCalibrationCatalog.LoadPlaybackFrom(root, key, host);
        Require(loaded.Model?.Playback?.Key == key && loaded.Model.Playback.FileHash == HashFile(Path.Combine(root, key.FileName))
            && loaded.Model.Scope == receipt.Measurement.Model.Scope, loaded.Reason ?? "Playback readback failed.");
        Write(Path.Combine(root, "assembly.json"), new { expectedHash, receipt.ReceiptHash, activated = false });
    }

    // A separate batch for each device or video-only cell. Freeze before
    // returning the model for held-out exports. No catalog writes here.
    internal sealed class PlaybackBatch(ReplayPlaybackKey key, int displayOutput, ReplayQualificationContext context,
        ReplayHostFacts host)
    {
        readonly List<PlaybackOutput> _packet = [], _exact = [];
        bool _closed;
        internal ReplayReferenceModel Frozen { get; private set; }

        internal void AddPair(PlaybackOutput primary, PlaybackOutput fallback)
        {
            Require(!_closed && _packet.Count < s_order.Length, "Closed playback batch.");
            _closed = true;
            Require(primary?.Sample != null && fallback?.Sample != null && primary.Inventory != null && fallback.Inventory != null,
                "Incomplete playback output pair.");
            var p = primary.Sample;
            var e = fallback.Sample;
            var first = _packet.FirstOrDefault()?.Sample ?? p;
            Require(displayOutput is >= 0 and <= 31 && ReplayReferenceModel.SupportedMinutes(key.Minutes)
                && context.Scope(ReplayReferenceModel.ExporterIdentity, key.Minutes) ==
                    CaptureSession.ReferenceRecipe(key, displayOutput).Scope(ReplayReferenceModel.ExporterIdentity, key.Minutes),
                "Playback capture context differs from this build.");
            Require(p.Label == s_order[_packet.Count] && e.Label == p.Label && e.AcquisitionIdentity == p.AcquisitionIdentity
                && p.NormalValidation?.ExportRecipe == ReplaySaveExport.PacketRecipe
                && e.NormalValidation?.ExportRecipe == ReplayExactExport.Recipe
                && p.Capture == e.Capture && p.Source == e.Source && p.SelectionHash == e.SelectionHash
                && p.CaptureArgumentsHash == e.CaptureArgumentsHash && p.InputBytes == e.InputBytes
                && p.OutputStart == e.OutputStart && p.OutputEnd == e.OutputEnd
                && p.CapturePollGrowthBytes == e.CapturePollGrowthBytes && p.CaptureStopGrowthBytes == e.CaptureStopGrowthBytes
                && ReplayCalibrationCatalog.IdentifiedProcess(p.Capture) && ReplayCalibrationCatalog.IdentifiedProcess(p.Source)
                && p.AcquisitionIdentity == ReplayReferenceModel.Hash(new { p.Scope, capture = p.Capture.EvidenceHash, source = p.Source.EvidenceHash })
                && _packet.All(o => o.Sample.SelectionHash != p.SelectionHash && o.Sample.Capture.EvidenceHash != p.Capture.EvidenceHash
                    && (o.Sample.Capture.ProcessId, o.Sample.Capture.StartedUtcTicks) != (p.Capture.ProcessId, p.Capture.StartedUtcTicks)),
                "Playback acquisition order or paired output changed.");
            Require(first.AllocationUnit > 0, "Invalid playback allocation unit.");
            foreach (var output in new[] { primary, fallback })
            {
                var s = output.Sample;
                Require(s.AllocationUnit > 0 && s.CaptureVolume == s.Volume && s.CapturePollGrowthBytes > 0
                    && s.CaptureStopGrowthBytes >= 0 && s.CaptureObservationMilliseconds == ReplayCapacityPolicy.CoverageMilliseconds
                    && s.MaximumCapacityGapMs is > 0 and <= ReplayCapacityPolicy.CoverageMilliseconds,
                    "Wrong playback volume, growth or observation horizon.");
                // Training observations supply the residual and finalization
                // overhead. Only held-outs have an existing numerical ceiling.
                var limits = Frozen ?? new ReplayReferenceModel(null, context.Scope(ReplayReferenceModel.ExporterIdentity, key.Minutes),
                    first.Volume, first.AllocationUnit, Math.Max(0, checked(s.FinalBytes - s.InputBytes)),
                    Math.Max(0, checked(s.PeakAllocation - ReplayReferenceModel.Round(s.FinalBytes, first.AllocationUnit))),
                    [], ReplayMinutes: key.Minutes);
                ReplayCalibrationCatalog.ValidateOutput(s, limits, ReplayCapacityPolicy.CoverageMilliseconds, !key.Audio);
                ReplayCalibrationCatalog.ValidatePlaybackStreams(output.Inventory.Probe, key.Audio, key.TrackLayout);
                if (key.TrackLayout == AudioTrackLayout.Separate)
                {
                    ReplayCalibrationCatalog.RequireSeparateOutput(s, output.Inventory, output.Separate);
                }
                else
                {
                    Require(output.Separate == null, "Separate audio evidence supplied for a different layout.");
                }
                Require(output.Inventory == ReplayCalibrationCatalog.PlaybackInventory(s, output.Inventory.Probe),
                    "Playback inventory changed before collection.");
                if (Frozen != null)
                {
                    Require(s.CapturePollGrowthBytes <= Frozen.CaptureHeadroom.PollGrowthBytes
                        && s.CaptureStopGrowthBytes <= Frozen.CaptureHeadroom.StopGrowthBytes
                        && s.CombinedPeakAllocation.HasValue && Frozen.CoversObservations(s.InputBytes, s.FinalBytes,
                            s.FinalAllocation, s.CombinedPeakAllocation.Value), "Held-out playback exceeds the frozen model.");
                }
            }
            _packet.Add(primary);
            _exact.Add(fallback);
            if (_packet.Count == 3)
            {
                var training = _packet.Concat(_exact).Select(o => o.Sample).ToArray();
                var unit = p.AllocationUnit;
                var growth = new ReplayCaptureHeadroom(p.Scope, p.Volume, unit,
                    ReplayReferenceModel.CaptureAllowance(training.Max(s => s.CapturePollGrowthBytes.Value), unit),
                    ReplayReferenceModel.CaptureAllowance(training.Max(s => s.CaptureStopGrowthBytes.Value), unit),
                    ReplayCapacityPolicy.CoverageMilliseconds);
                var model = new ReplayReferenceModel(null, p.Scope, p.Volume, unit,
                    Math.Max(0, training.Max(s => checked(s.FinalBytes - s.InputBytes))),
                    Math.Max(0, training.Max(s => checked(s.PeakAllocation - ReplayReferenceModel.Round(s.FinalBytes, unit)))),
                    _packet.Zip(_exact, (a, b) => ReplayCalibrationCatalog.PairHash(a.Sample, b.Sample)).ToArray(), growth, key.Minutes);
                Require(training.All(s => model.CoversObservations(s.InputBytes, s.FinalBytes, s.FinalAllocation,
                    s.CombinedPeakAllocation.Value)), "Training observations exceed the fitted playback model.");
                Frozen = model with { Revision = ReplayCalibrationCatalog.PlaybackModelRevision(model, key.Audio, host.Identity, key.TrackLayout) };
            }
            _closed = false;
        }

        ReplayCalibrationReceipt Measurement(double maximumGap, string observationHash, string admissionHash)
        {
            Require(!_closed && _packet.Count == s_order.Length, "Incomplete playback batch.");
            _closed = true;
            return ReplayCalibrationCatalog.CreateReceipt(Frozen, _packet.Select(p => p.Sample).ToArray(),
                maximumGap, observationHash, admissionHash, host.Identity, _exact.Select(p => p.Sample).ToArray(), host, !key.Audio,
                separate: key.TrackLayout == AudioTrackLayout.Separate);
        }

        internal ReplayPlaybackReceipt Complete(double maximumGap, string observationHash, string admissionHash)
        {
            Require(key.TrackLayout == AudioTrackLayout.Mixed, "Separate audio cannot issue a v1 playback receipt.");
            var measurement = Measurement(maximumGap, observationHash, admissionHash);
            return ReplayCalibrationCatalog.CreatePlaybackReceipt(key, displayOutput, context, measurement,
                _packet.Concat(_exact).Select(o => o.Inventory).ToArray());
        }

        internal ReplayPlaybackReceipt CompleteSeparate(double maximumGap, string observationHash, string admissionHash,
            string inputHash)
        {
            Require(key is { Audio: true, TrackLayout: AudioTrackLayout.Separate }, "Separate audio batch required.");
            var measurement = Measurement(maximumGap, observationHash, admissionHash);
            var all = _packet.Concat(_exact).ToArray();
            return ReplayCalibrationCatalog.CreatePlaybackReceipt(key, displayOutput, context, measurement,
                all.Select(o => o.Inventory).ToArray(), new(inputHash, ReplayReferenceModel.Hash(Frozen),
                    all.Select(o => o.Separate).ToArray()));
        }
    }
}
