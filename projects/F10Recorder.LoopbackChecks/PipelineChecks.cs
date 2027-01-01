using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    static Pipeline s_pipeline;

    // Real capture threads and transport. Only the device calls and passage
    // of time are simulated. The barrier makes each virtual 10 ms repeatable.
    sealed class Pipeline : IDisposable
    {
        readonly WorkerMicrophone _control;
        readonly MicrophoneShortcut _shortcut;
        readonly Settings _settings = new();
        int _now;
        internal Pipeline(WorkerMicrophone control)
        {
            this._control = control;
            _shortcut = new(control, (id, flags, key) => id == 4 && flags == 0x4001 && key == 113,
                id => id == 4, () => _now);
        }
        readonly AutoResetEvent _advance = new(false), _polled = new(false);
        internal Action StopDuringStart;
        internal Action<int> RecoveryStep { get; init; }
        internal int DisableAtMs { get; init; }
        internal void Release() => _advance.Set();
        internal void WaitForStep()
        {
            _polled.Set();
            Require(_advance.WaitOne(3000), "Virtual input was not advanced.");
        }
        internal void Ready()
        {
            if (StopDuringStart == null)
            {
                Require(_polled.WaitOne(3000), "Input owner did not poll.");
            }
        }

        internal static float[] Tones(int ms, params int[] hz)
        {
            var values = new float[480 * hz.Length];
            for (int i = 0; i < 480; i++)
            {
                for (int c = 0; c < hz.Length; c++)
                {
                    values[i * hz.Length + c] = (float)((hz.Length == 1 ? .25 : .15) *
                        Math.Sin(Math.Tau * hz[c] * (ms * 48 + i) / 48000));
                }
            }
            return values;
        }

        internal void Step(int ms)
        {
            if (StopDuringStart != null) { StopDuringStart(); return; }
            if (ms == 11100)
            {
                s_endpoint.Owner.Dispose();
                _advance.Set();
                return;
            }
            s_mic.Now = Origin + ms * Frequency / 1000;
            _now = ms;
            if (RecoveryStep != null)
            {
                RecoveryStep(ms);
                _advance.Set();
                Ready();
                return;
            }
            _shortcut.Sync(_settings, true);
            void Change(MicrophoneAction action) =>
                _control.Change(new(_control.State.Revision, action), Stopwatch.GetTimestamp(), default);

            // Playback has a 100 ms cushion. Revoke before the next delivered
            // block. On opening, the acquisition timestamp is the lower bound.
            switch (ms)
            {
                case 1100:
                case 4000:
                    Require(_shortcut.Dispatch(4, 0x710001, (uint)ms), "Simulated Alt+F2 rejected.");
                    break;
                case 5100: s_mic.Fail = "read"; break;
                case 6000:
                    s_mic.Fail = null;
                    _control.Refresh();
                    Require(_control.State.Action == MicrophoneAction.Enable, "Restoration enabled the microphone.");
                    Require(!_shortcut.Dispatch(4, 0x710001, (uint)ms), "Shortcut enabled restored input.");
                    break;
                case 7000: Change(MicrophoneAction.Enable); break;
            }
            if (ms == DisableAtMs)
            {
                Change(MicrophoneAction.Disable);
            }
            if (_control.State.Audible)
            {
                s_mic.Packets.Enqueue((ms, (ulong)ms * 48, 480, 0, 0));
            }
            _advance.Set();
            Ready();
        }

        public void Dispose()
        {
            _shortcut.Dispose();
            _advance.Dispose();
            _polled.Dispose();
        }
    }

    static WorkerMicrophone PipelineControl(string path)
    {
        var control = new WorkerMicrophone(() => [new("capture-A", "Studio input", MicrophoneAccess.Available, true)]);
        control.Start(RecordingProfile.Load(Path.Combine(path, "fresh")), _ => { });
        return control;
    }

    static void CheckPipeline(string path)
    {
        CheckTransport(path, AudioTrackLayout.Mixed);
        CheckTransport(path, AudioTrackLayout.Separate);
        CheckTransport(path, AudioTrackLayout.Mixed, disableDuringMargin: true);
        CheckTransport(path, AudioTrackLayout.Separate, disableDuringMargin: true);
        CheckRecoveryMedia(path, AudioTrackLayout.Mixed);
        CheckRecoveryMedia(path, AudioTrackLayout.Separate);
        CheckRecoveryMedia(path, AudioTrackLayout.Mixed, blockedStartMs: 4000);
        CheckRecoveryMedia(path, AudioTrackLayout.Mixed, blockedStartMs: 0);
        CheckRecoveryMedia(path, AudioTrackLayout.Mixed, blockedStartMs: 0, scenario: Scenario.ReturnBeforeStart);
        CheckRecoveryMedia(path, AudioTrackLayout.Mixed, blockedStop: true);
        CheckRecoveryMedia(path, AudioTrackLayout.Mixed, blockedStartMs: 0, scenario: Scenario.ShortMicrophonePackets);
        CheckRecoveryMedia(path, AudioTrackLayout.Mixed, blockedStartMs: 0, scenario: Scenario.MillisecondMicrophonePackets);
        CheckRecoveryMedia(path, AudioTrackLayout.Mixed, scenario: Scenario.CrossedPeriods);
        CheckRecoveryMedia(path, AudioTrackLayout.Separate, scenario: Scenario.CrossedPeriods);
        CheckRecoveryMedia(path, AudioTrackLayout.Mixed, scenario: Scenario.LongRenderPeriod);
        CheckRecoveryMedia(path, AudioTrackLayout.Separate, scenario: Scenario.LongRenderPeriod);
        CheckTrackLayout();
        CheckCalibrationRoute(path);
        CheckClockRestart(path);
        CheckBlockedInput(path);
        Console.WriteLine("Passed threaded mixed and separate microphone and playback transport.");
    }

    static void CheckCalibrationRoute(string path)
    {
        s_endpoint = new Endpoint(Scenario.Loss, Invalidated);
        using var audio = new LoopbackAudio(Selected);
        s_endpoint.Owner = audio;
        s_mic = new();
        int calls = 0;
        var control = new WorkerMicrophone(() => [new("generated", "Virtual", MicrophoneAccess.Available, true)])
        {
            CalibrationSamples = (_, _) => { },
            CalibrationMixer = (_, _, _, _) => calls++
        };
        control.Start(RecordingProfile.Load(Path.Combine(path, "generated")), _ => { });
        try
        {
            using var invalid = MicrophoneTrack.Start(audio, control);
            throw new InvalidDataException("Generated source accepted on the ordinary mixed layout.");
        }
        catch (IOException error) when (error.Message == "Invalid calibration microphone transport.") { }
        Require(!control.Attached, "Failed calibration remained attached.");
        audio._trackLayout = AudioTrackLayout.Separate;
        using (var track = MicrophoneTrack.Start(audio, control))
        {
            Require(control.Attached && track.Mixer != null, "Calibration route was not selected.");
            track.Mixer(new byte[8], 0, 8, 0);
        }
        Require(!control.Attached && calls == 1 && s_mic.Activations == 0 && s_mic.Starts == 0,
            "Generated input opened a microphone or survived closure.");
        s_mic = null;
        control.Stop();
    }

    static void CheckTransport(string path, AudioTrackLayout layout, bool disableDuringMargin = false)
    {
        bool separate = layout == AudioTrackLayout.Separate;
        var control = PipelineControl(path);
        s_endpoint = new Endpoint(Scenario.Loss, Invalidated);
        using var audio = new LoopbackAudio(Selected);
        s_endpoint.Owner = audio;
        s_mic = new();
        s_mic.Packets.Enqueue((0, 0, 480, 0, 0));
        // Keep the 9.110 s Disable as an independent revocation check.
        // The 9.130 s control delivers the last idle block through 9 s
        // before closing the gate, preserving the calibrated media.
        using var steps = s_pipeline = new Pipeline(control) { DisableAtMs = disableDuringMargin ? 9110 : 9130 };
        var file = Path.Combine(path, separate ? "separate.mka" : "mix.mka");
        using Stream stream = disableDuringMargin ? new MemoryStream() : File.Create(file);
        audio.Start(stream, new MediaClock(Origin, Frequency, 0, 0), control, layout);
        Require(audio._worker.Join(15000) && audio.ProducerAbsent, "Audio producer did not exit.");
        if (audio.Failure != null)
        {
            throw new IOException(layout + " capture failed.", audio.Failure);
        }
        Require(s_endpoint.Starts.Count == 1 && s_endpoint.Stops == 1 && s_mic.Starts == 3 && s_mic.Stops == 3 &&
            s_mic.Reads == s_mic.Releases + 1 && control.State.Peak == null, layout + " client lifetime changed.");
        // CI needs no codec installation. Check the exact PCM transport,
        // including every transition and the reused playback-silence buffer.
        using var expected = new MemoryStream();
        var writer = new TimestampedAudio(expected, 48000, 2, "f32le", layout);
        for (int ms = 0; ms < 11000; ms += 10)
        {
            var stereo = ms is >= 8000 and < 10000 ? new float[960] : Pipeline.Tones(ms, 440, 660);
            var input = separate ? new float[960] : stereo;
            if (ms / 1000 is 0 or 4 or 7 or 8 && (!disableDuringMargin || ms < 8980))
            {
                var mono = Pipeline.Tones(ms, 997);
                for (int i = 0; i < input.Length; i++)
                {
                    input[i] += mono[i / 2];
                }
            }
            var bytes = MemoryMarshal.AsBytes(stereo.AsSpan()).ToArray();
            writer.WriteAcquired(bytes, 0, bytes.Length, ms * 48,
                separate ? MemoryMarshal.AsBytes(input.AsSpan()).ToArray() : null);
        }
        byte[] actual = stream is MemoryStream memory ? memory.ToArray() : File.ReadAllBytes(file);
        Require(actual.AsSpan().SequenceEqual(
            expected.GetBuffer().AsSpan(0, (int)expected.Length)), layout + " PCM or packet timestamps changed.");
        Console.WriteLine($"{layout} idle playback and Disable at {steps.DisableAtMs} ms passed.");
        if (!disableDuringMargin)
        {
            File.WriteAllText(Path.Combine(path, separate ? "separate.json" : "pipeline.json"), JsonSerializer.Serialize(new
            {
                playbackStarts = s_endpoint.Starts.Count, playbackStops = s_endpoint.Stops, s_mic.Starts, s_mic.Stops,
                s_mic.Reads, s_mic.Releases, deniedReads = 1, audio.ProducerAbsent, AudioPacketClock.ResamplerFilter
            }));
        }
        s_pipeline = null;
        s_mic = null;
        control.Stop();
    }

    static void CheckTrackLayout()
    {
        using var output = new MemoryStream();
        var paired = new TimestampedAudio(output, 48000, 2, "f32le", AudioTrackLayout.Separate);
        var packet = new byte[16];
        long start = output.Length;
        foreach (var missing in new byte[][] { null, new byte[8] })
        {
            try
            {
                paired.WriteAcquired(packet, 0, packet.Length, 0, missing);
                throw new InvalidDataException("Missing or short microphone block became silence.");
            }
            catch (ArgumentException) { Require(output.Length == start, "Wrote half a packet."); }
        }
        paired.WriteAcquired(packet, 0, packet.Length, 0, packet);
        using var single = new MemoryStream();
        var mixed = new TimestampedAudio(single, 48000, 2, "f32le");
        try
        {
            mixed.WriteAcquired(packet, 0, packet.Length, 0, packet);
            throw new InvalidDataException("Changed track layout after opening the transport.");
        }
        catch (ArgumentException) { }
    }

    static void CheckClockRestart(string path)
    {
        var control = PipelineControl(path);
        using var shortcut = new MicrophoneShortcut(control, (_, _, _) => true, _ => true, () => 10);
        var settings = new Settings();
        for (int pass = 0; pass < 2; pass++)
        {
            s_endpoint = new Endpoint(Scenario.Loss, Invalidated);
            using var audio = new LoopbackAudio(Selected);
            s_endpoint.Owner = audio;
            audio._mediaClock = new MediaClock(Origin, Frequency, 0, 0);
            if (pass == 0)
            {
                audio.SampleRate = 44100;
            }
            else
            {
                audio.Channels = 6;
            }
            shortcut.Sync(settings, true);
            Require(shortcut.Status == MicrophoneShortcutStatus.Ready, "Missing initial shortcut.");
            using (var restricted = MicrophoneTrack.Start(audio, control))
            {
                Require(restricted != null && restricted.Mixer == null, "Mixed an unqualified playback format.");
                control.Refresh();
                shortcut.Sync(settings, true);
                var blocked = control.State;
                Require(blocked.UnsupportedPlayback && blocked.Access == MicrophoneAccess.Available &&
                    blocked.Choice.Mode == "enabled" && !blocked.Audible && blocked.Peak == null &&
                    !control.TryAcquire(out _, out _) && shortcut.Status == MicrophoneShortcutStatus.Inactive,
                    "Unsupported playback left the microphone active.");
            }
            Require(!control.State.UnsupportedPlayback && control.State.Peak == null,
                "Ended playback left a format warning on the paused worker.");
            audio.SampleRate = 48000;
            audio.Channels = 2;
            // Thirteen acquired packets are ready when Start returns.
            s_mic = new() { DuringStart = () => s_mic.Now += 13 * Frequency / 100 };
            using var steps = s_pipeline = new Pipeline(control);
            for (int i = 0; i < 13; i++)
            {
                s_mic.Packets.Enqueue((10 * i, (ulong)i * 480, 480, 0, 0));
            }
            var before = control.State.Revision;
            using (var track = MicrophoneTrack.Start(audio, control))
            {
                try
                {
                    steps.Ready();
                    shortcut.Sync(settings, true);
                    Require(track.Mixer != null && control.State.Audible && !control.State.UnsupportedPlayback &&
                        shortcut.Status == MicrophoneShortcutStatus.Ready, "Compatible playback did not restore input.");
                    Require(control.State.Revision != before && control.State.Peak == null &&
                        MicrophoneTrack.Start(audio, control) == null, "Timeline ownership or stale meter.");
                    var block = new byte[5280 * 8];
                    track.Mix(block, 0, block.Length, 0);
                    var samples = MemoryMarshal.Cast<byte, float>(block.AsSpan());
                    Require(samples[2] != 0 && samples[9602] != 0, "Large packet truncated or old epoch retained.");
                    var tail = new byte[480 * 8];
                    track.Mix(tail, 0, tail.Length, 5280 - 5);
                    Require(tail.AsSpan(0, 5 * 8).IndexOfAnyExcept((byte)0) < 0 &&
                        tail.AsSpan(6 * 8).IndexOfAnyExcept((byte)0) >= 0, "Replayed microphone frames on negative correction.");
                    Array.Clear(tail);
                    track.Mix(tail, 0, tail.Length, 5760);
                    Require(control.State.Peak > 0 && tail.AsSpan().IndexOfAnyExcept((byte)0) >= 0,
                        "Positive correction lost microphone stream.");
                }
                finally { audio._stopping = true; steps.Release(); }
            }
            Require(control.State.Peak == null && control.State.Audible && s_mic.Stops == 1, "Timeline did not detach.");
            s_pipeline = null;
            s_mic = null;
        }
        control.Stop();
        Console.WriteLine("Passed 44.1 kHz and surround restrictions, compatible restart, overlapping PTS and large playback packets.");
    }

    static void CheckBlockedInput(string path)
    {
        var control = PipelineControl(path);
        s_endpoint = new Endpoint(Scenario.Loss, Invalidated);
        using var audio = new LoopbackAudio(Selected);
        s_endpoint.Owner = audio;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var stopping = new ManualResetEventSlim();
        s_mic = new() { DuringStart = () => { entered.Set(); Require(release.Wait(5000), "Start release timed out."); } };
        using var steps = s_pipeline = new Pipeline(control);
        steps.StopDuringStart = () =>
        {
            Require(entered.Wait(3000), "Input start was never reached.");
            audio.Dispose();
            stopping.Set();
        };
        using var output = new MemoryStream();
        audio.Start(output, new MediaClock(Origin, Frequency, 0, 0), control);
        try { Require(stopping.Wait(4000) && !audio.ProducerAbsent, "Input owner disappeared during blocked Start."); }
        finally { release.Set(); }
        Require(audio._worker.Join(3000) && audio.Failure == null && audio.ProducerAbsent &&
            s_mic.Starts == 1 && s_mic.Stops == 1 && s_mic.Reads == 0, "Input read or leaked during shutdown.");
        s_pipeline = null;
        s_mic = null;
        control.Stop();
        Console.WriteLine("Passed producer shutdown during blocked microphone Start.");
    }
}
