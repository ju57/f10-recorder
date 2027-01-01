using System.Buffers.Binary;
using System.Text.Json;

namespace F10Recorder;

// Generated endpoint packets only. Exercise the worker protocol, native identity
// predicate, QPC bridge and the production timestamped transport without WASAPI.
internal static class PlaybackPacketChecks
{
    internal static async Task<int> Run(string root)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Fresh playback packet root required.");
        }
        Directory.CreateDirectory(root);
        const string left = "opaque-A", right = "opaque-a";
        Require(!LoopbackAudio.SelectedRender(left, left, 1, 1), "Accepted microphone.");
        Require(!LoopbackAudio.SelectedRender(left, left, 2, 0), "Accepted inactive endpoint.");
        Require(!LoopbackAudio.SelectedRender("", "", 1, 0), "Unbound device accepted.");
        foreach (string selected in new[] { left, right })
        {
            string tag = selected == left ? "low" : "high";
            var settings = new Settings { PlaybackEndpointId = selected, PlaybackEndpointName = "Speakers" };
            using var pipe = new MemoryStream();
            await WorkerProtocol.WriteAsync(pipe, new WorkerRequest { Command = "apply", Settings = settings }, default);
            pipe.Position = 0;
            var apply = await WorkerProtocol.ReadAsync<WorkerRequest>(pipe, default);
            apply.Settings.Validate();
            var profile = Path.Combine(root, tag);
            Directory.CreateDirectory(profile);
            RecordingProfile.Load(profile).Commit(apply.Settings, true, true, true);
            var saved = RecordingProfile.Load(profile);
            var status = new WorkerStatus { Config = saved.Settings, Metrics = new RecorderMetrics { PlaybackUnavailable = true } };
            using var reply = new MemoryStream();
            await WorkerProtocol.WriteAsync(reply, new WorkerReply { Status = status.ForClient() }, default);
            reply.Position = 0;
            var projected = (await WorkerProtocol.ReadAsync<WorkerReply>(reply, default)).Status;
            Require(projected.Config.PlaybackEndpointId == selected && projected.Config.PlaybackEndpointName == "Speakers"
                && projected.Metrics.PlaybackUnavailable && saved.Status.ActivationRequired, "Lost device identity or state.");

            const int rate = 48000;
            var clock = new MediaClock(70_000_000, 10_000_000, 0, 0);
            using var track = new MemoryStream();
            var buffer = new AudioPacketBuffer(track, rate, 2, "s16le", 0);
            int accepted = 0;
            foreach (int second in new[] { 0, 2 })
            {
                if (second == 2)
                {
                    buffer.Advance(2 * rate);
                }
                // Reverse order and restart device positions after one second of absence.
                foreach (string actual in second == 0 ? new[] { left, right } : new[] { right, left })
                {
                    if (!LoopbackAudio.SelectedRender(projected.Config.PlaybackEndpointId, actual, 1, 0))
                    {
                        continue;
                    }
                    accepted++;
                    var packets = new LoopbackAudio.PlaybackPackets(buffer, clock, rate);
                    for (int i = 0; i < 100; i++)
                    {
                        byte[] pcm = Tone(actual == left ? 440 : 880, i);
                        long time = clock.QpcEpoch + second * clock.QpcFrequency + i * 100000L;
                        packets.Add(pcm, (ulong)i * 480, (ulong)time, 0);
                        buffer.Advance(second * rate + i * 480);
                    }
                }
            }
            buffer.Advance(3 * rate);
            Require(accepted == 2, "The selected endpoint was missing or duplicated.");
            // Expected transport is built from the requested ID and absolute sample
            // numbers, independent of routing, client resets and QPC conversion.
            using var expected = new MemoryStream();
            var writer = new TimestampedAudio(expected, rate, 2, "s16le");
            for (int i = 0; i < 300; i++)
            {
                var data = i is >= 100 and < 200 ? new byte[1920] : Tone(selected == left ? 440 : 880, i % 100);
                writer.Write(data, 0, data.Length, i * 480);
            }
            Require(track.ToArray().SequenceEqual(expected.ToArray()), "Wrong device content, gap or timestamps.");
            Require(Math.Abs(new ReplaySaveClock(clock).PositionAt(clock.QpcEpoch + 3 * clock.QpcFrequency) - 3) < 1e-9,
                "Save cutoff lost the original epoch.");
            var returning = new LoopbackAudio.PlaybackPackets(buffer, clock, rate);
            bool rejected = false;
            try { returning.Add(new byte[1920], 0, 0, 4); }
            catch (IOException) { rejected = true; }
            Require(rejected, "Uncertain acquisition on return must fail.");
            File.WriteAllBytes(Path.Combine(root, tag + ".mka"), track.ToArray());
        }
        File.WriteAllText(Path.Combine(root, "filter.txt"), AudioPacketClock.ResamplerFilter);
        Console.WriteLine("Passed generated playback identity, framed Apply/status, timestamps, idle silence and return checks.");
        return 0;
    }

    static byte[] Tone(int frequency, int packet)
    {
        byte[] pcm = new byte[480 * 4];
        for (int j = 0; j < 480; j++)
        {
            short v = (short)(16000 * Math.Sin(2 * Math.PI * frequency * (480 * packet + j) / 48000));
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(4 * j), v);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(4 * j + 2), v);
        }
        return pcm;
    }

    static void Require(bool ok, string why)
    {
        if (!ok)
        {
            throw new IOException(why);
        }
    }
}
