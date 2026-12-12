using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    internal static int PlaybackCollectorPlan()
    {
        Console.WriteLine("Run --playback-collector-checks <fresh-artifacts-root> <approved-engine-root>. " +
            "Generate three one-second 1080p60 H.264 barcode files (tone, no audio, silent stereo). " +
            "Use pinned CPU FFmpeg/ffprobe for three encodes, four full inventories and three decodes, serially. " +
            "10 children, 15s maximum each plus closure, 60s work budget, 50 MB retained, 64.5 GB output volume floor, " +
            "150 GB system volume floor when separate. No capture, playback, device, preferences, installation or activation.");
        return 0;
    }

    internal static int PlaybackCollectorChecks(string root, string engineRoot)
    {
        Require(root.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !Directory.Exists(root) && !File.Exists(root), "Use a fresh artifacts directory.");
        string prior = MediaDependency.RootDirectory;
        string volume = Path.GetPathRoot(root), system = Path.GetPathRoot(Environment.SystemDirectory);
        var clock = Stopwatch.StartNew();
        int children = 0;
        void CheckBudget()
        {
            Require(clock.Elapsed.TotalSeconds < 60 && new DriveInfo(volume).AvailableFreeSpace >= 64_550_000_000L
                && (volume.Equals(system, StringComparison.OrdinalIgnoreCase) || new DriveInfo(system).AvailableFreeSpace >= 150_000_000_000L)
                && (!Directory.Exists(root) || Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Sum(p => new FileInfo(p).Length) < 40_000_000), "Collector work or disk budget reached.");
        }
        void BeforeChild()
        {
            CheckBudget();
            Require(++children <= 10 && clock.Elapsed.TotalSeconds <= 45, "Collector child or wall budget reached.");
        }
        CheckBudget();
        TrustedStorage.CreatePrivateDirectory(root);
        try
        {
            MediaDependency.RootDirectory = engineRoot;
            var engine = MediaDependency.ResolveExecutable();
            using (MediaDependency.OpenVerifiedExecutable(Path.Combine(Path.GetDirectoryName(engine), "ffprobe.exe"))) { }
            var cases = new List<string>();
            // Same static T01 seed and complement geometry as CalibrationPattern.
            string graph = "color=black:s=1920x1080:r=60:d=1";
            for (int bit = 0; bit < 24; bit++)
                graph += $",drawbox=x={16 + bit * 24}:y={(((13579 * 256) >> bit & 1) != 0 ? 8 : 32)}:w=24:h=24:color=white:t=fill";
            foreach (string name in new[] { "tone", "video", "silence" })
            {
                string folder = Path.Combine(root, name);
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, name + ".mp4");
                string partial = Path.Combine(folder, name + ".partial.mp4");
                bool audio = name != "video";
                string[] sound = audio ? ["-f", "lavfi", "-i", name == "tone"
                    ? "sine=frequency=523:sample_rate=48000:duration=1" : "anullsrc=r=48000:cl=stereo:d=1",
                    "-map", "0:v", "-map", "1:a", "-ac", "2", "-ar", "48000", "-c:a", "aac"] : ["-map", "0:v", "-an"];
                string[] args = ["-n", "-nostdin", "-v", "error", "-f", "lavfi", "-i", graph, .. sound,
                    "-c:v", "libx264", "-threads", "2", "-preset", "ultrafast", "-bf", "0", "-g", "60", "-fs", "2000000", partial];
                Write(Path.Combine(folder, "generate-arguments.json"), args);
                BeforeChild();
                var generated = ReplayExportProcess.Run(engine, args, folder, null, timeoutMilliseconds: 15000);
                Write(Path.Combine(folder, "generate.json"), SaveProcess(folder, "generate", generated));
                Require(generated.Success, "Generated clip failed: " + generated.StandardError);
                // Retain a second immutable reader across publication, as the
                // real calibration observer does before the validated rename.
                using var publisher = new ReplayPublicationLease(partial);
                var identity = publisher.CheckedIdentity;
                ReplayPublicationLease retained = new(partial);
                try
                {
                    publisher.Publish(file);
                    if (name == "silence")
                    {
                        int before = children;
                        using var other = new ReplayPublicationLease(Path.Combine(root, "tone", "tone.mp4"));
                        try
                        {
                            CollectPlaybackOutput(folder, file, "T01", 1, true, other.CheckedIdentity,
                                new ReplayPublicationLease(Path.Combine(root, "tone", "tone.mp4")), 15, BeforeChild);
                            throw new IOException("Wrong file was accepted.");
                        }
                        catch (IOException error) when (error.Message.Contains("identity or actual volume changed"))
                        {
                            Require(children == before, "Substituted object reached a media child.");
                            cases.Add("substituted-output-blocked-before-probe");
                        }
                        string wrong = Path.Combine(folder, "wrong-layout");
                        Directory.CreateDirectory(wrong);
                        try
                        {
                            CollectPlaybackOutput(wrong, file, "T01", 1, false, identity, new ReplayPublicationLease(file), 15, BeforeChild);
                            throw new IOException("Unexpected audio was accepted.");
                        }
                        catch (IOException error) when (error.Message.Contains("complete stream inventory differs"))
                        {
                            Require(!File.Exists(Path.Combine(wrong, name + ".mp4.decode.json")), "Unexpected decode after layout rejection.");
                            cases.Add("silent-track-is-not-video-only");
                        }
                    }
                    try
                    {
                        var owner = retained;
                        retained = null; // Inspect consumes ownership even on failure or uncertain child exit.
                        var result = CollectPlaybackOutput(folder, file, "T01", 1, audio, identity, owner, 15, BeforeChild);
                        Require(name != "silence" && result.Playback.Output == identity && result.Playback.Audio == audio
                            && result.Ids.All(id => id == 13579 * 256) && (audio ? result.AudioRmsDb < 0 : result.AudioRmsDb == 0),
                            "Unexpected playback result.");
                        cases.Add(name + "-layout-frames-source");
                    }
                    catch (IOException error) when (name == "silence" && error.Message.Contains("absent/silent"))
                    {
                        cases.Add("silent-track-is-not-a-reference-tone");
                    }
                    CheckBudget();
                }
                finally { retained?.Dispose(); }
            }
            Require(children == 10 && cases.Count == 5, "Missing collector case.");
            Write(Path.Combine(root, "result.json"), new { generated = true, cases, children, seconds = clock.Elapsed.TotalSeconds,
                MediaDependency.ExecutableSha256, MediaDependency.ProbeSha256, qualified = false });
            Console.WriteLine($"Passed {cases.Count} generated playback collector cases with {children} verified children. No capture or activation.");
            return 0;
        }
        catch (Exception error)
        {
            Write(Path.Combine(root, "failure.json"), new { children, error = error.ToString(), seconds = clock.Elapsed.TotalSeconds });
            Console.Error.WriteLine(error);
            return 1;
        }
        finally { MediaDependency.RootDirectory = prior; }
    }
}
