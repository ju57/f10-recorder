#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;

namespace F10Recorder;

// Read only pointer events dispatched to the owned source. Keep the digits
// private until the observer reports them independently.
internal sealed class NoticeWitness
{
    PixelRect source, card;
    long sent, shown, lastVisible;
    int challenge;

    internal void BindSource(JsonElement info)
    {
        if (info.GetProperty("frequency").GetInt64() != Stopwatch.Frequency)
            throw new IOException("Different fixture clocks.");
        source = new PixelRect(info.GetProperty("left").GetInt32(), info.GetProperty("top").GetInt32(),
            info.GetProperty("width").GetInt32(), info.GetProperty("height").GetInt32());
    }

    internal void Show(StorageNoticeStack stack, string root)
    {
        challenge = RandomNumberGenerator.GetInt32(100, 1000);
        const string instance = "controlled-loss";
        using var client = new WorkerRecorder(new WorkerStatus { Instance = instance, Phase = CapturePhase.Buffering, Ready = true },
            _ => throw new IOException("No recorder commands are allowed."), root);
        client.Changed += () => stack.ObserveTarget(client.Phase, client.State, client.Paused, client.ScreenshotInProgress, null);
        var loss = new WorkerStatus
        {
            Instance = instance,
            Revision = 1,
            Phase = CapturePhase.TargetMinimized,
            State = $"Test {challenge} · Click the center of this card once."
        };
        sent = Stopwatch.GetTimestamp();
        client.Update(loss);
        shown = lastVisible = Stopwatch.GetTimestamp();
    }

    internal void Sample(NoticeWindow notice)
    {
        if (shown == 0)
            return;
        long now = Stopwatch.GetTimestamp();
        if (now - shown > Stopwatch.Frequency * 15 / 4)
            return;
        if (!notice.IsVisible || notice.Opacity != 1 || notice.Heading != "Selected window minimized" ||
            now - lastVisible > Stopwatch.Frequency / 4)
            throw new NoticeObservationException("Loss card visibility or sampling continuity failed.");
        var top = notice.PointToScreen(default);
        var end = notice.PointToScreen(new Point(notice.Bounds.Width, notice.Bounds.Height));
        var bounds = new PixelRect(top.X, top.Y, end.X - top.X, end.Y - top.Y);
        if (card == default)
        {
            card = bounds;
            if (card.Width < 80 || card.Height < 40 ||
                !Inside(source, card.X + card.Width / 2, card.Y + card.Height / 2))
                throw new NoticeObservationException("Card center is outside the source.");
        }
        if (bounds != card)
            throw new NoticeObservationException("Loss card moved.");
        lastVisible = now;
    }

    static bool Inside(PixelRect rect, int x, int y) =>
        x >= rect.X + 8 && x < rect.Right - 8 && y >= rect.Y + 8 && y < rect.Bottom - 8;

    static long Click(IEnumerable<string> lines, PixelRect source, PixelRect card, long shown, long lastVisible)
    {
        long? tick = null;
        bool setup = false;
        foreach (string line in lines)
        {
            if (line.EndsWith(" manual setup complete", StringComparison.Ordinal))
            {
                if (setup || !long.TryParse(line.Split(' ')[0], out long start) || start <= 0 || start >= shown)
                    throw new NoticeObservationException("Invalid setup event.");
                setup = true;
            }
            if (line.EndsWith(" source moved", StringComparison.Ordinal))
                throw new NoticeObservationException("Source moved.");
            if (line.EndsWith(" deactivated", StringComparison.Ordinal) &&
                (!long.TryParse(line.Split(' ')[0], out long whenLost) || whenLost >= shown && whenLost <= lastVisible))
                throw new NoticeObservationException("Source lost focus during the warning.");
            if (!line.Contains(" pointer-down ", StringComparison.Ordinal))
                continue;
            var fields = line.Split(' ');
            if (!setup || tick != null || fields.Length < 6 || fields[^3] != "button=Left" ||
                !fields[^2].StartsWith("x=", StringComparison.Ordinal) || !fields[^1].StartsWith("y=", StringComparison.Ordinal) ||
                !int.TryParse(fields[^2].AsSpan(2), out int x) || !int.TryParse(fields[^1].AsSpan(2), out int y) ||
                !Inside(source, x, y) || !Inside(card, x, y) || !long.TryParse(fields[0], out long qpc))
                throw new NoticeObservationException("Expected one left click through the stable card into the source.");
            if (qpc < shown + Stopwatch.Frequency / 4)
                throw new NoticeObservationException("Click preceded the stable interval.");
            if (qpc > lastVisible)
                throw new NoticeObservationException("Click followed the last verified visible sample.");
            tick = qpc;
        }
        return tick ?? throw new NoticeObservationException("No source click.");
    }

    internal async Task Observe(Func<Task> run, Func<IEnumerable<string>> read, Action<string> write)
    {
        long? click = null;
        Exception? original = null;
        try
        {
            await run();
            if (lastVisible - shown < Stopwatch.Frequency * 7 / 2)
                throw new NoticeObservationException("Insufficient stable card observation.");
            click = Click(read(), source, card, shown, lastVisible);
        }
        catch (Exception error)
        {
            original = error;
            throw;
        }
        finally
        {
            // Keep the blind challenge independently of the click verdict.
            try
            {
                write(JsonSerializer.Serialize(new
                {
                    challenge,
                    sent,
                    shown,
                    lastVisible,
                    click,
                    failure = original?.Message,
                    clickVerified = click.HasValue,
                    frequency = Stopwatch.Frequency,
                    source = source.ToString(),
                    card = card.ToString(),
                    simulatedStatusToSourceDispatchMs = click is long tick
                                    ? Stopwatch.GetElapsedTime(sent, tick).TotalMilliseconds : (double?)null,
                    independentObserverRequired = true,
                    actualCaptureLossMeasured = false
                }));
            }
            catch (Exception reporting) when (original != null)
            {
                original.Data["witness"] = reporting.ToString();
            }
        }
    }

    internal static void CheckPolicy()
    {
        var source = new PixelRect(-900, 0, 900, 600);
        var card = new PixelRect(-300, 100, 320, 112);
        long since = -1;
        if (PacingFixture.StableFocus(false, true, 500, ref since) ||
            PacingFixture.StableFocus(true, true, 600, ref since) ||
            PacingFixture.StableFocus(true, false, 700, ref since) ||
            PacingFixture.StableFocus(true, true, 800, ref since) ||
            PacingFixture.StableFocus(true, true, 899, ref since) ||
            !PacingFixture.StableFocus(true, true, 900, ref since))
            throw new IOException("Setup must precede 100 ms of uninterrupted focus.");
        const string setup = "1 manual setup complete";
        long now = Stopwatch.Frequency;
        string Valid(long t, int x = -100, string button = "Left") =>
            $"{t} pointer-down screen={{X={x},Y=150}} button={button} x={x} y=150";
        string good = Valid(now);
        if (Click([setup, good], source, card, 2, now) != now)
            throw new IOException("Valid click lost.");
        string[][] invalid = [[setup], [setup, good, good], [setup, Valid(1)], [setup, Valid(now + 1)],
            [setup, Valid(now, -301)], [setup, Valid(now, 1)], [setup, Valid(now, -100, "Right")],
            [setup, good, "1 source moved"], [setup, good, "3 deactivated"], [setup, "bad pointer-down data"], [good], [setup, setup, good],
            ["3 manual setup complete", good]];
        foreach (var rows in invalid)
        {
            try
            {
                Click(rows, source, card, 2, now);
            }
            catch (IOException) { continue; }
            throw new IOException("Invalid click accepted.");
        }
        var sample = new NoticeWitness
        {
            source = source,
            card = card,
            challenge = 123,
            sent = 1,
            shown = 2,
            lastVisible = 4 * now
        };
        string report = "";
        try
        {
            sample.Observe(() => Task.CompletedTask, () => [setup, Valid(4 * now + 1)], json => report = json)
                .GetAwaiter().GetResult();
            throw new InvalidOperationException("Late click passed verification.");
        }
        catch (IOException error) when (error.Message == "Click followed the last verified visible sample.")
        {
            using var document = JsonDocument.Parse(report);
            var outcome = document.RootElement;
            if (outcome.GetProperty("challenge").GetInt32() != 123 ||
                outcome.GetProperty("lastVisible").GetInt64() != 4 * now ||
                outcome.GetProperty("clickVerified").GetBoolean() ||
                outcome.GetProperty("failure").GetString() != error.Message ||
                outcome.GetProperty("simulatedStatusToSourceDispatchMs").ValueKind != JsonValueKind.Null)
                throw new IOException("Rejected click lost its evidence or produced a timing verdict.");
        }
        report = "";
        NoticeTrial.Check(sample, setup, good);
        sample.lastVisible = now;
        try
        {
            sample.Observe(() => Task.FromException(new IOException("Focus lost before verification.")),
                () => throw new InvalidOperationException("Failed observation must skip click verification."),
                json => report = json).GetAwaiter().GetResult();
            throw new InvalidOperationException("Failed observation accepted.");
        }
        catch (IOException error) when (error.Message == "Focus lost before verification.")
        {
            using var document = JsonDocument.Parse(report);
            var outcome = document.RootElement;
            if (outcome.GetProperty("challenge").GetInt32() != 123 ||
                outcome.GetProperty("lastVisible").GetInt64() != now ||
                outcome.GetProperty("clickVerified").GetBoolean() ||
                outcome.GetProperty("failure").GetString() != error.Message)
                throw new IOException("Partial observation lost on focus failure.");
        }
        var original = new TimeoutException("Observation deadline.");
        try
        {
            sample.Observe(() => Task.FromException(original), () => [],
                _ => throw new IOException("Witness writer unavailable.")).GetAwaiter().GetResult();
            throw new InvalidOperationException("Failed observation accepted.");
        }
        catch (TimeoutException error) when (error == original && error.Data["witness"] != null) { }
        Console.WriteLine("Focus failure preserved the challenge and partial interval.");
        Console.WriteLine("Rejected click retained its independent challenge and timing evidence.");
        Console.WriteLine("Simulated loss click policy passed focus checks, one control and thirteen rejection cases.");
    }
}
