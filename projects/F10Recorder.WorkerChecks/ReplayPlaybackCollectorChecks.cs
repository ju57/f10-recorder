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

    internal static int SeparateCollectorPlan()
    {
        Console.WriteLine("Run --playback-dual-collector-checks <fresh-artifacts-root> <approved-engine-root>. " +
            "Seventeen generated 1080p60 one-second barcode clips. Pinned CPU FFmpeg/ffprobe only. " +
            "At most 49 serial children, 15s each plus cleanup, 60s total work, 50 MB retained, stop by 40 MB. " +
            "64.5 GB output volume floor, 150 GB system reserve on separate volume. " +
            "No live inputs, playback, devices, worker, activation, account catalog or installation.");
        return 0;
    }

    internal static int PlaybackCollectorChecks(string root, string engineRoot, bool separate = false)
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
            Require(++children <= (separate ? 49 : 10) && clock.Elapsed.TotalSeconds <= 45, "Collector child or wall budget reached.");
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
            {
                graph += $",drawbox=x={16 + bit * 24}:y={(((13579 * 256) >> bit & 1) != 0 ? 8 : 32)}:w=24:h=24:color=white:t=fill";
            }
            string[] names = separate ? ["ordered", "swapped", "duplicate", "missing", "third", "silent-mic", "mono", "gap",
                "partial", "delayed", "corrupt", "acoustic", "mic-leak", "system-leak", "unrelated", "weak", "trace"]
                : ["tone", "video", "silence"];
            foreach (string name in names)
            {
                string folder = Path.Combine(root, name);
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, name + ".mp4");
                string partial = Path.Combine(folder, name + ".partial.mp4");
                bool audio = name != "video";
                string[] sound = separate ? SeparateFixture(name) : audio ? ["-f", "lavfi", "-i", name == "tone"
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
                    if (separate)
                    {
                        var held = retained;
                        retained = null;
                        CheckSeparateFixture(folder, file, name, identity, held, BeforeChild);
                        cases.Add(name);
                        CheckBudget();
                        continue;
                    }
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
            Require(children == (separate ? 49 : 10) && cases.Count == names.Length + (separate ? 0 : 2), "Missing collector case.");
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

    static string[] SeparateFixture(string name)
    {
        static string Pair(string left, string right) => $"aevalsrc={left}|{right}:s=48000:d=1";
        // A one-sided leak can leave the digitally generated channel over 98% pure.
        string stereo = Pair("0.15*sin(2*PI*440*t)" + (name == "mic-leak" ? "+0.01*sin(2*PI*997*t)" : ""),
            "0.15*sin(2*PI*660*t)");
        string mic = name switch
        {
            "acoustic" => "0.04*sin(2*PI*997.5*t)+0.025*sin(2*PI*1995*t)",
            "unrelated" => "0.12*sin(2*PI*730*t)",
            "weak" => "0.0009*sin(2*PI*997*t)+0.0015*sin(2*PI*730*t)",
            "trace" => "0.01*sin(2*PI*997*t)+0.10*sin(2*PI*730*t)",
            _ => "0.25*sin(2*PI*997*t)"
        };
        string second = name == "silent-mic" ? "anullsrc=r=48000:cl=stereo:d=1" :
            Pair(mic, mic + (name == "system-leak" ? "+0.02*sin(2*PI*440*t)" : ""));
        string Source(string graph) => name == "partial" ? graph + ".01" : graph;
        var args = new List<string> { "-f","lavfi","-i",Source(stereo),"-f","lavfi","-i",Source(second),
            "-map","0:v","-map",name == "swapped" ? "2:a" : "1:a" };
        if (name != "missing")
        {
            args.AddRange(["-map", name is "swapped" or "duplicate" ? "1:a" : "2:a"]);
        }
        if (name == "third")
        {
            args.AddRange(["-map","1:a"]);
        }
        // Shift after input normalization, which resets each lavfi input
        // independently. A 10 ms edit starts inside an AAC frame.
        if (name == "partial")
        {
            args.AddRange(["-af","asetpts=PTS-480"]);
        }
        if (name == "delayed")
        {
            args.AddRange(["-filter:a:1","asetpts=PTS+4800"]);
        }
        if (name == "mono")
        {
            args.AddRange(["-ac:a:1","1"]);
        }
        if (name == "gap")
        {
            args.AddRange(["-bsf:a:1","noise=drop='eq(n,25)'"]);
        }
        if (name == "corrupt")
        {
            args.AddRange(["-bsf:a:1","noise=amount='if(eq(n,25),1,0)'"]);
        }
        args.AddRange(["-c:a","aac","-b:a","192k"]);
        return args.ToArray();
    }

    static void CheckSeparateFixture(string folder, string file, string name, ReplayFileExtent identity,
        ReplayPublicationLease owner, Action beforeChild)
    {
        string reason = name switch
        {
            "swapped" or "duplicate" or "unrelated" or "weak" or "trace" => "Separate reference tone",
            "mic-leak" or "system-leak" => "Separate marker leakage",
            "missing" or "third" => "complete stream inventory",
            "silent-mic" => "Nonfinite or silent",
            "mono" => "48 kHz stereo AAC-LC",
            "gap" or "delayed" => "Separate audio timestamp discontinuity",
            "corrupt" => "All-track full decode",
            _ => null
        };
        Inspection result;
        try { result = CollectPlaybackOutput(folder, file, "T01", 1, true, identity, owner, 15, beforeChild, AudioTrackLayout.Separate); }
        catch (IOException error) when (reason != null && error.Message.Contains(reason))
        {
            Write(Path.Combine(folder, "rejection.json"), new { name, error.Message });
            return;
        }
        Require(reason == null && result.Playback.Separate?.Output == identity && result.Ids.All(id => id == 13579 * 256),
            "Unexpected separate inspection outcome for " + name);
        var saved = ReplayCalibrationCatalog.ReadEvidence<SeparateProof>(File.ReadAllBytes(file + ".separate.json"));
        foreach (var channel in new[] { saved.Microphone.Left, saved.Microphone.Right })
        {
            double share = channel.Hz997.Power / Math.Pow(10, channel.WindowRmsDb / 10);
            Require(name == "acoustic" ? share is > .35 and < .50 : share is >= .98 and <= 1.02,
                "Unexpected generated microphone marker strength.");
        }
        Require(saved == result.Playback.Separate && saved.Digest == ReplayReferenceModel.Hash(saved with { Digest = null }),
            "Separate measurement did not round-trip.");
    }
}
