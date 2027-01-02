using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void CheckRehearsalPath(PlaybackPlan plan, string root)
    {
        string reserved = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.Root)) + Path.DirectorySeparatorChar;
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        Require(!target.StartsWith(reserved, StringComparison.OrdinalIgnoreCase),
            "Rehearsal output would occupy the future acquisition directory.");
    }

    internal static int RehearsePlaybackMinute(string planFile, string digest, string source, string sourceDigest, string root)
        => RehearseMinute(ReadPlaybackPlan(planFile, digest), digest, source, sourceDigest, root);

    static int RehearseMinute(PlaybackPlan plan, string digest, string source, string sourceDigest, string root,
        GeneratedSignal generated = null)
    {
        bool dual = plan.Key.TrackLayout == AudioTrackLayout.Separate;
        if (dual)
        {
            RequireGeneratedMinute(plan, generated);
        }
        else
        {
            Require(generated == null, "Generated microphone requires a separate offline minute.");
        }
        long limit = dual ? 64_000_000 : 10_000_000;
        CheckRehearsalPath(plan, root);
        Require(source.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(source).Equals(".mp4", StringComparison.OrdinalIgnoreCase),
            "Use a reviewed synthetic MP4 from artifacts.");
        FreshPlaybackFolder(root);
        var prior = MediaDependency.RootDirectory;
        int children = 0;
        void Check()
        {
            var capacity = ReplayStorage.ObserveCapacity(root);
            Require(capacity.Volume == plan.Volume && capacity.AvailableBytes >= plan.Limits.OutputReserve + limit
                && ReplayStorage.ObserveCapacity(Environment.SystemDirectory).AvailableBytes >= SystemFloor
                && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length) < limit,
                "Synthetic inspection budget or volume changed.");
        }
        void Admit() { Check(); Require(++children <= 3, "Synthetic child limit exceeded."); }
        try
        {
            MediaDependency.RootDirectory = plan.EngineRoot;
            string partial = Path.Combine(root, "minute.partial.mp4"), file = Path.Combine(root, "minute.mp4");
            string pcm = Path.Combine(root, "generated.mka");
            string[] audio = dual
                ? ["-protocol_whitelist", "file", "-f", "matroska", "-i", pcm, "-map", "0:v:0", "-map", "1:a:0", "-map", "1:a:1",
                    "-af", AudioPacketClock.ResamplerFilter, "-c:a", "aac", "-b:a", "192k", "-ar", "48000", "-ac", "2"]
                : ["-map", "0:v:0", "-an"];
            string[] args = ["-n", "-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "file",
                "-stream_loop", "59", "-f", "mov", "-i", source, ..audio, "-c:v", "copy", "-fs", dual ? "8000000" : "2000000", partial];
            // Both inputs must survive an uncertain process exit.
            var inputs = new ReplayExportInputLease();
            var lease = new ReplayDecodeLease(source);
            inputs.Add(lease);
            ReplayDecodeLease signal = null;
            string signalHash = null;
            bool absent = true;
            try
            {
                Require(lease.CheckedIdentity.Length is > 0 and <= 2_000_000 && HashFile(source) == sourceDigest,
                    "Generated input differs from its reviewed digest.");
                if (dual)
                {
                    Check();
                    using (var stream = new FileStream(pcm, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    {
                        WriteDualSignal(root, stream, generated, Check);
                        Require(stream.Length < 48_000_000, "Oversized generated minute.");
                        // Bind the bytes before releasing exclusive ownership.
                        stream.Flush();
                        stream.Position = 0;
                        signalHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
                    }
                    signal = new ReplayDecodeLease(pcm);
                    inputs.Add(signal);
                    RequireGeneratedBytes(pcm, signalHash);
                    Write(Path.Combine(root, "signal.json"), new { plan.Fixture, generated, signal.CheckedIdentity, sha256 = signalHash });
                }
                Write(Path.Combine(root, "remux-arguments.json"), new { digest, sourceDigest, args });
                Admit();
                var remux = ReplayExportProcess.Run(MediaDependency.ExecutablePath, args, root, null,
                    producerStopped: stopped => absent = stopped, timeoutMilliseconds: dual ? 30000 : 15000, inputLease: inputs);
                Write(Path.Combine(root, "remux.json"), SaveProcess(root, "remux", remux));
                Require(remux.Success, "Generated stream copy failed: " + remux.StandardError);
                lease.VerifyUnchanged();
                signal?.VerifyUnchanged();
            }
            finally
            {
                if (absent)
                {
                    inputs.Dispose();
                }
            }
            using var publisher = new ReplayPublicationLease(partial);
            var owner = new ReplayPublicationLease(partial);
            try
            {
                publisher.Publish(file);
                var result = BoundedInspection(plan.Limits, Admit, before => {
                    var retained = owner;
                    owner = null;
                    return CollectPlaybackOutput(root, file, "T01", 60, plan.Key.Audio, publisher.CheckedIdentity,
                        retained, plan.Limits.DecodeSeconds, before, plan.Key.TrackLayout);
                });
                Check();
                Require(children == 3 && result.Playback.Audio == dual && result.Playback.Output == publisher.CheckedIdentity
                    && (!dual || result.Playback.Separate?.Output == publisher.CheckedIdentity)
                    && !Path.Exists(plan.Root), "Incorrect synthetic minute inspection.");
                string outputHash = HashFile(file);
                if (dual)
                {
                    Write(Path.Combine(root, "generated-minute.json"), new {
                        source = "offline-generated", plan.Fixture, plan.Helper, digest, sourceDigest,
                        generated, signalHash, outputHash, publisher.CheckedIdentity, result.Playback.Separate,
                        qualified = false
                    });
                    Check();
                }
                Write(Path.Combine(root, "result.json"), new { digest, sourceDigest, children, frames = 3600, result.Ids,
                    outputHash, result.Process.ElapsedMilliseconds, synthetic = true, qualified = false });
                Console.WriteLine("Passed 3600-frame synthetic minute under the planned " + (dual ? "two-track" : "video-only") + " inspection limits.");
                return 0;
            }
            finally { owner?.Dispose(); }
        }
        finally { MediaDependency.RootDirectory = prior; }
    }

    static void CheckSilentHandoff(string folder, PlaybackPlan plan,
        Action<string, bool> check, Action<string, Action> reject)
    {
        check("mouse movement allowed", SilentFixtureInput.Interruption(0, 0) == null);
        SilentFixtureInput.RequireReleased(_ => 1);
        reject("drag started before registration", () => SilentFixtureInput.RequireReleased(
            control => control == System.Windows.Forms.Keys.LButton ? short.MinValue : (short)0));
        reject("modifier held before registration", () => SilentFixtureInput.RequireReleased(
            control => control == System.Windows.Forms.Keys.Menu ? short.MinValue : (short)0));
        check("keyboard stops", SilentFixtureInput.Interruption(1, 0) != null);
        check("unknown input stops", SilentFixtureInput.Interruption(2, 0) != null);
        foreach (ushort flag in new ushort[] { 1, 2, 4, 8, 16, 32, 64, 128, 256, 512 })
        {
            check("button stops " + flag, SilentFixtureInput.Interruption(0, flag) != null);
            check("button with scroll stops " + flag, SilentFixtureInput.Interruption(0, (ushort)(flag | 0x0400)) != null);
        }
        foreach (ushort flag in new ushort[] { 0x0400, 0x0800, 0x0C00 })
        {
            check("wheel motion allowed " + flag, SilentFixtureInput.Interruption(0, flag) == null);
        }
        foreach (ushort flag in new ushort[] { 0x1000, 0x2800, 0x4000, 0x8000 })
        {
            check("unknown mouse flags stop " + flag, SilentFixtureInput.Interruption(0, flag) != null);
        }
        check("automatic contract distinct", ContractFor(plan, "digest") != ContractFor(plan, "digest", true)
            && ContinuationEffects != AutomaticContinuation);
        reject("manual plan with automatic command", () => RequireVideoMode(true, false));
        reject("automatic plan with manual command", () => RequireVideoMode(false, true));
        RequireSilentFocus(true, true, true);
        reject("changed fixture owner", () => RequireSilentFocus(false, true, true));
        reject("hidden fixture", () => RequireSilentFocus(true, false, true));
        reject("lost fixture focus", () => RequireSilentFocus(true, true, false));
        string stop = Path.Combine(folder, "stop.request");
        File.WriteAllText(stop, "cancel");
        reject("automatic cancellation", () => CheckT01Stop(folder));
        RequireVideoMode(true, true);
        RequireVideoMode(false, false);

        var release = CalibrationForegroundRelease.Create("T01", 123, 456);
        string ready = Path.Combine(folder, "foreground-handoff-ready.json");
        var handoff = new CalibrationPattern.VideoHandoff(automatic: true);
        void Unexpected() => throw new IOException("Unverified silent handoff.");
        void TrySilent() => handoff.TryRelease(folder, "T01", 123, 456, () => true, Unexpected);
        TrySilent();
        Write(ready, new { release, automatic = false, captureStarted = false });
        TrySilent();
        File.WriteAllText(ready, JsonSerializer.Serialize(new { release, automatic = true, captureStarted = true }));
        TrySilent();
        File.WriteAllText(ready, JsonSerializer.Serialize(new { release, automatic = true, captureStarted = false }));
        handoff.TryRelease(folder, "T01", 124, 456, () => true, Unexpected);
        handoff.TryRelease(folder, "T01", 123, 457, () => true, Unexpected);
        handoff.TryRelease(folder, "T02", 123, 456, () => true, Unexpected);
        handoff.TryRelease(folder, "T01", 123, 456, () => false, Unexpected);
        new CalibrationPattern.VideoHandoff().TryRelease(folder, "T01", 123, 456, () => true, Unexpected);
        new CalibrationPattern.VideoHandoff(audio: true, automatic: true)
            .TryRelease(folder, "T01", 123, 456, () => true, Unexpected);
        check("manual, audio, foreign and unready handoffs remain disarmed", !release.IsReleased(folder));
        bool focus = true;
        handoff.TryRelease(folder, "T01", 123, 456, () => focus, () => focus = false);
        check("focus lost during clear prevents automatic release", handoff.Waiting && !release.IsReleased(folder));
        bool repainted = false;
        handoff.TryRelease(folder, "T01", 123, 456, () => true, () => repainted = !release.IsReleased(folder));
        check("automatic silent handoff without click", repainted && !handoff.Waiting && release.IsReleased(folder));
        TrySilent();
    }

    internal static int PlaybackAcquisitionChecks(string folder)
    {
        FreshPlaybackFolder(folder);
        var host = ReplayCalibrationCatalogChecks.ControlledHostFacts;
        var volume = ReplayStorage.ObserveCapacity(folder);
        var plan = PlaybackTemplate(Path.Combine(folder, "rehearsal"), "no-engine", 0, host.Identity, volume, "separate-system");
        var limits = plan.Limits;
        long systemFree = limits.SystemReserve + limits.BuildBytes;
        var cases = new List<string>();
        void Check(string name, bool pass) { Require(pass, name); cases.Add(name); }
        void Reject(string name, Action operation)
        {
            try { operation(); }
            catch (IOException) { cases.Add(name); return; }
            throw new IOException("Unexpected acceptance: " + name);
        }
        void Review(PlaybackPlan proposed) => CheckPlaybackPlan(proposed, plan, limits.RequiredFree, systemFree);
        Review(ReplayCalibrationCatalog.ReadEvidence<PlaybackPlan>(JsonSerializer.SerializeToUtf8Bytes(plan)));
        CheckSilentHandoff(folder, plan, Check, Reject);
        const string Marker = "\n[Parsed_ddagrab_0 @ 000001b012345678] F10 desktop timing: delayed";
        CheckDelayedConfirmation(true, Marker);
        void Invalid(string name, string text) =>
            Reject(name, () => CheckDelayedConfirmation(true, text));
        Invalid("missing-confirmation", "");
        Invalid("legacy-surface", Marker.Replace("delayed", "legacy"));
        Invalid("unavailable-surface", Marker.Replace("delayed", "required delay unavailable"));
        Invalid("duplicate-confirmation", Marker + Marker);
        Invalid("extra-warning", Marker + "\nwarning");
        Invalid("earlier-warning", "warning" + Marker);
        Invalid("truncated-confirmation", Marker[..^1]);
        Invalid("trailing-newline", Marker + "\n");
        Invalid("wrong-filter", Marker.Replace("ddagrab_0", "ddagrab_1"));
        Invalid("invalid-address", Marker.Replace("000001b", "000001z"));
        Reject("hidden-line-or-incomplete-drain", () => CheckDelayedConfirmation(false, Marker));
        if (plan.EngineHash == "c8b8529bb1bd69ec70fcf8e4b96e90e63c941ad1cb8d64d31fd9c861bfe18b0d")
        {
            CheckCaptureClosure(plan, true, true, 0, true, Marker);
            cases.Add("delayed-display-confirmation");
            Reject("silent-delayed-capture", () => CheckCaptureClosure(plan, true, true, 0, false, ""));
            Reject("multiple-diagnostic-lines", () => CheckCaptureClosure(plan, true, true, 0, false, Marker));
            Reject("failed-exit", () => CheckCaptureClosure(plan, true, true, 1, true, Marker));
            Reject("missing-exit", () => CheckCaptureClosure(plan, false, true, 0, true, Marker));
            Reject("producer-still-present", () => CheckCaptureClosure(plan, true, false, 0, true, Marker));
            Reject("other-engine", () => CheckCaptureClosure(plan with { EngineHash = "other" }, true, true, 0, true, Marker));
            Reject("other-profile", () => CheckCaptureClosure(plan with { Key = new(1, true, "device") }, true, true, 0, true, Marker));
            Reject("other-duration", () => CheckCaptureClosure(plan with { Key = new(5, false, "") }, true, true, 0, true, Marker));
            Reject("different-output", () => CheckCaptureClosure(plan with { DisplayOutput = 1 }, true, true, 0, true, Marker));
            Reject("other-revision", () => CheckCaptureClosure(plan with { Revision = "other" }, true, true, 0, true, Marker));
        }
        else
        {
            CheckCaptureClosure(plan, true, true, 0, false, "");
            Reject("unexpected-timing-confirmation", () => CheckCaptureClosure(plan, true, true, 0, true, Marker));
        }
        Reject("unrelated-calibration", () => CheckCaptureClosure(null, true, true, 0, true, Marker));
        Check("continuation-requires-explicit-run-mode",
            ContinuationCommand(["--playback-continuation-run", "invalid", "invalid"]) == 2
            && ContinuationCommand(["--playback-continuation-fixture", folder, "invalid"]) == 2);
        Check("volatile-handoff", CalibrationFixturePublication.IsVolatile("foreground-handoff-ready.json.tmp")
            && CalibrationFixturePublication.IsVolatile(CalibrationForegroundRelease.FileName + ".tmp")
            && CalibrationFixturePublication.IsVolatile(".creator-exit-packet-export-0.json.tmp")
            && !CalibrationFixturePublication.IsVolatile("creator-exit-packet-export-0.json")
            && !CalibrationFixturePublication.IsVolatile("unrelated.json.tmp"));
        var video = new ReplaySessionInfo("<session>", "<manifest>", 60, 20, 60, "h264_nvenc", ".ts", true, false);
        foreach (string heldLabel in s_order.Skip(3))
        {
            double offset = PlaybackTriggerOffset(heldLabel, true);
            Check(heldLabel + "-staging-candidate", ReplaySavePreparation.Candidate(video, new(offset, 60 + offset, 60),
                new Segment { Start = 0, End = 1 }) != null);
        }
        Check("six-pairs-twelve-probes", plan.Labels.SequenceEqual(s_order) && limits.Probes == 12 && limits.Children == 73
            && limits.ValidationChildren == 30 && limits.OfflineSeconds == 2040 && limits.WholeSeconds == 7440
            && limits.AcquisitionSeconds == 180 && limits.FixtureSeconds == 375 && limits.InspectionSeconds == 80);
        Check("video-only-recipes", plan.Context.Arguments.Contains("-an") && plan.ExactExport.Contains("-an")
            && plan.ExactValidation.Contains("-an") && plan.Inspection.Contains("-an") && !plan.Inspection.Contains("-af")
            && !plan.Inventory.Contains("-select_streams") && plan.Context.Endpoint == "" && plan.Context.Channels == 0);
        Reject("capture-authorization-injection", () => Review(plan with { CaptureAuthorized = true }));
        Reject("reserved-output", () => CheckRehearsalPath(plan, plan.Root));
        Reject("reserved-descendant", () => CheckRehearsalPath(plan, Path.Combine(plan.Root, "T01")));
        Reject("different-device", () => Review(plan with { Key = new(1, true, "different") }));
        Reject("wrong-duration", () => Review(plan with { Key = new(5, false, "") }));
        Reject("changed-helper", () => Review(plan with { Helper = "different" }));
        Reject("wrong-host", () => Review(plan with { Host = "different" }));
        Reject("changed-command", () => Review(plan with { Inspection = InspectionArguments("root", "file", 60) }));
        Reject("filtered-probe", () => Review(plan with { Inventory = [.. plan.Inventory, "-select_streams", "v"] }));
        Reject("legacy-child-limit", () => Review(plan with { Limits = limits with { Children = 61 } }));
        Reject("missing-probe-time", () => Review(plan with { Limits = limits with { InspectionSeconds = 60 } }));
        Reject("missing-held-out", () => Review(plan with { Labels = plan.Labels[..^1] }));
        Reject("insufficient-disk", () => CheckPlaybackPlan(plan, plan, limits.RequiredFree - 1, systemFree));
        Reject("system-reserve", () => CheckPlaybackPlan(plan, plan, limits.RequiredFree, systemFree - 1));
        var shared = PlaybackTemplate(plan.Root, "no-engine", 0, host.Identity, volume, volume.Volume);
        Reject("shared-volume-reserve", () => CheckPlaybackPlan(shared, shared, SystemFloor, SystemFloor));
        CheckPlaybackPlan(shared, shared, SystemFloor + limits.BudgetBytes, SystemFloor + limits.BudgetBytes);
        var stopped = new PlaybackSequence(plan, host);
        Reject("stop-before-overrun", () => stopped.Begin("T01", limits.StopBytes, limits.RequiredFree, systemFree, 1, 0, 0, 0, 0));
        Reject("no-retry", () => stopped.Begin("T01", 0, limits.RequiredFree, systemFree, 1, 0, 0, 0, 0));
        Reject("deadline", () => new PlaybackSequence(plan, host).Begin("T01", 0, limits.RequiredFree, systemFree, 1, 0, 0, limits.WholeSeconds - 800, 0));
        Reject("child-ceiling", () => new PlaybackSequence(plan, host).Begin("T01", 0, limits.RequiredFree, systemFree, 8, 0, 0, 0, 0));
        Reject("interrupted-inspection", () => BoundedInspection(limits, () => { }, before => { before(); return 0; }));
        Reject("extra-child", () => BoundedInspection(limits, () => { }, before => { before(); before(); before(); return 0; }));
        var missing = new PlaybackSequence(plan with { Root = Path.Combine(folder, "missing") }, host);
        missing.Begin("T01", 0, limits.RequiredFree, systemFree, 1, 0, 0, 0, 0);
        Reject("no-unreserved-pair", () => missing.InspectPair((_, _) => null, 8));
        string retainedFolder = Path.Combine(folder, "retained-control");
        Directory.CreateDirectory(retainedFolder);
        string part = Path.Combine(retainedFolder, "part.bin"), manifest = Path.Combine(folder, "control-manifest.json");
        File.WriteAllBytes(part, [1]);
        var index = new RetainedManifest("controlled", 0, 0, 0, [new(part, 1, HashFile(part))]);
        Write(manifest, index);
        string reviewed = HashFile(manifest);
        Reject("unreviewed-manifest", () => { using var files = new RetainedFiles(manifest, "different"); });
        using (var files = new RetainedFiles(manifest, reviewed))
        {
            files.PinTree(retainedFolder);
            Check("verified-retained-file", files.Count == 1 && files.Bytes == 1);
        }
        File.WriteAllBytes(part, [2]);
        Reject("same-length-change", () => { using var files = new RetainedFiles(manifest, reviewed); files.PinTree(retainedFolder); });
        string incomplete = Path.Combine(folder, "incomplete-manifest.json");
        Write(incomplete, index with { files = [new(part, 1, HashFile(part)),
            new(Path.Combine(retainedFolder, "absent.bin"), 1, HashFile(part))] });
        Reject("absent-retained-file", () => {
            using var files = new RetainedFiles(incomplete, HashFile(incomplete));
            files.PinTree(retainedFolder);
        });
        string failed = Path.Combine(folder, "failed-manifest.json");
        Write(failed, index with { exit = 1 });
        Reject("failed-manifest", () => { using var files = new RetainedFiles(failed, HashFile(failed)); });
        var receipt = ReplayCalibrationCatalogChecks.PlaybackFixture(folder, s_videoCell);
        var retained = new PlaybackOutput(receipt.Measurement.Sources[0], receipt.Inventories[0]);
        var fallback = new PlaybackOutput(receipt.Measurement.LegacyOutputs[0], receipt.Inventories[PairCount]);
        var resume = new PlaybackSequence(plan with { Root = Path.Combine(folder, "resume") }, host);
        resume.ImportFirst(retained, fallback);
        Check("one-retained-training-pair", resume.Current == "T02" && resume.HeldOut == null);
        Reject("duplicate-t01", () => resume.ImportFirst(retained, fallback));
        Reject("one-pair-cannot-finish", () => resume.Finish(100, "unused", "unused"));
        Reject("duplicate-variant", () => new PlaybackSequence(plan, host).ImportFirst(retained, retained));
        Reject("different-volume", () => new PlaybackSequence(plan with { Volume = "changed" }, host).ImportFirst(retained, fallback));
        Reject("changed-playback-inventory", () => new PlaybackSequence(plan, host).ImportFirst(
            retained with { Inventory = fallback.Inventory }, fallback));
        Reject("missing-order", () => new PlaybackSequence(plan with { Labels = ["T01"] }, host).ImportFirst(retained, fallback));
        Reject("continuation-process-budget", () => resume.Begin("T02", 0, limits.RequiredFree, systemFree,
            limits.Children - 5 * 11 + 1, 0, 0, 100, 10));
        var tight = new PlaybackSequence(plan, host);
        tight.ImportFirst(retained, fallback);
        Reject("continuation-closure-budget", () => tight.Begin("T02", 0, limits.RequiredFree, systemFree,
            11, 0, 0, 1000, limits.OfflineSeconds - 10 * limits.InspectionSeconds - 5 * IndexSeconds - FinalizationSeconds + 1));
        var sequence = new PlaybackSequence(plan, host);
        TrustedStorage.CreatePrivateDirectory(plan.Root);
        var scope = plan.Context.Scope(plan.Exporter, 1);
        for (int i = 0; i < PairCount; i++)
        {
            string label = plan.Labels[i];
            int launched = 7 + 11 * i;
            var settings = sequence.Begin(label, 0, limits.RequiredFree, systemFree, launched, 0, 0, 600 * i, 160 * i);
            var key = ReplayPlaybackKey.From(settings);
            string cell = settings.OutputDirectory, buffer = Path.Combine(cell, "buffer");
            Directory.CreateDirectory(buffer);
            var inputs = new List<ReplayOutputInput>();
            for (int n = 0; n < 60; n++)
            {
                string path = Path.Combine(buffer, $"{n:D3}.ts");
                File.WriteAllBytes(path, new byte[n < 40 ? 17 : 16]);
                inputs.Add(new(path, n, n + 1, ReplayStorage.Observe(path)));
            }
            PlaybackOutput Output(bool legacy) => legacy
                ? new(receipt.Measurement.LegacyOutputs[i], receipt.Inventories[i + PairCount])
                : new(receipt.Measurement.Sources[i], receipt.Inventories[i]);
            foreach (bool legacy in new[] { false, true })
            {
                var selection = new ReplayOutputSelection(Output(legacy).Sample.RequestSelectionHash, plan.Exporter, cell, 60, true, inputs);
                var demand = sequence.Demand(legacy, selection, scope, buffer);
                if (i == 0)
                {
                    Check(legacy ? "exact-open-recheck" : "packet-open-recheck",
                        sequence.Recheck(selection with { Closed = false }, scope, buffer).CoversOpenTail);
                }
                Check(label + (legacy ? "-exact" : "-packet"), key == s_videoCell && demand.Kind == (i < 3
                    ? ReplayOutputEvidenceKind.SourceBound : ReplayOutputEvidenceKind.CalibratedEstimate));
            }
            if (i >= 3)
            {
                var model = sequence.HeldOut;
                bool Applies(ReplayReferenceModel m, string path) =>
                    ReplayCalibrationCatalog.IsApplicableToDestination(m, path, host.Identity);
                Check(label + "-private-only", !Applies(model, folder) && !Applies(model, Path.Combine(plan.Root, "T01"))
                    && ReplayCalibrationCatalog.LoadPlaybackFrom(plan.Root, key, host.Identity).Model == null);
                string authority = Path.Combine(plan.Root, "authority");
                using var guard = new ReplayStorageCoordinator(new(cell, authority), new(authority),
                    applicable: Applies, playbackCatalog: _ => new(model, null));
                guard.RequireAdmission(buffer, cell, settings);
                Reject(label + "-wrong-key", () => guard.RequireResume(buffer, cell, ReplayPlaybackKey.Legacy(1)));
                int stops = 0;
                guard.BeginCapture(scope, buffer, cell, () => Interlocked.Increment(ref stops),
                    replayMinutes: 1, playback: key, expectedRevision: model.Revision);
                Check(label + "-real-guard", guard.CapturePending && !guard.Stopped && stops == 0);
                guard.CompleteCapture(true);
            }
            sequence.InspectPair((legacy, beforeChild) => {
                beforeChild(); // Inventory slot, no child.
                beforeChild(); // Independent decode slot, no child.
                return Output(legacy);
            }, launched + 7);
            Check(label + "-freeze", (sequence.HeldOut != null) == (i >= 2));
            if (i == 0)
            {
                // Continue the remaining five controlled cases with the two
                // original T01 receipts. Finish must still pass the full loader.
                sequence = new PlaybackSequence(plan, host);
                sequence.ImportFirst(Output(false), Output(true));
                Check("resume-before-t02", sequence.Current == "T02" && sequence.HeldOut == null);
            }
        }
        string digest = ReplayReferenceModel.Hash(plan);
        var evidence = sequence.Finish(100, ReplayReferenceModel.Hash("controlled"), digest);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(evidence);
        string handoff = Path.Combine(folder, "controlled.json");
        File.WriteAllBytes(handoff, bytes);
        WritePlaybackEvidence(handoff, HashFile(handoff), Path.Combine(folder, "controlled-readback"), host.Identity);
        Check("closed-after-six", sequence.Current == null);
        string held = Path.Combine(plan.Root, "H03");
        string isolated = Path.Combine(folder, "isolated-catalog");
        TrustedStorage.CreatePrivateDirectory(isolated);
        var pin = new ReplayPlaybackBinding(isolated, s_videoCell, digest, ReplayCalibrationCatalog.PlaybackRevision);
        string copy = Path.Combine(isolated, s_videoCell.FileName);
        ReplayCalibrationAvailability ReadPrivate() => ReplayCalibrationCatalog.LoadForSource(s_videoCell, false, pin);
        Check("private-missing", ReadPrivate().Model == null);
        File.WriteAllText(copy, "{");
        Check("private-corrupt", ReadPrivate().Model == null);
        File.Move(copy, copy + ".invalid");
        File.Copy(Path.Combine(folder, "controlled-readback", s_videoCell.FileName), copy);
        var foreign = ReplayCalibrationCatalog.LoadPlaybackFrom(isolated, s_videoCell, host.Identity);
        Require(foreign.Model?.Playback != null, "Expected controlled video receipt.");
        pin = foreign.Model.Playback;
        Check("private-wrong-host", ReadPrivate().Model == null);
        Check("private-wrong-source", ReplayCalibrationCatalog.LoadForSource(s_videoCell, true, pin).Model == null);
        using (var isolatedGuard = new ReplayStorageCoordinator(new(held, isolated), new(isolated), qualification: pin))
        {
            var silent = new Settings { SystemAudio = false, ReplayMinutes = 1, CaptureMode = "monitor" };
            Reject("private-invalid-admission", () => isolatedGuard.RequireAdmission(held, held, silent));
            File.Move(copy, copy + ".withdrawn");
            Reject("private-withdrawn-resume", () => isolatedGuard.RequireResume(held, held, s_videoCell));
        }
        Reject("cannot-repeat", () => sequence.Finish(100, digest, digest));
        var detached = JsonSerializer.Deserialize<ReplayReferenceModel>(JsonSerializer.Serialize(sequence.HeldOut));
        Check("serialization-removes-training-authority", detached.Training == null
            && !ReplayCalibrationCatalog.IsApplicableToDestination(detached, held, host.Identity));
        string freeze = Path.Combine(plan.Root, ReplayPlaybackTraining.FileName);
        using (File.Open(freeze, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            Check("writer-invalidates-freeze", !ReplayCalibrationCatalog.IsApplicableToDestination(sequence.HeldOut, held, host.Identity));
        Write(Path.Combine(folder, "checks.json"), new { cases, limits, controlled = true, captureStarted = false });
        Console.WriteLine($"Passed {cases.Count} offline playback acquisition checks. No capture, media or activation.");
        return 0;
    }
}
