using System.Globalization;
using System.Text.RegularExpressions;

namespace F10Recorder;

// Frames is the number freshly decoded by this check. Coded pictures and AAC
// packets are separate evidence; source-byte inspection never claims decoding.
internal sealed record ReplayValidation(string Kind, long Frames, double Milliseconds,
    long CodedPictures = 0, long AudioPackets = 0, string ExportRecipe = null, string SourceProofHash = null,
    ReplayFileExtent CheckedOutput = null, bool PublicationIdentityBound = false);

// Correctness-first candidate from the precision experiment: decode the closed
// input interval, trim actual pictures/samples, then encode a new independent MP4.
// No edit-list preroll, synthetic history or altered duration metadata is used.
internal static class ReplayExactExport
{
    internal const string Recipe = "replay-exact-reencode-mp4-v3";
    // AAC priming can cross zero in the first MPEG-TS segment. The demuxer can
    // report that initial packet group one 33-bit epoch ahead. Map it back
    // before concatdec_select discards it. Keep the original sub-frame offset.
    const string UnwrapFirstAudio = "asetpts='if(lt(abs(PTS*TB-8589934592/90000),1),PTS-round(8589934592/(90000*TB)),PTS)',";
    const double TimestampTolerance = 1.0 / 48000 + 0.000001;
    static string Number(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
    internal static List<string> Arguments(ReplaySessionInfo info, ReplayInterval interval,
        double inputStart, string concat, string partial)
    {
        double start = interval.Start - inputStart;
        var args = new List<string> { "-hide_banner", "-loglevel", "warning", "-xerror", "-err_detect", "explode", "-y",
            "-copyts",
            "-f", "concat", "-safe", "1", "-protocol_whitelist", "file", "-segment_time_metadata", "1", "-i", concat,
            "-map", "0:v:0", "-vf",
            "select=concatdec_select,settb=1/48000,setpts=round((PTS*TB+" + Number(inputStart) + ")*"
                + info.FramesPerSecond + ")*48000/" + info.FramesPerSecond + ",trim=start=" + Number(interval.Start) +
                    ":end=" + Number(interval.End)
                + ",setpts=PTS-" + Number(interval.Start) + "/TB",
            "-fps_mode", "passthrough", "-enc_time_base:v", "1:48000", "-video_track_timescale", "48000",
            "-c:v", info.Codec, "-preset", "p3", "-tune", "ll", "-rc", "cbr",
            "-b:v", info.BitrateMbps + "M", "-maxrate", info.BitrateMbps + "M", "-bufsize",
            (info.BitrateMbps * 2) + "M",
            "-g", info.FramesPerSecond.ToString(CultureInfo.InvariantCulture), "-bf", "0" };
        string unwrap = info.Extension == ".ts" && inputStart == 0 && start < 1 ? UnwrapFirstAudio : "";
        if (info.SeparateAudio && !info.RecordAudio)
        {
            throw new IOException("Separate replay has no audio source.");
        }
        if (info.RecordAudio)
        {
            args.AddRange(["-map", "0:a:0"]);
            if (info.SeparateAudio)
            {
                args.AddRange(["-map", "0:a:1"]);
            }
            // Trim and rebase on one 48 kHz clock. A fractional subtraction
            // truncates toward zero on the first frame and can make every
            // subsequent PTS one sample early. Preserve real gaps in PTS.
            long first = checked((long)Math.Round(start * 48000));
            long stop = checked(first + (long)Math.Round(interval.Seconds * 48000));
            string cut = FormattableString.Invariant($"atrim=start_pts={first}:end_pts={stop},asetpts=PTS-{first}");
            args.AddRange(["-af",
                unwrap + "aselect=concatdec_select,asettb=1/48000," + cut,
                "-c:a", "aac", "-b:a", "192k", "-ar", "48000", "-ac", "2"]);
        }
        else
        {
            args.Add("-an");
        }
        if (info.Codec == "hevc_nvenc")
        {
            args.AddRange(["-tag:v", "hvc1"]);
        }
        args.AddRange(["-movflags", "+faststart", partial]);
        return args;
    }

    // Keep diagnostic output bounded for healthy files. Decode every AAC frame,
    // reporting the first, the expected last and any departures from the clock.
    static string AudioWitness(string role, ReplayInterval interval)
    {
        long last = (checked((long)Math.Round(interval.Seconds * 48000)) - 1) / 1024;
        // Mark a discontinuity before selection. Otherwise a final frame
        // after a dropped penultimate frame could still have the expected PTS.
        return "asettb=1/48000,asetpts='if(eq(PTS,N),PTS,-1)',"
            + "aselect='eq(n,0)+not(eq(pts,n*1024))+not(eq(samples_n,1024))+gte(n,"
            + last.ToString(CultureInfo.InvariantCulture) + ")',ashowinfo@" + role;
    }

    internal static IReadOnlyList<string> DecodeArguments(string path, bool audio, int fps,
        ReplayInterval separate = null) => [
        "-hide_banner", "-loglevel", "info", "-xerror", "-err_detect", "explode", "-copyts",
        "-progress", "pipe:1", "-nostats", "-i", path,
        "-filter_complex", "[0:v:0]split[full][timing];[timing]select='eq(n,0)+gt(abs((pts-prev_pts)*TB-"
            + Number(1.0 / fps) + "),0.0011)+gt(abs((pts-start_pts)*TB-n/" + fps
            + "),0.000022)',showinfo,nullsink", "-map", "[full]",
        .. (separate != null ? new[] { "-map", "0:a:0", "-map", "0:a:1",
                "-filter:a:0", AudioWitness("system", separate), "-filter:a:1", AudioWitness("microphone", separate) }
            : audio ? new[] { "-map", "0:a:0" } : new[] { "-an" }),
        "-fps_mode", "passthrough", "-f", "null", "-" ];

    static string CheckAudio(string log, ReplayInterval interval)
    {
        long length = checked((long)Math.Round(interval.Seconds * 48000));
        long last = (length - 1) / 1024 * 1024;
        int mapping = log.IndexOf("Stream mapping:", StringComparison.Ordinal);
        if (mapping < 0)
        {
            throw new IOException("Missing exact MP4 input inventory.");
        }
        var inputs = Regex.Matches(log[..mapping], @"(?m)^[ \t]*Stream #0:\d+[^:\r\n]*: Audio: ([^\r\n]+)");
        if (inputs.Count != 2 ||
            inputs.Any(row => !row.Groups[1].Value.StartsWith("aac (LC)", StringComparison.Ordinal)))
        {
            throw new IOException("Exact MP4 must contain two AAC-LC streams.");
        }
        foreach (string role in new[] { "system", "microphone" })
        {
            string pattern = @"\[ashowinfo@" + role +
                @" [^\]]+\] n:\d+ pts:(-?\d+)[^\r\n]*? channels:2 chlayout:stereo rate:48000 nb_samples:(\d+)[^\r\n]*";
            var rows = Regex.Matches(log, pattern);
            if (rows.Count != 2 || rows[0].Groups[1].Value != "0" || rows[0].Groups[2].Value != "1024" ||
                !long.TryParse(rows[1].Groups[1].Value, out long pts) || pts != last ||
                !int.TryParse(rows[1].Groups[2].Value, out int samples) || samples < length - last || samples > 1024)
            {
                throw new IOException("Exact MP4 failed decoded " + role + " sample timing or coverage.");
            }
            log = Regex.Replace(log, pattern, "");
        }
        return log;
    }

    internal static ReplayValidation ReadValidation(ReplayExportProcessReceipt receipt, ReplayInterval interval,
        int fps, bool separate = false)
    {
        var frames = Regex.Matches(receipt.StandardOutput, @"(?m)^frame=(\d+)\s*$");
        string log = separate ? CheckAudio(receipt.StandardError, interval) : receipt.StandardError;
        var timing = Regex.Matches(log, @"\bn:\s*\d+\s+pts:\s*-?\d+\s+pts_time:([-0-9.e+]+)");
        if (!receipt.Success || !receipt.StandardOutput.Contains("progress=end") || frames.Count == 0
            || !long.TryParse(frames[^1].Groups[1].Value, out long count) || count < fps
            || Math.Abs(count - interval.Seconds * fps) > 1.000001 || timing.Count != 1
            || !double.TryParse(timing[0].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                out double first)
            || first < -TimestampTolerance || first > 1.0 / fps + TimestampTolerance
            || Math.Abs(first + count / (double)fps - interval.Seconds) > 1.0 / fps + TimestampTolerance)
        // The complete receipt remains on CaptureSession. Public errors also
        // enter the worker's bounded event history and JSON control reply.
        //1024chars keeps even64 worst-case escaped events below the wire cap.
        {
            throw new IOException(ReplayOutputDemand.Bounded("Replay MP4 failed full decode or frame-duration validation: "
                + receipt.Error + " " + receipt.StandardError, 1024));
        }
        return new("FullDecode", count, receipt.ElapsedMilliseconds, count);
    }

    // Finite deadline scales with the selected workload; it is not a latency claim.
    internal static int Deadline(ReplayInterval interval) => checked((int)Math.Min(3_600_000,
        Math.Max(120_000, Math.Ceiling(interval.Seconds * 2000))));
}
