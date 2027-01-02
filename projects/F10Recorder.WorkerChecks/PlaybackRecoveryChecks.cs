using System.Security.Cryptography;
using System.Text.Json;
using Phase = F10Recorder.PlaybackRecoveryController.Phase;

namespace F10Recorder;

internal static partial class PlaybackRecoveryChecks
{
    readonly record struct Poll(int At, bool Present, bool Missing);
    static readonly PlaybackRecoveryController.Binding s_fixture = new("opaque-A", "worker", 31, 32,
        new Guid("d576e617-fc8e-4f61-94f7-3dfcb7324eed"), 10000000, "simulated-revision");

    internal static int Run(string[] args)
    {
        if (args is ["--playback-recovery-plan"])
        {
            Console.WriteLine("Offline only. --playback-recovery-frame-check <fresh-folder> checks D3D11 software-only WARP textures, " +
                "split counters and simulated display receipts, 1 MB. No swap chain or presentation. " +
                "--playback-recovery-check generates simulated worker data and 48 kHz PCM, 20 MB. " +
                "--playback-recovery-monitor-check runs the real polling loop with simulated worker, UI and two blocking cues, 2 MB. " +
                "--playback-recovery-stimulus-check <fresh-folder> <single-digit-cards> <double-digit-cards> " +
                "rehearses prompts, numbered pictures and named cues in memory with simulated focus, 3 MB. No window or playback. " +
                "--playback-recovery-input-check <fresh-folder> <single-digit-cards> <double-digit-cards> <segment-folder> uses retained renders, " +
                "wire status and 16 software segments, 25 MB. --playback-recovery-retained-check <fresh-folder> " +
                "<closed-session-csv> <SHA256> hashes 16 already closed native files, 1 MB output. " +
                "Each requires a fresh directory. No hardware, capture, Save or catalog access.");
            return 0;
        }
        if (args is ["--playback-recovery-frame-check", var frames])
        {
            return CheckFrames(frames);
        }
        if (args is ["--playback-recovery-monitor-check", var folder])
        {
            return CheckMonitor(folder);
        }
        if (args is ["--playback-recovery-stimulus-check", var sequence, var narrow, var wide])
        {
            return CheckStimulus(Path.GetFullPath(sequence), Path.GetFullPath(narrow), Path.GetFullPath(wide));
        }
        if (args is ["--playback-recovery-input-check", var check, var single, var cards, var segments])
        {
            return CheckInputs(Path.GetFullPath(check), Path.GetFullPath(single), Path.GetFullPath(cards), Path.GetFullPath(segments));
        }
        if (args is ["--playback-recovery-retained-check", var review, var csv, var expected])
        {
            return CheckRetained(Path.GetFullPath(review), Path.GetFullPath(csv), expected);
        }
        if (args.Length is not (2 or 4) || args[0] != "--playback-recovery-check")
        {
            return 2;
        }
        string root = Path.GetFullPath(args[1]);
        if (Directory.Exists(root) || File.Exists(root))
        {
            throw new IOException("Fresh recovery directory required.");
        }
        CheckResponseLimits();
        var cases = CheckFailures();
        var rows = args.Length == 4 ? ReadPolls(args[2], args[3]) :
            Enumerable.Range(0, 161).Select(i => new Poll(i * 100, i < 36 || i >= 128, i >= 36 && i < 138)).ToArray();
        var controller = new PlaybackRecoveryController(s_fixture);
        var changes = new List<object>();
        int additional = 0;
        var previous = rows[0];
        void Step(Poll poll)
        {
            Phase before = controller.Current;
            // A retained audio-only poll cannot establish visible UI or healthy video.
            var phase = controller.Observe(poll.At, Snapshot(poll), new(s_fixture.Session, s_fixture.Epoch,
                s_fixture.StorageRevision, poll.Present, poll.Missing, poll.Present && !poll.Missing));
            if (phase != before)
            {
                changes.Add(new { poll.At, phase = phase.ToString() });
            }
        }
        foreach (var row in rows)
        {
            // The audio-only probe did not poll during chirps. Exercise the
            // independent worker heartbeat with explicitly synthetic observations.
            for (int at = previous.At + 100; at < row.At && row.At - previous.At > 400; at += 100)
            {
                if (controller.Current is not (Phase.Baseline or Phase.Restored) || row.Present != previous.Present
                    || row.Missing != previous.Missing)
                {
                    throw new InvalidDataException("Unobserved transition.");
                }
                Step(previous with { At = at });
                additional++;
            }
            Step(row);
            previous = row;
        }
        controller.Finish();
        changes.Add(new { At = rows[^1].At, phase = controller.Current.ToString() });
        int loss = rows.First(r => r.Missing).At, resume = rows.First(r => r.At > loss && !r.Missing).At;
        int duration = (rows[^1].At + 999) / 1000 * 1000;
        int lossMs = (loss + 9) / 10 * 10, resumeMs = (resume + 9) / 10 * 10;
        Directory.CreateDirectory(root);
        var audio = GenerateAudio(root, lossMs, resumeMs, duration);
        var report = new { simulated = true, liveAdmission = false, simulatedUiAndMediaHealth = true,
            inputSha256 = args.Length == 4 ? args[3] : null,
            inputPolls = rows.Length, simulatedExtraPolls = additional, changes, cases, lossMs, resumeMs, duration,
            filter = AudioPacketClock.ResamplerFilter, audio };
        using var output = new FileStream(Path.Combine(root, "recovery.json"), FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(output, report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine($"Passed simulated recovery and {cases.Count} rejection checks. No live evidence.");
        return 0;
    }

    static Poll[] ReadPolls(string path, string digest)
    {
        using var input = File.OpenRead(path);
        if (input.Length is <= 0 or > 131072)
        {
            throw new InvalidDataException("Invalid poll log size.");
        }
        byte[] bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != digest)
        {
            throw new InvalidDataException("Poll hash changed.");
        }
        using var reader = new StringReader(System.Text.Encoding.UTF8.GetString(bytes));
        var rows = new List<Poll>();
        bool started = false, done = false, passed = false;
        while (reader.ReadLine() is string line)
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            if (passed)
            {
                throw new InvalidDataException("Trailing probe data.");
            }
            if (!started)
            {
                if (e.GetProperty("stage").GetString() != "starting")
                {
                    throw new InvalidDataException("Missing probe start.");
                }
                started = true;
            }
            else if (done)
            {
                if (!e.GetProperty("passed").GetBoolean())
                {
                    throw new InvalidDataException("Probe failed.");
                }
                passed = true;
            }
            else if (e.TryGetProperty("status", out var status))
            {
                int at = e.GetProperty("at").GetInt32();
                int gap = at - (rows.Count == 0 ? 0 : rows[^1].At);
                if (at is < 0 or > 40000 || gap is <= 0 or > 1500 || rows.Count >= 512 ||
                    status.GetProperty("Failed").GetBoolean() || status.GetProperty("WrongId").GetBoolean() ||
                    status.GetProperty("Incompatible").GetBoolean())
                {
                    throw new InvalidDataException("Invalid device poll.");
                }
                rows.Add(new(at, status.GetProperty("Present").GetBoolean(), status.GetProperty("Unavailable").GetBoolean()));
            }
            else
            {
                int end = e.GetProperty("Done").GetInt32();
                if (rows.Count == 0 || end < rows[^1].At || end > 40000 || end - rows[^1].At > 400)
                {
                    throw new InvalidDataException("Invalid probe end.");
                }
                done = true;
            }
        }
        if (!passed || rows.Count == 0)
        {
            throw new InvalidDataException("Incomplete probe.");
        }
        return rows.ToArray();
    }

    static WorkerStatus Snapshot(Poll p) => new()
    {
        Instance = s_fixture.Worker, Revision = p.At + 1, Ready = true, Phase = CapturePhase.Buffering,
        Config = new Settings { PlaybackEndpointId = s_fixture.Endpoint, SystemAudio = true, ReplayMinutes = 1, FramesPerSecond = 60 },
        Metrics = new RecorderMetrics
        {
            WorkerProcessId = s_fixture.WorkerPid, CaptureProcessId = s_fixture.CapturePid, PlaybackUnavailable = p.Missing,
            EncodedFrames = 60 + p.At * 60 / 1000, CaptureProgressSeconds = 1 + p.At / 1000d,
            ReplayStorageSafetyKind = "Safe", ReplayStorageSafetyReason = null, ReplayOutputDemandKind = "Unmeasured",
            ReplayOutputDemandRevision = null, ReplayOutputDemandReason = "Waiting for a closed reference replay selection."
        }
    };

    // Last polls before either source changes are 3400 and 7400 ms.
    // Exercise both callback orders, inclusive limits and one ms late.
    static void CheckResponseLimits()
    {
        foreach (bool workerFirst in new[] { false, true })
        {
            foreach (int delay in new[] { 0, 1, 2 })
            {
                var controller = new PlaybackRecoveryController(s_fixture);
                int warning = delay == 1 ? 5401 : 5400, healthy = delay == 2 ? 17401 : 17400;
                try
                {
                    for (int tick = 0; tick <= 19600; tick += 100)
                    {
                        int at = tick == 5400 ? warning : tick == 17400 ? healthy : tick;
                        bool early = at >= 3500 && at < 7500, late = at >= 3800 && at < 7800;
                        bool missing = workerFirst ? early : late, present = !(workerFirst ? late : early);
                        controller.Observe(tick, at, Snapshot(new(at, present, missing)), new(s_fixture.Session, s_fixture.Epoch,
                            s_fixture.StorageRevision, present, missing && at >= warning, at < 3500 || at >= healthy));
                    }
                    controller.Finish();
                    if (delay != 0)
                    {
                        throw new InvalidOperationException("Accepted a late response.");
                    }
                }
                catch (InvalidDataException ex) when ((delay == 1 && ex.Message == "Warning deadline")
                    || (delay == 2 && ex.Message == "Recovery deadline")) { }
            }
        }
    }

    static List<string> CheckFailures()
    {
        var passed = new List<string>();
        void Reject(string name, string expected, Action<WorkerStatus> change = null)
        {
            var c = new PlaybackRecoveryController(s_fixture);
            try
            {
                for (int at = 0; at <= 22500; at += 100)
                {
                    bool inject = at == 4500;
                    if (name == "gap" && at >= 4500 && at < 4900)
                    {
                        continue;
                    }
                    bool away = at >= 3500 && (at < 7500 || name == "timeout");
                    if ((name == "baseline" && at == 0) || (name == "repeat" && at == 8500))
                    {
                        away = true;
                    }
                    if ((name == "early" && inject) || name == "no-loss")
                    {
                        away = false;
                    }
                    var status = Snapshot(new(at, !away, away && name != "no-warning"));
                    if (inject)
                    {
                        change?.Invoke(status);
                    }
                    if (name == "freeze" && at >= 4500)
                    {
                        status.Metrics.EncodedFrames = 330;
                    }
                    if (name == "clock-stall" && at >= 4500)
                    {
                        status.Metrics.CaptureProgressSeconds = 5.5;
                    }
                    if (name == "truncated" && inject)
                    {
                        break;
                    }
                    bool present = !away;
                    if (name == "worker-first-loss" && at < 6500)
                    {
                        present = true;
                    }
                    if (name == "worker-first-return" && at >= 7500 && at < 17500)
                    {
                        present = false;
                    }
                    bool visible = status.Metrics.PlaybackUnavailable && (name != "late-warning" || at >= 5500)
                        && (name != "worker-first-loss" || at >= 7500);
                    bool healthy = !away && (name != "late-recovery" || at < 3500 || at >= 17500);
                    if (name == "unstable" && at == 8500)
                    {
                        healthy = false;
                    }
                    c.Observe(at, status, new(name == "session" && inject ? Guid.Empty : s_fixture.Session,
                        name == "epoch" && inject ? s_fixture.Epoch + 1 : s_fixture.Epoch,
                        name == "withdrawal" && inject ? null : s_fixture.StorageRevision, present, visible, healthy));
                }
                c.Finish();
            }
            catch (InvalidDataException ex) when (ex.Message == expected && c.Current == Phase.Failed)
            {
                passed.Add(name);
                return;
            }
            throw new InvalidOperationException("Accepted " + name);
        }
        Reject("baseline", "Missing baseline");
        Reject("early", "Early return");
        Reject("repeat", "Repeated loss");
        Reject("timeout", "Return deadline");
        Reject("no-loss", "Unconfirmed loss");
        Reject("no-warning", "Warning deadline");
        Reject("late-warning", "Warning deadline");
        Reject("late-recovery", "Recovery deadline");
        Reject("worker-first-loss", "Warning deadline");
        Reject("worker-first-return", "Recovery deadline");
        Reject("unstable", "Unstable recovery");
        Reject("gap", "Poll deadline");
        Reject("truncated", "Incomplete recovery");
        Reject("session", "Session changed");
        Reject("epoch", "Session changed");
        Reject("worker", "Session changed", s => s.Instance += "-new");
        Reject("capture", "Session changed", s => s.Metrics.CaptureProcessId++);
        Reject("stale", "Session changed", s => s.Revision = 1);
        Reject("wrong-id", "Endpoint changed", s => s.Config.PlaybackEndpointId = "opaque-a");
        Reject("off", "Endpoint changed", s => s.Config.SystemAudio = false);
        Reject("format", "Endpoint changed", s => s.Metrics.PlaybackFormatMismatch = true);
        Reject("hold", "Storage changed", s => s.Metrics.ReplayStorageSafetyHeld = true);
        Reject("warning", "Storage changed", s => s.Metrics.ReplayStorageSafetyWarning = true);
        Reject("unmeasured", "Storage changed", s => s.Metrics.ReplayStorageSafetyKind = "Unmeasured");
        Reject("withdrawal", "Storage changed");
        Reject("unexpected-save", "Worker interrupted", s => s.Metrics.ReplaySaveState = "Saved");
        Reject("unexpected-output", "Storage changed", s => s.Metrics.ReplayOutputDemandKind = "CalibratedEstimate");
        Reject("restart", "Worker interrupted", s => s.Metrics.Recoveries++);
        Reject("not-ready", "Worker interrupted", s => s.Ready = false);
        Reject("drop", "Video regressed", s => s.Metrics.EncoderReportedDrops++);
        Reject("duplicate", "Video regressed", s => s.Metrics.EncoderReportedDuplicates++);
        Reject("nan", "Video regressed", s => s.Metrics.CaptureProgressSeconds = double.NaN);
        Reject("freeze", "Video stalled");
        Reject("clock-stall", "Video stalled");
        return passed;
    }

    static string GenerateAudio(string root, int loss, int resume, int duration)
    {
        const int rate = 48000;
        var clock = new MediaClock(s_fixture.Epoch, 10000000, 0, 0);
        string file = Path.Combine(root, "recovery.mka");
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite);
        var buffer = new AudioPacketBuffer(output, rate, 2, "f32le", 0);
        var packets = new LoopbackAudio.PlaybackPackets(buffer, clock, rate);
        using var expected = new MemoryStream();
        var writer = new TimestampedAudio(expected, rate, 2, "f32le");
        var silence = new byte[480 * 8];
        for (int ms = 0; ms <= duration + 100; ms += 10)
        {
            if (ms == resume)
            {
                packets = new LoopbackAudio.PlaybackPackets(buffer, clock, rate);
            }
            if (ms < duration && (ms < loss || ms >= resume))
            {
                int local = (ms >= resume ? ms - resume : ms) * 48;
                var pcm = new byte[480 * 8];
                var values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(pcm.AsSpan());
                for (int i = 0; i < 480; i++)
                {
                    values[2 * i] = values[2 * i + 1] = (float)(.25 * Math.Sin(Math.Tau * 440 * (local + i) / rate));
                }
                writer.Write(pcm, 0, pcm.Length, ms * 48);
                packets.Add(pcm, (ulong)local, (ulong)(clock.QpcEpoch + ms * 10000L), 0);
            }
            else if (ms < duration)
            {
                writer.Write(silence, 0, silence.Length, ms * 48);
            }
            buffer.Advance(Math.Max(0, ms - 100) * 48);
        }
        output.Position = 0;
        expected.Position = 0;
        byte[] actual = SHA256.HashData(output);
        if (!actual.SequenceEqual(SHA256.HashData(expected)))
        {
            throw new InvalidDataException("PCM timing or content changed.");
        }
        return Convert.ToHexString(actual);
    }
}
