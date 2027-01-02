using System.Runtime.InteropServices;
using System.Text.Json;

namespace F10Recorder;

// Only the test executable supplies these platform operations. Each case
// joins the real loopback thread before replacing the virtual endpoint.
public sealed partial class LoopbackAudio
{
    const string Selected = "opaque-A";
    const long Epoch = 70_000_000;
    const int Invalidated = unchecked((int)0x88890004);
    static Endpoint s_endpoint;

    static IMMDeviceEnumerator CreateEnumerator() =>
        s_pipeline != null && Thread.CurrentThread == s_endpoint.Owner._worker ? s_endpoint : (IMMDeviceEnumerator)s_mic ?? s_endpoint;
    static bool MicrophoneAllowed() => s_mic.Allowed;
    static bool QueryPerformanceCounter(out long value)
    {
        if (s_mic != null) { value = s_mic.Now; return true; }
        value = s_endpoint.Qpc;
        if (Thread.CurrentThread != s_endpoint.Owner._worker)
        {
            Interlocked.Increment(ref s_endpoint.WriterReads);
        }
        return true;
    }
    static void WaitForAudio(int milliseconds) => s_endpoint.Advance(milliseconds);
    static void WaitForMicrophone() => s_pipeline.WaitForStep();

    enum Scenario
    {
        Missing, ReturnBeforeStart, Loss, LostAfterMismatch, BadTimestamp, FutureTimestamp, Fatal, Stop,
        ShortMicrophonePackets, MillisecondMicrophonePackets, CrossedPeriods, LongRenderPeriod, LostAtService
    }
    enum State { Active, Missing, Incompatible }

    static int Main(string[] args)
    {
        if (args is not [var path] || Directory.Exists(path))
        {
            return 2;
        }
        Log.DirectoryPath = Directory.CreateDirectory(path).FullName;
        CheckTeardown();
        CheckRecovery(Scenario.Missing);
        CheckRecovery(Scenario.Loss);
        CheckRecovery(Scenario.Loss, unchecked((int)0x88890026));
        CheckRecovery(Scenario.Loss, unchecked((int)0x88890010));
        CheckRecovery(Scenario.LostAfterMismatch);
        CheckRecovery(Scenario.LostAfterMismatch, unchecked((int)0x8889000F));
        CheckRecovery(Scenario.LostAfterMismatch, unchecked((int)0x8889000A));
        CheckRecovery(Scenario.LostAfterMismatch, unchecked((int)0x80070490));
        CheckRecovery(Scenario.LostAtService);
        CheckRecovery(Scenario.BadTimestamp);
        CheckRecovery(Scenario.BadTimestamp, unchecked((int)0x88890026));
        CheckRecovery(Scenario.FutureTimestamp);
        CheckRecovery(Scenario.Fatal, unchecked((int)0x80004005));
        CheckRecovery(Scenario.Stop);
        CheckFormatReturn();
        CheckFormatAtStartup();
        CheckReturnBeforeStart();
        CheckReopen(path);
        CheckMicrophone(path);
        CheckShortcut(path);
        CheckPipeline(path);
        Console.WriteLine("Passed virtual loopback, delayed reopen and microphone checks. No devices opened.");
        return 0;
    }

    static void CheckFormatAtStartup()
    {
        s_endpoint = new Endpoint(Scenario.Loss, Invalidated) { ReturnAt = 0, ReturnRate = 44100, ReturnChannels = 1 };
        s_endpoint.SaveClock = new ReplaySaveClock(s_endpoint.Clock);
        using var probe = new LoopbackAudio(Selected, requireDevice: true);
        Require(probe.MatchesStream(44100, 1, 4, "f32le"), "The native format probe hid a changed mix.");
        using var audio = new LoopbackAudio(Selected, recording: true);
        s_endpoint.Owner = audio;
        Require(!audio.ContinuousPlayback, "Converted playback counted as a native qualification.");
        Require(audio.MatchesStream(48000, 2, 8, "f32le"), "Changed startup format would block the microphone.");
        Require(audio.EndpointId == probe.EndpointId &&
            audio.LaunchFormat == (probe.SampleRate, probe.Channels, probe.FfmpegFormat),
            "A converted cold start borrowed the native 48 kHz storage scope.");
        using var stream = new MemoryStream();
        audio.Start(stream, s_endpoint.Clock);
        Require(audio._worker.Join(4000) && audio.Failure == null && s_endpoint.Conversions == 1 &&
            s_endpoint.Starts.SequenceEqual([0]) && s_endpoint.Stops == 1, "Cold adapter failed.");
        using var expected = new MemoryStream();
        var writer = new TimestampedAudio(expected, 48000, 2, "f32le");
        var pcm = new byte[480 * 8];
        MemoryMarshal.Cast<byte, float>(pcm.AsSpan()).Fill(.25f);
        for (int i = 0; i < 100; i++)
        {
            writer.Write(pcm, 0, pcm.Length, 480 * i);
        }
        Require(stream.ToArray().AsSpan().SequenceEqual(expected.ToArray()),
            "Cold conversion lost PCM or acquisition time.");
    }

    static void CheckReturnBeforeStart()
    {
        s_endpoint = new Endpoint(Scenario.ReturnBeforeStart, Invalidated) { ReturnAt = 0 };
        s_endpoint.SaveClock = new ReplaySaveClock(s_endpoint.Clock);
        using var audio = new LoopbackAudio(Selected, recording: true);
        s_endpoint.Owner = audio;
        Require(audio.Unavailable, "Absent device appeared available at cold start.");
        using var stream = new MemoryStream();
        audio.Start(stream, s_endpoint.Clock);
        Require(audio._worker.Join(4000) && audio.Failure == null && !audio.Unavailable &&
            s_endpoint.Starts.SequenceEqual([0]) && s_endpoint.States[0] == State.Active && !audio.ContinuousPlayback,
            "An immediate return between probing and starting retained a stale warning.");
    }

    static void CheckFormatReturn()
    {
        foreach (var (rate, channels) in new[] { (44100, 2), (48000, 1), (96000, 2) })
        {
            s_endpoint = new Endpoint(Scenario.Loss, Invalidated)
            {
                ReturnRate = rate,
                ReturnChannels = (short)channels
            };
            s_endpoint.SaveClock = new ReplaySaveClock(s_endpoint.Clock);
            using var audio = new LoopbackAudio(Selected);
            s_endpoint.Owner = audio;
            Require(audio.LaunchFormat == (48000, 2, "f32le"), "Wrong measured startup format.");
            using var stream = new MemoryStream();
            audio.Start(stream, s_endpoint.Clock);
            Require(audio._worker.Join(4000) && audio.ProducerAbsent, "Format recovery did not exit.");
            Require(audio.LaunchFormat == (48000, 2, "f32le"), "A retry changed the launch scope.");
            Require(audio.Failure == null, audio.Failure?.ToString());
            Require(s_endpoint.Conversions == 1 && s_endpoint.Starts.SequenceEqual([0, 4000]) && s_endpoint.Stops == 2 &&
                s_endpoint.States.SequenceEqual([State.Active, State.Missing, State.Missing, State.Incompatible,
                    State.Active, State.Active]) && !audio.ContinuousPlayback && !audio.Unavailable &&
                audio.MatchesStream(48000, 2, 8, "f32le"),
                $"No same-stream return from {rate} Hz, {channels} channels.");
            CheckTransport(stream.ToArray(), 4000);
        }
    }

    static void CheckRecovery(Scenario scenario, int loss = Invalidated)
    {
        s_endpoint = new Endpoint(scenario, loss);
        s_endpoint.SaveClock = new ReplaySaveClock(s_endpoint.Clock);
        using var audio = new LoopbackAudio(Selected);
        s_endpoint.Owner = audio;
        Require(audio.ContinuousPlayback == !audio.Unavailable && audio.Unavailable == (scenario is Scenario.Missing or Scenario.Stop)
            && audio.MatchesStream(48000, 2, 8, "f32le"), "Unexpected startup availability or stream format.");
        using var stream = new MemoryStream();
        audio.Start(stream, s_endpoint.Clock);
        Require(audio._worker.Join(4000) && audio.ProducerAbsent, "Loopback did not stop.");
        byte[] bytes = stream.ToArray();
        string name = $"{scenario}-{loss:X8}";
        File.WriteAllText(Path.Combine(Log.DirectoryPath, name + ".json"), JsonSerializer.Serialize(new {
            s_endpoint.Lookups, s_endpoint.Starts, s_endpoint.Stops, states = s_endpoint.States.Select(x => x.ToString()),
            bytes = bytes.Length, error = audio.Failure?.Message
        }));
        Require(audio.EndpointId == Selected && s_endpoint.Stops == s_endpoint.Starts.Count, "Wrong ID or leaked client.");
        if (scenario == Scenario.Fatal)
        {
            Require(audio.Failure?.HResult == loss && s_endpoint.Starts.Count == 1, "Unrecognized failure was retried.");
            return;
        }
        if (scenario is Scenario.BadTimestamp or Scenario.FutureTimestamp)
        {
            Require(audio.Failure is IOException && audio.Failure.Message.Contains("invalid timestamp")
                && s_endpoint.Starts.Count == 2, "Uncertain acquisition on return must fail.");
            return;
        }
        Require(audio.Failure == null, audio.Failure?.ToString());
        if (scenario == Scenario.Stop)
        {
            Require(s_endpoint.Starts.Count == 0 && s_endpoint.Lookups.Count == 2, "Retried after cancellation.");
            return;
        }

        bool missing = scenario == Scenario.Missing;
        Require(s_endpoint.Lookups.SequenceEqual(missing ? new[] { 0, 0, 1000, 2000, 3000 } : new[] { 0, 0, 2000, 3000, 4000 }),
            "Unexpected retry schedule.");
        Require(s_endpoint.Starts.SequenceEqual(missing ? new[] { 3000 } : new[] { 0, 4000 }), "Unexpected stream activation.");
        Require(!audio.ContinuousPlayback, "Reconnection hid the playback interruption from qualification.");
        State[] expected = scenario switch
        {
            Scenario.Missing => [State.Missing, State.Missing, State.Incompatible, State.Active, State.Active],
            Scenario.LostAfterMismatch => [State.Active, State.Missing, State.Incompatible, State.Missing, State.Active, State.Active],
            Scenario.LostAtService => [State.Active, State.Missing, State.Missing, State.Missing, State.Active, State.Active],
            _ => [State.Active, State.Missing, State.Missing, State.Incompatible, State.Active, State.Active]
        };
        Require(s_endpoint.States.SequenceEqual(expected), $"Incorrect availability during {name}.");
        CheckTransport(bytes, missing ? 3000 : 4000);
    }

    // Use absolute sample positions, independent of the client clock which
    // restarts at zero. The last 100 ms of silence drains at the 5 ms poll
    // cadence once the new client opens. Retry waits advance by 10 ms.
    static void CheckTransport(byte[] actual, int resumeMs, bool backlogged = false)
    {
        using var expected = new MemoryStream();
        var writer = new TimestampedAudio(expected, 48000, 2, "f32le");
        for (int ms = 0; ms < resumeMs + 1000;)
        {
            int step = !backlogged && ms >= resumeMs - 100 && ms < resumeMs ? 5 : 10;
            float sample = ms >= resumeMs ? -.5f : resumeMs >= 4000 && ms < 1000 ? .25f : 0;
            byte[] pcm = new byte[step * 48 * 8];
            MemoryMarshal.Cast<byte, float>(pcm.AsSpan()).Fill(sample);
            writer.Write(pcm, 0, pcm.Length, ms * 48);
            ms += step;
        }
        Require(actual.AsSpan().SequenceEqual(expected.GetBuffer().AsSpan(0, (int)expected.Length)),
            "Incorrect silence, timestamps or samples after reopening.");
    }

    static void Require(bool ok, string reason)
    {
        if (!ok)
        {
            throw new InvalidDataException(reason);
        }
    }
}
