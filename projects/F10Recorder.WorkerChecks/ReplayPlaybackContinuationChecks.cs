using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static int CheckContinuation(ContinuationPlan c, string sha, VerifiedT01 prior, string scratch, Stopwatch wall)
    {
        var cases = new List<string>();
        void Reject(string name, Action operation)
        {
            try { operation(); }
            catch (IOException) { cases.Add(name); return; }
            throw new IOException("Unexpected continuation admission " + name);
        }
        var p = c.Schedule with { Root = Path.Combine(scratch, "admission") };
        var h = c.History;
        Reject("digest", () => {
            string file = Path.Combine(Path.GetDirectoryName(c.Schedule.Root), "continuation.json");
            using var input = File.OpenRead(file);
            ReadContinuation(file, "wrong", input);
        });
        Reject("reserved-output", () => CheckRehearsalPath(c.Schedule, c.Schedule.Root));
        Reject("changed-helper", () => CheckContinuationBinding(c with { Schedule = c.Schedule with { Helper = "different" } }, c));
        Reject("changed-charge", () => CheckContinuationBinding(c with { History = h with { Charge = 0 } }, c));
        Reject("changed-trace", () => CheckContinuationBinding(c with { History = h with { TraceHash = "different" } }, c));
        Reject("spent-root", () => CheckPlaybackPlan(p with { Root = scratch }, p with { Root = scratch },
            p.Limits.RequiredFree, long.MaxValue));
        var ledger = new PlaybackAdmissions(p.Limits, h);
        Reject("repeated-t01", () => ledger.Admit("fixture:T01"));
        Reject("wrong-phase", () => ledger.Admit("runtime-validation:T02"));
        Reject("incomplete", () => ledger.Close("T02"));
        ledger.Admit("fixture:T02");
        ledger.Admit("capture:T02");
        for (int i = 0; i < 3; i++)
        {
            ledger.Admit("export:T02");
        }
        Reject("extra-export", () => ledger.Admit("export:T02"));
        using (var root = PilotStorageObservation.Create(p.Root))
        {
            var controller = ContinuationController(p, h, wall);
            Require(controller.Order.SequenceEqual(s_order.Skip(1)) && controller.RetainedChildren == h.Children
                && controller.RetainedOfflineSeconds >= h.Offline && controller.RetainedElapsedSeconds >= h.Elapsed,
                "Missing cumulative history.");
            using var sampler = new Sampler(controller, active: false);
            var sequence = new PlaybackSequence(p, ReplayCalibrationCatalog.CaptureHostFacts());
            sequence.ImportFirst(prior.Packet, prior.Exact);
            Reject("premature-held-out", () => BeginContinuationCase(p, sequence, "H02", sampler, h.Children + 1, h.Elapsed));
            var context = BeginContinuationCase(p, sequence, "T02", sampler, h.Children + 1, h.Elapsed + wall.Elapsed.TotalSeconds);
            Require(sequence.PendingLabel == "T02" && sequence.HeldOut == null && sampler.Used >= h.Charge + p.Limits.BuildBytes
                && !Directory.Exists(Path.Combine(p.Root, "T01")), "Original T01 was not charged or resumed correctly.");
            Reject("repeat-begin", () => BeginContinuationCase(p, sequence, "T02", sampler, h.Children + 1, h.Elapsed));
            context.Settings.SystemAudio = true;
            Reject("wrong-profile", () => CheckT01Settings(context.Settings, context.Settings.OutputDirectory));
            sampler.StopAndCheck();
            sampler.Dispose();
            File.WriteAllText(Path.Combine(p.Root, "stop.request"), "controlled");
            Reject("stop", () => CheckT01Stop(p.Root));
            Write(Path.Combine(p.Root, "checks.json"), new { sha, cases, capture = false, h, sampler.PeakUsed, next = "T02" });
        }
        // Never fit a model from a mixture of real and simulated measurements.
        var controlled = PlaybackTemplate(Path.Combine(scratch, "controlled"), p.EngineRoot, 0,
            ReplayCalibrationCatalogChecks.ControlledHostFacts.Identity, ReplayStorage.ObserveCapacity(scratch), p.SystemVolume);
        Console.WriteLine("Verified retained T01 and T02 admission. Rejected " + string.Join(", ", cases));
        return RunContinuation(c with { Schedule = controlled }, sha, prior, wall,
            ReplayCalibrationCatalogChecks.PlaybackFixture(scratch, s_videoCell));
    }

    static PlaybackOutput SimulatedOutput(ReplayPlaybackReceipt receipt, int index, bool exact)
    {
        int ordinal = exact ? index + PairCount : index;
        var sample = exact ? receipt.Measurement.LegacyOutputs[index] : receipt.Measurement.Sources[index];
        return new(sample, receipt.Inventories[ordinal]) { Separate = receipt.Separate?.Proofs[ordinal] };
    }

    static void SimulateContinuationPair(PlaybackContext context, ReplayPlaybackReceipt receipt, Sampler sampler)
    {
        var (p, sequence, settings) = context;
        string label = sequence.PendingLabel;
        int i = Array.IndexOf(s_order, label);
        string cell = settings.OutputDirectory, buffer = Path.Combine(cell, "buffer");
        string scope = p.Context.Scope(p.Exporter, 1);
        Directory.CreateDirectory(buffer);
        void Admit(string role) => AdmitNativeChild(role + ":" + label);
        sampler.BeginActive();
        Admit("fixture");
        if (context.DualMicrophone != null)
        {
            SimulateDualInput(cell, context.DualMicrophone);
        }
        Admit("capture");
        var inputs = new List<ReplayOutputInput>();
        for (int n = 0; n < 60; n++)
        {
            string path = Path.Combine(buffer, $"{n:D3}.ts");
            File.WriteAllBytes(path, new byte[n < 40 ? 17 : 16]);
            inputs.Add(new(path, n, n + 1, ReplayStorage.Observe(path)));
        }
        if (sequence.HeldOut is { } model)
        {
            string authority = Path.Combine(p.Root, "calibration-ownership");
            using var guard = PlaybackGuard(new(cell, authority), new(authority), context, p.Host);
            guard.RequireAdmission(buffer, cell, settings);
            int stops = 0;
            BeginGuardedPlayback(guard, context, scope, buffer, cell, () => Interlocked.Increment(ref stops));
            Require(guard.CapturePending && !guard.Stopped && stops == 0, "Held-out playback guard did not start.");
            guard.CompleteCapture(true);
        }
        foreach (bool exact in new[] { false, true })
        {
            var sample = SimulatedOutput(receipt, i, exact).Sample;
            var selection = new ReplayOutputSelection(sample.RequestSelectionHash, p.Exporter, cell, 60, true, inputs);
            if (i == 3 && p.Key.Audio)
            {
                Require(!sequence.Applies(sequence.HeldOut, Path.Combine(p.Root, "T03"), p.Host), "Training path accepted.");
                using var writer = File.Open(Path.Combine(p.Root, ReplayPlaybackTraining.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                bool refused = false;
                try { sequence.Recheck(selection, scope, buffer); } catch (IOException) { refused = true; }
                Require(refused, "Write-open training evidence accepted.");
            }
            var demand = sequence.Demand(exact, selection, scope, buffer);
            Require(demand.Kind == (i < 3 ? ReplayOutputEvidenceKind.SourceBound : ReplayOutputEvidenceKind.CalibratedEstimate),
                "Unexpected continuation demand.");
            Admit("export");
        }
        Admit("runtime-validation");
        sampler.EndActive();
        sequence.InspectPair((exact, beforeChild) => {
            sampler.BeginOffline(exact ? "legacy-inspection" : "inspection", 32_000_000, p.Limits.InspectionSeconds);
            beforeChild();
            Admit("offline-playback-inventory");
            beforeChild();
            Admit("offline-inspection");
            sampler.EndOffline();
            return SimulatedOutput(receipt, i, exact);
        }, s_nativeChildren, context.DualMicrophone);
        Require((sequence.HeldOut != null) == (i >= 2), "Training freeze occurred at the wrong point.");
    }
}
