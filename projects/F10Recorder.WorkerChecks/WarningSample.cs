#nullable enable
namespace F10Recorder;

internal sealed record WarningCard(string Heading, string Detail);

internal sealed record WarningSample(long At, int Producer, string Tray, WarningCard[] Cards)
{
    internal static string? Evaluate(WarningSample[] samples, long minimized, long decoy, long restored,
        long finished, long frequency, int original, int fresh)
    {
        const string active = "F10 Recorder · Replay recording active";
        var loss = new WarningCard("Selected window minimized",
            "Application unavailable. Restore the selected window to resume.");
        var ambiguity = new WarningCard("Waiting for a window",
            "Multiple matching windows are open. Close the extra windows to resume.");
        var history = new WarningCard("Selected window was unavailable",
            "Capture was interrupted. Check recording status for current availability.");
        if (samples.Length == 0 || samples[0].At >= minimized || samples[0].Producer != original
            || samples[0].Tray != active || samples[0].Cards.Length != 0
            || samples.Any(s => s.Cards.Length > 1)
            || samples.Zip(samples.Skip(1)).Any(pair => pair.First.At >= pair.Second.At))
        {
            return "Missing healthy baseline, duplicate warning or invalid Desktop timeline.";
        }
        var first = samples.FirstOrDefault(s => s.At >= minimized && s.At < decoy && s.Producer == 0
            && s.Tray == "F10 Recorder · Application unavailable · minimized" && s.Cards is [var card] && card == loss);
        if (first == null || first.At - minimized > 2 * frequency
            || samples.Any(s => s.At < minimized && s.Cards.Length != 0))
        {
            return "No native minimized warning with matching tray status within two seconds of minimize.";
        }
        var waiting = samples.FirstOrDefault(s => s.At >= decoy && s.At < restored && s.Producer == 0
            && s.Tray == "F10 Recorder · Waiting for a window" && s.Cards is [var card] && card == ambiguity);
        if (waiting == null || waiting.At - decoy > 2 * frequency
            || samples.Any(s => s.At >= first.At && s.At < decoy && !s.Cards.SequenceEqual(first.Cards))
            || samples.Any(s => s.At >= waiting.At && s.At < restored && !s.Cards.SequenceEqual(waiting.Cards)))
        {
            return "No matching ambiguity notice and tray status before restoration.";
        }
        var resumed = samples.FirstOrDefault(s => s.At >= restored && s.Tray == active);
        if (resumed == null || resumed.Producer != fresh || resumed.At - restored > 10 * frequency)
        {
            return "No healthy tray status on the fresh producer within ten seconds of restoration.";
        }
        // A truthful past-tense interruption may persist while the new producer starts.
        // Allow four seconds plus fade and sampling margin, then observe a quiet interval.
        bool dismissed = false;
        foreach (var sample in samples.Where(s => s.At >= resumed.At))
        {
            if (sample.Producer != fresh || sample.Tray != active ||
                sample.Cards is [var card] && (card != history || dismissed))
            {
                return "Stale, reissued or incorrect Desktop warning or tray status after recovery.";
            }
            if (!dismissed && sample.At - resumed.At > 5 * frequency)
            {
                return "Interrupted warning persisted after recovery.";
            }
            dismissed |= sample.Cards.Length == 0;
        }
        return !dismissed || finished - resumed.At < 5 * frequency || finished - samples[^1].At < frequency / 2
            ? "Dismissal and quiet interval not established." : null;
    }
}
