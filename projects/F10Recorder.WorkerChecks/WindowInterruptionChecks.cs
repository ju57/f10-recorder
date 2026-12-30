#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal static class WindowInterruptionChecks
{
    static void CheckWarnings()
    {
        const string active = "F10 Recorder · Replay recording active";
        var healthy = new WarningSample(0, 10, active, []);
        var lost = new WarningSample(2100, 0, "F10 Recorder · Application unavailable · minimized",
            [new("Selected window minimized", "Application unavailable. Restore the selected window to resume.", 12)]);
        var waiting = new WarningSample(2300, 0, "F10 Recorder · Waiting for a window",
            [new("Waiting for a window", "Multiple matching windows are open. Close the extra windows to resume.", 12)]);
        var restored = new WarningSample(3000, 11, active,
            [new("Selected window was unavailable", "Capture was interrupted. Check recording status for current availability.", 12)]);
        var end = new WarningSample(7150, 11, active, []);
        string? Check(params WarningSample[] samples) =>
            WarningSample.Evaluate(samples, 100, 2200, 2500, 8100, 1000, 10, 11);
        var replaced = restored with
        {
            At = 3100,
            Cards = [restored.Cards.Single() with { Handle = 24 }]
        };
        var wrongTray = lost with
        {
            At = 2150,
            Tray = active
        };
        var wrongProducer = waiting with
        {
            At = 2350,
            Producer = 10
        };
        if (Check(healthy, lost, waiting, restored, end) != null
            || Check(healthy, lost, waiting, restored, replaced, end) == null
            || Check(healthy, lost, wrongTray, waiting, restored, end) == null
            || Check(healthy, lost, waiting, wrongProducer, restored, end) == null
            || Check(healthy, waiting, restored, end) == null
            || Check(healthy, lost with
            {
                At = 2101
            }, waiting, restored, end) == null
            || Check(healthy, lost with
            {
                Cards = []
            }, waiting, restored, end) == null
            || Check(healthy, lost, waiting, restored with
            {
                Cards = waiting.Cards
            }, end) == null
            || Check(healthy, lost, waiting, restored, end with
            {
                Cards = restored.Cards
            }) == null
            || Check(healthy, lost, waiting, restored with
            {
                Cards = [.. restored.Cards, .. restored.Cards]
            }, end) == null
            || Check(healthy, lost, waiting, restored, end with
            {
                Tray = waiting.Tray
            }) == null)
        {
            throw new IOException("Missing, late, duplicated or stale Desktop feedback escaped detection.");
        }
    }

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
        CheckWarnings();
        using var warning = new StringWriter();
        var console = Console.Out;
        try
        {
            Console.SetOut(warning);
            if (WorkerChecks.Main(["--bounded-recording-plan", output, "desktop-warning"]) != 0
                || Path.Exists(output))
            {
                throw new IOException("Missing side-effect-free Desktop warning plan.");
            }
        }
        finally
        {
            Console.SetOut(console);
        }
        using var preview = JsonDocument.Parse(warning.ToString());
        var desktop = preview.RootElement;
        if (desktop.GetProperty("Desktop").ValueKind != JsonValueKind.Object
            || desktop.GetProperty("Acquisitions").GetInt32() != 2 || desktop.GetProperty("ForegroundRequired").GetBoolean()
            || desktop.GetProperty("RunArguments")[2].GetString() != "desktop-warning")
        {
            throw new IOException("Expected private Desktop attachment and both window acquisitions.");
        }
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
