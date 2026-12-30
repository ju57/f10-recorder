#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal static class WindowInterruptionChecks
{
    static void CheckFootage()
    {
        long step = System.Diagnostics.Stopwatch.Frequency / 60;
        var paints = Enumerable.Range(1, 180).ToDictionary(n => n, n => n * step);
        var frames = Enumerable.Range(61, 120).ToArray();
        string? Check(int[] actual, bool retained = true) => WindowFootage.Evaluate(actual, frames, paints,
            60 * step, 181 * step, 2, retained);
        if (!WindowFootage.ContainsDecoy([[0xA55A, 0xA55A], frames])
            || WindowFootage.ContainsDecoy([[0xA55A], frames])
            || ActiveSave.Observation("decode-retained", "failed", true, ActiveSave.StopReason.Privacy).Category != "Safety"
            || ActiveSave.Observation("restore", "failed", true, ActiveSave.StopReason.Storage).Category != "Safety"
            || Check(frames) != null || Check(frames, false) != null
            || Check([.. frames, 0xA55A, 0xA55A]) != "privacy"
            || Check([.. frames, -1]) != "unobserved"
            || Check([1, .. frames], false) != "stale"
            || Check(frames[..90]) != "boundary"
            || Check([.. frames, 179], false) != "timeline"
            || WindowFootage.Evaluate(frames, frames, paints, 0, 240 * step, 2, false) != "boundary")
        {
            throw new IOException("Wrong source, missing evidence, stale footage or incorrect clip boundary.");
        }
    }

    internal static void Preview(string output, JsonElement single)
    {
        CheckFootage();
        using var scope = new ActiveSaveScope(output, new(0, 0, 0, Guid.Empty),
            BoundedVolume.Plan(ReplayStorage.ObserveCapacity(output), interruption: true));
        bool Accept(string command) => scope.Accept(new()
        {
            Command = command
        }, Environment.ProcessId);
        if (scope.CanAwaitRestoration || Accept("restart") || !Accept("save") || Accept("save"))
        {
            throw new IOException("Unexpected restart or extra save before a verified transition.");
        }
        using var buffer = new StringWriter();
        var original = Console.Out;
        try
        {
            Console.SetOut(buffer);
            if (WorkerChecks.Main(["--bounded-recording-plan", output, "window-interruption"]) != 0
                || Path.Exists(output))
            {
                throw new IOException("Missing side-effect-free interruption plan.");
            }
        }
        finally
        {
            Console.SetOut(original);
        }
        using var result = JsonDocument.Parse(buffer.ToString());
        var plan = result.RootElement;
        if (plan.GetProperty("Scenario").GetString() != "window-interruption"
            || plan.GetProperty("RunArguments")[2].GetString() != "window-interruption"
            || plan.GetProperty("Saves").GetInt32() != 2 || plan.GetProperty("Acquisitions").GetInt32() != 2
            || plan.GetProperty("Audio").GetBoolean() || plan.GetProperty("ForegroundRequired").GetBoolean()
            || plan.GetProperty("Volumes")[0].GetProperty("CommitmentBytes").GetInt64()
                != 2 * single.GetProperty("Volumes")[0].GetProperty("CommitmentBytes").GetInt64())
        {
            throw new IOException("Both captures and exports must be fully covered before starting.");
        }
    }
}
