#nullable enable
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace F10Recorder;

internal sealed partial class ActiveSave
{
    sealed record Evidence(string Path, long Length, string Hash);

    internal static (long Cutoff, bool WorkerChunks) RetainedInputs(JsonElement capture, MediaClock clock,
        Func<string, JsonElement> readVerified)
    {
        // The original worker Save retained its admission and numbered cache chunks.
        // Later offline exports preserve the actual transport prefixes instead.
        if (!capture.TryGetProperty("workerSaveSubmitted", out var submitted) || submitted.GetBoolean())
        {
            long requested = readVerified("admission.json").EnumerateObject()
                .Single(p => p.Name.Equals("ReplayRequestedQpc", StringComparison.OrdinalIgnoreCase)).Value.GetInt64();
            return (requested, true);
        }
        if (capture.TryGetProperty("audioCutoffQpc", out var cutoff))
        {
            return (cutoff.GetInt64(), false);
        }
        // Successful exports before the manifest recorded the cutoff retained it in audio.json.
        var audio = readVerified("audio.json");
        if (audio.GetProperty("QpcEpoch").GetInt64() != clock.QpcEpoch
            || audio.GetProperty("QpcFrequency").GetInt64() != clock.QpcFrequency
            || audio.GetProperty("BridgeUncertaintyTicks").GetInt64() != clock.BridgeUncertaintyTicks)
        {
            throw new IOException("Retained audio clock differs from the worker clock.");
        }
        return (audio.GetProperty("cutoff").GetInt64(), false);
    }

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
            var (clock, cutoff) = PrepareRetained(source, destination, files, scenario.CheckStorage);
            AudioSave.Export(destination, clock, cutoff, scenario.CheckStorage, scenario._audioExport);
        }
        catch (Exception error)
        {
            failure = error.ToString();
            Console.Error.WriteLine(failure);
        }
        finally
        {
            if (scenario._audioExport.Stopped)
            {
                reservation.ConfirmStopped();
            }
            reservation.Dispose();
            scenario.Write("manifest", new
            {
                source,
                digest,
                build,
                exportRevision = ScenarioTurn.CurrentRevision,
                failure,
                exportStopped = scenario._audioExport.Stopped,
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

    static (MediaClock Clock, long CutoffQpc) PrepareRetained(string source, string destination, Evidence[] files,
        Action checkStorage)
    {
        string Copy(string name, string target, int limit)
        {
            checkStorage();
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
        var (cutoff, workerChunks) = RetainedInputs(capture, clock, name =>
            JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Copy(name, "capture-" + name, 1 << 20))));
        if (cutoff <= clock.QpcEpoch)
        {
            throw new IOException("Missing or invalid retained audio cutoff.");
        }
        Copy("paint.csv", "paint.csv", 1 << 20);
        Copy("source-render-clock.csv", "source-render-clock.csv", 4 << 20);
        for (int i = 1; i <= 11; i++)
        {
            string available = $"available-{i:D2}.ts";
            Copy(workerChunks ? $"chunk-{i:D9}.ts" : available, available, 8 << 20);
        }
        return (clock, cutoff);
    }
}
