using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

// Only the helper can supply a private catalog and closed sources. All check
// modes veto capture. The single-take command needs a separate bound preflight.
internal static partial class ReplayCalibrationRun
{
    internal static int PlaybackSwitchCommand(string[] args) => PlaybackSwitchCommand(args, null);

    // A staged, same-assembly test owner can reuse the validated private
    // profile. The ordinary commands and the prelaunch veto never supply it.
    delegate int RecoveryOwner(StereoPlan plan, string sha, string digest, string root, string data,
        Settings settings, string startup, Func<ReplayPlaybackKey, ReplayCalibrationAvailability> read, CancellationToken token);

    static int PlaybackSwitchCommand(string[] args, RecoveryOwner recoveryOwner, bool microphoneTake = false)
    {
        if (recoveryOwner != null && PlaybackRequest.Parse(args, true) == null)
        {
            return 2;
        }
        if (args is ["--playback-switch-recovery-controls", var controlsRoot])
        {
            return CheckRecoveryCatalog(Path.GetFullPath(controlsRoot));
        }
        if (args is ["--playback-switch-cover-plan"])
        {
            Console.WriteLine("--playback-switch-cover-controls <fresh-folder>. Offline focus and display checks " +
                "including both idle schedules with simulated queries, flushes and pauses. No window or devices. Allow 1 MB.");
            Console.WriteLine("--playback-switch-cover-idle-check <fresh-folder> original|probes --display-once. " +
                "One primary display check with four dark setup frames, black, five flashes and their clears. " +
                "5.5 s to first flash, 26.4 s black before the fifth. Probes redraw black 500 ms before both groups. " +
                "Click if prompted within 8 s. Escape or stop.request stops. Allow 45 s and 1 MB per schedule. " +
                "No worker, audio, recording, event session or retry.");
            Console.WriteLine("--playback-switch-cover-check <fresh-folder>. Display only. Covers the primary monitor " +
                "in black, may prompt for a focused click within eight seconds, verifies four small visual markers and exits. " +
                "Escape stops. No worker, playback, audio observation or recording. Allow 12 seconds and 1 MB.");
            Console.WriteLine("--playback-switch-cover-gap-check <fresh-folder>. Same display-only effects, " +
                "plus 26.4 seconds of black before marker 21. Allow 40 seconds and 1 MB. Escape stops.");
            Console.WriteLine("--playback-switch-cover-warmup-check <fresh-folder>. Display only. Same focus prompt " +
                "and four markers, with four dark setup frames before black. One second from the first setup submission " +
                "to confirm black. Escape stops. No audio, recording or worker. Allow 12 seconds and 1 MB.");
            Console.WriteLine("--playback-switch-cover-event-check <fresh-folder> <pinned-PresentMon> --observe-display-once. " +
                "Separately authorized warm-up check with a 16 s graphics ETW session. Same focus and Escape controls. " +
                "Allow 23 seconds total and 2 MB. No audio, worker, recording or automatic retry.");
            return 0;
        }
        if (args is ["--playback-switch-cover-idle-check", var idleRoot, var mode, "--display-once"]
            && mode is "original" or "probes")
        {
            return CheckIdleCover(Path.GetFullPath(idleRoot), mode == "probes");
        }
        if (args is ["--playback-switch-cover-event-check", var eventRoot, var tool, "--observe-display-once"])
        {
            return ComparePlaybackEvents(Path.GetFullPath(eventRoot), Path.GetFullPath(tool));
        }
        if (args is ["--playback-switch-cover-check", var coverRoot])
        {
            return CheckPlaybackCover(Path.GetFullPath(coverRoot), includeGap: false);
        }
        if (args is ["--playback-switch-cover-gap-check", var gapRoot])
        {
            return CheckPlaybackCover(Path.GetFullPath(gapRoot), includeGap: true);
        }
        if (args is ["--playback-switch-cover-warmup-check", var warmupRoot])
        {
            return CheckPlaybackCover(Path.GetFullPath(warmupRoot), includeGap: false, warmup: true);
        }
        if (args is ["--playback-switch-cover-controls", var controlRoot])
        {
            return CheckCoverGate(Path.GetFullPath(controlRoot));
        }
        if (args is ["--playback-switch-controller-plan"])
        {
            Console.WriteLine("--playback-switch-controller <stereo.json> <plan-SHA256> <named-receipt-SHA256> " +
                "<video-receipt> <video-receipt-SHA256> <fresh-folder> <generated-history> <history-digest> " +
                "<simulation.json> <simulation-SHA256>. Offline only. One closed worker Save with retained synthetic " +
                "segments and private storage receipts. Reads endpoint format and startup metadata. Hidden message " +
                "window, current-user pipe, temporary Ctrl+Alt+Shift+F4-F6 and offline media processing. " +
                "No capture, sound, presentation or account changes. Allow 600 MB and 90 s plus 30 s shutdown.");
            Console.WriteLine("--playback-switch-controller-preflight uses the same arguments without history or history digest. " +
                "It verifies both named endpoints and stops at the launch veto without opening the display cover. " +
                "The single take requires verified recording scope, playback permission and one matching preflight. " +
                "After focus (click if prompted), four dark frames and black must pass the shared one-second startup check " +
                "before the worker starts. The take includes primary desktop capture, playback and observation of both " +
                "named mixes. One minute, one Save. Allow 8 GB, 90 s to request, 60 s to outcome, 30 s shutdown.");
            Console.WriteLine("--playback-switch-black-probe-preflight and --playback-switch-black-probe-take " +
                "use the ordinary preflight and take arguments and limits. Separate matching receipt required. " +
                "Only the acknowledged take redraws black 500 ms before each group. No retry.");
            return 0;
        }
        ControllerInputs inputs = null;
        var take = TakeRequest.Parse(args);
        if (take != null)
        {
            args = ["--playback-switch-check", .. args[1..7]];
        }
        if (args is ["--playback-switch-controller", _, _, _, _, _, _, var history, var digest, var simulation, var hash])
        {
            inputs = new(Path.GetFullPath(history), digest, Path.GetFullPath(simulation), hash);
            args = ["--playback-switch-check", .. args[1..7]];
        }
        if (args is ["--playback-switch-plan"])
        {
            Console.WriteLine("--playback-switch-check <stereo.json> <plan-SHA256> <named-receipt-SHA256> " +
                "<video-receipt> <video-receipt-SHA256> <fresh-folder>. Two measured one-minute receipts, " +
                "private current-user worker pipe and profile, hidden window, temporary Ctrl+Alt+Shift+F4-F6. " +
                "Reads endpoint metadata and startup state. Hashes the engine without running it. " +
                "The switch check uses closed inputs. --playback-switch-prelaunch takes the same arguments " +
                "and checks one named worker startup, aborting before process launch and loopback start. " +
                "--playback-switch-recovery-preflight also binds the recovery observer, checks its status pipe, " +
                "session, retention, clock and selected mix under that same veto. No screen sample or cue. " +
                "--playback-switch-recovery-only-preflight <stereo.json> <plan-SHA256> <named-receipt-SHA256> <fresh-folder> " +
                "uses only the selected one-minute receipt under the same veto and limits. " +
                "--playback-switch-separate-preflight <attended.json> <plan-SHA256> <separate-receipt-SHA256> <fresh-folder> " +
                "uses a closed worker source, private storage guard and disabled microphone, no hotkeys or capture. " +
                "--playback-switch-layout-check uses those arguments plus a generated fixture root (ts-separate, ts-mixed). " +
                "Two offline worker Saves, simulated mixed storage and temporary shortcuts during Apply. Allow 80 MB. " +
                "--playback-switch-recovery-controls <fresh-folder> tests synthetic private receipts only. " +
                "No worker or real devices in controls. Allow 5 MB. " +
                "No account install, volume change, playback or live capture. " +
                "Allow 25 MB, 90 seconds plus shutdown.");
            return 0;
        }
        string layouts = null;
        if (args is ["--playback-switch-layout-check", _, _, _, _, var fixtures])
        {
            layouts = Path.GetFullPath(fixtures);
            args = ["--playback-switch-separate-preflight", .. args[1..5]];
        }
        var request = PlaybackRequest.Parse(args, recoveryOwner != null);
        if (request == null)
        {
            return 2;
        }
        var (file, sha, audioHash, folder, video, videoHash) = request;
        string root = Path.GetFullPath(folder);
        bool separate = args[0] == "--playback-switch-separate-preflight";
        var plan = separate ? SeparatePreflightPlan(Path.GetFullPath(file), sha) : ReadStereo(Path.GetFullPath(file), sha);
        var p = plan.Schedule;
        var endpoint = plan.Endpoint;
        var key = p.Key;
        var expectedKey = new ReplayPlaybackKey(1, true, endpoint.Id)
            { TrackLayout = separate ? AudioTrackLayout.Separate : AudioTrackLayout.Mixed };
        Require(!p.CaptureAuthorized && key == expectedKey
            && p.Host == ReplayCalibrationCatalog.HostIdentity && p.Exporter == ReplayReferenceModel.ExporterIdentity
            && p.DisplayOutput == Native.PrimaryOutputIndex() && Native.DisplayBounds(IntPtr.Zero) is { Width: 1920, Height: 1080 }
            && !string.IsNullOrWhiteSpace(endpoint.Id), "Measured host, display, product or profile changed.");
        var named = ReplayCalibrationCatalog.ReadEvidence<NamedPlan>(AdmissionInput(plan.NamedFile, plan.NamedHash, 131072));
        var device = named.Devices.Single(d => d.IdHash == endpoint.IdHash);
        Require(separate ? device with { FileName = key.FileName, Scope = p.Context.Scope(p.Exporter, 1) } == endpoint
            : device == endpoint, "Unexpected endpoint.");
        CheckEndpoint(device, named);
        CheckRehearsalPath(p, root);
        if (!request.NamedOnly)
        {
            CheckRehearsalPath(p with { Root = Path.GetDirectoryName(Path.GetFullPath(video)) }, root);
        }
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        string Private(string name)
        {
            string path = Path.Combine(root, name);
            TrustedStorage.CreatePrivateDirectory(path);
            return path;
        }
        string catalog = Private("catalog"), data = Private("profile"), authority = Private("authority");
        string output = Private("output"), pictures = Private("screenshots");
        string cache = Path.Combine(data, "buffer");
        Directory.CreateDirectory(cache);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(microphoneTake ? 180 : take?.Preflight == null ? 90 : 150));
        var trace = new List<object>();
        var receipts = new PlaybackCatalog(request, key, catalog, null, p.Exporter, p.DisplayOutput, p.Volume,
            p.AllocationUnit, cache, output);
        receipts.Prepare(Path.Combine(p.Root, "private-readback"));
        ReplayCalibrationAvailability Read(ReplayPlaybackKey requested) => receipts.Read(requested);
        ReplayQualificationContext Recipe(ReplayPlaybackKey requested) => receipts.Recipe(requested);
        string other = request.NamedOnly ? key.Endpoint + "-unselected"
            : named.Devices.First(d => d.Id != key.Endpoint && d.Eligible).Id;
        Require(ReplayCalibrationCatalog.LoadPlaybackFrom(catalog, new(1, true, other)).Model == null,
            "Competing endpoint unexpectedly qualified.");
        var settings = new Settings {
            SystemAudio = true, PlaybackEndpointId = endpoint.Id, PlaybackEndpointName = endpoint.Name,
            AudioTracks = separate ? "separate" : "mixed",
            ReplayMinutes = 1, OutputDirectory = output, ScreenshotDirectory = pictures,
            DisplayIndex = -1, CaptureMode = "monitor", BitrateMbps = 20, FramesPerSecond = 60, VideoCodec = "h264_nvenc",
            SaveKey = 115, SaveModifiers = 7, OverlayKey = 116, OverlayModifiers = 7, ScreenshotKey = 117, ScreenshotModifiers = 7
        };
        settings.Validate();
        Require(ReplayCacheLocations.Current(settings, data) == cache, "Expected private buffer.");
        string startup = ProfileCorrectionChecks.StartupFingerprint();
        ProfileOwnership.RootDirectory = authority;
        MediaDependency.RootDirectory = p.EngineRoot;
        Log.DirectoryPath = data;
        CaptureSession.StartingForChecks = _ => throw new IOException("Playback switch test forbids acquisition.");
        using var engine = MediaDependency.OpenVerifiedExecutable(MediaDependency.ResolveExecutable());
        RecordingProfile.Load(data).Commit(settings, false, false, false);
        if (separate)
        {
            return CheckSeparateAdmission(plan, sha, root, data, receipts, settings, startup, deadline.Token, layouts);
        }
        if (recoveryOwner != null)
        {
            return recoveryOwner(plan, sha, audioHash, root, data, settings, startup, Read, deadline.Token);
        }
        if (take != null)
        {
            return RunPlaybackTake(take, plan, sha, audioHash, root, data, settings, startup, Read, deadline.Token);
        }
        if (request.NamedOnly || args[0] is "--playback-switch-prelaunch" or "--playback-switch-recovery-preflight")
        {
            return CheckNamedPrelaunch(plan, sha, audioHash, root, data, receipts, settings, other, startup, deadline.Token,
                request.NamedOnly || args[0] == "--playback-switch-recovery-preflight");
        }

        RecorderRuntime.CaptureArgumentProbe = _ => throw new IOException("Playback switch test forbids capture.");
        if (inputs != null)
        {
            return CheckPlaybackController(inputs, plan, sha, audioHash, root, data, settings, startup, Read, deadline.Token);
        }

        ReplayStorageCoordinator Guard(Func<ReplayPlaybackKey, ReplayCalibrationAvailability> read) =>
            new(new ReplayStorageStopLatch(data, authority),
                new ReplayVolumeReservations(authority, ReplayStorageSafety.MinimumBytes), playbackCatalog: read);

        // Closed worker sessions intentionally skip RequirePlaybackChange.
        // Exercise the real metadata preflight separately in both directions.
        using (var guard = Guard(Read))
        {
            var off = RecordingProfile.Load(data).Settings;
            off.SystemAudio = false;
            foreach (var (from, to) in new[] { (key, off), (s_videoCell, settings) })
            {
                var target = ReplayPlaybackKey.From(to);
                guard.RequireAdmission(cache, output, to);
                guard.RequirePlaybackChange(Recipe(from), to);
                guard.RequireResume(cache, output, target);
                trace.Add(new { preflight = target.FileName, from = from.FileName });
            }
            var unmeasured = RecordingProfile.Load(data).Settings;
            unmeasured.PlaybackEndpointId = other;
            bool rejected = false;
            try { guard.RequirePlaybackChange(Recipe(key), unmeasured); }
            catch (IOException e) when (e.Message.Contains("lacks matching recording storage measurements")) { rejected = true; }
            Require(rejected, "Unmeasured scope passed change preflight.");
            trace.Add(new { rejectedCompetingId = ReplayReferenceModel.Hash(other) });
        }

        string failure = null;
        try
        {
            var sources = new List<SwitchSource>();
            var lookups = new System.Collections.Concurrent.ConcurrentQueue<ReplayPlaybackKey>();
            var fault = new TaskCompletionSource<string>();
            IReplaySessionSource Next()
            {
                try
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    int index;
                    lock (sources) index = sources.Count;
                    Require(index < 3, "Unexpected additional source.");
                    var actual = ReplayPlaybackKey.From(RecordingProfile.Load(data).Settings);
                    Require(actual == (index == 1 ? s_videoCell : key), "Unexpected persisted source.");
                    var source = new SwitchSource(Path.Combine(cache, "switch-" + index), actual,
                        Read(actual), Recipe(actual).Scope(p.Exporter, 1));
                    lock (sources) sources.Add(source);
                    return source;
                }
                catch (Exception e) { fault.TrySetResult(e.ToString()); return null; }
            }
            SwitchSource Current(int count, ReplayPlaybackKey expected)
            {
                WaitSwitch(() => {
                    if (fault.Task.IsCompleted)
                    {
                        throw new IOException(fault.Task.Result);
                    }
                    lock (sources) return sources.Count >= count && sources[^1].Registered.IsSet;
                }, deadline.Token);
                lock (sources)
                {
                    Require(sources.Count == count && sources[^1].Key == expected
                        && sources.Take(count - 1).All(s => s.Released), "Wrong closed session or incomplete retirement.");
                    return sources[^1];
                }
            }
            using var storage = Guard(request => { lookups.Enqueue(request); return Read(request); });
            var closed = new ClosedReplayCheck(storage, Next, (_, _, closing) => {
                lock (sources) sources[^1].Registered.Set();
                while (!closing() && !deadline.IsCancellationRequested)
                {
                    Thread.Sleep(10);
                }
            });
            RunSwitchWorker(data, closed, deadline.Token, trace, call =>
            {
                var first = Current(1, key);
                var initial = call(new()).Status;
                CheckSwitchState(initial, data, settings, true, false);
                CheckPendingSwitchSave(call, data, settings, first, initial, deadline.Token, trace);
                var denied = ApplySwitch(call, true, other, expectedError: "unmeasured");
                CheckSwitchState(denied, data, settings, true, false);
                Require(lookups.Contains(new ReplayPlaybackKey(1, true, other))
                    && denied.EngineCapabilityContext == initial.EngineCapabilityContext && Current(1, key) == first
                    && first.HistoryIntact(), "Rejected Apply disturbed the original session.");
                trace.Add(new { transition = "unmeasured-device-rejected", denied.CompletedApply, historyPreserved = true });
                var disabled = ApplySwitch(call, false);
                CheckSwitchState(disabled, data, settings, false, false);
                Current(2, s_videoCell);
                Require(disabled.EngineCapabilityContext != initial.EngineCapabilityContext, "Audio-off did not replace the engine.");
                trace.Add(new { transition = "off", disabled.CompletedApply, disabled.EngineCapabilityContext,
                    disabled.Config.SystemAudio, retainedId = ReplayReferenceModel.Hash(disabled.Config.PlaybackEndpointId) });
                var enabled = ApplySwitch(call, true);
                CheckSwitchState(enabled, data, settings, true, false);
                Current(3, key);
                Require(enabled.EngineCapabilityContext != disabled.EngineCapabilityContext, "Audio-on did not replace the engine.");
                trace.Add(new { transition = "on", enabled.CompletedApply, enabled.EngineCapabilityContext,
                    enabled.Config.SystemAudio, retainedId = ReplayReferenceModel.Hash(enabled.Config.PlaybackEndpointId) });
            });
            Require(sources.Count == 3 && sources.All(s => s.Released), "Closed sessions did not retire.");
            var observed = lookups.ToArray();
            int offIndex = Array.IndexOf(observed, s_videoCell);
            Require(offIndex > 0 && observed[0] == key && observed[^1] == key,
                "Missing worker-side private catalog transitions.");
            trace.Add(new { workerLookups = observed.Select(k => k.FileName).ToArray() });
            Require(RecordingProfile.Load(data).State.UserStopped, "Quit intent was not persisted.");
            using var reopened = Guard(Read);
            RunSwitchWorker(data, closed with { Storage = reopened }, deadline.Token, trace, call =>
                CheckSwitchState(call(new()).Status, data, settings, true, true));
            Require(sources.Count == 3 && !fault.Task.IsCompleted, "Unexpected closed source attempt.");
            using var ledger = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(authority, "replay-volume-reservations.json")));
            Require(ledger.RootElement.GetProperty("Owners").GetArrayLength() == 0 &&
                !Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Any(), "Leftover claim or output.");
            trace.Add(new { retired = sources.Count, outstandingClaims = 0, persistedStop = true });
            receipts.Validate();
            Require(ProfileCorrectionChecks.StartupFingerprint() == startup, "Startup changed.");
            deadline.Token.ThrowIfCancellationRequested();
        }
        catch (Exception e) { failure = e.ToString(); throw; }
        finally
        {
            Write(Path.Combine(root, "switch.json"), new { sha, audioHash, videoHash, helper = HashFile(typeof(ReplayCalibrationRun).Assembly.Location),
                p.Exporter, p.Host, endpoint.IdHash, startupPreserved = ProfileCorrectionChecks.StartupFingerprint() == startup,
                trace, failure, closedSource = true, capture = false, activated = false });
        }
        Console.WriteLine("Passed combined catalog, metadata preflights, closed worker switch, rejection, pending Save and paused reopen.");
        return 0;
    }
}
