#nullable enable
using System.Diagnostics;
using System.Text.Json;
using GeneratedSource = F10Recorder.ReplayAudioTrackChecks.GeneratedSource;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static GeneratedSource LayoutHistory(string fixtures, string cache, string output, string layout, Action? gate)
    {
        string input = Path.Combine(fixtures, "ts-" + layout);
        Require(input.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase), "Expected generated fixture under artifacts.");
        string session = Path.Combine(cache, "session-" + layout);
        TrustedStorage.CreatePrivateDirectory(session);
        var rows = new List<string>();
        long total = 0;
        for (int i = 0; i < 11; i++)
        {
            string path = Path.Combine(input, $"{i:D6}.ts");
            string name = $"chunk-{i:D9}.ts";
            using var source = File.OpenRead(path);
            Require(source.Length > 0 && (total += source.Length) <= 8000000, "Generated history exceeds limit.");
            using var copy = new FileStream(Path.Combine(session, name), FileMode.CreateNew, FileAccess.Write);
            source.CopyTo(copy);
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
        using var first = LayoutHistory(fixtures, receipts.Cache, receipts.Output, "separate", () =>
        {
            entered.Set();
            Require(release.Wait(TimeSpan.FromSeconds(15), token), "Pending layout check timed out.");
        });
        using var second = LayoutHistory(fixtures, receipts.Cache, receipts.Output, "mixed", null);
        var ready = new[] { new TaskCompletionSource<Guid>(), new TaskCompletionSource<Guid>() };
        int starts = 0;
        var closed = new ClosedReplayCheck(guard, () => Interlocked.Increment(ref starts) switch
            {
                1 => first,
                2 => second,
                _ => null
            }, (cache, id, closing) =>
        {
            int index = starts - 1;
            while (!closing() && !token.IsCancellationRequested)
            {
                if (!ready[index].Task.IsCompleted)
                {
                    cache.Maintain(id);
                    if (cache.CompletedHistoryStatusForChecks(id) is { PreparedSources: 11, Parsing: false })
                        ready[index].TrySetResult(id.Value);
                }
                Thread.Sleep(10);
            }
        });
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
                    ack = call(new()
                    {
                        Command = "save",
                        AfterEvent = status.Sequence
                    });
                    Require(ack.ReplayAccepted == true && ack.ReplaySessionId == session && ack.ReplayRequestId != null
                        && ack.ReplayRequestStart == 1 && ack.ReplayRequestEnd == 11, "Unexpected Save: " + ack.ReplayRejection);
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
                finally { if (index == 0) release.Set(); }
                WorkerEvent? done = null;
                WaitSwitch(() =>
                {
                    done = call(new()
                    {
                        AfterEvent = status.Sequence
                    }).Status.Events.SingleOrDefault(e =>
                        e.Kind == "saved" && e.ReplayRequestId == ack.ReplayRequestId);
                    return done != null;
                }, token);
                Require(done != null, "Missing Saved event.");
                CheckSaved(ack, done, Stopwatch.GetTimestamp(), status.Sequence);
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
