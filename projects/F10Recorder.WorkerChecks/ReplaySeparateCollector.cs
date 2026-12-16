using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Positive calibration fixture only. Ordinary recordings have no tone or
    // level requirement. Silent microphone output is tested independently.
    internal const string SeparateRevision = "offline-separate-440-660-997-v2";

    internal sealed record SeparateReport(string Revision, string InputHash, string MeasurementHash,
        string FrozenRevision, string[] PacketProofs, string[] ExactProofs, bool Activated);

    internal static SeparateReport ReviewSeparateEvidence(byte[] bytes, string expectedHash, string host)
    {
        var (evidence, batch) = ReadPlaybackBatch(bytes, expectedHash, host, AudioTrackLayout.Separate);
        string hash = batch.ReviewSeparate(evidence.MaximumGap, evidence.ObservationHash, evidence.AdmissionHash);
        return new(SeparateRevision, expectedHash, hash, batch.Frozen.Revision,
            evidence.Packet.Select(o => o.Separate.Digest).ToArray(),
            evidence.Exact.Select(o => o.Separate.Digest).ToArray(), false);
    }

    internal static int ReviewSeparateFile(string path, string expectedHash, string root)
    {
        try
        {
            Require(root.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !Path.Exists(root), "Use a fresh artifacts directory.");
            WriteSeparateReview(path, expectedHash, root, ReplayCalibrationCatalog.HostIdentity);
            Console.WriteLine("Reviewed six separate audio pairs. No storage receipt or activation.");
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or ArgumentException or OverflowException)
        {
            Console.Error.WriteLine("Separate review refused: " + error.Message);
            return 1;
        }
    }

    internal static void WriteSeparateReview(string path, string expectedHash, string root, string host)
    {
        Require(!Path.Exists(root), "Use a fresh review directory.");
        using var input = File.OpenRead(path);
        Require(input.Length is > 0 and <= ReplayCalibrationCatalog.CoverageMaximumBytes, "Unexpected playback evidence size.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        var report = ReviewSeparateEvidence(bytes, expectedHash, host);
        TrustedStorage.CreatePrivateDirectory(root);
        Write(Path.Combine(root, "review.json"), report);
    }

    internal sealed record ChannelProof(int Hz, double FullRmsDb, double WindowRmsDb, double Sin, double Cos);
    internal sealed record LaneProof(int Stream, long Samples, ChannelProof Left, ChannelProof Right)
    {
        internal double PeakChannelRmsDb => Math.Max(Left.FullRmsDb, Right.FullRmsDb);
    }
    internal sealed record SeparateProof(string Revision, ReplayFileExtent Output, string ProbeHash,
        string ProbeReceiptHash, string DecodeHash, string LogHash, string ArgumentsHash,
        LaneProof System, LaneProof Microphone, string Digest);

    // One decoding child. The two full-length audio outputs measure every
    // decoded frame before selecting only anomalies for diagnostic logging.
    // The other two outputs measure phase-independent tone energy in the
    // first second. No PCM or paths supplied by the source enter the graph.
    static string[] SeparateInspectionArguments()
    {
        // Feed the null muxer immediately. An anomalies-only output would
        // delay its header until EOF and interleave it with the astats rows.
        static string Full(string role) =>
            $"astats@{role}=measure_perchannel=RMS_level+Number_of_NaNs+Number_of_Infs:measure_overall=Number_of_samples," +
            "asplit[pass][check];[check]asettb=1/48000,asetpts='if(eq(PTS,N),PTS,-1)'," +
            $"aselect='lt(pts,0)+isnan(pts)+lt(samples_n,1)+gt(samples_n,1024)',ashowinfo@{role}Error,anullsink;[pass]anull";
        static string Tone(string role, int left, int right) =>
            $"atrim=start_sample=4800:end_sample=43200,astats@{role}Window=measure_perchannel=RMS_level:measure_overall=Number_of_samples," +
            $"aeval=exprs=val(0)*sin(2*PI*{left}*t)|val(0)*cos(2*PI*{left}*t)|" +
            $"val(1)*sin(2*PI*{right}*t)|val(1)*cos(2*PI*{right}*t):c=quad," +
            $"astats@{role}Tone=measure_perchannel=DC_offset:measure_overall=Number_of_samples";
        // DecodeArguments already maps the system stream once.
        return ["-map","0:a:1","-map","0:a:0","-map","0:a:1",
            "-filter:a:0",Full("system"), "-filter:a:1",Full("microphone"),
            "-filter:a:2",Tone("system",440,660), "-filter:a:3",Tone("microphone",997,997)];
    }

    static void RequireLane(LaneProof lane, int stream, long length)
    {
        Require(lane != null && lane.Stream == stream && lane.Samples >= length && lane.Samples < length + 1024,
            "Incomplete separate audio coverage.");
        void Channel(ChannelProof channel, int frequency)
        {
            Require(channel != null && channel.Hz == frequency && double.IsFinite(channel.FullRmsDb) && channel.FullRmsDb <= 0
                && double.IsFinite(channel.WindowRmsDb) && channel.WindowRmsDb is >= -60 and <= 0,
                "Invalid separate reference channel.");
            double energy = 2 * (channel.Sin * channel.Sin + channel.Cos * channel.Cos);
            double fraction = energy / Math.Pow(10, channel.WindowRmsDb / 10);
            Require(fraction is >= .98 and <= 1.02, "Separate reference tone missing or on the wrong channel.");
        }
        Channel(lane.Left, stream == 1 ? 440 : 997);
        Channel(lane.Right, stream == 1 ? 660 : 997);
    }

    static SeparateProof ReadSeparateProof(PlaybackObservation observation, ReplayExportProcessReceipt receipt,
        string prefix, double seconds)
    {
        string log = receipt.StandardError;
        int mapping = log.IndexOf("Stream mapping:", StringComparison.Ordinal);
        Require(mapping > 0 && !log.Contains("ashowinfo@"), "Separate audio timestamp discontinuity.");
        var inputs = Regex.Matches(log[..mapping], @"(?m)^[ \t]*Stream #0:(\d+)[^:\r\n]*: Audio: ([^\r\n]+)");
        Require(inputs.Count == 2, "Unexpected decoded audio count.");
        long length = checked((long)Math.Round(seconds * 48000));
        LaneProof ReadLane(string role, int index, int left, int right)
        {
            var input = inputs[index - 1];
            Require(input.Groups[1].Value == index.ToString(CultureInfo.InvariantCulture)
                && Regex.IsMatch(input.Groups[2].Value, @"^aac \(LC\).*?, 48000 Hz, stereo,"),
                "Separate audio requires two 48 kHz stereo AAC-LC inputs.");
            double[] Values(string group, string field, int count)
            {
                var rows = Regex.Matches(log, @"(?m)^\[astats@" + role + group + @" @ [^\]\r\n]+\] " + field + @": ([^\r\n]+)");
                Require(rows.Count == count, "Missing or duplicate " + role + " " + field + ".");
                return rows.Select(row =>
                {
                    Require(double.TryParse(row.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                        && double.IsFinite(value), "Nonfinite or silent separate audio.");
                    return value;
                }).ToArray();
            }
            double samples = Values("", "Number of samples", 1)[0];
            Require(samples == Math.Truncate(samples) && samples >= length && samples < length + 1024 &&
                Values("", "Number of NaNs", 2).Concat(Values("", "Number of Infs", 2)).All(v => v == 0) &&
                Values("Window", "Number of samples", 1)[0] == 38400 && Values("Tone", "Number of samples", 1)[0] == 38400,
                "Incomplete separate audio coverage.");
            var rms = Values("", "RMS level dB", 2);
            var window = Values("Window", "RMS level dB", 2);
            var offsets = Values("Tone", "DC offset", 4);
            var lane = new LaneProof(index, (long)samples, new(left, rms[0], window[0], offsets[0], offsets[1]),
                new(right, rms[1], window[1], offsets[2], offsets[3]));
            RequireLane(lane, index, length);
            return lane;
        }
        var proof = new SeparateProof(SeparateRevision, observation.Output, ReplayCalibrationCatalog.ByteHash(observation.Probe),
            observation.ProbeReceiptHash, HashFile(prefix + ".decode.json"), ReplayCalibrationCatalog.ByteHash(Encoding.UTF8.GetBytes(log)),
            HashFile(prefix + ".decode-arguments.json"), ReadLane("system", 1, 440, 660), ReadLane("microphone", 2, 997, 997), null);
        Require(proof.System.Samples == proof.Microphone.Samples, "Different separate audio endpoints.");
        return proof with { Digest = ReplayReferenceModel.Hash(proof) };
    }

    static void RequireSeparateOutput(PlaybackOutput output)
    {
        var proof = output.Separate;
        var sample = output.Sample;
        static bool Digest(string hash) => hash?.Length == 64 && hash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
        Require(proof?.Revision == SeparateRevision && proof.Output == sample.QualificationOutput &&
            proof.ProbeHash == ReplayCalibrationCatalog.ByteHash(output.Inventory.Probe) &&
            proof.DecodeHash == sample.Decode.EvidenceHash && Digest(proof.LogHash) && Digest(proof.ArgumentsHash)
            && Digest(proof.ProbeReceiptHash) && proof.Digest == ReplayReferenceModel.Hash(proof with { Digest = null }),
            "Substituted separate audio evidence.");
        long length = checked((long)Math.Round(sample.ExportSeconds * 48000));
        RequireLane(proof.System, 1, length);
        RequireLane(proof.Microphone, 2, length);
        Require(sample.AudioRmsDb == proof.System.PeakChannelRmsDb && proof.System.Samples == proof.Microphone.Samples,
            "Different system level or track endpoints.");
        if (sample.NormalValidation.ExportRecipe == ReplaySaveExport.PacketRecipe)
        {
            long packets = sample.NormalValidation.AudioPackets;
            long minimum = (length + 1023) / 1024;
            Require(packets % 2 == 0 && packets / 2 >= minimum + 2 && packets / 2 <= minimum + 3,
                "Packet evidence does not cover both AAC tracks.");
        }
    }
}
