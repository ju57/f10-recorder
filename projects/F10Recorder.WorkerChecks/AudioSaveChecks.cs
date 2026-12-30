#nullable enable
namespace F10Recorder;

internal static class AudioSaveChecks
{
    internal static void Run()
    {
        using var release = new ManualResetEventSlim();
        var thread = new Thread(() => release.Wait(5000));
        var render = new RenderLifetime();
        render.Track(thread);
        if (render.Closed)
        {
            throw new IOException("Render startup treated as completed.");
        }
        thread.Start();
        try
        {
            if (render.Closed)
            {
                throw new IOException("Unjoined render startup permitted reservation release.");
            }
        }
        finally
        {
            release.Set();
            thread.Join();
        }
        if (!render.Closed)
        {
            throw new IOException("Missing positive render closure.");
        }
        var quiet = new PlaybackReadiness(true, 5, true, false, .4f, 0, 0);
        if (!quiet.Ready || (quiet with
        {
            Local = false
        }).Ready || (quiet with
        {
            Idle = null
        }).Ready
            || (quiet with
            {
                Idle = 4
            }).Ready || (quiet with
            {
                Connected = false
            }).Ready
            || (quiet with
            {
                Muted = true
            }).Ready || (quiet with
            {
                Volume = 0
            }).Ready
            || (quiet with
            {
                Peak = float.NaN
            }).Ready || (quiet with
            {
                Peak = .01f
            }).Ready
            || (quiet with
            {
                Active = 1
            }).Ready)
        {
            throw new IOException("Unverified or busy playback host accepted.");
        }
        const int seconds = 9;
        var pcm = new float[seconds * 8000 * 2];
        for (int i = 0; i < pcm.Length / 2; i++)
        {
            pcm[2 * i] = pcm[2 * i + 1] = CalibrationSourceReference.Signal(i * 6);
        }
        var paints = Enumerable.Range(0, seconds * 60)
            .Select(i => new AudioSave.Paint(i, i / 60d, i / 60d + .003)).ToArray();
        var clock = Enumerable.Range(0, seconds * 100 + 1)
            .Select(i => new AudioSave.Position(i / 100d, i / 100d)).ToArray();
        var markers = AudioSave.Measure(pcm, seconds, clock, paints, .0001);
        if (markers.Length != 3 || markers.Any(m => m.BoundSeconds >= .05))
        {
            throw new IOException("Expected three complete synchronized coded markers.");
        }
        void Reject(float[] data, string reason)
        {
            try
            {
                AudioSave.Measure(data, seconds, clock, paints, .0001);
                throw new InvalidOperationException("Accepted " + reason);
            }
            catch (IOException)
            {
            }
        }
        Reject([], "missing audio");
        Reject(new float[pcm.Length], "silent audio");
        var dropout = pcm.ToArray();
        Array.Clear(dropout, 8000, 1600);
        Reject(dropout, "100 ms dropout outside the first complete marker");
        var delayed = new float[pcm.Length];
        Array.Copy(pcm, 0, delayed, 640, pcm.Length - 640);
        Reject(delayed, "40 ms A/V shift exceeding the bound with uncertainty");
        clock[300] = clock[290];
        try
        {
            AudioSave.Measure(pcm, seconds, clock, paints, .0001);
            throw new InvalidOperationException("Accepted a reset render clock.");
        }
        catch (AudioSave.InconclusiveException)
        {
        }
        Console.WriteLine("Passed coded stereo, missing audio, dropout, A/V offset and uncertain clock controls.");
    }
}
