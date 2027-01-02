using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using Frame = F10Recorder.GpuPacingSource.RecoveryFrame;
using Phase = F10Recorder.PlaybackRecoveryController.Phase;

namespace F10Recorder;

internal static partial class PlaybackRecoveryChecks
{
    static int CheckFrames(string root)
    {
        if (Directory.Exists(root) || File.Exists(root))
        {
            throw new IOException("Fresh frame check folder required.");
        }
        Directory.CreateDirectory(root);
        using var surface = Frame.Software();
        using var image = new Bitmap(Frame.Width, Frame.Height);
        using var g = Graphics.FromImage(image);
        using var font = new Font(FontFamily.GenericSansSerif, 32, FontStyle.Bold, GraphicsUnit.Pixel);
        int rejected = 0, guards = 0;
        void Reject<T>(Action attempt) where T : Exception
        {
            try { attempt(); }
            catch (T) { rejected++; return; }
            throw new InvalidOperationException("Accepted invalid frame or display receipt.");
        }
        void Publish(int id)
        {
            g.Flush();
            var phase = id == 1025 ? Phase.Hold : (Phase)(id % 5);
            if (surface.Publish(image, id, phase, () => guards++, null, default) != null)
            {
                throw new InvalidOperationException("Offscreen check returned live evidence.");
            }
        }
        for (int id = 0; id <= 1024; id++)
        {
            var phase = (Phase)(id % 5);
            PlaybackRecoveryStimulus.Draw(g, font, id, phase);
            Publish(id);
        }
        if (guards != 2050)
        {
            throw new InvalidOperationException("Missing presentation guard.");
        }
        Reject<InvalidDataException>(() => Publish(1024));
        Reject<InvalidDataException>(() => Publish(1026));
        PlaybackRecoveryStimulus.Draw(g, font, 1025, Phase.Reconnect);
        Reject<InvalidDataException>(() => Publish(1025));
        PlaybackRecoveryStimulus.Draw(g, font, 1025, Phase.Hold);
        g.FillRectangle(Brushes.Black, 0, 64, Frame.Width, Frame.Height - 64);
        Reject<InvalidDataException>(() => Publish(1025));
        for (int row = 1; row < 64; row++)
        {
            PlaybackRecoveryStimulus.Draw(g, font, 1025, Phase.Hold);
            using var low = new SolidBrush(Color.FromArgb(32, 32, 32));
            using var high = new SolidBrush(Color.FromArgb(224, 224, 224));
            if (row < 32)
            {
                g.FillRectangle(low, 0, row, 16, 32 - row);
            }
            int bottom = Math.Max(32, row);
            g.FillRectangle(high, 0, bottom, 16, 64 - bottom);
            Reject<InvalidDataException>(() => Publish(1025));
        }
        PlaybackRecoveryStimulus.Draw(g, font, 1025, Phase.Hold);
        int calls = 0;
        Reject<OperationCanceledException>(() => surface.Publish(image, 1025, Phase.Hold,
            () =>
            {
                if (++calls == 2)
                {
                    throw new OperationCanceledException();
                }
            }, null, default));
        Publish(1025);
        var ok = new GpuPacingSource.DisplaySample(0, 9, 17, 17, 120, 130);
        if (Frame.Confirm(8, 16, 90, 100, ok, false) != 120)
        {
            throw new IOException("Display timestamp changed.");
        }
        foreach (var bad in new[] { ok with { Count = 8 }, ok with { Count = 10 }, ok with { Hr = -1 },
            ok with { Displayed = 0 }, ok with { Sampled = 18 }, ok with { Sync = 99 }, ok with { Sync = 131 },
            ok with { Displayed = 16, Sampled = 16 }, ok with { Displayed = 15, Sampled = 15 },
            ok with { Observed = 100 + Stopwatch.Frequency / 10 } })
        {
            Reject<IOException>(() => Frame.Confirm(8, 16, 90, 100, bad, false));
        }
        Reject<IOException>(() => Frame.Confirm(8, 16, 120, 100, ok, false));
        long later = 121 + Stopwatch.Frequency / 20;
        Reject<IOException>(() => Frame.Confirm(8, 16, 120, later, ok with { Sync = later, Observed = later }, false));
        using var file = new FileStream(Path.Combine(root, "frames.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(file, new { software = true, presented = false, verified = 1026, rejected });
        Console.WriteLine($"Passed 1026 software frames and {rejected} rejections. No display evidence.");
        return 0;
    }
}
