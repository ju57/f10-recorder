using System.ComponentModel;
using System.Text.Json;

namespace F10Recorder;

// A disabled input keeps its preference in Settings, but has no endpoint in
// the capture recipe. An empty enabled ID still needs initial selection.
internal readonly record struct ReplayPlaybackKey(int Minutes, bool Audio, string Endpoint)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public AudioTrackLayout TrackLayout
    {
        get; init;
    }
    // Session-local. A measured window's dimensions also select its playback
    // and storage receipt, including during Save after an in-session resize.
    internal WindowCanvas Canvas
    {
        get; init;
    }

    internal static ReplayPlaybackKey From(Settings settings, WindowCanvas canvas = WindowCanvas.FullHd) =>
        new(settings.ReplayMinutes, settings.SystemAudio, settings.SystemAudio ? settings.PlaybackEndpointId : "")
        {
            TrackLayout = settings.AppliedAudioLayout,
            Canvas = canvas
        };
    internal static ReplayPlaybackKey Legacy(int minutes) => new(minutes, true, "");
    internal string FileName => $"playback-{Minutes}m-{(Audio ? ReplayReferenceModel.Hash(Endpoint) : "video-only")}"
        + (TrackLayout == AudioTrackLayout.Separate ? "-separate-v3.json" : "-v1.json");
}

internal abstract record ReplayQualificationBinding(string Directory, string FileHash);
internal sealed record ReplayPlaybackBinding(string Directory, ReplayPlaybackKey Key, string FileHash, string Revision)
    : ReplayQualificationBinding(Directory, FileHash);
internal sealed record ReplayPlaybackTraining(string Root, ReplayPlaybackKey Key, string FrozenHash,
    int DisplayOutput = -1)
{
    internal const string FileName = "frozen-training-model.json";

    internal bool Applies(ReplayReferenceModel model, string destination, string host)
    {
        bool separate = Key is { Minutes: 1, Audio: true, TrackLayout: AudioTrackLayout.Separate };
        if (separate && (string.IsNullOrWhiteSpace(Key.Endpoint) || DisplayOutput is < 0 or > 31
            || model.Scope != CaptureSession.ReferenceRecipe(Key,
                DisplayOutput).Scope(ReplayReferenceModel.ExporterIdentity, 1)))
        {
            return false;
        }
        if ((!separate && Key != new ReplayPlaybackKey(1, false, "")) || model.ReplayMinutes != Key.Minutes
            || model.Playback != null || model.Coverage != null || model.PrivateReceipt != null
            || model.WindowProfile != null
            || model.Revision != ReplayCalibrationCatalog.PlaybackModelRevision(model, Key.Audio, host, Key.TrackLayout)
            || FrozenHash != ReplayReferenceModel.Hash(model))
        {
            return false;
        }
        // Only the three held-out directories and their cache descendants.
        string relative = Path.GetRelativePath(Root, Path.GetFullPath(destination));
        if (relative.Split(Path.DirectorySeparatorChar)[0] is not ("H02" or "H01" or "H03"))
        {
            return false;
        }
        using var owner = TrustedStorage.Acquire(Root);
        string path = Path.Combine(Root, FileName);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        TrustedStorage.ValidateFile(path);
        return input.Length is > 0 and <= 16384
            && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)) == FrozenHash;
    }
}
internal sealed record ReplayStreamInventory(string SampleHash, string DecodeHash, byte[] Probe, string InventoryHash);
internal sealed record ReplayPlaybackReceipt(string Revision, int DisplayOutput, ReplayQualificationContext Context,
    ReplayCalibrationReceipt Measurement, ReplayStreamInventory[] Inventories, string ReceiptHash)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SeparatePlaybackEvidence Separate
    {
        get; init;
    }
}

internal static partial class ReplayCalibrationCatalog
{
    internal const string PlaybackRevision = "reference-playback-v1";
    internal const string VideoOnlyRevision = "reference-video-only-measurement-v1";
    internal static string VideoOnlyRecipeHash => ReplayReferenceModel.Hash(new
    {
        baseRecipe = RecipeHash,
        revision = VideoOnlyRevision,
        audioRequirement = "replace stereo requirement with one video stream, no other streams and zero audio packets on both paths"
    });

    internal static ReplayCalibrationAvailability LoadPlayback(ReplayPlaybackKey key)
    {
        if (key.Audio && key.TrackLayout == AudioTrackLayout.Mixed && CandidateForChecks is { } candidate)
        {
            return candidate(key.Minutes);
        }
        return LoadPlaybackFrom(Path.Combine(TrustedStorage.DefaultRoot, "storage-calibration"), key);
    }

    // Only absence allows the original audio route. Corruption, access errors
    // and conflicts on the selected file never fall through to another model.
    internal static ReplayCalibrationAvailability LoadPlaybackFrom(string directory, ReplayPlaybackKey key,
        string host = null)
    {
        try
        {
            Require(Enum.IsDefined(key.TrackLayout), "Invalid audio layout.");
            if (key.Audio &&
                (string.IsNullOrEmpty(key.Endpoint) || !ReplayReferenceModel.SupportedMinutes(key.Minutes)))
            {
                return Missing();
            }
            Require(ReplayReferenceModel.SupportedMinutes(key.Minutes),
                "This duration needs independent video-only evidence.");
            if (!Directory.Exists(directory))
            {
                return Missing();
            }
            byte[] bytes;
            try
            {
                bytes = ReadPlaybackFile(directory, key);
            }
            catch (FileNotFoundException)
            {
                return Missing();
            }
            var envelope = ReadEvidence<ReplayPlaybackReceipt>(bytes);
            ValidatePlayback(envelope, key, host ?? HostIdentity, directory);
            var model = Project(envelope.Measurement,
                envelope.Context.Scope(ReplayReferenceModel.ExporterIdentity, key.Minutes));
            var binding = new ReplayPlaybackBinding(Path.GetFullPath(directory), key, ByteHash(bytes),
                envelope.Revision);
            return new(model with
            {
                Playback = binding,
                Revision = PlaybackRevisionHash(model.Revision, binding)
            }, null);
        }
        catch (ReplayBuildException error)
        {
            return new(null, error.Message)
            {
                BuildProblem = error.Problem
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
            or JsonException or ArgumentException or OverflowException or InvalidOperationException or
                NotSupportedException)
        {
            return new(null, ReplayOutputDemand.Bounded("Playback calibration rejected. " + ex.Message, 160));
        }

        ReplayCalibrationAvailability Missing()
        {
            if (key.TrackLayout == AudioTrackLayout.Separate)
            {
                return new(null, "Separate audio tracks require a matching two-track storage measurement.");
            }
            if (!key.Audio)
            {
                return new(null, "Video-only capture requires a matching storage measurement.");
            }
            var legacy = LoadFrom(directory, host, key.Minutes, playback: key);
            if (legacy.Model is not { } model || string.IsNullOrEmpty(key.Endpoint))
            {
                return legacy;
            }
            // Legacy direct receipts carry only the scope digest. Match the
            // exact selected ID without enumerating devices during preflight.
            if (model.Coverage is { } coverage
                ? coverage.Frozen.Context.Endpoint == key.Endpoint
                : Enumerable.Range(0, 32).Any(index => CaptureSession.ReferenceRecipe(key, index)
                    .Scope(ReplayReferenceModel.ExporterIdentity, key.Minutes) == model.Scope))
            {
                return legacy;
            }
            return new(null, "The existing audio measurement does not cover the selected playback device.");
        }
    }

    internal static byte[] ReadPlaybackFile(string directory, ReplayPlaybackKey key)
    {
        using var owner = TrustedStorage.Acquire(directory);
        string path = Path.Combine(directory, key.FileName);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        TrustedStorage.ValidateFile(path);
        Require(key.Minutes != 5 || !File.Exists(Path.Combine(directory, PrivateFiveMinuteFile)),
            "Conflicting private and direct five-minute measurements.");
        Require(input.Length is > 0 and <= MaximumBytes, "Playback receipt size is invalid.");
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    static string EnvelopeRevision(ReplayPlaybackKey key, SeparatePlaybackEvidence separate) =>
        key.TrackLayout != AudioTrackLayout.Separate ? PlaybackRevision :
        separate?.Proofs?.Any(p => p?.Hybrid != null) == true ? HybridPlaybackRevision : SeparatePlaybackRevision;

    static string PlaybackRevisionHash(string measuredRevision, ReplayPlaybackBinding binding) =>
        ReplayReferenceModel.Hash(new
        {
            PlaybackRevision = binding.Revision,
            measuredRevision,
            binding.Key,
            binding.FileHash
        });

    static bool PlaybackApplicable(ReplayReferenceModel model, ReplayPlaybackBinding binding, string host)
    {
        string measured = PlaybackModelRevision(model, binding.Key.Audio, host, binding.Key.TrackLayout);
        return model.ReplayMinutes == binding.Key.Minutes && model.PrivateReceipt == null && model.Coverage == null
            && model.Revision == PlaybackRevisionHash(RuntimeRevision(measured, model.Measurement), binding)
            && ByteHash(ReadPlaybackFile(binding.Directory, binding.Key)) == binding.FileHash;
    }

    internal static string PlaybackModelRevision(ReplayReferenceModel model, bool audio, string host,
        AudioTrackLayout layout = AudioTrackLayout.Mixed) =>
        MeasurementModelRevision(model,
            layout == AudioTrackLayout.Separate ? SeparateRecipeHash : audio ? RecipeHash : VideoOnlyRecipeHash,
            ReplayReferenceModel.ExporterIdentity, host, false);

    // ffprobe -show_entries stream=index,codec_type,codec_name -of json
    // Keep the entire unfiltered stream list so the loader recomputes layout.
    sealed record StreamEntry(int index, string codec_type, string codec_name);
    sealed record ProbeReport(StreamEntry[] streams, JsonElement[] programs = null, JsonElement[] stream_groups = null);

    internal static void ValidatePlaybackStreams(byte[] bytes, bool audio,
        AudioTrackLayout layout = AudioTrackLayout.Mixed)
    {
        bool separate = layout == AudioTrackLayout.Separate;
        Require(Enum.IsDefined(layout) && (!separate || audio), "Invalid playback stream layout.");
        Require(bytes is { Length: > 0 and <= 2048 }, "Missing or oversized stream inventory.");
        var report = ReadEvidence<ProbeReport>(bytes);
        Require(report.programs is null or [] && report.stream_groups is null or []
            && report.streams?.Length == (separate ? 3 : audio ? 2 : 1)
            && report.streams[0] is { index: 0, codec_type: "video", codec_name: "h264" }
            && (!audio || report.streams[1] is { index: 1, codec_type: "audio", codec_name: "aac" })
            && (!separate || report.streams[2] is { index: 2, codec_type: "audio", codec_name: "aac" }),
            "The complete stream inventory differs from the capture profile.");
    }

    internal static ReplayStreamInventory PlaybackInventory(ReplayCalibrationSourceReceipt sample, byte[] probe) =>
        new(sample.SampleHash, sample.Decode.EvidenceHash, probe, ReplayReferenceModel.Hash(new
        {
            sample.SampleHash,
            decode = sample.Decode.EvidenceHash,
            sample.QualificationOutput,
            probe = ByteHash(probe)
        }));

    internal static ReplayPlaybackReceipt CreatePlaybackReceipt(ReplayPlaybackKey key, int output,
        ReplayQualificationContext context, ReplayCalibrationReceipt measurement, ReplayStreamInventory[] inventories,
        SeparatePlaybackEvidence separate = null)
    {
        var receipt = new ReplayPlaybackReceipt(EnvelopeRevision(key, separate), output, context, measurement,
            inventories, null)
        {
            Separate = separate
        };
        receipt = receipt with
        {
            ReceiptHash = ReplayReferenceModel.Hash(receipt)
        };
        ValidatePlayback(receipt, key, measurement?.HostIdentity);
        Require(JsonSerializer.SerializeToUtf8Bytes(receipt, s_json).Length <= MaximumBytes);
        return receipt;
    }

    static void ValidatePlayback(ReplayPlaybackReceipt receipt, ReplayPlaybackKey key, string host,
        string directory = null)
    {
        ValidatePlaybackEnvelope(receipt, key);
        Validate(receipt.Measurement, host, videoOnly: !key.Audio,
            separate: key.TrackLayout == AudioTrackLayout.Separate, directory: directory);
        ValidatePlaybackOutputs(receipt, key);
    }

    // A diagnostic reads the original evidence under its measured exporter.
    // It must not project a model or confer authority on the consumer.
    internal static ReplayCalibrationReceipt ReadExportBaseline(byte[] evidence)
    {
        Require(evidence is { Length: > 0 and <= MaximumBytes }, "Export baseline size is invalid.");
        using var document = JsonDocument.Parse(evidence, new JsonDocumentOptions { MaxDepth = 32 });
        var bytes = evidence;
        if (document.RootElement.TryGetProperty("Measurement", out var inner))
        {
            var envelope = ReadEvidence<ReplayPlaybackReceipt>(evidence);
            var key = new ReplayPlaybackKey(1, true, envelope.Context?.Endpoint);
            ValidatePlaybackEnvelope(envelope, key);
            bytes = System.Text.Encoding.UTF8.GetBytes(inner.GetRawText());
            var measured = ReadOriginal(bytes);
            ValidatePlaybackOutputs(envelope, key);
            return measured;
        }
        return ReadOriginal(bytes);

        static ReplayCalibrationReceipt ReadOriginal(byte[] original)
        {
            var raw = ReadEvidence<ReplayCalibrationReceipt>(original);
            var exporter = ReplayExporterIdentity.ForCurrentEngine(raw.ExporterIdentity);
            Require(raw.Revision == ReceiptRevision && raw.Model?.ReplayMinutes == 1 && exporter != null,
                "The reference export requires one minute, the same engine and both original image hashes.");
            var format = exporter.Policy == ExportFormat.BeforeSeparateAudio.Policy
                ? ExportFormat.BeforeSeparateAudio : ExportFormat.Current;
            Require(exporter.Policy == format.Policy, "Unknown export policy.");
            return ReadMeasurement(new("original", original, ByteHash(original), OriginalModelHash(original), null),
                format);
        }
    }

    static void ValidatePlaybackEnvelope(ReplayPlaybackReceipt receipt, ReplayPlaybackKey key)
    {
        bool separate = key.TrackLayout == AudioTrackLayout.Separate;
        Require(Enum.IsDefined(key.TrackLayout) && (!separate || key.Audio), "Invalid playback layout.");
        Require(!separate || receipt?.Revision != PlaybackRevision,
            "Playback v1 cannot qualify separate audio tracks.");
        Require(ReplayReferenceModel.SupportedMinutes(key.Minutes) && key.Audio == !string.IsNullOrEmpty(key.Endpoint));
        Require(receipt?.Revision == EnvelopeRevision(key, receipt?.Separate) && (receipt.Separate != null) == separate
            && receipt.ReceiptHash == ReplayReferenceModel.Hash(receipt with
            {
                ReceiptHash = null
            }),
            "The playback receipt changed.");
        var measurement = receipt.Measurement;
        Require(measurement?.Model?.CaptureHeadroom != null && measurement.Model.ReplayMinutes == key.Minutes,
            "Missing growth evidence or wrong playback duration.");
        var context = receipt.Context;
        Require(context != null && receipt.DisplayOutput is >= 0 and <= 31 && context.Endpoint == key.Endpoint
            && (key.Audio ? context.Valid :
                context is { Endpoint: "", SampleRate: 0, Channels: 0, FfmpegFormat: "", Width: 1920, Height: 1080 }),
            "The measured playback device or format does not match.");
        var expected = CaptureSession.ReferenceRecipe(key, receipt.DisplayOutput);
        Require(context.Arguments != null && context.Arguments.SequenceEqual(expected.Arguments)
            && context.Scope(measurement.ExporterIdentity, key.Minutes) == measurement.Model.Scope,
            "Capture arguments or scope differ from this playback profile.");
    }

    static void ValidatePlaybackOutputs(ReplayPlaybackReceipt receipt, ReplayPlaybackKey key)
    {
        var measurement = receipt.Measurement;
        bool separate = key.TrackLayout == AudioTrackLayout.Separate;
        if (separate)
        {
            ValidateSeparateBatch(receipt.Separate, measurement);
        }
        Require(measurement.Sources.Select(s => (s.Capture.ProcessId, s.Capture.StartedUtcTicks)).Distinct().Count() == 6,
            "Each acquisition requires an independent capture.");
        foreach (var sample in measurement.Sources)
        {
            Require(IdentifiedProcess(sample.Capture) && IdentifiedProcess(sample.Source)
                && sample.AcquisitionIdentity == ReplayReferenceModel.Hash(new
                {
                    sample.Scope,
                    capture = sample.Capture.EvidenceHash,
                    source = sample.Source.EvidenceHash
                }),
                "The acquisition is not bound to this scope and source.");
        }

        // Absence is an observed stream inventory, never inferred from -an,
        // zero RMS or the decoder reporting success while ignoring extra tracks.
        var outputs = measurement.Sources.Concat(measurement.LegacyOutputs).ToArray();
        Require(receipt.Inventories?.Length == outputs.Length, "Every paired output needs a stream inventory.");
        for (int i = 0; i < outputs.Length; i++)
        {
            var output = outputs[i];
            var inventory = receipt.Inventories[i];
            ValidatePlaybackStreams(inventory?.Probe, key.Audio, key.TrackLayout);
            Require(inventory.SampleHash == output.SampleHash && inventory.DecodeHash == output.Decode.EvidenceHash
                && inventory.InventoryHash == PlaybackInventory(output, inventory.Probe).InventoryHash,
                "Substituted output stream evidence.");
            if (separate)
            {
                RequireSeparateOutput(output, inventory, receipt.Separate.Proofs[i]);
            }
        }
    }
}
