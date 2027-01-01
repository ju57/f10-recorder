using System.Text.Json;

namespace F10Recorder;

internal static class RecordingFootprintChecks
{
    static void CheckRetirementDuringScan(string root)
    {
        var output = Directory.CreateDirectory(Path.Combine(root, "scan"));
        var sibling = output.CreateSubdirectory("retained");
        File.WriteAllBytes(Path.Combine(sibling.FullName, "clip"), [1, 2, 3]);
        var work = output.CreateSubdirectory("work");
        // Simulate both retirement windows without racing a second thread.
        IEnumerable<FileSystemInfo> Scan(DirectoryInfo dir)
        {
            if (dir.FullName == output.FullName)
            {
                return [sibling, work, new DirectoryInfo(Path.Combine(output.FullName, "already-retired"))];
            }
            if (dir.FullName == work.FullName)
            {
                throw new DirectoryNotFoundException();
            }
            return dir.EnumerateFileSystemInfos();
        }
        if (RecordingFootprintSession.MeasureOutput(output.FullName, Scan) != 3)
        {
            throw new IOException("Retired snapshot obscured a retained sibling.");
        }
        try
        {
            RecordingFootprintSession.MeasureOutput(Path.Combine(root, "missing-root"), Scan);
            throw new IOException("Missing trial root accepted.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        try
        {
            RecordingFootprintSession.MeasureOutput(output.FullName, dir =>
                dir.FullName == work.FullName ? throw new UnauthorizedAccessException() : Scan(dir));
            throw new IOException("Unreadable descendant accepted.");
        }
        catch (UnauthorizedAccessException) { }
        Console.WriteLine("Passed concurrent retirement, sibling accounting, missing root and access denial controls.");
    }

    internal static int Run(string root)
    {
        if (Path.Exists(root))
        {
            throw new IOException("Fresh synthetic output required.");
        }
        Directory.CreateDirectory(root);
        BoundedRecordingChecks.Run(root);
        CheckRetirementDuringScan(root);
        TrialCopyChecks.Run(Path.GetFullPath(root));
        string originalTemp = Environment.GetEnvironmentVariable("TEMP"), originalTmp = Environment.GetEnvironmentVariable("TMP");
        foreach (var scenario in new[] { "shared-low", "split", "low-before", "save-wait", "unconfirmed",
            "last-write", "output-full", "scratch-low", "volume-changed", "scratch-full" })
        {
            var c = Directory.CreateDirectory(Path.Combine(root, scenario, "C")).FullName;
            var d = Directory.CreateDirectory(Path.Combine(root, scenario, "D")).FullName;
            const long floor = 1_000_000_000, budget = 3_000_000_000, stop = 2_000_000_000, commitment = 2_000_000_000;
            var profile = RecordingFootprint.Declare(Path.Combine(c, "out"), budget, stop, floor) with { Scratch = Path.Combine(d, "scratch") };
            profile = JsonSerializer.Deserialize<RecordingFootprint>(JsonSerializer.Serialize(profile));
            long free = scenario switch { "shared-low" => floor + commitment, "low-before" => floor - 1, _ => floor + budget };
            bool changed = false;
            ReplayVolumeCapacity Read(string path) => new(changed ? "other" : scenario == "shared-low" || path.StartsWith(c) ? "C" : "D",
                scenario == "scratch-full" && path.StartsWith(d) ? LauncherDiskGuard.ScratchHeadroom : 4096,
                scenario == "scratch-low" && path.StartsWith(d) ? floor : free);
            if (scenario == "output-full")
            {
                profile = profile with { OutputBudget = 1000, OutputShutdown = 995 };
            }
            bool rejected = false;
            try
            {
                using var session = profile.Begin(profile.Output, profile.OutputBudget, profile.OutputBudget - profile.OutputShutdown, floor, commitment, Read);
                Directory.CreateDirectory(profile.Output);
                File.WriteAllText(Path.Combine(profile.Output, "synthetic.partial"), "synthetic write");
                if (scenario == "save-wait") { free = floor; session.Poll(); }
                if (scenario == "last-write")
                {
                    free = floor;
                }
                if (scenario == "volume-changed") { changed = true; session.Poll(); }
                if (scenario == "output-full")
                {
                    session.PollOutput();
                }
                if (scenario == "scratch-full")
                {
                    File.WriteAllText(Path.Combine(profile.Scratch, "tiny"), "x");
                }
                session.Completed = scenario is "split" or "last-write" or "scratch-full";
            }
            catch (IOException e) when (e.Message.Contains("free space below minimum") ||
                scenario == "volume-changed" && e.Message.Contains("volume changed") ||
                scenario == "scratch-full" && e.Message.Contains("occupied bytes") ||
                scenario == "output-full" && e.Message.Contains("stop threshold"))
            { rejected = true; }
            if (Environment.GetEnvironmentVariable("TEMP") != originalTemp || Environment.GetEnvironmentVariable("TMP") != originalTmp)
            {
                throw new IOException("Trial scratch environment leaked.");
            }
            if (rejected != (scenario is not ("split" or "unconfirmed")))
            {
                throw new IOException("Unexpected rejection for " + scenario);
            }
            if (scenario is "shared-low" or "low-before" or "scratch-low")
            {
                if (Directory.Exists(profile.Output))
                {
                    throw new IOException("Producer ran after capacity rejection");
                }
            }
            else
            {
                using var inventory = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(profile.Scratch, "retention-inventory.json")));
                if (inventory.RootElement.GetProperty("completed").GetBoolean() != (scenario == "split") ||
                    !File.Exists(Path.Combine(profile.Output, "synthetic.partial")))
                {
                    throw new IOException("Incorrect shutdown evidence");
                }
            }
        }
        Console.WriteLine("Passed ten synthetic recording-footprint scenarios.");
        return 0;
    }
}
