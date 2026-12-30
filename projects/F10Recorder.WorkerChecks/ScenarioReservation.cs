#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal sealed class ScenarioReservation : IDisposable
{
    readonly string _run;
    readonly string _root;
    bool _stopped;
    internal bool Released
    {
        get; private set;
    }
    internal long Competing
    {
        get;
    }

    internal ScenarioReservation(string root, BoundedVolume volume, Guid? turn = null)
    {
        _run = "active-save-" + (turn ?? Guid.NewGuid()).ToString("N");
        _root = root;
        string plan = Path.Combine(root, "allocation.json");
        File.WriteAllText(plan, JsonSerializer.Serialize(BoundedRecording.ReservationPlan(
            Path.GetDirectoryName(root) ?? throw new IOException("Missing output parent."), volume)));
        Check("preflight", "artifact_preflight", plan);
        var receipt = Check("reservation", "artifact_reservations", "reserve", _run, plan);
        var totals = receipt.GetProperty("volumes").EnumerateObject().Single().Value;
        if (!receipt.GetProperty("reserved").GetBoolean() || totals.GetProperty("committed").GetInt64()
            != volume.CommitmentBytes)
        {
            throw new IOException("Unconfirmed shared reservation.");
        }
        if (totals.TryGetProperty("outstanding", out var prior))
        {
            Competing = checked(prior.GetProperty("committed").GetInt64() +
                Math.Max(0, prior.GetProperty("reserve").GetInt64() - volume.MinimumFreeBytes));
        }
    }

    internal sealed class CapacityException(string stage) : IOException($"Insufficient capacity at {stage}. No allocation made.");

    internal static bool CapacityRefused(string stage, int exit, JsonElement report, string run) =>
        exit == 1 && report.ValueKind == JsonValueKind.Object
        && report.TryGetProperty("estimateFits", out var fits) && fits.ValueKind == JsonValueKind.False
        && (stage == "preflight" || stage == "reservation"
            && report.TryGetProperty("run", out var id) && id.GetString() == run
            && report.TryGetProperty("reserved", out var reserved) && reserved.ValueKind == JsonValueKind.False);

    JsonElement Check(string stage, string script, params string[] arguments)
    {
        var start = new ProcessStartInfo("python")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            ArgumentList = { "-B", Path.GetFullPath($"tests/{script}.py") }
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start) ?? throw new IOException($"Could not run {stage}.");
        var response = process.StandardOutput.ReadToEndAsync();
        string json;
        try
        {
            if (!process.WaitForExit(5000))
            {
                throw new IOException($"Reconcile shared reservations after {stage} timeout.");
            }
            json = response.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        }
        catch (Exception failure)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                }
                if (!process.WaitForExit(2000))
                {
                    throw new IOException($"Cannot verify {stage} exit.");
                }
            }
            catch (Exception cleanup)
            {
                failure.Data["helper exit"] = cleanup.ToString();
                Console.Error.WriteLine(cleanup);
            }
            try
            {
                string partial = response.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(_root, stage + ".partial.json"), partial);
            }
            catch (Exception cleanup)
            {
                failure.Data["helper response"] = cleanup.ToString();
                Console.Error.WriteLine(cleanup);
            }
            throw;
        }
        File.WriteAllText(Path.Combine(_root, stage + ".json"), json);
        if (process.ExitCode == 1 && CapacityRefused(stage, process.ExitCode, JsonSerializer.Deserialize<JsonElement>(json), _run))
        {
            throw new CapacityException(stage);
        }
        if (process.ExitCode != 0)
        {
            throw new IOException($"Private {stage} failed. Check {_root}.");
        }
        return JsonSerializer.Deserialize<JsonElement>(json);
    }

    internal void ConfirmStopped() => _stopped = true;

    public void Dispose()
    {
        if (!_stopped)
        {
            Console.Error.WriteLine($"Retained shared reservation {_run}. Verify producer release before recovery.");
            return;
        }
        Check("release", "artifact_reservations", "release", _run, "--stopped");
        var status = Check("released-status", "artifact_reservations", "status");
        if (status.GetProperty("active").EnumerateArray().Any(row => row.GetProperty("run").GetString() == _run))
        {
            throw new IOException("Shared ledger still contains the private recording reservation.");
        }
        Released = true;
    }
}
