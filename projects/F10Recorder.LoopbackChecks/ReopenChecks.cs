using System.Text.Json;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    // Observe completed payloads, not just timestamps in a stream flushed after recovery.
    sealed class ObservedOutput : MemoryStream
    {
        int _delivered, _writing;
        internal int DeliveredMs => Volatile.Read(ref _delivered);
        internal Action OnPayload;

        public override void Write(byte[] data, int offset, int count)
        {
            Require(Interlocked.Exchange(ref _writing, 1) == 0, "Concurrent transport writers.");
            try
            {
                // In these fixtures the smallest PCM payload is 5 ms, larger than any header.
                bool pcm = count >= 5 * 48 * 8;
                if (pcm)
                {
                    OnPayload?.Invoke();
                }
                base.Write(data, offset, count);
                if (pcm)
                {
                    Interlocked.Add(ref _delivered, count / (48 * 8));
                }
            }
            finally { Volatile.Write(ref _writing, 0); }
        }
    }

    static void CheckReopen(string root)
    {
        var results = new List<object>();
        foreach (string test in new[] { "initialize", "start", "late", "write-failure", "stop", "stop-join" })
        {
            s_endpoint = new Endpoint(Scenario.Loss, Invalidated);
            s_endpoint.SaveClock = new ReplaySaveClock(s_endpoint.Clock);
            using var audio = new LoopbackAudio(Selected);
            s_endpoint.Owner = audio;
            using var output = new ObservedOutput();
            using var blocked = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var started = new ManualResetEventSlim();
            int progress = 0;
            void Delay(Endpoint e)
            {
                Require(audio.Unavailable && output.DeliveredMs >= 3890, "Premature recovery.");
                // Only this mock advances virtual time. Require actual writes while the
                // native call is still waiting, with 100 ms held back throughout.
                for (int step = 0; step <= 250; step += 10)
                {
                    if (step > 0)
                    {
                        e.Elapse(10);
                    }
                    if (test == "start" && step == 250)
                    {
                        // Force a full writer iteration after the cap. A loop that
                        // blindly filled to now - 100 ms would overwrite 150 ms.
                        int reads = Volatile.Read(ref e.WriterReads);
                        Require(SpinWait.SpinUntil(() => Volatile.Read(ref e.WriterReads) >= reads + 3, 1000),
                            "No writer turn during delayed Start.");
                    }
                    int expected = 3900 + Math.Min(step, test == "start" ? 100 : 250);
                    Require(SpinWait.SpinUntil(() => output.DeliveredMs >= expected, 1000),
                        $"Audio stalled in {test} at {step} ms, delivered {output.DeliveredMs} ms.");
                    Require(output.DeliveredMs == expected && audio.Unavailable, "Silence overran first packet.");
                    progress = output.DeliveredMs;
                }
            }
            switch (test)
            {
                case "initialize":
                    s_endpoint.ReturnAt = 4250;
                    s_endpoint.Opening = Delay;
                    break;
                case "start":
                    s_endpoint.Starting = Delay;
                    break;
                case "late":
                    s_endpoint.Late = true;
                    break;
                case "write-failure":
                case "stop":
                case "stop-join":
                    s_endpoint.Opening = e =>
                    {
                        output.OnPayload = () =>
                        {
                            blocked.Set();
                            if (test == "write-failure")
                            {
                                throw new IOException("injected transport failure");
                            }
                            Require(release.Wait(5000), "Blocked write not released.");
                        };
                        e.Elapse(20);
                        Require(blocked.Wait(1000), "Writer did not run during open.");
                        if (test == "write-failure")
                        {
                            throw new System.Runtime.InteropServices.COMException("loss", Invalidated);
                        }
                        if (test == "stop")
                        {
                            Require(release.Wait(2000), "Open not released.");
                        }
                    };
                    if (test == "stop-join")
                    {
                        s_endpoint.Starting = _ => started.Set();
                    }
                    break;
            }
            audio.Start(output, s_endpoint.Clock);
            if (test == "stop")
            {
                Require(blocked.Wait(2000) && !audio.ProducerAbsent, "Blocked producer missed.");
                var stop = Task.Run(audio.Dispose);
                try { Require(SpinWait.SpinUntil(() => !output.CanWrite, 1000), "Dispose did not close the pipe."); }
                finally { release.Set(); }
                Require(stop.Wait(2000), "Shutdown exceeded deadline.");
            }
            if (test == "stop-join")
            {
                try
                {
                    Require(started.Wait(2000) && SpinWait.SpinUntil(() =>
                        (audio._worker.ThreadState & ThreadState.WaitSleepJoin) != 0, 1000), "Missing writer join.");
                    // This stream deliberately ignores Close until release. Dispose must
                    // remain bounded without declaring the blocked producer gone.
                    Require(Task.Run(audio.Dispose).Wait(2500) && !output.CanWrite && !audio.ProducerAbsent,
                        "Unbounded shutdown or premature absence.");
                }
                finally { release.Set(); }
            }
            Require(audio._worker.Join(4000) && audio.ProducerAbsent, "Loopback did not join.");
            Require(s_endpoint.Stops == s_endpoint.Starts.Count && s_endpoint.Lookups.SequenceEqual(new[] { 0, 0, 2000, 3000, 4000 }),
                "Unexpected retry or leaked client.");
            switch (test)
            {
                case "late":
                    Require(audio.Failure is IOException && audio.Failure.Message.Contains("idle range"),
                        "Late packet did not fail closed.");
                    break;
                case "write-failure":
                    Require(audio.Failure?.Message == "injected transport failure", "Device loss masked writer failure.");
                    break;
                case "stop":
                    Require(audio.Failure == null && audio.Unavailable && s_endpoint.Starts.Count == 1, "Started after stop.");
                    break;
                case "stop-join":
                    Require(audio.Failure == null && audio.Unavailable && s_endpoint.Starts.Count == 2, "Unclean handoff.");
                    break;
                default:
                    Require(audio.Failure == null, audio.Failure?.ToString());
                    Require(s_endpoint.Starts.Count == 2 && !audio.Unavailable, "Missing recovered client.");
                    CheckTransport(output.ToArray(), s_endpoint.ReturnAt, test == "start");
                    break;
            }
            results.Add(new { test, progress, s_endpoint.Starts, s_endpoint.Stops, error = audio.Failure?.Message });
            Console.WriteLine(progress == 0 ? $"Passed {test}." : $"Passed {test}, delivered through {progress} ms during simulated delay.");
        }
        File.WriteAllText(Path.Combine(root, "reopen.json"), JsonSerializer.Serialize(results));
    }
}
