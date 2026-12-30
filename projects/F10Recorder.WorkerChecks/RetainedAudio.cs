#nullable enable
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace F10Recorder;

internal sealed partial class ActiveSave
{
    sealed record Evidence(string Path, long Length, string Hash);

    // Reuse a closed acquisition without reissuing a worker request or touching its profile.
    internal static int Retained(string destination, BoundedVolume budget, string inventory, string digest)
    {
        const string suffix = ".inventory.json";
        if (!MediaDependency.SupportsWindowEpoch || Environment.GetEnvironmentVariable("FFREPORT") != null
            || !FunctionalCapture.TryOutput(inventory, out string list) || !list.EndsWith(suffix, StringComparison.Ordinal)
            || !Directory.Exists(list[..^suffix.Length]) || digest.Length != 64 || !digest.All(Uri.IsHexDigit))
        {
            return 2;
        }
        string source = list[..^suffix.Length];
        using var inventoryLease = TrialCopies.OpenFixture(list, digest, 1 << 20);
        var files = JsonSerializer.Deserialize<Evidence[]>(inventoryLease);
        if (files == null || files.Length > 512 || files.Any(f => !f.Path.StartsWith(source + Path.DirectorySeparatorChar,
            StringComparison.Ordinal) || f.Path != Path.GetFullPath(f.Path)))
        {
            throw new IOException("Unexpected retained input inventory.");
        }
        var scenario = new ActiveSave(destination, budget, Stopwatch.StartNew(), true);
        TrustedStorage.CreatePrivateDirectory(destination);
        using var pin = TrustedStorage.PinDirectories(destination);
        string? failure = null;
        var reservation = new ScenarioReservation(destination, budget);
        bool exporting = false;
        var build = typeof(ActiveSave).Module.ModuleVersionId;
        try
        {
            scenario.Write("started", new
            {
                source,
                digest,
                build,
                ScenarioTurn.CurrentRevision,
                budget.CommitmentBytes
            });
            scenario._freeRequired = checked(budget.MinimumFreeBytes + budget.CommitmentBytes + reservation.Competing);
            using var timeout = FunctionalWatchdog.Start(TimeSpan.FromSeconds(30), Stopwatch.StartNew());
            scenario.CheckStorage();
            scenario.PrepareEngine();
            using var engine = MediaDependency.OpenVerifiedExecutable(MediaDependency.ExecutablePath);
            string Copy(string name, string target, int limit)
            {
                scenario.CheckStorage();
                var row = files.Single(f => Path.GetFileName(f.Path) == name);
                using var input = TrialCopies.OpenFixture(row.Path, row.Hash, limit);
                if (input.Length != row.Length)
                {
                    throw new IOException("Retained inventory length changed.");
                }
                string path = Path.Combine(destination, target);
                using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
                input.CopyTo(output);
                return path;
            }
            using var manifest = JsonDocument.Parse(File.ReadAllText(Copy("manifest.json", "capture.json", 65536)));
            var capture = manifest.RootElement;
            if (capture.GetProperty("scenario").GetString() != "audio-save"
                || !capture.GetProperty("released").GetBoolean() || !capture.GetProperty("renderClosed").GetBoolean()
                || !capture.GetProperty("attempted").GetBoolean() || capture.GetProperty("evidence").GetString() != source)
            {
                throw new IOException("Expected a released worker audio trial.");
            }
            string log = Copy("worker.log", "capture.log", 1 << 20);
            var clockLine = File.ReadLines(log).Single(line => line.Contains("Media clock: QPC=", StringComparison.Ordinal));
            var match = Regex.Match(clockLine, @"Media clock: QPC=(\d+); frequency=(\d+); UTC microseconds=(\d+); bridge bracket ticks=(\d+)$");
            long Field(int i) => long.Parse(match.Groups[i].Value);
            var clock = new MediaClock(Field(1), Field(2), Field(3), Field(4));
            string admission = Copy("admission.json", "capture-admission.json", 1 << 20);
            using var trigger = JsonDocument.Parse(File.ReadAllText(admission));
            long cutoff = trigger.RootElement.EnumerateObject()
                .Single(p => p.Name.Equals("ReplayRequestedQpc", StringComparison.OrdinalIgnoreCase)).Value.GetInt64();
            Copy("paint.csv", "paint.csv", 1 << 20);
            Copy("source-render-clock.csv", "source-render-clock.csv", 4 << 20);
            for (int i = 1; i <= 11; i++)
            {
                Copy($"chunk-{i:D9}.ts", $"available-{i:D2}.ts", 8 << 20);
            }
            exporting = true;
            AudioSave.Export(destination, clock, cutoff, scenario.CheckStorage, value => scenario._decoderRunning = value);
            reservation.ConfirmStopped();
        }
        catch (Exception error)
        {
            failure = error.ToString();
            Console.Error.WriteLine(failure);
            if (!exporting)
            {
                reservation.ConfirmStopped();
            }
        }
        finally
        {
            reservation.Dispose();
            scenario.Write("manifest", new
            {
                source,
                digest,
                build,
                exportRevision = ScenarioTurn.CurrentRevision,
                failure,
                reservation.Released,
                budget.CommitmentBytes,
                retainedBytes = Measure(destination),
                offline = true,
                captureStarted = false,
                workerSaveSubmitted = false
            });
        }
        return failure == null && reservation.Released ? 0 : 1;
    }
}
