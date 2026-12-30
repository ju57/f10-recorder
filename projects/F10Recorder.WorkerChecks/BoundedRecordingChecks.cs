#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal static class BoundedRecordingChecks
{
    internal static int Rehearse(string root)
    {
        TrustedStorage.CreatePrivateDirectory(root);
        using var reservation = new ScenarioReservation(root, BoundedVolume.Plan(ReplayStorage.ObserveCapacity(root)));
        using var scope = new ActiveSaveScope(root, new(0, 0, 0, Guid.Empty),
            BoundedVolume.Plan(ReplayStorage.ObserveCapacity(root)));
        string exe = Environment.ProcessPath ?? throw new IOException("Missing rehearsal executable.");
        using var worker = new ScenarioWorker(root, scope, scope.Configuration(exe, "fixture"), paused: true);
        scope.BeforeLaunch();
        if (!File.Exists(Path.Combine(root, "launch-pending.json")) || scope.Attempted != null)
        {
            throw new IOException("Uncertain launch was counted as a preflight failure.");
        }
        var status = worker.Send(new()).Status;
        if (!status.Paused || status.Metrics.CaptureProcessId != 0 || status.SaveRegistered ||
            worker.Send(new()
            {
                Command = "restart"
            }).Error == null)
        {
            throw new IOException("Unexpected private control or capture state.");
        }
        Console.WriteLine("Passed paused worker identity and control checks.");
        using var watch = new FunctionalWatchdog(TimeSpan.FromSeconds(10), () => TimeSpan.Zero,
            () => throw new IOException("Unexpected offline timeout."));
        scope.Writer.Start(reservation.Competing, watch, worker.Dispose);
        scope.Writer.BeforeWrite(scope.Writer.Volume.StopBytes);
        var profile = Path.Combine(root, "profile");
        var cache = ReplayCacheLocations.Default(profile);
        TrustedStorage.CreatePrivateDirectory(cache);
        var reservations = new ReplayVolumeReservations(ProfileOwnership.RootDirectory,
            ReplayStorageSafety.MinimumBytes);
        using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(profile), reservations,
            bounded: scope);
        var settings = status.Config;
        storage.RequireAdmission(cache, settings.OutputDirectory, settings);
        using var ordinary = new ReplayStorageCoordinator(new ReplayStorageStopLatch(profile), reservations);
        try
        {
            ordinary.RequireAdmission(cache, settings.OutputDirectory, settings);
            throw new InvalidOperationException("Ordinary worker inherited private storage admission.");
        }
        catch (IOException)
        {
        }
        Console.WriteLine("Passed isolation from ordinary worker admission.");
        scope.Writer.Stop();
        reservation.ConfirmStopped();
        return 0;
    }

    internal static void Run(string root)
    {
        CheckDesktopEvidence(Path.Combine(root, "desktop-evidence"));
        if (ActiveSave.LaunchState(null) != (false, false, 0))
        {
            throw new IOException("A preflight refusal cannot imply a pending launch.");
        }
        string target = Path.GetFullPath(Path.Combine(root, "b3"));
        using var desktopPreview = new StringWriter();
        var outputWriter = Console.Out;
        int code;
        try
        {
            Console.SetOut(desktopPreview);
            code = WorkerChecks.Main(["--bounded-recording-plan", target, "desktop-save"]);
        }
        finally
        {
            Console.SetOut(outputWriter);
        }
        using var parsed = JsonDocument.Parse(desktopPreview.ToString());
        if (code != 0 || Path.Exists(target) || parsed.RootElement.GetProperty("RunArguments")[2].GetString() != "desktop-save"
            || parsed.RootElement.GetProperty("ForegroundRequired").GetBoolean())
        {
            throw new IOException("Desktop preview must be available offline without launching Desktop.");
        }
        CheckSegments(root);
        using var waiting = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var partial = new ReplayManifestStream(root, ".ts", 32, beforePublish: _ =>
        {
            waiting.Set();
            resume.Wait(3000);
        });
        var pending = Task.Run(() => partial.Accept("chunk-000000001.ts,1.0,2.0"));
        try
        {
            if (!waiting.Wait(2000) || !Task.Run(partial.CheckHealthy).Wait(500))
            {
                throw new IOException("A blocked pipe prevented replay history observation.");
            }
            partial.Complete();
        }
        finally
        {
            resume.Set();
            pending.GetAwaiter().GetResult();
        }
        try
        {
            partial.CheckHealthy();
            throw new InvalidOperationException("Segment published after stream completion.");
        }
        catch (IOException)
        {
        }
        var frames = Enumerable.Range(1, 120).ToArray();
        int[][] transport = [Enumerable.Repeat(0, 60).ToArray(), frames[..60], frames[60..]];
        if (!CounterDecoder.EligibleHistory(transport).SequenceEqual(frames)
            || CounterDecoder.EligibleHistory(transport).SequenceEqual(frames[60..]))
        {
            throw new IOException("Wrong live history boundary.");
        }
        var frozen = frames.Select(i => i is >= 75 and < 105 ? 75 : i).ToArray();
        var jump = frames.Select(i => i == 72 ? 100 : i).ToArray();
        var paints = frames.ToDictionary(i => i, i => i * System.Diagnostics.Stopwatch.Frequency / 60);
        if (!CounterDecoder.Matches(frames, frames[..60], paints)
            || CounterDecoder.Matches(frames[60..], CounterDecoder.EligibleHistory(transport), paints)
            || CounterDecoder.Matches(frozen, frames[..60], paints)
            || CounterDecoder.Matches(jump, frames[..60], paints)
            || CounterDecoder.Matches(frames, frames[1..60], paints))
        {
            throw new IOException("Controlled source discontinuity or missing history escaped validation.");
        }
        AudioSaveChecks.Run();
        ActiveSave.CheckAudioRoundTrip(Path.GetFullPath(root));
        AudioSaveChecks.CheckStorage(Path.GetFullPath(Path.Combine(root, "audio-storage")));
        var turn = Guid.NewGuid();
        var refusal = JsonSerializer.SerializeToElement(new
        {
            run = "mine",
            reserved = false,
            estimateFits = false
        });
        if (!ScenarioReservation.CapacityRefused("reservation", 1, refusal, "mine")
            || ScenarioReservation.CapacityRefused("reservation", 2, refusal, "mine")
            || ScenarioReservation.CapacityRefused("reservation", 1, refusal, "other")
            || ScenarioReservation.CapacityRefused("reservation", 1,
                JsonSerializer.SerializeToElement(new
                {
                    run = "mine",
                    estimateFits = false
                }), "mine")
            || !ScenarioReservation.CapacityRefused("preflight", 1,
                JsonSerializer.SerializeToElement(new
                {
                    estimateFits = false
                }), "mine")
            || ActiveSave.Observation("admission", "refused", true).Category != "Capacity"
            || ActiveSave.Observation("admission", "refused", false).Category != "Safety")
        {
            throw new IOException("Capacity refusal confused with unknown release.");
        }
        if (ActiveSave.Observation("shutdown", "failed", false).Category != "Safety"
            || ActiveSave.Observation("decode", "inconclusive", true).Category != "Inconclusive"
            || ActiveSave.Observation("decode", "passed", false).Category != "Safety"
            || ActiveSave.Observation("save", "inconclusive", true).Category != "Inconclusive"
            || ActiveSave.Observation("save", "failed", true).Category != "Technical"
            || ActiveSave.Observation("retained-save", "failed", true).Category != "Technical"
            || ActiveSave.Observation("audio and video timing", "failed", true).Category != "Technical"
            || ActiveSave.Observation("audio and video timing", "inconclusive", true).Category != "Inconclusive"
            || ActiveSave.Observation("decode", "failed", true).Category != "Technical"
            || ActiveSave.Observation("save", "failed", false).Category != "Safety")
        {
            throw new IOException("Uncertain shutdown or attribution incorrectly resolved.");
        }
        var owner = Guid.NewGuid();
        string fixtureScope = Path.GetFullPath(root);
        string receipt = Path.Combine(fixtureScope, $"{turn:D}.json");
        var approval = new ScenarioTurn(turn, owner, Environment.MachineName, root,
            typeof(ScenarioTurn).Module.ModuleVersionId, ScenarioTurn.CurrentRevision, DateTimeOffset.UtcNow.AddMinutes(2),
            true, true, true, "active-save", ScenarioTurn.Fingerprint("active-save"), true, true);
        File.WriteAllText(receipt, JsonSerializer.Serialize(approval));
        string sharedScope = ScenarioTurn.SharedScope();
        void RequireRefusal(string scenario, string message, bool shared = false)
        {
            try
            {
                ScenarioTurn.Consume(receipt, root, owner, scenario, shared ? sharedScope : fixtureScope);
                throw new InvalidOperationException(message);
            }
            catch (IOException)
            {
            }
        }
        RequireRefusal("audio-save", "Video-only approval authorized audible playback.");
        foreach (var scenario in new[] { "", "desktop-save" })
        {
            var invalid = JsonSerializer.SerializeToNode(approval)!;
            invalid["Scenario"] = scenario;
            File.WriteAllText(receipt, invalid.ToJsonString());
            RequireRefusal("active-save", "Accepted a turn for a different scenario.");
        }
        File.WriteAllText(receipt, JsonSerializer.Serialize(approval));
        RequireRefusal("window-interruption", "Active-save review allowed a second capture.");
        RequireRefusal("active-save", "Accepted a detached receipt.");
        string checkpoint = Path.Combine(root, $"bounded-{Environment.MachineName}.json");
        File.WriteAllBytes(checkpoint + ".lock", [1]);
        var active = new
        {
            Phase = "Launching",
            Turn = turn,
            Receipt = receipt,
            ReceiptHash = ReplayWorkerLatencyPilot.Hash(receipt).ToUpperInvariant()
        };
        File.WriteAllText(checkpoint, JsonSerializer.Serialize(new
        {
            Active = active
        }));
        RequireRefusal("active-save", "Accepted incomplete checkpoint without review.");
        var reviewed = new
        {
            active.Phase,
            active.Turn,
            active.Receipt,
            active.ReceiptHash,
            Owner = owner,
            Output = root,
            Scenario = approval.Scenario,
            Review = new
            {
                Outcome = "Approved",
                Reviewer = Guid.NewGuid()
            },
            Coordinator = owner
        };
        File.WriteAllText(checkpoint, JsonSerializer.Serialize(new
        {
            Active = reviewed
        }));
        RequireRefusal("active-save", "Accepted a private copy outside shared coordination.", shared: true);
        File.AppendAllText(receipt, " ");
        RequireRefusal("active-save", "Accepted changed receipt.");
        File.WriteAllText(receipt, JsonSerializer.Serialize(approval));
        using (File.Open(checkpoint + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            RequireRefusal("active-save", "Claimed a receipt while the coordinator was recovering it.");
        }
        // Recovery can publish its result and then lose the checkpoint update.
        using (new FileStream(root + ".result.json", FileMode.CreateNew, FileAccess.Write, FileShare.Read,
            4096, FileOptions.DeleteOnClose))
        {
            RequireRefusal("active-save", "Claimed a receipt after interrupted recovery published its result.");
        }
        if (ScenarioTurn.Consume(receipt, root, owner, "active-save", fixtureScope) != approval)
        {
            throw new IOException("Reviewed receipt changed.");
        }
        RequireRefusal("active-save", "Reused turn authorized another capture.");
        var blockedPipe = new SegmentPipes(Directory.CreateDirectory(Path.Combine(root, "blocked")).FullName, _ => { });
        try
        {
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", blockedPipe.Name(0),
                System.IO.Pipes.PipeDirection.Out);
            client.Connect(1000);
            client.WriteByte(1);
            client.WaitForPipeDrain();
            blockedPipe.Dispose();
        }
        finally
        {
            blockedPipe.Dispose();
        }
        if (blockedPipe.Failures.Length == 0)
        {
            throw new IOException("Connected producer interruption was mistaken for an unused slot.");
        }
        byte[] counter = [255, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 255, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255];
        if (CounterDecoder.Read(counter) != 5)
        {
            throw new IOException("Wrong controlled source counter.");
        }
        counter[16] = 255;
        if (CounterDecoder.Read(counter) != null)
        {
            throw new IOException("Accepted inconsistent controlled source pixels.");
        }
        var witness = new AcquisitionWitness();
        witness.Record(0, new byte[188], 50);
        witness.Record(0, new byte[188], 120);
        witness.Record(1, new byte[188], 201);
        var overlap = witness.During(100, 200);
        if (overlap.Length != 1 || overlap[0].Payload.Length != 376 || overlap[0].Received != 120
            || witness.During(121, 201).Length != 0)
        {
            throw new IOException("Overlap used stale or post-publication footage.");
        }
        using var outputBytes = new MemoryStream();
        using var outputGuard = new ReplayGuardedPacketOutput(outputBytes, () => { }, maximumBytes: 16);
        outputGuard.Write(new byte[16]);
        outputGuard.Flush();
        try
        {
            outputGuard.WriteByte(1);
            throw new InvalidOperationException("MP4 writer exceeded its bound.");
        }
        catch (IOException) when (outputBytes.Length == 16)
        {
        }
        var fixture = new WindowSelection(123, Environment.ProcessId, 1, Guid.NewGuid());
        var scope = new ActiveSaveScope(root, fixture, BoundedVolume.Plan(ReplayStorage.ObserveCapacity(root)));
        var desktop = new DesktopSession(root, scope, () => { });
        try
        {
            desktop.RequireWarningObserver();
            throw new InvalidOperationException("Continued without a live warning observer.");
        }
        catch (IOException)
        {
        }
        string warning = Directory.CreateDirectory(Path.Combine(root, "warning")).FullName;
        File.Create(Path.Combine(warning, "focus-violation")).Dispose();
        if (!desktop.FocusViolation || ActiveSave.Observation("warning", "failed", true,
            ActiveSave.StopReason.Focus).Category != "Safety")
        {
            throw new IOException("Desktop focus violation did not stop the batch.");
        }
        if (desktop.Accept(new()
        {
            Command = "save"
        }, Environment.ProcessId)
            || desktop.Accept(new()
            {
                AttachUi = true
            }, Environment.ProcessId + 1)
            || desktop.Accept(new()
            {
                Command = "quit"
            }, Environment.ProcessId + 1)
            || !desktop.Accept(new()
            {
                Command = "quit"
            }, Environment.ProcessId))
        {
            throw new IOException("Desktop scenario allowed an unowned client or controller save.");
        }
        var settings = new Settings
        {
            CaptureMode = "window",
            WindowExecutable = "fixture.exe",
            WindowClass = "fixture",
            SystemAudio = false,
            VideoCodec = "h264_nvenc",
            FramesPerSecond = 60,
            BitrateMbps = 20,
            ReplayMinutes = 1,
            OutputDirectory = Path.Combine(root, "clips")
        };
        scope.Validate(settings, Path.Combine(root, "profile", "buffer"), WindowCanvas.FullHd);
        scope.ChargeMetadata(16 << 20);
        try
        {
            scope.ChargeMetadata(1);
            throw new InvalidOperationException("Private metadata writes exceeded their ceiling.");
        }
        catch (IOException)
        {
        }
        try
        {
            scope.Demand(new("selection", "exporter", settings.OutputDirectory, 10, false, []));
            throw new InvalidOperationException("An unsupervised profile acquired output admission.");
        }
        catch (IOException)
        {
        }
        settings.SystemAudio = true;
        try
        {
            scope.Validate(settings, Path.Combine(root, "profile", "buffer"), WindowCanvas.FullHd);
            throw new InvalidOperationException("Unreviewed audio enabled.");
        }
        catch (IOException)
        {
        }
        using var audioScope = new ActiveSaveScope(root, fixture, scope.Writer.Volume, endpoint: "fixture");
        var playback = audioScope.Configuration("fixture.exe", "fixture");
        string cache = Path.Combine(root, "profile", "buffer");
        audioScope.Validate(playback, cache, WindowCanvas.FullHd);
        bool continuous = true;
        audioScope.ObserveClock(MediaClock.Capture(), () => continuous);
        audioScope.CheckPlayback();
        continuous = false;
        try
        {
            audioScope.CheckPlayback();
            throw new InvalidOperationException("Accepted an interrupted playback endpoint.");
        }
        catch (AudioSave.InconclusiveException)
        {
        }
        foreach (Action<Settings> change in new Action<Settings>[]
        {
            s => s.PlaybackEndpointId = "other", s => s.MicrophoneMode = "enabled",
            s => s.SystemAudio = false, s => s.AudioTracks = "separate"
        })
        {
            var invalidAudio = audioScope.Configuration("fixture.exe", "fixture");
            change(invalidAudio);
            try
            {
                audioScope.Validate(invalidAudio, cache, WindowCanvas.FullHd);
                throw new InvalidOperationException("Unexpected bounded audio configuration.");
            }
            catch (IOException)
            {
            }
        }
        // 992 MiB plus 1,040 allocation units, alongside 1 GiB already promised.
        const long exact = (101L << 30) + (992L << 20) + 1040L * 4096;
        var volumeId = @"\\?\Volume{00000000-0000-0000-0000-000000000001}\";
        var sample = new ReplayVolumeCapacity(volumeId, 4096, exact);
        var budget = BoundedVolume.Plan(sample);
        if (budget.Refusals(1L << 30, new BoundedWriter(budget)).Length != 0
            || budget.Refusals((1L << 30) + 1, new BoundedWriter(budget)).Length == 0
            || budget.Refusals(null, new BoundedWriter(budget)).Length == 0
            || budget.Refusals(0, null).Length == 0
            || ReplayStorageSafety.Assess(new(volumeId, 4096, exact), null).SafeToResume)
        {
            throw new IOException("Private admission lost the capacity boundary or changed ordinary admission.");
        }
        using var fallback = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        long seconds = 0;
        using (var watch = new FunctionalWatchdog(TimeSpan.FromSeconds(30),
            () => TimeSpan.FromSeconds(Interlocked.Read(ref seconds)), fallback.Set, TimeSpan.FromMilliseconds(100)))
        {
            var writer = new BoundedWriter(budget);
            writer.Start(1L << 30, watch, stopped.Set);
            using var second = new FunctionalWatchdog(TimeSpan.FromSeconds(30), () => TimeSpan.Zero, fallback.Set);
            try
            {
                new BoundedWriter(budget).Start(1L << 30, second, stopped.Set);
                throw new InvalidOperationException("Two producers spent the same private commitment.");
            }
            catch (IOException)
            {
            }
            try
            {
                var contender = new BoundedWriter(BoundedVolume.Plan(new ReplayVolumeCapacity(volumeId, 4096, exact)));
                contender.Start(1L << 30, second, stopped.Set);
                throw new InvalidOperationException("Independent plan spent an outstanding volume reservation.");
            }
            catch (IOException)
            {
            }
            writer.BeforeWrite(budget.StopBytes - 1);
            // The producer cannot spend the shutdown reserve even if the polling thread has stalled.
            try
            {
                writer.BeforeWrite(2);
                throw new InvalidOperationException("Write crossed the stop boundary.");
            }
            catch (IOException) when (stopped.IsSet)
            {
            }
            // Stalled producer failed to acknowledge release. Independent supervision must escalate.
            Interlocked.Exchange(ref seconds, 4);
            if (!fallback.Wait(3000))
            {
                throw new IOException("Unconfirmed producer survived interrupted supervision.");
            }
        }
        foreach (var observation in new ReplayVolumeCapacity?[]
        {
            null,
            sample with { Volume = "substituted" },
            sample with { AvailableBytes = exact - 1 },
            sample with { AllocationUnit = 8192 }
        })
        {
            stopped.Reset();
            using var watch = new FunctionalWatchdog(TimeSpan.FromSeconds(30), () => TimeSpan.Zero, fallback.Set);
            var writer = new BoundedWriter(BoundedVolume.Plan(sample));
            writer.Start(1L << 30, watch, stopped.Set);
            writer.Observe(sample);
            try
            {
                writer.Observe(observation);
                throw new InvalidOperationException("Observation lost identity or capacity without stopping.");
            }
            catch (IOException) when (stopped.IsSet && writer.SafetyStopped)
            {
            }
            try
            {
                writer.BeforeWrite(1);
                throw new InvalidOperationException("Stopped producer reopened.");
            }
            catch (IOException)
            {
            }
        }
        stopped.Reset();
        using (var watch = new FunctionalWatchdog(TimeSpan.FromSeconds(30),
            () => TimeSpan.FromSeconds(Interlocked.Read(ref seconds)), fallback.Set))
        {
            var writer = new BoundedWriter(BoundedVolume.Plan(sample));
            writer.Start(1L << 30, watch, stopped.Set);
            Interlocked.Add(ref seconds, 4);
            if (!stopped.Wait(3000) || !writer.SafetyStopped)
            {
                throw new IOException("Missing observation did not stop the writer independently.");
            }
        }
        stopped.Reset();
        var interrupted = new BoundedWriter(BoundedVolume.Plan(sample));
        using (var watch = new FunctionalWatchdog(TimeSpan.FromSeconds(30), () => TimeSpan.Zero, fallback.Set))
        {
            interrupted.Start(1L << 30, watch, stopped.Set);
            var other = new BoundedWriter(BoundedVolume.Plan(new ReplayVolumeCapacity("other", 4096, exact)));
            try
            {
                other.Start(1L << 30, watch, fallback.Set);
                throw new InvalidOperationException("Second writer replaced the first stop callback.");
            }
            catch (IOException)
            {
            }
        }
        if (!stopped.IsSet)
        {
            throw new IOException("Disposal left an idle producer running.");
        }
        try
        {
            interrupted.BeforeWrite(1);
            throw new InvalidOperationException("Writer survived disposal of its supervisor.");
        }
        catch (IOException) when (stopped.IsSet)
        {
        }
        using var release = new ManualResetEventSlim();
        using var shutdownReturned = new ManualResetEventSlim();
        fallback.Reset();
        try
        {
            using (var watch = new FunctionalWatchdog(TimeSpan.FromSeconds(30), () => TimeSpan.Zero,
                fallback.Set, TimeSpan.FromMilliseconds(100)))
            {
                var blocked = new BoundedWriter(BoundedVolume.Plan(sample));
                blocked.Start(1L << 30, watch, () =>
                {
                    release.Wait(5000);
                    shutdownReturned.Set();
                });
            }
            if (!fallback.IsSet || shutdownReturned.IsSet)
            {
                throw new IOException("Disposal failed to bound a blocked producer shutdown.");
            }
            using var next = new FunctionalWatchdog(TimeSpan.FromSeconds(30), () => TimeSpan.Zero, fallback.Set);
            try
            {
                new BoundedWriter(BoundedVolume.Plan(sample)).Start(1L << 30, next, stopped.Set);
                throw new InvalidOperationException("Blocked shutdown released its volume prematurely.");
            }
            catch (IOException)
            {
            }
        }
        finally
        {
            release.Set();
            if (!shutdownReturned.Wait(3000))
            {
                throw new IOException("Blocked shutdown fixture did not return.");
            }
        }
        string output = Path.GetFullPath(Path.Combine(root, "preview"));
        using (var audio = new StringWriter())
        {
            var console = Console.Out;
            try
            {
                Console.SetOut(audio);
                if (WorkerChecks.Main(["--bounded-recording-plan", output, "audio-save"]) != 0 || Path.Exists(output))
                {
                    throw new IOException("Expected an offline audio-save preview.");
                }
            }
            finally
            {
                Console.SetOut(console);
            }
            using var preview = JsonDocument.Parse(audio.ToString());
            var scenario = preview.RootElement;
            if (!scenario.GetProperty("Audio").GetBoolean() || scenario.GetProperty("RunArguments")[2].GetString() != "audio-save"
                || scenario.GetProperty("Mode").GetString() != "Background"
                || !scenario.GetProperty("Prerequisites").GetString()!.Contains("busy or unknown", StringComparison.Ordinal)
                || !scenario.GetProperty("Effects").GetString()!.Contains("audible", StringComparison.Ordinal))
            {
                throw new IOException("Missing system audio or playback notice.");
            }
        }
        string[] args = ["--bounded-recording-plan", output, "active-save"];
        foreach (var invalid in new string[][]
        {
            [output, "--bounded-recording-plan", "active-save"],
            ["--window-measure", "--bounded-recording-plan", "close"],
            ["--window-measure-plan", "--assess-calibration", "close"],
            ["--assess-calibration", "qualification", root, output, "monitor", "1", "mixed", "--window-minimize-plan"],
            ["--assess-calibration", "qualification", root, output, "monitor", "1", "mixed", "--bounded-recording-plan"],
            ["--bounded-recording-plan", output, "production"],
            ["--bounded-recording-plan", output, "active-save", "--microphone"],
            ["--bounded-recording-plan", output, "audio-save", "--microphone"],
            ["--bounded-recording-run", output, "audio-save"],
            ["--bounded-recording-run", output, "active-save"],
            ["--bounded-recording-run", output, "active-save", "--reviewed-turn", "unverified", "--notice-given"],
            ["--bounded-recording-plan", Path.GetFullPath("."), "active-save"],
            ["--bounded-recording-plan", root, "active-save"],
            ["--bounded-recording-plan", output + ":stream", "active-save"],
            ["--bounded-recording-plan", output + ".", "active-save"]
        })
        {
            if (WorkerChecks.Main(invalid) != 2)
            {
                throw new IOException("Unsupported scenario or unsafe private root accepted.");
            }
        }
        using var buffer = new StringWriter();
        var original = Console.Out;
        try
        {
            Console.SetOut(buffer);
            if (WorkerChecks.Main(args) != 0 || Path.Exists(output))
            {
                throw new IOException("Preview must not acquire or create the profile.");
            }
        }
        finally
        {
            Console.SetOut(original);
        }
        using var result = JsonDocument.Parse(buffer.ToString());
        var plan = result.RootElement;
        if (plan.GetProperty("ForegroundRequired").GetBoolean()
            || plan.GetProperty("FixtureHost").GetString() == Environment.ProcessPath
            || plan.GetProperty("FixtureHostSha256").GetString()?.Length != 64
            || plan.GetProperty("RunArguments").GetArrayLength() != 6)
        {
            throw new IOException("Missing reviewed background run contract.");
        }
        WindowInterruptionChecks.Preview(output, plan);
        var volume = plan.GetProperty("Volumes")[0];
        var reservation = plan.GetProperty("ReservationPlan")[0];
        if (reservation.GetProperty("budget").GetInt64() != volume.GetProperty("CommitmentBytes").GetInt64()
            || reservation.GetProperty("parent").GetString() != Path.GetDirectoryName(output))
        {
            throw new IOException("Shared ledger plan failed to cover the isolated tree.");
        }
        if (volume.GetProperty("CommitmentBytes").GetInt64() <= volume.GetProperty("StopBytes").GetInt64()
            || volume.GetProperty("MinimumFreeBytes").GetInt64() < 100L << 30
            || volume.GetProperty("Allocations").GetArrayLength() != 9)
        {
            throw new IOException("Missing per-volume reservation or shutdown margin.");
        }
        if (plan.GetProperty("CanStart").GetBoolean() || plan.GetProperty("Refusals").GetArrayLength() == 0
            || plan.GetProperty("ProductionAdmission").GetBoolean() || plan.GetProperty("IssuesCalibration").GetBoolean())
        {
            throw new IOException("A preview cannot authorize recording or issue calibration.");
        }
    }

    static void CheckDesktopEvidence(string directory)
    {
        Directory.CreateDirectory(directory);
        using (var commands = new DesktopCommands(directory))
        {
            if (commands.Save || commands.Close)
            {
                throw new IOException("Spurious Desktop command.");
            }
            File.Create(Path.Combine(directory, "save")).Dispose();
            File.Create(Path.Combine(directory, "close")).Dispose();
            if (!SpinWait.SpinUntil(() => commands.Save && commands.Close, 2000))
            {
                throw new IOException("Desktop commands not observed.");
            }
        }
        int caller = Environment.CurrentManagedThreadId;
        using var release = new ManualResetEventSlim();
        var observed = new List<string>();
        var writer = new DesktopEvidence();
        writer.Enqueue(() =>
        {
            if (Environment.CurrentManagedThreadId == caller || !release.Wait(2000))
            {
                throw new IOException("Desktop evidence blocked the caller.");
            }
            observed.Add("ready");
        });
        writer.Enqueue(() => observed.Add("saved"));
        release.Set();
        writer.DrainAsync().GetAwaiter().GetResult();
        if (!observed.SequenceEqual(["ready", "saved"]))
        {
            throw new IOException("Desktop closure lost or reordered evidence.");
        }
        var failed = new DesktopEvidence();
        failed.Enqueue(() => throw new IOException("receipt failed"));
        if (!SpinWait.SpinUntil(() => failed.Faulted, 2000))
        {
            throw new IOException("Missing controlled receipt failure.");
        }
        try
        {
            failed.Check(true, directory);
            throw new IOException("Desktop focus violation ignored.");
        }
        catch (IOException error) when (error.Message == "Private Desktop took focus.")
        {
            // Focus must take precedence even with a faulted receipt.
        }
        try
        {
            failed.DrainAsync().GetAwaiter().GetResult();
            throw new IOException("Desktop closure ignored a failed write.");
        }
        catch (IOException error) when (error.Message == "receipt failed")
        {
            if (!File.Exists(Path.Combine(directory, "focus-violation")))
            {
                throw new IOException("Receipt failure concealed a focus violation.");
            }
        }
    }

    static void CheckSegments(string root)
    {
        var path = Path.Combine(root, "chunk-000000000.ts");
        long remaining = 188;
        using var segments = new SegmentPipes(root, bytes =>
        {
            if (Interlocked.Add(ref remaining, -bytes) < 0)
            {
                throw new IOException("Over budget.");
            }
        });
        var manifest = new ReplayManifestStream(root, ".ts", 32,
            beforePublish: index => segments.Finish(index, Environment.ProcessId));
        for (int i = 0; i < 2; i++)
        {
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", segments.Name(i),
                System.IO.Pipes.PipeDirection.Out);
            client.Connect(1000);
            client.Write(new byte[188]);
            client.Dispose();
            try
            {
                manifest.Accept($"chunk-{i:D9}.ts,{i}.0,{i + 1}.0");
                manifest.CheckHealthy();
                if (i != 0 || new FileInfo(path).Length != 188)
                {
                    throw new InvalidOperationException("Manifest advanced without a bounded, closed segment.");
                }
            }
            catch (IOException) when (i == 1 && !Path.Exists(Path.Combine(root, "chunk-000000001.ts")))
            {
            }
        }
        if (File.ReadAllLines(Path.Combine(root, "segments.csv")).Length != 1)
        {
            throw new IOException("Uncharged file entered completed history.");
        }
    }
}
