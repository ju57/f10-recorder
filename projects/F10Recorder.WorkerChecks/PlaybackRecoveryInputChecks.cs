using System.Drawing;
using System.Text.Json;
using Panel = F10Recorder.PlaybackRecoveryMonitor.Panel;
using Monitor = F10Recorder.PlaybackRecoveryMonitor;

namespace F10Recorder;

internal static partial class PlaybackRecoveryChecks
{
    // Review an immutable prefix from a prior, fully stopped native session.
    // These controls do not assert that a device interruption happened there.
    static int CheckRetained(string root, string csv, string expected)
    {
        string artifacts = PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar;
        if (!csv.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(csv) != "segments.csv"
            || !root.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase) || Directory.Exists(root) || File.Exists(root)
            || new FileInfo(csv).Length is <= 0 or > 1048576)
        {
            throw new InvalidDataException("Invalid retained paths");
        }
        string directory = Path.GetDirectoryName(csv);
        TrustedStorage.ValidateFile(csv);
        using var guard = File.Open(csv, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(guard)) != expected)
        {
            throw new InvalidDataException("Manifest changed");
        }
        var segments = ReplaySelection.Read(csv, directory).Take(17).ToList();
        if (segments.Count != 17 || File.Exists(segments[0].Path))
        {
            throw new InvalidDataException("Expected a discarded startup segment");
        }
        var history = new PlaybackRecoverySegments(directory, excludeInitial: true);
        if (history.Observe(segments.Take(1).ToList(), 1000, 1000))
        {
            throw new InvalidDataException("Startup counted as valid footage");
        }
        for (int i = 2; i <= segments.Count; i++)
        {
            if (!history.Observe(segments.Take(i).ToList(), i * 1000, 1000))
            {
                throw new InvalidDataException("No closed segment progress");
            }
        }
        var closed = history.Seal(segments, true, true, segments[^1].End, segments[1].Start);
        Directory.CreateDirectory(root);
        using var output = File.Open(Path.Combine(root, "retained.json"), FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(output, new { liveAdmission = false, prefixOnly = true, expected, closed });
        Console.WriteLine($"Verified {closed.Length} retained chunks after excluded startup. No live evidence.");
        return 0;
    }

    static int CheckInputs(string root, string single, string cards, string chunks)
    {
        static void Check(bool good, string why)
        {
            if (!good)
            {
                throw new InvalidDataException(why);
            }
        }
        foreach (var path in new[] { root, single, cards, chunks })
        {
            Check(path.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase), "Expected private artifacts");
        }
        Check(!Directory.Exists(root) && !File.Exists(root), "Fresh folder required");
        Directory.CreateDirectory(root);
        var dir = Path.Combine(root, "session");
        TrustedStorage.CreatePrivateDirectory(dir);
        var rejected = new List<string>();
        void Reject(string name, Action action)
        {
            try { action(); }
            catch (InvalidDataException) { rejected.Add(name); return; }
            throw new InvalidOperationException("Accepted " + name);
        }
        Bitmap Card(string folder, string name)
        {
            string file = Path.Combine(folder, name + "-824.png");
            Check(new FileInfo(file).Length is > 0 and < 131072, "Card size");
            return new Bitmap(file);
        }
        using var first = Card(single, "before");
        using var lost = Card(single, "absent");
        using var firstReturn = Card(single, "restored");
        using var firstWait = Card(single, "waiting");
        using var baseline = Card(cards, "before");
        using var warning = Card(cards, "absent");
        using var waiting = Card(cards, "waiting");
        using var restored = Card(cards, "restored");
        var panel = new PlaybackRecoveryPanel();
        panel.Add(baseline, warning);
        Check(panel.Classify(first) == Panel.Unknown, "Unrecognized counter width accepted");
        panel.Add(first, lost);
        Check(panel.Classify(firstReturn) == Panel.Clear && panel.Classify(firstWait) == Panel.Unavailable,
            "One-digit card mismatch");
        Reject("identical templates", () => panel.Add(baseline, baseline));
        Check(panel.Classify(waiting) == Panel.Unavailable && panel.Classify(restored) == Panel.Clear,
            "Retained production card mismatch");
        using var obscured = new Bitmap(waiting);
        using (var graphics = Graphics.FromImage(obscured)) graphics.FillRectangle(Brushes.Black, 300, 41, 100, 19);
        Check(panel.Classify(obscured) == Panel.Unknown, "Occluded warning accepted");
        using var clipped = new Bitmap(400, 50);
        Check(panel.Classify(clipped) == Panel.Unknown, "Clipped warning accepted");
        var mix = new PlaybackRecoveryInputs.Mix(s_fixture.Endpoint, true, true);
        Check(PlaybackRecoveryInputs.ReadWitness(panel, new(1, false, baseline), mix, true).Visible == Panel.Unknown,
            "Invisible window accepted");

        var csv = Path.Combine(chunks, "closed.csv");
        Check(new FileInfo(csv).Length is > 0 and < 4096, "Unexpected manifest size");
        var lines = File.ReadAllLines(csv);
        Check(lines.Length == 16, "Expected 16 segments");
        string schedule = Path.Combine(chunks, "schedule.json");
        Check(new FileInfo(schedule).Length is > 0 and < 1024, "Schedule size");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(schedule));
        string report = doc.RootElement.GetProperty("report").GetString();
        int loss = doc.RootElement.GetProperty("lossMs").GetInt32();
        int resume = doc.RootElement.GetProperty("resumeMs").GetInt32();
        Check(report?.Length == 64 && loss is > 3000 and < 10000 && resume is > 12800 and <= 14000
            && loss + 2000 < 12800, "Invalid synthetic recovery timeline");
        var stream = new ReplayManifestStream(dir, ".ts", 80);
        var history = new PlaybackRecoverySegments(dir);
        var controller = new PlaybackRecoveryController(s_fixture);
        var changes = new List<object>();
        int polls = 0;
        // Transfer one complete file at a time through the production reader.
        // Simulate the device returning before loopback. Keep the warning
        // visible throughout that interval even though the endpoint is listed.
        var times = Enumerable.Range(10, 151).Select(t => t * 100).Concat([loss, loss + 2000, resume]);
        foreach (int time in times.Distinct().Order())
        {
            if (time % 1000 == 0)
            {
                int i = time / 1000 - 1;
                string file = $"chunk-{i:D9}.ts";
                string input = Path.Combine(chunks, file);
                Check(new FileInfo(input).Length is > 0 and < 1000000, "Invalid source size");
                using (var reader = File.OpenRead(input))
                using (var writer = File.Open(Path.Combine(dir, file), FileMode.CreateNew, FileAccess.Write))
                    reader.CopyTo(writer);
                Check(stream.Accept(lines[i]), "Rejected completed entry");
            }
            var completed = stream.Read();
            Check(completed.Count == time / 1000, "Unpublished segment");
            bool moving = history.Observe(completed, time, 1000);
            bool present = time < loss || time >= 12800, missing = time >= loss && time < resume;
            var incoming = Snapshot(new(time, present, missing));
            using var wire = new MemoryStream();
            WorkerProtocol.WriteAsync(wire, new WorkerReply { Status = incoming.ForClient() }, default)
                .GetAwaiter().GetResult();
            wire.Position = 0;
            var status = WorkerProtocol.ReadAsync<WorkerReply>(wire, default).GetAwaiter().GetResult().Status;
            Bitmap image = time < loss ? first : time < 10000 ? lost : time < 12800 ? warning : time < resume ? waiting : restored;
            var evidence = PlaybackRecoveryInputs.ReadWitness(panel, new(time, true, image),
                mix with { Present = present, Compatible = present }, moving);
            var sample = new Monitor.Sample(status, new(s_fixture.Session, s_fixture.Epoch, s_fixture.StorageRevision), evidence);
            var previous = controller.Current;
            var phase = controller.Observe(time - 1000, status, Monitor.Validate(s_fixture.Endpoint, sample, time, time));
            if (phase != previous)
            {
                changes.Add(new { time, phase = phase.ToString(), present, missing });
            }
            polls++;
        }
        controller.Finish();
        stream.Complete();
        stream.WaitForCompletion(1000);
        var final = stream.Read();
        Check(!history.Observe(final, 17501, 1000), "Stale closed history accepted");
        Reject("worker active", () => history.Seal(final, false, true, 16));
        Reject("producer active", () => history.Seal(final, true, false, 16));
        Reject("incomplete tail", () => history.Seal(final, true, true, 16.1));
        Reject("pruned", () => history.Seal(final.Skip(1).ToList(), true, true, 16));
        var replaced = stream.Read();
        replaced[3].Path = replaced[2].Path;
        Reject("duplicate chunk", () => history.Seal(replaced, true, true, 16));
        var shifted = stream.Read();
        shifted[3].Start += 0.1;
        Reject("time jump", () => history.Seal(shifted, true, true, 16));
        var changed = stream.Read();
        changed[4].End -= 0.001;
        Reject("rewritten metadata", () => history.Seal(changed, true, true, 16));
        var closed = history.Seal(final, true, true, 16);
        var native = new PlaybackRecoverySegments(dir, excludeInitial: true);
        native.Observe(final, 16000, 1000);
        Reject("coverage begins in startup", () => native.Seal(final, true, true, 16, 0.9));
        var incomplete = final.Where((_, i) => i != 3).ToList();
        Reject("missing interior chunk", () => new PlaybackRecoverySegments(dir, true).Observe(incomplete, 16000, 1000));
        using var output = File.Open(Path.Combine(root, "integration.json"), FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(output, new { simulated = true, liveAdmission = false, report, polls, changes, rejected, closed });
        Console.WriteLine($"Passed {polls} virtual polls, retained card checks and {closed.Length} closed chunks. Decode still required.");
        return 0;
    }
}
