#nullable enable
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    internal sealed record SeparateReport(string Revision, string InputHash, string MeasurementHash,
        string FrozenRevision, string[] PacketProofs, string[] ExactProofs, bool Activated);

    static ReplayPlaybackReceipt AssembleSeparate(byte[] bytes, string expectedHash, string host)
    {
        var (evidence, batch) = ReadPlaybackBatch(bytes, expectedHash, host, AudioTrackLayout.Separate);
        return batch.CompleteSeparate(evidence.MaximumGap, evidence.ObservationHash, evidence.AdmissionHash, expectedHash);
    }

    internal static SeparateReport ReviewSeparateEvidence(byte[] bytes, string expectedHash, string host)
    {
        var receipt = AssembleSeparate(bytes, expectedHash, host);
        var proofs = receipt.Separate.Proofs;
        return new(proofs[0].Revision, expectedHash, receipt.Measurement.ReceiptHash,
            receipt.Measurement.Model.Revision, proofs.Take(s_order.Length).Select(o => o.Digest ?? throw new IOException("Missing proof digest.")).ToArray(),
            proofs.Skip(s_order.Length).Select(o => o.Digest ?? throw new IOException("Missing proof digest.")).ToArray(), false);
    }

    internal static int ReviewSeparateFile(string path, string expectedHash, string root, bool assemble = false)
    {
        try
        {
            Require(root.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !Path.Exists(root), "Use a fresh artifacts directory.");
            if (assemble)
            {
                WritePlaybackEvidence(path, expectedHash, root, ReplayCalibrationCatalog.HostIdentity, AudioTrackLayout.Separate);
                Console.WriteLine("Separate receipt verified in private artifacts. No account activation.");
            }
            else
            {
                WriteSeparateReview(path, expectedHash, root, ReplayCalibrationCatalog.HostIdentity);
                Console.WriteLine("Reviewed six separate audio pairs. No storage receipt or activation.");
            }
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

    // One decoding child. The two full-length audio outputs measure every
    // decoded frame before selecting only anomalies for diagnostic logging.
    // Measure the three markers on both channels of each track in the same
    // window. No PCM or paths supplied by the source enter the graph.
    static string[] SeparateInspectionArguments()
    {
        // Feed the null muxer immediately. An anomalies-only output would
        // delay its header until EOF and interleave it with the astats rows.
        static string Full(string role) =>
            $"astats@{role}=measure_perchannel=RMS_level+Number_of_NaNs+Number_of_Infs:measure_overall=Number_of_samples," +
            "asplit[pass][check];[check]asettb=1/48000,asetpts='if(eq(PTS,N),PTS,-1)'," +
            $"aselect='lt(pts,0)+isnan(pts)+lt(samples_n,1)+gt(samples_n,1024)',ashowinfo@{role}Error,anullsink;[pass]anull";
        static string Tone(string role, int hz) =>
            "atrim=start_sample=4800:end_sample=43200," +
            (hz == 440 ? $"astats@{role}Window=measure_perchannel=RMS_level:measure_overall=Number_of_samples," : "") +
            $"aeval=exprs=val(0)*sin(2*PI*{hz}*t)|val(0)*cos(2*PI*{hz}*t)|" +
            $"val(1)*sin(2*PI*{hz}*t)|val(1)*cos(2*PI*{hz}*t):c=quad," +
            $"astats@{role}Tone{hz}=measure_perchannel=DC_offset:measure_overall=Number_of_samples";
        // DecodeArguments already maps the system stream once.
        var args = new List<string> { "-map", "0:a:1", "-filter:a:0", Full("system"), "-filter:a:1", Full("microphone") };
        int output = 2;
        foreach (int hz in new[] { 440, 660, 997 })
        {
            args.AddRange(["-map","0:a:0","-map","0:a:1",
                $"-filter:a:{output++}",Tone("system", hz), $"-filter:a:{output++}",Tone("microphone", hz)]);
        }
        return args.ToArray();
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
                Values("Window", "Number of samples", 1)[0] == 38400,
                "Incomplete separate audio coverage.");
            var rms = Values("", "RMS level dB", 2);
            var window = Values("Window", "RMS level dB", 2);
            double[] Offsets(int hz)
            {
                Require(Values("Tone" + hz, "Number of samples", 1)[0] == 38400, "Incomplete marker window.");
                return Values("Tone" + hz, "DC offset", 4);
            }
            var a = Offsets(440);
            var b = Offsets(660);
            var c = Offsets(997);
            ChannelProof Channel(int hz, int side)
            {
                MarkerProjection Read(double[] offsets) => new(offsets[2 * side], offsets[2 * side + 1]);
                return new(hz, rms[side], window[side], Read(a), Read(b), Read(c));
            }
            return new(index, (long)samples, Channel(left, 0), Channel(right, 1));
        }
        var proof = new SeparateProof(ReplayCalibrationCatalog.SeparateRevision, observation.Output, ReplayCalibrationCatalog.ByteHash(observation.Probe),
            observation.ProbeReceiptHash, HashFile(prefix + ".decode.json"), ReplayCalibrationCatalog.ByteHash(Encoding.UTF8.GetBytes(log)),
            HashFile(prefix + ".decode-arguments.json"), ReadLane("system", 1, 440, 660), ReadLane("microphone", 2, 997, 997), null);
        ReplayCalibrationCatalog.RequireIsolatedMarkers(proof.System, proof.Microphone, length);
        return proof with
        {
            Digest = ReplayReferenceModel.Hash(proof)
        };
    }

}
