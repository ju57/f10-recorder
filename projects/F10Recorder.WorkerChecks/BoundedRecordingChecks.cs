#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal static class BoundedRecordingChecks
{
    internal static void Run(string root)
    {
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
            catch (IOException) when (stopped.IsSet)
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
            if (!stopped.Wait(3000))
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
        string[] args = ["--bounded-recording-plan", output, "active-save"];
        foreach (var invalid in new string[][]
        {
            [output, "--bounded-recording-plan", "active-save"],
            ["--window-measure", "--bounded-recording-plan", "close"],
            ["--bounded-recording-plan", output, "production"],
            ["--bounded-recording-plan", output, "active-save", "--microphone"],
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
}
