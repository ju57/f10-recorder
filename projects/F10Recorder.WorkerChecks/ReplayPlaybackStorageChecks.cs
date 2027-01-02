using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationCatalogChecks
{
    static byte[] StreamReport(bool audio) => System.Text.Encoding.UTF8.GetBytes(audio
        ? """{"streams":[{"index":0,"codec_type":"video","codec_name":"h264"},{"index":1,"codec_type":"audio","codec_name":"aac"}]}"""
        : """{"streams":[{"index":0,"codec_type":"video","codec_name":"h264"}]}""");

    // Supplied metadata only. Never write these receipts to the account catalog.
    internal static ReplayPlaybackReceipt PlaybackFixture(string directory, ReplayPlaybackKey key, int displayOutput = 0)
    {
        var fixture = Fixture(directory, key.Minutes);
        var context = CaptureSession.ReferenceRecipe(key, displayOutput);
        string scope = context.Scope(ReplayReferenceModel.ExporterIdentity, key.Minutes);
        var model = fixture.Model with { Scope = scope, CaptureHeadroom = new(scope, fixture.Model.Volume, 4096,
            16_789_504, 16_801_792, ReplayCapacityPolicy.CoverageMilliseconds) };
        model = model with { Revision = ReplayCalibrationCatalog.PlaybackModelRevision(model, key.Audio, ControlledHost) };
        ReplayCalibrationSourceReceipt Adapt(ReplayCalibrationSourceReceipt source, int index)
        {
            var sample = source with {
                Scope = scope, CaptureVolume = model.Volume, MaximumCapacityGapMs = 100,
                AcquisitionIdentity = ReplayReferenceModel.Hash(new { Scope = scope,
                    capture = source.Capture.EvidenceHash, source = source.Source.EvidenceHash }),
                CapturePollGrowthBytes = index < 3 ? 4096L * (index + 1) : 8192,
                CaptureStopGrowthBytes = index < 3 ? 8192L * (index + 1) : 16384,
                CaptureObservationMilliseconds = ReplayCapacityPolicy.CoverageMilliseconds
            };
            return key.Audio ? sample : sample with {
                ReferenceAudioFormat = false, NonSilentAudio = false, AudioSampleRate = 0, AudioChannels = 0, AudioRmsDb = 0,
                NormalValidation = sample.NormalValidation with { AudioPackets = 0 }
            };
        }
        ReplayCalibrationRun.PlaybackOutput Output(ReplayCalibrationSourceReceipt sample) =>
            ReplayCalibrationRun.PlaybackOutput.Bind(sample, StreamReport(key.Audio));
        var batch = new ReplayCalibrationRun.PlaybackBatch(key, displayOutput, context, ControlledHostFacts);
        for (int i = 0; i < fixture.Sources.Length; i++)
        {
            batch.AddPair(Output(Adapt(fixture.Sources[i], i)), Output(Adapt(fixture.LegacyOutputs[i], i)));
            Require(i < 2 ? batch.Frozen == null : batch.Frozen?.Revision == model.Revision,
                "The playback model must freeze at T03 and stay unchanged across held-outs.");
        }
        return batch.Complete(100, Hash("observer"), Hash("admission"));
    }

    internal static int PlaybackChecks(string root, string audioReport = null, string videoReport = null)
    {
        Require(!Directory.Exists(root) && !File.Exists(root), "Use a fresh playback fixture root.");
        TrustedStorage.CreatePrivateDirectory(root);
        string directory = Path.Combine(root, "catalog");
        TrustedStorage.CreatePrivateDirectory(directory);
        var cases = new List<string>();
        void Check(string name, bool pass)
        {
            Require(pass, name);
            cases.Add(name);
        }
        CheckExactAudioCuts(Check);
        if (audioReport != null)
        {
            foreach (var (file, audio) in new[] { (audioReport, true), (videoReport, false) })
            {
                using var reportFile = File.OpenRead(file);
                Require(reportFile.Length is > 0 and <= 2048, "Unexpected probe report size.");
                var bytes = new byte[(int)reportFile.Length];
                reportFile.ReadExactly(bytes);
                ReplayCalibrationCatalog.ValidatePlaybackStreams(bytes, audio);
                bool refused = false;
                try { ReplayCalibrationCatalog.ValidatePlaybackStreams(bytes, !audio); } catch (IOException) { refused = true; }
                Check(audio ? "external-stereo-layout" : "external-video-only-layout", refused);
            }
        }
        string FileFor(ReplayPlaybackKey key) => Path.Combine(directory, key.FileName);
        ReplayCalibrationAvailability Read(ReplayPlaybackKey key) =>
            ReplayCalibrationCatalog.LoadPlaybackFrom(directory, key, ControlledHost);
        void Put(ReplayPlaybackKey key, ReplayPlaybackReceipt receipt)
        {
            // Recompute both hashes so negative cases exercise validation of the operands.
            var inner = receipt.Measurement with { ReceiptHash = null };
            var envelope = receipt with { Measurement = inner with { ReceiptHash = ReplayReferenceModel.Hash(inner) }, ReceiptHash = null };
            File.WriteAllBytes(FileFor(key), JsonSerializer.SerializeToUtf8Bytes(envelope with { ReceiptHash = ReplayReferenceModel.Hash(envelope) }));
        }
        void Reject(string name, ReplayPlaybackKey key, ReplayPlaybackReceipt receipt)
        {
            Put(key, receipt);
            Check(name, Read(key).Model == null);
        }
        var settings = new Settings { SystemAudio = false, ReplayMinutes = 5, PlaybackEndpointId = "Device-A" };
        var off = ReplayPlaybackKey.From(settings);
        var on = new ReplayPlaybackKey(5, true, "Device-A");
        var other = on with { Endpoint = "device-a" };
        Check("disabled-ignores-remembered-id", off.Endpoint == "" && settings.PlaybackEndpointId == on.Endpoint);
        var named = PlaybackFixture(directory, on);
        Write(directory, named.Measurement);
        Check("legacy-same-device", Read(on).Model?.Scope == named.Measurement.Model.Scope);
        var separate = on with { TrackLayout = AudioTrackLayout.Separate };
        Check("separate-no-legacy-fallback", Read(separate).Model == null);
        Reject("separate-refuses-renamed-mix", separate, named);
        Check("separate-requires-v2", Read(separate).Reason?.Contains("Playback v1 cannot qualify") == true);
        Check("legacy-wrong-device", Read(other).Model == null);
        File.WriteAllText(FileFor(on), "{}");
        Check("bad-selected-file-blocks-legacy", Read(on).Model == null);
        Put(on, named);
        Check("selected-audio", Read(on).Model?.Playback?.Key == on);
        var changedMix = named.Context with { SampleRate = 44100, Channels = 1 };
        Check("original-mix-only", named.Context.Valid && !changedMix.Valid &&
            named.Context.Scope(ReplayReferenceModel.ExporterIdentity, on.Minutes) == Read(on).Model.Scope &&
            changedMix.Scope(ReplayReferenceModel.ExporterIdentity, on.Minutes) != Read(on).Model.Scope);
        var alternateDisplay = PlaybackFixture(directory, on, 1);
        Put(on, alternateDisplay);
        Check("named-display-scope", Read(on).Model?.Scope == alternateDisplay.Measurement.Model.Scope
            && alternateDisplay.Measurement.Model.Scope != named.Measurement.Model.Scope);
        Put(on, named);
        Check("case-sensitive", Read(other).Model == null);
        Check("unbound-audio-uses-original-only", Read(ReplayPlaybackKey.Legacy(5)).Model?.Revision == named.Measurement.Model.Revision);
        Check("missing-video-only", Read(off).Model == null);
        Reject("wrong-device", other, named);
        Put(other, PlaybackFixture(directory, other));
        Check("distinct-devices", Read(other).Model?.Scope != Read(on).Model.Scope && Read(other).Model != null);
        var silent = named.Measurement.Sources.ToArray();
        silent[0] = silent[0] with { NonSilentAudio = false };
        Reject("silent-audio", on, named with { Measurement = named.Measurement with { Sources = silent } });
        Put(on, named);
        var video = PlaybackFixture(directory, off);
        var paired = new ReplayCalibrationRun.PlaybackEvidence(off, 0, video.Context, ControlledHostFacts, video.Measurement.Model,
            video.Measurement.Sources.Select((s, i) => new ReplayCalibrationRun.PlaybackOutput(s, video.Inventories[i])).ToArray(),
            video.Measurement.LegacyOutputs.Select((s, i) => new ReplayCalibrationRun.PlaybackOutput(s, video.Inventories[i + 6])).ToArray(),
            100, Hash("observer"), Hash("admission"));
        ReplayPlaybackReceipt Assemble(ReplayCalibrationRun.PlaybackEvidence data, string digest = null)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(data);
            return ReplayCalibrationRun.AssemblePlayback(bytes,
                digest ?? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), ControlledHost);
        }
        void MustFail(string name, Action work)
        {
            try { work(); } catch (IOException) { cases.Add(name); return; }
            throw new IOException("Unexpected collector acceptance: " + name);
        }
        CheckSeparateBatch(root, named, Check, MustFail);
        foreach (int minutes in new[] { 1, 30 })
        {
            string cell = Path.Combine(root, $"dual-{minutes}m");
            TrustedStorage.CreatePrivateDirectory(cell);
            var measured = PlaybackFixture(directory, on with { Minutes = minutes });
            if (minutes == 1)
            {
                CheckBuildProof(directory, measured, Check, MustFail);
            }
            CheckSeparateBatch(cell, measured,
                (name, pass) => Check(name + "-" + minutes + "m", pass),
                (name, work) => MustFail(name + "-" + minutes + "m", work));
        }
        Check("assembled-receipt-roundtrip", Assemble(paired).ReceiptHash == video.ReceiptHash);
        string handoff = Path.Combine(root, "controlled-batch.json"), assembled = Path.Combine(root, "controlled-output");
        var handoffBytes = JsonSerializer.SerializeToUtf8Bytes(paired);
        File.WriteAllBytes(handoff, handoffBytes);
        string handoffHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(handoffBytes));
        ReplayCalibrationRun.WritePlaybackEvidence(handoff, handoffHash, assembled, ControlledHost);
        Check("assembled-private-readback", ReplayCalibrationCatalog.LoadPlaybackFrom(assembled, off, ControlledHost).Model?.Scope
            == paired.Frozen.Scope);
        MustFail("no-assembly-overwrite", () => ReplayCalibrationRun.WritePlaybackEvidence(handoff, handoffHash, assembled, ControlledHost));
        MustFail("changed-review-digest", () => Assemble(paired, Hash("other")));
        MustFail("incomplete-collection", () => Assemble(paired with { Exact = paired.Exact[..^1] }));
        MustFail("altered-freeze", () => Assemble(paired with { Frozen = paired.Frozen with { FinalResidual = 0 } }));
        var partial = new ReplayCalibrationRun.PlaybackBatch(off, 0, video.Context, ControlledHostFacts);
        partial.AddPair(paired.Packet[0], paired.Exact[0]);
        partial.AddPair(paired.Packet[1], paired.Exact[1]);
        var bad = paired.Exact[2].Sample with { SourceLineageVerified = false };
        MustFail("no-invalid-training-freeze", () => partial.AddPair(paired.Packet[2],
            ReplayCalibrationRun.PlaybackOutput.Bind(bad, StreamReport(false))));
        Check("no-model-after-failed-training", partial.Frozen == null);
        MustFail("no-retry-of-rejected-pair", () => partial.AddPair(paired.Packet[2], paired.Exact[2]));
        var held = new ReplayCalibrationRun.PlaybackBatch(off, 0, video.Context, ControlledHostFacts);
        for (int i = 0; i < 3; i++)
        {
            held.AddPair(paired.Packet[i], paired.Exact[i]);
        }
        ReplayCalibrationRun.PlaybackOutput Overrun(ReplayCalibrationRun.PlaybackOutput o) =>
            ReplayCalibrationRun.PlaybackOutput.Bind(o.Sample with { CapturePollGrowthBytes = 100_000_000 }, StreamReport(false));
        MustFail("held-out-growth-overrun", () => held.AddPair(Overrun(paired.Packet[3]), Overrun(paired.Exact[3])));
        Check("no-refit-after-overrun", held.Frozen.Revision == paired.Frozen.Revision);
        var training = new ReplayCalibrationRun.PlaybackBatch(off, 0, video.Context, ControlledHostFacts);
        const long peak = 64L * 1024 * 1024;
        var expensive = paired.Packet[0].Sample with { PeakAllocation = peak, CombinedPeakAllocation = peak + 12288 };
        training.AddPair(ReplayCalibrationRun.PlaybackOutput.Bind(expensive, StreamReport(false)), paired.Exact[0]);
        for (int i = 1; i < 3; i++)
        {
            training.AddPair(paired.Packet[i], paired.Exact[i]);
        }
        Check("measured-training-peak-before-freeze", training.Frozen.SampledFinalizationExtra == peak - 4096);
        Reject("audio-substitution", off, named);
        Reject("display-change", off, video with { DisplayOutput = 1 });
        Reject("changed-command", off, video with { Context = video.Context with { Arguments = ["-an"] } });
        Reject("duration-substitution", off with { Minutes = 1 }, video);
        Reject("missing-inventory", off, video with { Inventories = video.Inventories[..^1] });
        var inventories = video.Inventories.ToArray();
        inventories[^1] = ReplayCalibrationCatalog.PlaybackInventory(video.Measurement.LegacyOutputs[^1], StreamReport(true));
        Reject("silent-extra-track", off, video with { Inventories = inventories });
        inventories[^1] = video.Inventories[0];
        Reject("inventory-swap", off, video with { Inventories = inventories });
        var measurement = video.Measurement;
        Reject("relabeled-acquisition", off, video with { Measurement = measurement with {
            Sources = measurement.Sources.Select(s => s with { AcquisitionIdentity = Hash(s.Label) }).ToArray(),
            LegacyOutputs = measurement.LegacyOutputs.Select(s => s with { AcquisitionIdentity = Hash(s.Label) }).ToArray()
        } });
        Reject("no-growth", off, video with { Measurement = measurement with { Model = measurement.Model with { CaptureHeadroom = null } } });
        foreach (bool exact in new[] { false, true })
        {
            var outputs = (exact ? measurement.LegacyOutputs : measurement.Sources).ToArray();
            outputs[^1] = outputs[^1] with { NormalValidation = outputs[^1].NormalValidation with { AudioPackets = 1 } };
            Reject(exact ? "unexpected-exact-audio" : "unexpected-packet-audio", off, video with {
                Measurement = exact ? measurement with { LegacyOutputs = outputs } : measurement with { Sources = outputs }
            });
        }
        foreach (int minutes in new[] { 1, 5, 30 })
        {
            var key = off with { Minutes = minutes };
            Put(key, minutes == 5 ? video : PlaybackFixture(directory, key));
            var loaded = Read(key);
            Check("video-only-" + minutes + "m " + loaded.Reason, loaded.Model?.Playback?.Key == key && Applicable(loaded.Model, root));
        }
        Check("wrong-host", ReplayCalibrationCatalog.LoadPlaybackFrom(directory, off, Hash("other host")).Model == null);
        using (File.Open(FileFor(off), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            Check("active-writer", Read(off).Model == null);
        File.WriteAllBytes(FileFor(off), new byte[ReplayCalibrationCatalog.MaximumBytes + 1]);
        Check("oversize", Read(off).Model == null);
        Put(off, video);
        var availability = Read(off);
        var model = availability.Model;
        string profile = Path.Combine(root, "profile"), authority = Path.Combine(root, "authority");
        Directory.CreateDirectory(profile);
        string input = Path.Combine(profile, "000.ts");
        File.WriteAllBytes(input, [0]);
        var selection = new ReplayOutputSelection(Hash("fixture"), ReplayReferenceModel.ExporterIdentity, root, 1, true,
            [new(input, 0, 1, ReplayStorage.Observe(input))]);
        ReplayOutputEvidenceKind Estimate(string scope) => availability.Estimate(selection, scope, profile, ControlledHost).Kind;
        Check("output-demand", Estimate(model.Scope) == ReplayOutputEvidenceKind.CalibratedEstimate);
        Check("different-audio-scope", Estimate(Read(on).Model.Scope) == ReplayOutputEvidenceKind.Unmeasured);
        using var coordinator = new ReplayStorageCoordinator(new(profile, authority), new(authority),
            applicable: Applicable, playbackCatalog: Read);
        coordinator.RequireAdmission(profile, root, settings);
        bool separateRefused = false;
        try
        {
            coordinator.RequireAdmission(profile, root, new Settings { SystemAudio = true, ReplayMinutes = separate.Minutes,
                PlaybackEndpointId = separate.Endpoint, AudioTracks = "separate" });
        }
        catch (IOException error) when (error.Message.Contains("Playback v1 cannot qualify")) { separateRefused = true; }
        Check("separate-refuses-admission-before-launch", separateRefused && !coordinator.CapturePending);
        coordinator.RequireResume(profile, root, off);
        Check("waiting-window-to-measured-video-only",
            coordinator.RequirePlaybackModel(null, settings, waitingForWindow: true).Revision == model.Revision);
        bool startingRejected = false;
        try { coordinator.RequirePlaybackModel(null, settings, waitingForWindow: false); }
        catch (IOException) { startingRejected = true; }
        Check("starting-without-context-still-blocked", startingRejected);
        int stops = 0;
        void Begin(string revision, bool resume = false) => coordinator.BeginCapture(model.Scope, profile, root,
            () => Interlocked.Increment(ref stops), explicitResume: resume, replayMinutes: off.Minutes, playback: off, expectedRevision: revision);
        bool rejected = false;
        try { Begin(Read(on).Model.Revision); } catch (IOException) { rejected = true; }
        Check("revision-changed-before-guard", rejected && !coordinator.CapturePending && coordinator.Stopped
            && coordinator.Hold.Durable && coordinator.Hold.Held && stops == 1);
        rejected = false;
        try { Begin(model.Revision); } catch (IOException) { rejected = true; }
        Check("no-automatic-retry", rejected && coordinator.Hold.Held);
        coordinator.RequireResume(profile, root, off);
        Begin(model.Revision, true);
        Check("admission-resume-and-guard", coordinator.CapturePending && !coordinator.Stopped);
        File.WriteAllText(FileFor(off), "{}");
        var wait = Stopwatch.StartNew();
        while (!coordinator.Stopped && wait.Elapsed.TotalSeconds < 5) { coordinator.Poll(); Thread.Sleep(5); }
        Check("withdrawal-stops-guard", coordinator.Stopped && stops == 2);
        Check("withdrawal-invalidates-queued-estimate", Estimate(model.Scope) == ReplayOutputEvidenceKind.Unmeasured);
        coordinator.CompleteCapture(true);
        File.WriteAllBytes(Path.Combine(root, "checks.json"), JsonSerializer.SerializeToUtf8Bytes(new { synthetic = true, cases }));
        Console.WriteLine($"Passed {cases.Count} playback storage checks with controlled metadata and no capture.");
        return 0;
    }
}
