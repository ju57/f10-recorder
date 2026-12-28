#nullable enable
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    // At 250 ms and every 500 ms thereafter, transmit a 64 ms chirp. The
    // sweep identifies the endpoint and a Walsh code identifies the flash.
    // Pilots continue between flashes, including through the other input's loss.
    static float[] Markers(int ms, bool microphone, int deviceRate)
    {
        int channels = microphone ? 1 : 2;
        int frames = deviceRate / 100;
        var native = new float[(frames + 1) * channels];
        for (int i = 0; i <= frames; i++)
        {
            double offset = i * 48000d / deviceRate;
            double time = (ms * 48 + offset) / 48000d;
            double sample = (ms % 500 - 250) * 48 + offset;
            double pulse = 0;
            if (sample is >= 0 and < 3072)
            {
                double t = sample / 48000d;
                // Scramble the periodic Walsh rows to separate secondary
                // correlation peaks from the actual acquisition event.
                int chip = (int)sample / 96;
                uint mask = microphone ? 0x6a09e667u : 0x9e3779b9u;
                int parity = (BitOperations.PopCount((uint)(chip & ms / 500)) + (int)(mask >> chip & 1)) % 2;
                double taper = Math.Sin(Math.PI * (sample % 96) / 96);
                double cycles = (microphone ? 2500 : 700) * t + 12000 * t * t;
                pulse = (parity == 0 ? .28 : -.28) * taper * taper * Math.Sin(Math.Tau * cycles);
            }
            for (int channel = 0; channel < channels; channel++)
            {
                int hz = microphone ? 997 : channel == 0 ? 330 : 550;
                native[i * channels + channel] = (float)(pulse + .06 * Math.Sin(Math.Tau * hz * time));
            }
        }

        // Simulate the shared engine's client format with linear interpolation.
        // One lookahead sample covers the fractional end of a 44.1 kHz packet.
        var pcm = new float[480 * channels];
        for (int i = 0; i < 480; i++)
        {
            double index = i * frames / 480d;
            int left = (int)index;
            float fraction = (float)(index - left);
            for (int channel = 0; channel < channels; channel++)
            {
                int start = left * channels + channel;
                pcm[i * channels + channel] = float.Lerp(native[start], native[start + channels], fraction);
            }
        }
        return pcm;
    }

    static void CheckRecoveryMedia(string path, AudioTrackLayout layout, int? blockedStartMs = null,
        Scenario scenario = Scenario.Loss, bool blockedStop = false)
    {
        bool separate = layout == AudioTrackLayout.Separate;
        string name = separate ? "recovery-separate" : "recovery-mixed";
        var selected = new MicrophoneDevice("capture-A", "Studio input", MicrophoneAccess.Available, true);
        var replacement = selected with
        {
            Id = "capture-a"
        };
        MicrophoneDevice[] devices = [selected];
        var control = new WorkerMicrophone(() => devices);
        bool crossed = scenario is Scenario.CrossedPeriods or Scenario.LongRenderPeriod;
        control.Start(RecordingProfile.Load(Path.Combine(path, "fresh")), _ => { });
        endpoint = new Endpoint(scenario, Invalidated)
        {
            InitialRate = separate ? 44100 : 48000,
            ReturnRate = separate ? 96000 : 44100
        };
        using var audio = new LoopbackAudio(Selected, recording: true);
        endpoint.Owner = audio;
        mic = new();
        int periodMs = scenario switch
        {
            Scenario.MillisecondMicrophonePackets => 1,
            Scenario.ShortMicrophonePackets => 2,
            _ => 10
        };
        bool shortPackets = periodMs < 10;
        if (!shortPackets && !crossed)
        {
            SupplyMicrophone(0, 480);
        }
        int backlogMs = shortPackets ? 100 : 300;
        bool deliveredDuringStop = false;
        using var steps = pipeline = new Pipeline(control) { RecoveryStep = Step };
        string file = Path.Combine(path, name + ".mka");
        using Stream stream = blockedStartMs.HasValue || blockedStop || crossed
            ? new ObservedOutput() : File.Create(file);
        if (stream is ObservedOutput closing && blockedStop)
        {
            endpoint.OnStop = () =>
            {
                if (endpoint.Stops == 1)
                {
                    bool delivered = true;
                    for (int elapsed = 10; elapsed <= 600; elapsed += 10)
                    {
                        endpoint.Advance(10);
                        if (elapsed % 100 == 0)
                        {
                            int expected = 2000 + elapsed - 100;
                            delivered = delivered && audio.Unavailable &&
                                SpinWait.SpinUntil(() => closing.DeliveredMs == expected, 1000);
                        }
                    }
                    deliveredDuringStop = delivered;
                }
                return 0;
            };
        }
        if (stream is ObservedOutput delayed && blockedStartMs is int start)
        {
            bool missingAtProbe = scenario == Scenario.ReturnBeforeStart;
            Require(audio.Unavailable == missingAtProbe, "Wrong initial playback availability.");
            endpoint.Starting = device =>
            {
                if (device.Starts[^1] != start)
                {
                    return;
                }
                // Accumulate a real queue on the microphone thread while
                // the returning playback client blocks for 600 ms.
                bool delivered = true;
                for (int elapsed = 10; elapsed <= 600; elapsed += 10)
                {
                    device.Advance(10);
                    // Give the writer its normal 10 ms turns for a fast
                    // microphone and also stress 100 ms turns for the rest.
                    if (delivered && (shortPackets || elapsed % 100 == 0))
                    {
                        int expected = start + Math.Max(0, elapsed - backlogMs);
                        bool warning = missingAtProbe || start != 0 || elapsed > backlogMs;
                        delivered = SpinWait.SpinUntil(() => delayed.DeliveredMs == expected, 1000) &&
                            audio.Unavailable == warning;
                    }
                }
                Require(control.State.Audible && mic.Stops == 0,
                    $"Slow playback Start at {start} ms interrupted the healthy microphone.");
                Require(delivered, $"Delayed playback Start at {start} ms stalled recording or hid the warning.");
            };
        }
        audio.Start(stream, new MediaClock(Origin, Frequency, 0, 0), control, layout);
        Require(audio.worker.Join(15000) && audio.ProducerAbsent, "Recovery producer did not exit.");
        if (audio.Failure != null)
        {
            throw new IOException(name + " failed.", audio.Failure);
        }
        Require(endpoint.Starts.SequenceEqual([0, 4000, 7000]) && endpoint.Stops == 3 &&
            endpoint.Conversions == (separate ? 2 : 1) && mic.Starts == 3 && mic.Stops == 3 &&
            mic.Reads == mic.Releases && control.State.Audible && !control.Attached && !audio.Unavailable,
            "Recovery selected a replacement, lost user intent or leaked a client.");
        if (stream is ObservedOutput output)
        {
            byte[] transport = output.ToArray();
            CheckRecoveryPcm(transport, layout, blockedStartMs, 600 - backlogMs);
            if (crossed)
            {
                // The encoder and scorer consume the ordinary fixture.
                // Bind both schedules to exactly the same transport bytes.
                using var ordinary = File.OpenRead(file);
                byte[] digest = SHA256.HashData(transport);
                Require(digest.AsSpan().SequenceEqual(SHA256.HashData(ordinary)),
                    "Crossed device periods changed the recorded calibration input.");
                Console.WriteLine($"{name}.mka with crossed periods {Convert.ToHexString(digest)}");
            }
            string operation = blockedStop ? " with 600 ms playback Stop at 2000 ms" :
                blockedStartMs.HasValue ? $" with 600 ms playback Start at {blockedStartMs} ms" : "";
            Console.WriteLine($"Passed {scenario} {layout}{operation} and continuous microphone PCM.");
        }
        else
        {
            CheckRecoveryPcm(File.ReadAllBytes(file), layout, null);
            using var recording = File.OpenRead(file);
            File.WriteAllText(Path.Combine(path, name + ".json"), JsonSerializer.Serialize(new
            {
                sha256 = Convert.ToHexString(SHA256.HashData(recording)),
                endpoint.InitialRate,
                endpoint.ReturnRate,
                endpoint.Starts,
                endpoint.Conversions,
                microphoneStarts = mic.Starts,
                microphoneReturnRate = mic.DeviceRate,
                audio.ProducerAbsent,
                AudioPacketClock.ResamplerFilter
            }));
        }
        pipeline = null;
        mic = null;
        control.Stop();

        void Change(MicrophoneAction action) =>
            control.Change(new(control.State.Revision, action), Stopwatch.GetTimestamp(), default);

        void ShortPackets(int ms)
        {
            for (int timeMs = ms - 10; timeMs < ms; timeMs += periodMs)
            {
                SupplyMicrophone(timeMs, periodMs * 48);
            }
        }

        void Step(int ms)
        {
            if (shortPackets && ms <= 600)
            {
                ShortPackets(ms);
                if (ms < 600)
                {
                    return;
                }
            }
            // Stop exceptions are cleanup diagnostics. Check the observed
            // progress outside that native call, before the next retry.
            if (blockedStop && ms == 2610)
            {
                Require(control.State.Audible && mic.Stops == 0, "Slow playback Stop interrupted the microphone.");
                Require(deliveredDuringStop, "Slow playback Stop stalled recording or hid the warning.");
            }
            switch (ms)
            {
                // Revocation drops the 100 ms of undelivered samples as well.
                case 5100:
                    mic.Fail = "lost";
                    return;
                case 5110:
                case 7400:
                case 8400:
                    mic.Fail = null;
                    devices = [replacement];
                    control.Refresh();
                    break;
                case 6000:
                case 7600:
                case 8200:
                case 8600:
                    mic.DeviceRate = separate ? 44100 : 96000;
                    devices = [replacement, selected with { Default = false }];
                    control.Refresh();
                    break;
                // Mute during active playback, after the last idle block
                // and the first returned packet have both been delivered.
                case 7200:
                    Change(MicrophoneAction.Mute);
                    break;
                case 8000:
                    devices = [selected with { Access = MicrophoneAccess.Denied }];
                    control.Refresh();
                    break;
                case 9000:
                    Change(MicrophoneAction.Enable);
                    break;
            }
            var state = control.State;
            string expected = ms is >= 7200 and < 8000 ? "muted" : ms is >= 8000 and < 9000 ? "disabled" : "enabled";
            Require(state.Choice.Id == selected.Id && state.Choice.Mode == expected, "Wrong microphone or intent.");
            if (crossed && SupplyCrossedPackets(ms, scenario))
            {
                return;
            }
            // Return at 96 kHz while playback is absent. Keep the 1 ms
            // period into normal mixing when playback returns at 7 s.
            if (periodMs == 1 && ms is >= 6000 and <= 7050)
            {
                if (ms > 6000)
                {
                    ShortPackets(ms);
                }
                if (ms < 7050)
                {
                    return;
                }
            }
            // The returning device can offer its first packet before the
            // recorder has confirmed it and reopened the microphone gate.
            if (ms is < 5100 or >= 6000 and < 7200 or >= 9000)
            {
                SupplyMicrophone(ms, 480);
            }
        }
    }

    static void SupplyMicrophone(int timeMs, int frames)
    {
        int originMs = timeMs switch
        {
            >= 9500 => 9500,
            >= 9000 => 9000,
            >= 6000 => 6000,
            _ => 0
        };
        ulong position = (ulong)(timeMs - originMs) * (uint)mic.DeviceRate / 1000;
        mic.Packets.Enqueue((timeMs, position, frames, 0, timeMs == 9500 ? 1u : 0));
    }

    static bool SupplyCrossedPackets(int ms, Scenario scenario)
    {
        // The slow side of a 500 ppm clock can still be acquiring a
        // 100 ms render period one sample after the nominal deadline.
        if (ms == 9200 || ms == 9100 && scenario == Scenario.LongRenderPeriod)
        {
            mic.Now += (Frequency + 47999) / 48000;
        }
        // A 100 ms input becomes readable one poll after playback is due.
        // Cover cold start and an ordinary return during playback loss.
        if (ms is <= 1010 or >= 6000 and <= 7110)
        {
            int origin = ms < 6000 ? 0 : 6000;
            if (ms - origin >= 110 && ms % 100 == 10)
            {
                SupplyMicrophone(ms - 110, 4800);
            }
            if (ms is not (1010 or 7110))
            {
                return true;
            }
            // Catch up to the regular 10 ms schedule after the long packet.
            SupplyMicrophone(ms - 10, 480);
        }
        // After explicit Enable, deliver 1 ms inputs throughout each
        // 100 ms render period, including the simultaneous counter reset.
        if (ms < 9000)
        {
            return false;
        }
        for (int time = Math.Max(9000, ms - 10); time < ms; time++)
        {
            SupplyMicrophone(time, 48);
        }
        return true;
    }

    static void CheckRecoveryPcm(byte[] actual, AudioTrackLayout layout, int? blockedStartMs, int coveredMs = 0)
    {
        using var expected = new MemoryStream();
        var writer = new TimestampedAudio(expected, 48000, 2, "f32le", layout);
        bool separate = layout == AudioTrackLayout.Separate;
        for (int ms = 0; ms < 11000; ms += 10)
        {
            int playbackRate = ms switch
            {
                < 2000 when separate => 44100,
                >= 4000 and < 6000 => separate ? 96000 : 44100,
                _ => 48000
            };
            bool missing = ms / 1000 is 2 or 3 or 6 || ms >= blockedStartMs && ms < blockedStartMs + coveredMs;
            var system = missing ? new float[960] : Markers(ms, false, playbackRate);
            var input = separate ? new float[960] : system;
            if (ms is not (>= 5000 and < 6000 or >= 7100 and < 9000))
            {
                var mono = Markers(ms, true, ms < 6000 ? 48000 : separate ? 44100 : 96000);
                for (int i = 0; i < input.Length; i++)
                {
                    input[i] += mono[i / 2];
                }
            }
            byte[] pcm = MemoryMarshal.AsBytes(system.AsSpan()).ToArray();
            writer.WriteAcquired(pcm, 0, pcm.Length, ms * 48,
                system == input ? null : MemoryMarshal.AsBytes(input.AsSpan()).ToArray());
        }
        Require(actual.AsSpan().SequenceEqual(expected.GetBuffer().AsSpan(0, (int)expected.Length)),
            layout + " acquisition lost samples, silence or timestamps across recovery.");
    }
}
