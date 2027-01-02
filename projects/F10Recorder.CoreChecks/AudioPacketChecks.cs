using F10Recorder;

internal static class AudioPacketChecks
{
    internal static void Run(string directory)
    {
        void Require(bool ok, string why)
        {
            if (!ok)
            {
                throw new Exception(why);
            }
        }
        void Reject(Action action, string why) { bool rejected = false; try { action(); } catch (IOException) { rejected = true; } Require(rejected, why); }
        const int rate = 48000, frames = 480;
        File.WriteAllText(Path.Combine(directory, "audio-resampler-filter.txt"), AudioPacketClock.ResamplerFilter);
        foreach (int ppm in new[] { -500, -100, 0, 100, 500 })
        {
            var clock = new AudioPacketClock(rate); long last = -1; double finalError = 0;
            // Thirty minutes of modeled clock drift, with alternating 0.6ms jitter.
            for (int i = 0; i < 180000; i++)
            {
                long nominal = i * (long)frames;
                long observed = 24000 + (long)Math.Round(nominal * (1 + ppm / 1000000.0)) + (i == 0 ? 0 : i % 2 == 0 ? 29 : -29);
                var time = clock.Map((ulong)nominal, frames, observed, true, i == 0);
                Require(time.Start > last && time.Boundary == (i == 0), "Jitter/drift must not break native packet order or create boundaries.");
                last = time.Start; finalError = time.Start - (24000 + nominal * (1 + ppm / 1000000.0));
                if (i > 2000)
                {
                    Require(Math.Abs(finalError) < rate * .008, "Declared +/-500ppm clock envelope did not converge within8ms.");
                }
            }
        }
        CheckConvertedCounters();
        CheckShortPacketDrift();
        CheckCorrectionReset();
        CheckSlowStart();
        CheckMixerDeadline();
        CheckInferredIdle();
        var uncertain = new AudioPacketClock(rate);
        uncertain.Map(1000, frames, 2000, true, true);
        for (int i = 1; i <= 100; i++)
        {
            Require(uncertain.Map(ulong.MaxValue, frames, long.MaxValue, false, false).Start == 2000 + i * frames, "Untrusted timestamp fields must not drive the packet clock.");
        }
        Require(!uncertain.Map(1000 + 101 * (ulong)frames, frames, 2000 + 101 * frames, true, false).Boundary, "A valid counter must reconcile predicted frames after timestamp errors.");
        Reject(() => new AudioPacketClock(rate).Map(0, frames, 0, false, false), "First packet needs a trustworthy epoch.");
        Reject(() => uncertain.Map(0, frames, 0, false, true), "Unlocatable discontinuities need recovery.");
        var lost = new AudioPacketClock(rate); lost.Map(0, frames, 0, true, true);
        for (int i = 0; i < 500; i++)
        {
            lost.Map(0, frames, 0, false, false);
        }
        Reject(() => lost.Map(0, frames, 0, false, false), "Uncertainty must be bounded.");
        var reset = new AudioPacketClock(rate); reset.Map(100000, frames, 10000, true, true);
        Require(reset.Map(0, frames, 20000, true, true).Boundary, "Marked device resets must establish a new shared-clock anchor.");
        Reject(() => reset.Map(0, frames, 30000, true, false), "Unmarked backwards counters must not silently duplicate payload.");
        var backwards = new AudioPacketClock(rate); backwards.Map(0, frames, 10000, true, true);
        Reject(() => backwards.Map(0, frames, 9999, true, true), "A reset must not move media backwards.");
        using (var resetOverlap = new MemoryStream())
        {
            var buffer = new AudioPacketBuffer(resetOverlap, rate, 1, "s16le", 0);
            buffer.Add(new byte[960 * 2], 0, 0, 1, true); buffer.Advance(0);
            Reject(() => buffer.Add(new byte[480 * 2], 0, 1, 1, true), "A reset must not retreat the prior end and synthesize silence over emitted payload.");
        }
        var jump = new AudioPacketClock(rate); jump.Map(0, rate, 0, true, true);
        Reject(() => jump.Map((ulong)rate, frames, rate + 10000, true, false), "Large unexplained clock jumps need recovery.");
        foreach (int shift in new[] { -2401, 2401 })
        {
            var earlyJump = new AudioPacketClock(rate);
            earlyJump.Map(0, frames, rate, true, true);
            Reject(() => earlyJump.Map(frames, frames, rate + frames + shift, true, false),
                "A clock jump beyond the alignment budget was hidden between phase updates.");
        }
        var outlier = new AudioPacketClock(rate);
        for (int i = 0; i < 500; i++)
        {
            var time = outlier.Map((ulong)(i * frames), frames, i * frames + (i == 100 ? 1440 : 0), true, i == 0);
            Require(Math.Abs(time.Start - i * frames) <= 48, "A single30ms timing outlier must not cause an abrupt acquisition jump.");
        }
        using (var stalled = new MemoryStream())
        {
            var buffer = new AudioPacketBuffer(stalled, rate, 1, "s16le", 0);
            Reject(() => buffer.Advance(rate * 3), "A blocked capture must recover rather than synthesize a large silence burst.");
        }

        foreach (string format in new[] { "u8", "s16le", "s24le", "s32le", "f32le" })
        {
            int width = format == "u8" ? 1 : format == "s16le" ? 2 : format == "s24le" ? 3 : 4;
            string name = Path.Combine(directory, "packet-" + format);
            using var stream = File.Create(name + ".mka");
            using var expected = File.Create(name + "-expected.pcm");
            var buffer = new AudioPacketBuffer(stream, rate, 2, format, 0);
            // Real delivery path: jitter, silent flags, one timestamp-error packet,
            // then recovery. No per-packet sample padding/trimming is permitted.
            for (int i = 0; i < 2000; i++)
            {
                byte[] payload = new byte[frames * 2 * width];
                for (int b = 0; b < payload.Length; b++)
                {
                    payload[b] = format == "f32le" ? BitConverter.GetBytes(.25f + i / 10000f)[b % 4] : (byte)(1 + (i + b) % 120);
                }
                uint flags = i == 10 ? 2u : i == 20 ? 4u : i == 0 ? 1u : 0u;
                if (flags == 2)
                {
                    Array.Fill(payload, (byte)(format == "u8" ? 128 : 0));
                }
                expected.Write(payload);
                buffer.Add(payload, i == 20 ? ulong.MaxValue : (ulong)(i * frames), i * frames + (i == 0 ? 0 : i % 2 == 0 ? 29 : -29), flags, i != 20);
                buffer.Advance(Math.Max(0, i * frames - 4800));
            }
            buffer.Advance(2000L * frames - frames + 100);
        }

        foreach (int delta in new[] { -53, -43, 43, 53, 4752, 4848 })
        {
            using var file = File.Create(Path.Combine(directory, "resampler-step" + delta + ".mka"));
            var writer = new TimestampedAudio(file, rate, 2, "f32le");
            byte[] payload = Enumerable.Range(0, frames * 2).SelectMany(_ => BitConverter.GetBytes(.25f)).ToArray();
            for (int i = 0; i < 2000; i++)
            {
                writer.WriteAcquired(payload, 0, payload.Length, 24000 + i * (long)frames + (i >= 1000 ? delta : 0));
            }
        }
        using (var idle = new MemoryStream())
        {
            var buffer = new AudioPacketBuffer(idle, rate, 2, "u8", 0);
            buffer.Advance(24000);
            buffer.Add(Enumerable.Repeat((byte)140, frames * 2).ToArray(), 10000, 28800, 1, true);
            buffer.Advance(28800);
            File.WriteAllBytes(Path.Combine(directory, "packet-idle.mka"), idle.ToArray());
            File.WriteAllBytes(Path.Combine(directory, "packet-idle-expected.pcm"), Enumerable.Repeat((byte)128, 28800 * 2).Concat(Enumerable.Repeat((byte)140, frames * 2)).ToArray());
            buffer.Advance(30000);
            Reject(() => { buffer.Add(new byte[frames * 2], 10480, 29280, 0, true); buffer.Advance(30000); }, "Late packets must not silently overwrite emitted inactivity.");
        }
        using (var gaps = new MemoryStream())
        {
            var buffer = new AudioPacketBuffer(gaps, rate, 1, "s16le", 0);
            byte[] payload = Enumerable.Repeat((byte)1, frames * 2).ToArray();
            buffer.Add(payload, 0, 0, 1, true);
            buffer.Add(payload, 960, 960, 1, true);
            buffer.Advance(960);
            File.WriteAllBytes(Path.Combine(directory, "packet-gap.mka"), gaps.ToArray());
            File.WriteAllBytes(Path.Combine(directory, "packet-gap-expected.pcm"), payload.Concat(new byte[960]).Concat(payload).ToArray());
        }
        using (var pausedCounter = new MemoryStream())
        {
            var buffer = new AudioPacketBuffer(pausedCounter, rate, 1, "s16le", 0);
            byte[] payload = Enumerable.Repeat((byte)1, 960).ToArray();
            var resumed = Enumerable.Range(2, 4).Select(v => Enumerable.Repeat((byte)v, 960).ToArray()).ToArray();
            buffer.Add(payload, 1000, 0, 1, true); buffer.Advance(0);
            buffer.Advance(24000);
            buffer.Add(resumed[0], 1480, 28800, 0, true);
            buffer.Advance(24500); // Resume queued, but not delivery-due yet.
            buffer.Add(resumed[1], 1960, 29280 - 27, 0, true);
            buffer.Advance(25000);
            buffer.Add(resumed[2], 2440, 29760 + 29, 0, true);
            buffer.Advance(26000);
            buffer.Add(resumed[3], 2920, 30240 - 27, 0, true);
            buffer.Advance(30240);
            File.WriteAllBytes(Path.Combine(directory, "packet-paused-counter.mka"), pausedCounter.ToArray());
            File.WriteAllBytes(Path.Combine(directory, "packet-paused-counter-expected.pcm"), payload.Concat(new byte[(28800 - frames) * 2]).Concat(resumed.SelectMany(p => p)).ToArray());
        }
        using (var negative = new MemoryStream())
        {
            var buffer = new AudioPacketBuffer(negative, rate, 1, "s16le", 0);
            buffer.Add(Enumerable.Repeat((byte)1, 960).ToArray(), 0, -240, 1, true);
            buffer.Advance(0);
            File.WriteAllBytes(Path.Combine(directory, "packet-negative.mka"), negative.ToArray());
            File.WriteAllBytes(Path.Combine(directory, "packet-negative-expected.pcm"), Enumerable.Repeat((byte)1, 480).ToArray());
        }
        Console.WriteLine("Passed: audio packet continuity, +/-500ppm modeled30minute drift, bounded timestamp uncertainty, silence/idle, gaps, reset, pre-epoch and late-packet recovery.");
    }

    static void CheckShortPacketDrift()
    {
        const int rate = 48000, anchor = rate / 2;
        foreach (int frames in new[] { 48, 64 })
        {
            foreach (int ppm in new[] { -500, 500 })
            {
                var clock = new AudioPacketClock(rate);
                clock.Map(1000, 480, 0, true, true);
                long last = 0;
                double peak = 0;
                // A returned 96 kHz device delivers 1 ms or 128 native
                // frames per period. Model thirty minutes on the new clock.
                for (int i = 0; i < 1800 * rate / frames; i++)
                {
                    long nominal = (long)i * frames;
                    double expected = anchor + nominal * (1 + ppm / 1000000.0);
                    long observed = (long)Math.Round(expected) + (i == 0 ? 0 : i % 2 == 0 ? 29 : -29);
                    var time = clock.Map((ulong)nominal * 2, frames, observed, true, i == 0, 96000);
                    if (time.Boundary != (i == 0) || time.Start <= last)
                    {
                        throw new Exception("Short device periods lost order after a clock reset.");
                    }
                    last = time.Start;
                    peak = Math.Max(peak, Math.Abs(time.Start - expected));
                }
                if (peak >= rate * .008)
                {
                    throw new Exception($"Short packets exceeded 8 ms at {ppm} ppm.");
                }
                Console.WriteLine($"{frames} frames at {ppm} ppm after return, peak error {peak * 1000 / rate:F3} ms.");
            }
        }
    }

    static void CheckCorrectionReset()
    {
        // A 30 ms outlier on a 1 ms packet cannot be corrected in one
        // step. Count through uncertainty and forget the old correction
        // when a different clock takes over.
        const int rate = 48000, frames = 48;
        foreach (int shift in new[] { -1440, 1440 })
        {
            var clock = new AudioPacketClock(rate);
            clock.Map(0, rate, 0, true, true);
            var adjusted = clock.Map(rate, frames, rate + shift, true, false);
            var counted = clock.Map(ulong.MaxValue, frames, long.MaxValue, false, false);
            var reset = clock.Map(0, frames, 2 * rate, true, true);
            var next = clock.Map(frames, frames, 2 * rate + frames, true, false);
            if (Math.Abs(adjusted.Start - rate) > frames / 4 || counted.Start != adjusted.Start + frames ||
                !reset.Boundary || reset.Start != 2 * rate || next.Boundary || next.Start != reset.Start + frames)
            {
                throw new Exception("A clock correction crossed an invalid observation or a new acquisition anchor.");
            }
        }
    }

    static void CheckInferredIdle()
    {
        const int margin = 960;
        using var output = new MemoryStream();
        using var expected = new MemoryStream();
        var buffer = new AudioPacketBuffer(output, 48000, 1, "s16le", 0);
        var writer = new TimestampedAudio(expected, 48000, 1, "s16le");
        buffer.Advance(margin, idleMarginSamples: margin);
        Check();
        buffer.Advance(margin + 1, idleMarginSamples: margin);
        writer.WriteAcquired(new byte[2], 0, 2, 0);
        Check();
        // A confirmed boundary removes the need to wait for the gap.
        // Deliver the acquired block on its normal deadline.
        byte[] pcm = Enumerable.Repeat((byte)42, 9600).ToArray();
        buffer.Add(pcm, 0, 481, 1, true);
        buffer.Advance(margin + 1, idleMarginSamples: margin);
        writer.WriteAcquired(new byte[960], 0, 960, 1);
        writer.WriteAcquired(pcm, 0, pcm.Length, 481);
        Check();

        void Check()
        {
            if (!output.ToArray().AsSpan().SequenceEqual(expected.ToArray()))
            {
                throw new Exception("Inferred silence crossed the deadline or delayed an acquired block.");
            }
        }
    }

    static void CheckMixerDeadline()
    {
        const int frames = 480, bytes = frames * 8;
        using var output = new MemoryStream();
        using var expected = new MemoryStream();
        var buffer = new AudioPacketBuffer(output, 48000, 2, "f32le", 0, (_, _, _, _) => { });
        var writer = new TimestampedAudio(expected, 48000, 2, "f32le");
        var block = Enumerable.Range(0, 10 * bytes).Select(i => (byte)(1 + i % 251)).ToArray();
        buffer.Add(block, 0, 0, 0, true);
        for (int i = 0; i < 10; i++)
        {
            // The microphone never supplies a packet. Keep the 20 ms
            // grace after each slice ends, then deliver playback alone.
            long due = (i + 3) * frames;
            buffer.Advance(due - 1, microphoneEndSample: 0);
            Check();
            buffer.Advance(due, microphoneEndSample: 0);
            writer.WriteAcquired(block, i * bytes, bytes, i * frames);
            Check();
        }
        buffer.Advance(13 * frames, microphoneEndSample: 0);
        writer.WriteAcquired(new byte[bytes], 0, bytes, 10 * frames);
        Check();

        // A synchronous calibration source does not have a queue. Its
        // callback still receives each complete native packet.
        using var calibration = new MemoryStream();
        int calls = 0;
        var direct = new AudioPacketBuffer(calibration, 48000, 2, "f32le", 0,
            (_, _, count, _) =>
            {
                if (count != 2 * bytes)
                {
                    throw new Exception("Synchronous mixer lost the native packet boundary.");
                }
                calls++;
            }, AudioTrackLayout.Separate);
        direct.Add(block[..(2 * bytes)], 0, 0, 0, true);
        direct.Advance(0);
        if (calls != 1)
        {
            throw new Exception("A synchronous mixer waited for a nonexistent input queue.");
        }

        void Check()
        {
            if (!output.ToArray().AsSpan().SequenceEqual(expected.ToArray()))
            {
                throw new Exception("Stalled microphone changed playback data, delivery deadline or acquisition time.");
            }
        }
    }

    static void CheckSlowStart()
    {
        // The writer reached frame 720 while Start was blocked. Of the
        // two buffered packets, only the last 240 frames are still due.
        using var actual = new MemoryStream();
        var buffer = new AudioPacketBuffer(actual, 48000, 1, "s16le", 0);
        buffer.Advance(720);
        buffer.Add(new byte[960], 0, 0, 1, true, retryStartSample: 0);
        byte[] packet = Enumerable.Range(0, 960).Select(i => (byte)(1 + i % 251)).ToArray();
        buffer.Add(packet, 480, 480, 0, true, retryStartSample: 0);
        buffer.Advance(960);
        using var expected = new MemoryStream();
        var writer = new TimestampedAudio(expected, 48000, 1, "s16le");
        writer.WriteAcquired(new byte[960], 0, 960, 0);
        writer.WriteAcquired(new byte[480], 0, 480, 480);
        writer.WriteAcquired(packet, 480, 480, 720);
        if (!actual.ToArray().AsSpan().SequenceEqual(expected.ToArray()))
        {
            throw new Exception("A delayed start lost the packet tail or replaced already delivered samples.");
        }

        foreach (string failure in new[] { "before Start", "invalid anchor", "jump within backlog" })
        {
            using var refused = new MemoryStream();
            var client = new AudioPacketBuffer(refused, 48000, 1, "s16le", 0);
            client.Advance(4800);
            try
            {
                client.Add(packet, 0, 0, 1, failure != "invalid anchor",
                    retryStartSample: failure == "before Start" ? 1 : 0);
                if (failure == "jump within backlog")
                {
                    client.Add(packet, 480, 3000, 0, true, retryStartSample: 0);
                }
                client.Advance(4800);
            }
            catch (IOException)
            {
                continue;
            }
            throw new Exception("A delayed start accepted a clock failure: " + failure);
        }
    }

    static void CheckConvertedCounters()
    {
        // A 128-frame period at 44.1 kHz does not end on a whole 48 kHz
        // sample. The converter emits only complete frames each period.
        const int deviceRate = 44100, rate = 48000;
        var clock = new AudioPacketClock(rate);
        for (int i = 0; i < 1000; i++)
        {
            long position = i * 128L;
            int begin = (int)(position * rate / deviceRate);
            int end = (int)((position + 128) * rate / deviceRate);
            bool trusted = i != 500;
            var time = clock.Map(trusted ? (ulong)position : ulong.MaxValue,
                end - begin, begin, trusted, false, deviceRate);
            if (time.Boundary != (i == 0) || time.Start != begin)
            {
                throw new Exception("Rate conversion created a false discontinuity.");
            }
        }
        if (!clock.Map(132410, 480, 144119, true, false, deviceRate).Boundary)
        {
            throw new Exception("A genuine gap after rate conversion must reanchor at acquisition.");
        }
    }
}
