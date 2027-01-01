#nullable enable
using System.Diagnostics;
using System.Text.Json;
using GeneratedSource = F10Recorder.ReplayAudioTrackChecks.GeneratedSource;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static GeneratedSource LayoutHistory(string input, string cache, string output, string layout, Action? gate,
        CancellationToken token, string[]? expectedHashes = null)
    {
        Require(input.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase), "Expected generated fixture under artifacts.");
        string session = Path.Combine(cache, "session-" + layout);
        TrustedStorage.CreatePrivateDirectory(session);
        var rows = new List<string>();
        long total = 0;
        for (int i = 0; i < 11; i++)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(input, $"{i:D6}.ts");
            string name = $"chunk-{i:D9}.ts";
            using var source = expectedHashes == null
                ? File.OpenRead(path) : TrialCopies.OpenFixture(path, expectedHashes[i], 8000000 - total);
            Require(source.Length > 0 && (total += source.Length) <= 8000000, "Generated history exceeds limit.");
            string retained = Path.Combine(session, name);
            using (var copy = new FileStream(retained, FileMode.CreateNew, FileAccess.Write))
            {
                source.CopyTo(copy);
            }
            TrustedStorage.ValidateFile(retained);
            rows.Add($"{name},{i},{i + 1}");
        }
        string manifest = Path.Combine(session, "segments.csv");
        File.WriteAllLines(manifest, rows);
        var info = new ReplaySessionInfo(session, manifest, 10, 20, 60, "h264_nvenc", ".ts", false, true)
        {
            TrackLayout = layout == "separate" ? AudioTrackLayout.Separate : AudioTrackLayout.Mixed
        };
        return new(info, output, null, false, gate);
    }

    static void MaintainLayout(ReplayCache cache, ReplaySessionId id, Func<bool> closing,
        TaskCompletionSource<Guid> ready, CancellationToken token)
    {
        while (!closing() && !token.IsCancellationRequested)
        {
            if (!ready.Task.IsCompleted)
            {
                cache.Maintain(id);
                if (cache.CompletedHistoryStatusForChecks(id) is { PreparedSources: 11, Parsing: false })
                {
                    ready.TrySetResult(id.Value);
                }
            }
            Thread.Sleep(10);
        }
    }

    static WorkerReply SubmitLayoutSave(Func<WorkerRequest, WorkerReply> call, WorkerStatus status, Guid session)
    {
        var ack = call(new()
        {
            Command = "save",
            AfterEvent = status.Sequence
        });
        Require(ack.ReplayAccepted == true && ack.ReplaySessionId == session && ack.ReplayRequestId != null &&
            ack.ReplayRequestStart == 1 && ack.ReplayRequestEnd == 11, "Unexpected Save: " + ack.ReplayRejection);
        return ack;
    }

    static WorkerEvent WaitForLayoutSave(Func<WorkerRequest, WorkerReply> call, WorkerStatus status,
        WorkerReply ack, CancellationToken token)
    {
        WorkerEvent? saved = null;
        WaitSwitch(() =>
        {
            saved = call(new()
            {
                AfterEvent = status.Sequence
            }).Status.Events.SingleOrDefault(e =>
                e.Kind == "saved" && e.ReplayRequestId == ack.ReplayRequestId);
            return saved != null;
        }, token);
        Require(saved != null, "Missing Saved event.");
        CheckSaved(ack, saved, Stopwatch.GetTimestamp(), status.Sequence);
        return saved;
    }

    // Keep the worker path separate from attended calibration. Only this
    // closed source supplies demand, and it can never start acquisition.
    internal static int CheckRecoverySave(string prepared, string expected, string root, string layout)
    {
        Require(expected.Length == 64 && expected.All(char.IsAsciiHexDigitUpper), "Expected scored MP4 SHA-256.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        string score = Path.Combine(prepared, "score.json");
        Require(prepared.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase), "Expected prepared data under artifacts.");
        using var scoreLease = File.OpenRead(score);
        Require(scoreLease.Length is > 0 and <= 131072, "Expected bounded score.");
        using var report = JsonDocument.Parse(scoreLease);
        var hashes = report.RootElement.GetProperty("chunks").Deserialize<string[]>() ?? [];
        Require(hashes.Length == 11 && report.RootElement.GetProperty("layout").GetString() == layout,
            "Expected scored chunks for this layout.");
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        string Private(string name)
        {
            string path = Path.Combine(root, name);
            TrustedStorage.CreatePrivateDirectory(path);
            return path;
        }
        string data = Private("profile"), output = Private("published");
        ProfileOwnership.RootDirectory = Private("authority");
        MediaDependency.RootDirectory = Private("media");
        CaptureSession.StartingForChecks = _ => throw new IOException("Closed replay forbids acquisition.");
        string startup = ProfileCorrectionChecks.StartupFingerprint();
        var settings = new Settings
        {
            SystemAudio = true,
            PlaybackEndpointId = "opaque-A",
            PlaybackEndpointName = "Generated",
            AudioTracks = layout,
            ReplayMinutes = 1,
            OutputDirectory = output,
            ScreenshotDirectory = Private("pictures"),
            BitrateMbps = 20,
            FramesPerSecond = 60,
            VideoCodec = "h264_nvenc"
        };
        RecordingProfile.Load(data).Commit(settings, false, false, false);
        using var source = LayoutHistory(Path.Combine(prepared, "chunks"), Private(Path.Combine("profile", "buffer")),
            output, layout, null, deadline.Token, hashes);
        deadline.Token.ThrowIfCancellationRequested();
        var volume = ReplayStorage.ObserveCapacity(root);
        var key = ReplayPlaybackKey.From(settings);
        string scope = ReplayReferenceModel.Hash(new
        {
            volume.Volume,
            key,
            Closed = true
        });
        var headroom = new ReplayCaptureHeadroom(scope, volume.Volume, volume.AllocationUnit, 65536, 32768,
            ReplayCapacityPolicy.CoverageMilliseconds);
        var model = new ReplayReferenceModel("closed-only", scope, volume.Volume, volume.AllocationUnit,
            0, 0, [], headroom, 1)
        {
            Training = new(root, key, scope)
        };
        var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(data),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes),
            catalog: () => new(model, null),
            applicable: (_, path) => ReplayStorage.ObserveCapacity(path).Volume == volume.Volume);
        var ready = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;
        var closed = new ClosedReplayCheck(storage, () => Interlocked.Increment(ref starts) == 1 ? source : null,
            (cache, id, closing) => MaintainLayout(cache, id, closing, ready, deadline.Token));
        var trace = new List<object>();
        string published = "";
        RunSwitchWorker(data, closed, deadline.Token, trace, call =>
        {
            Guid session = ready.Task.WaitAsync(TimeSpan.FromSeconds(12), deadline.Token).GetAwaiter().GetResult();
            var status = call(new()).Status;
            CheckSwitchState(status, data, settings, true, false);
            Require(status.Config.AudioTracks == layout && !status.SaveRegistered, "Unexpected layout or shortcut.");
            var ack = SubmitLayoutSave(call, status, session);
            var saved = WaitForLayoutSave(call, status, ack, deadline.Token);
            published = saved.Message;
            trace.Add(new
            {
                session,
                ack.ReplayRequestId,
                ack.ReplayRequestStart,
                ack.ReplayRequestEnd,
                source.Pipeline
            });
        });
        string ledgerFile = Path.Combine(ProfileOwnership.RootDirectory, "replay-volume-reservations.json");
        using var ledger = JsonDocument.Parse(File.ReadAllBytes(ledgerFile));
        Require(starts == 1 && source.Released && source.OutputProducerStopped && source.Pipeline != null &&
            ledger.RootElement.GetProperty("Owners").GetArrayLength() == 0 &&
            ProfileCorrectionChecks.StartupFingerprint() == startup, "Worker cleanup incomplete.");
        Require(CheckPublishedFile(output, published).Digest == expected, "Worker Save changed the scored MP4.");
        Write(Path.Combine(root, "worker.json"), new
        {
            layout,
            published,
            sha256 = expected,
            trace,
            capture = false,
            syntheticHistory = true,
            activated = false
        });
        Console.WriteLine($"Passed {layout} worker Save and byte comparison with the scored replay.");
        return 0;
    }

    static int CheckLayoutSaves(string fixtures, StereoPlan plan, string sha, string root, string data,
        PlaybackCatalog receipts, Settings settings, string startup, CancellationToken token)
    {
        var separate = receipts.Key;
        var mixed = separate with
        {
            TrackLayout = AudioTrackLayout.Mixed
        };
        string controlled = Path.Combine(root, "controlled-mixed");
        TrustedStorage.CreatePrivateDirectory(controlled);
        var fixture = ReplayCalibrationCatalogChecks.PlaybackFixture(root, mixed, plan.Schedule.DisplayOutput);
        Write(Path.Combine(controlled, mixed.FileName), fixture);
        Require(ReplayCalibrationCatalog.LoadPlaybackFrom(controlled, mixed).Model == null,
            "Synthetic model must not qualify this machine.");
        var host = ReplayCalibrationCatalogChecks.ControlledHost;
        ReplayCalibrationAvailability Read(ReplayPlaybackKey key) => key == mixed
            ? ReplayCalibrationCatalog.LoadPlaybackFrom(controlled, mixed, host) : receipts.Read(key);
        var guard = new ReplayStorageCoordinator(new ReplayStorageStopLatch(data),
            new ReplayVolumeReservations(ProfileOwnership.RootDirectory, ReplayStorageSafety.MinimumBytes),
            playbackCatalog: Read, applicable: (model, path) => ReplayCalibrationCatalog.IsApplicableToDestination(
                model, path, model.Playback?.Key == mixed ? host : null));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var first = LayoutHistory(Path.Combine(fixtures, "ts-separate"), receipts.Cache, receipts.Output,
            "separate", () =>
        {
            entered.Set();
            Require(release.Wait(TimeSpan.FromSeconds(15), token), "Pending layout check timed out.");
        }, token);
        using var second = LayoutHistory(Path.Combine(fixtures, "ts-mixed"), receipts.Cache, receipts.Output,
            "mixed", null, token);
        var ready = new[] { new TaskCompletionSource<Guid>(), new TaskCompletionSource<Guid>() };
        int starts = 0;
        var closed = new ClosedReplayCheck(guard, () => Interlocked.Increment(ref starts) switch
            {
                1 => first,
                2 => second,
                _ => null
            }, (cache, id, closing) => MaintainLayout(cache, id, closing, ready[starts - 1], token));
        var trace = new List<object>();
        var files = new List<string>();
        RunSwitchWorker(data, closed, token, trace, call =>
        {
            void Layout(WorkerStatus status, string layout)
            {
                CheckSwitchState(status, data, settings, true, false);
                Require(status.Config.AudioTracks == layout && RecordingProfile.Load(data).Settings.AudioTracks == layout
                    && status.Config.MicrophoneMode == "disabled", "Wrong persisted or applied layout.");
            }
            void Save(int index, GeneratedSource source, string layout)
            {
                Guid session = ready[index].Task.WaitAsync(TimeSpan.FromSeconds(12), token).GetAwaiter().GetResult();
                var status = call(new()).Status;
                Layout(status, layout);
                WorkerReply ack;
                try
                {
                    ack = SubmitLayoutSave(call, status, session);
                    if (index == 0)
                    {
                        WaitSwitch(() => entered.IsSet, token);
                        var denied = ApplySwitch(call, true, expectedError: "Wait for accepted replays", layout: "mixed");
                        Layout(denied, layout);
                        Require(denied.EngineCapabilityContext == status.EngineCapabilityContext && denied.Saving
                            && denied.ReplayRequests.Any(r => r.RequestId == ack.ReplayRequestId) && !first.Released,
                            "Rejected Apply disturbed the active Save.");
                        trace.Add(new
                        {
                            denied.CompletedApply,
                            protectedRequest = ack.ReplayRequestId
                        });
                    }
                }
                finally
                {
                    if (index == 0)
                    {
                        release.Set();
                    }
                }
                var done = WaitForLayoutSave(call, status, ack, token);
                Require(source.Pipeline != null && File.Exists(done.Message) && !files.Contains(done.Message)
                    && Path.GetExtension(done.Message) == ".mp4" && !done.Message.EndsWith(".partial.mp4")
                    && Directory.EnumerateFiles(receipts.Output, "*", SearchOption.AllDirectories)
                        .ToHashSet().SetEquals(files.Append(done.Message)), "Unexpected published files.");
                files.Add(done.Message);
                trace.Add(new
                {
                    layout,
                    session,
                    ack.ReplayRequestId,
                    done.Message,
                    hash = HashFile(done.Message),
                    source.Pipeline
                });
            }
            Save(0, first, "separate");
            string original = HashFile(files[0]);
            var old = call(new()).Status;
            var applied = ApplySwitch(call, true, layout: "mixed");
            Layout(applied, "mixed");
            Require(first.Released && old.EngineCapabilityContext != applied.EngineCapabilityContext,
                "Apply must retire the original session.");
            Save(1, second, "mixed");
            Require(ready[0].Task.Result != ready[1].Task.Result && HashFile(files[0]) == original,
                "Replacement changed the first Save or reused its session.");
        });
        receipts.Validate();
        using var ledger = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(ProfileOwnership.RootDirectory, "replay-volume-reservations.json")));
        Require(starts == 2 && second.Released && first.OutputProducerStopped && second.OutputProducerStopped
            && ledger.RootElement.GetProperty("Owners").GetArrayLength() == 0
            && ProfileCorrectionChecks.StartupFingerprint() == startup, "Worker cleanup incomplete.");
        Write(Path.Combine(root, "layouts.json"), new
        {
            sha,
            receipts.Request.AudioHash,
            trace,
            files,
            plan.Schedule.Exporter,
            helper = HashFile(typeof(ReplayCalibrationRun).Assembly.Location),
            syntheticHistory = true,
            controlledMixedStorage = true,
            syntheticOutputDemand = true,
            capture = false,
            activated = false
        });
        Console.WriteLine("Passed two worker Saves across layout replacement. Independent decode required.");
        return 0;
    }
}
