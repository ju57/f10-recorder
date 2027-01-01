using F10Recorder;

internal static class ReplayHybridPlanChecks
{
    static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }
    static void Reject<T>(Action action, string message) where T : Exception
    { try { action(); } catch (T) { return; } throw new Exception(message); }

    internal static void Run()
    {
        // Metadata fixtures test selection/epoch math only, never decoding.
        foreach (int fps in new[] { 24, 60, 120 })
        {
            foreach (int seconds in new[] { 1, 300, 1800 })
            {
                var inputs = Enumerable.Range(0, seconds + 3).Select(n => Input(n * (long)fps, fps, fps)).ToArray();
                var interval = new ReplayInterval(1.25, seconds + 1.25, seconds);
                var plan = ReplayHybridPlan.Create(inputs, interval, fps, true);
                Require(plan.FirstFrame == (long)Math.Ceiling(interval.Start * fps) && plan.EndFrame == (long)Math.Ceiling(interval.End * fps)
                    && plan.Parts.Sum(p => p.Count) == seconds * fps, "Hybrid selection changed frozen physical frame boundaries.");
                Require(plan.Parts.Where(p => p.Count > 0).First().First == fps / 4
                    && plan.Parts.Where(p => p.Count > 0).Last().Count == fps / 4,
                    "Partial boundary chunks must use exact picture offsets, not GOP ordinals.");
                Require(plan.ClockShift == ReplayHybridPlan.OutputEpoch - (long)Math.Round(interval.Start * 90000),
                    "All selected source streams require one common-clock translation.");
            }
        }
        const int rate = 60;
        ActiveWarmUp();
        // A silent display interruption left fourteen complete seconds and
        // 21 pictures. Both CSV endpoints rounded up by a third of a µs.
        var silent = Enumerable.Range(0, 15).Select(n =>
        {
            var input = Input(142 + n * rate, n == 14 ? 21 : rate, rate);
            return input with { Start = Math.Round(input.Start, 6), End = Math.Round(input.End, 6),
                Index = input.Index with { Audio = [] } };
        }).ToArray();
        Reject<IOException>(() => ReplayHybridPlan.Create(silent, new(2.366667, 16.716667, 60), rate, false),
            "An already accepted cut was silently shortened.");
        double verified = ReplayHybridPlan.RetainedEnd(silent[^1], rate, false);
        var frozen = ReplayHybridPlan.RetainedInterval(silent[0].Start, verified, 60, rate);
        var display = ReplayHybridPlan.Create(silent, frozen, rate, false);
        Require(display.FirstFrame == 142 && display.EndFrame == 1003 && display.Parts.Sum(p => p.Count) == 861,
            "Silent display loss changed the retained physical pictures.");
        Reject<IOException>(() => ReplayHybridPlan.RetainedEnd(silent[^1] with { End = 16.733333 }, rate, false),
            "Inconsistent silent display timestamps were accepted.");
        // A 60 FPS boundary recorded by the segmenter at six decimal places.
        var listed = Input(445, 60, rate) with { Start = 7.416667, End = 8.416667 };
        var retained = ReplayHybridPlan.RetainedEnd(listed, rate, true);
        var postLoss = ReplayHybridPlan.Create([Input(385, 60, rate), listed],
            new(7, retained, 60), rate, true);
        Require(postLoss.EndFrame == 505, "Rounded CSV invented a picture after the window stopped.");
        var exactSecond = ReplayHybridPlan.RetainedInterval(listed.Start, retained, 60, rate);
        Require(exactSecond.Start == 445d / rate, "Rounded CSV hid a full second of completed history.");
        var exactMinute = ReplayHybridPlan.RetainedInterval(2, 3787d / rate, 60, rate);
        Require(ReplayHybridPlan.FrameAtOrAfter(exactMinute.Start, rate) == 187,
            "Subtracting one minute from a verified physical cutoff lost the first picture.");
        Require(ReplayHybridPlan.RetainedStart(7.416668, rate) == 7.416668, "Changed an off-grid boundary.");
        double later = Math.BitIncrement(3787d / rate);
        Require(ReplayHybridPlan.RetainedInterval(2, later, 60, rate).Start == later - 60,
            "Rounded a non-frame cutoff.");
        Reject<IOException>(() => ReplayHybridPlan.RetainedInterval(listed.Start, retained - 1d / rate, 60, rate),
            "Admitted fewer than 60 complete pictures.");
        Reject<IOException>(() => ReplayInterval.AtRequest([new() { Start = listed.Start }], retained, 60),
            "An ordinary press used the window-only adjustment.");
        var tail = Input(146, 21, rate);
        var early = tail with { Index = tail.Index with { Audio = [new(0, 240107, 1024)] } };
        Require(ReplayHybridPlan.RetainedEnd(early, rate, true) == 161d / rate,
            "Window loss included six pictures after audio ended.");
        Require(ReplayHybridPlan.RetainedEnd(tail, rate, true) == tail.End,
            "Window loss cut a complete final picture.");
        var acrossWrap = Input(ReplayTransportReader.TimestampModulus / 1500 - 20, 60, rate);
        Require(ReplayHybridPlan.RetainedEnd(acrossWrap, rate, true) == acrossWrap.End,
            "Wrapped AAC timestamps shortened the retained window.");
        Reject<IOException>(() => ReplayHybridPlan.RetainedEnd(tail with { Index = tail.Index with { Audio = [] } }, rate, true),
            "Missing audio was treated as a complete window tail.");
        foreach (int fps in new[] { 24, 60, 120 })
        {
            var boundaries = Enumerable.Range(0, 7).Select(n => Input(n * (long)fps, fps, fps)).ToArray();
            double start = (fps + 2d) / fps, finish = (4d * fps + 2) / fps;
            foreach (var (cutoff, expected) in new[] { (Math.BitDecrement(start), fps + 2L), (start, fps + 2L), (Math.BitIncrement(start), fps + 3L) })
            {
                var exact = ReplayHybridPlan.Create(boundaries, new(cutoff, finish, 3), fps, true);
                Require(exact.FirstFrame == expected && exact.EndFrame == 4L * fps + 2
                    && exact.Parts.Sum(p => p.Count) == 4L * fps + 2 - expected, "An exact/adjacent source frame boundary selected the wrong picture.");
            }
        }
        long epochFrame = ((long)Math.Ceiling(ReplayTransportReader.TimestampModulus / 90000d) + 24) * rate;
        var wrapped = Enumerable.Range(-2, 9).Select(n => Input(epochFrame + n * rate, rate, rate)).ToArray();
        var wrappedInterval = new ReplayInterval(epochFrame / (double)rate + 0.25, epochFrame / (double)rate + 5.25, 5);
        var mapped = ReplayHybridPlan.Create(wrapped, wrappedInterval, rate, true);
        Require(mapped.FirstFrame == epochFrame + 15 && mapped.Parts.Sum(p => p.Count) == 300,
            "Transport wrap lost the acquisition epoch or selected the wrong source pictures.");
        long crossingFrame = 95442 * rate;
        var crossing = new[] { Input(crossingFrame - 60, 180, rate), Input(crossingFrame + 120, 30, rate),
            Input(crossingFrame + 150, 180, rate), Input(crossingFrame + 330, 30, rate) };
        Require(crossing[0].Index.Pictures[0].Pts > crossing[0].Index.Pictures[^1].Pts
            && crossing[0].Index.Audio[0].Pts > crossing[0].Index.Audio[^1].Pts, "The fixture must physically cross both transport clock wraps.");
        var crossingPlan = ReplayHybridPlan.Create(crossing, new(95442.25, 95447.25, 5), rate, true);
        Require(crossingPlan.FirstFrame == crossingFrame + 15 && crossingPlan.EndFrame == crossingFrame + 315
            && crossingPlan.Parts.Sum(p => p.Count) == 300, "Variable-size chunks crossing modulo zero changed source boundaries.");
        var regular = Enumerable.Range(0, 6).Select(n => Input(n * 60, 60, 60)).ToArray();
        var request = new ReplayInterval(1.25, 4.25, 3);
        Reject<IOException>(() => ReplayHybridPlan.Create([regular[0], regular[2], regular[3], regular[4]], request, 60, true),
            "Missing protected video chunk was padded or shortened.");
        var damaged = regular.ToArray();
        damaged[2] = damaged[2] with { End = damaged[2].End + 0.0001 };
        Reject<IOException>(() => ReplayHybridPlan.Create(damaged, request, 60, true), "Manifest/source clock mismatch was accepted.");
        damaged = regular.ToArray(); var audio = damaged[2].Index.Audio.ToArray(); audio[0] = audio[0] with { Pts = audio[0].Pts + 90 };
        damaged[2] = damaged[2] with { Index = damaged[2].Index with { Audio = audio } };
        Reject<IOException>(() => ReplayHybridPlan.Create(damaged, request, 60, true), "AAC context gap was silently normalized.");
        damaged = regular.ToArray(); damaged[2] = damaged[2] with { Index = damaged[2].Index with { Sps = new byte[] { 9 } } };
        Reject<NotSupportedException>(() => ReplayHybridPlan.Create(damaged, request, 60, true), "Different SPS was silently spliced.");
        Reject<NotSupportedException>(() => ReplayHybridPlan.Create(regular, new(0, 2, 300), 60, true),
            "Warm-up without the required real AAC preroll entered the fast path.");
        var warm = ReplayHybridPlan.Create(regular, new(0, 2, 300), 60, false);
        Require(warm.FirstFrame == 0 && warm.EndFrame == 120, "Video-only warm-up invented requested history.");
        Console.WriteLine("Passed: hybrid physical cuts at1/5/30minutes,24/60/120FPS,33-bit epoch mapping, honest warm-up and source/AAC gap rejection.");
    }

    static void ActiveWarmUp()
    {
        const double press = 12.5041157;
        foreach (int first in new[] { 145, 146 })
        {
            var source = Enumerable.Range(0, 11).Select(n => Input(first + 60 * n, 60, 60))
                .Select(s => s with { Start = Math.Round(s.Start, 6), End = Math.Round(s.End, 6) }).ToArray();
            List<Segment> segments = [new() { Start = source[0].Start }];
            var interval = ReplayInterval.AtRequest(segments, press, 60, verifiedActiveFps: 60);
            var plan = ReplayHybridPlan.Create(source, interval, 60, false);
            Require(plan.FirstFrame == first && plan.Parts[0].First == 0 && interval.End == press &&
                plan.EndFrame == 751, "Active warm-up skipped an eligible picture or changed the press.");
            Require(ReplayInterval.AtRequest(segments, press, 60).Start == segments[0].Start,
                "Unverified history was adjusted.");
            var limited = ReplayInterval.AtRequest(segments, 61, 60, verifiedActiveFps: 60);
            Require(limited.LimitedHistory && ReplayHybridPlan.FrameAtOrAfter(limited.Start, 60) == first,
                "A later availability-limited press lost the first picture.");
            double checkpoint = Math.BitIncrement(first / 60d);
            var unsaved = interval.Since(checkpoint);
            Require(unsaved.Start == checkpoint && ReplayHybridPlan.Create(source, unsaved, 60, false).FirstFrame ==
                first + 1, "Only new footage included a picture before the checkpoint.");
            double later = first / 60d + 60.0000001;
            var full = ReplayInterval.AtRequest(segments, later, 60, verifiedActiveFps: 60);
            Require(full.Start == later - 60 && full.End == later &&
                ReplayHybridPlan.FrameAtOrAfter(full.Start, 60) == first + 1,
                "Rounded a full request into the preceding picture.");
        }
    }

    internal static ReplayTransportInput Input(long firstFrame, int count, int fps)
    {
        long step = 90000 / fps, start = firstFrame * step, end = start + count * step;
        long Mod(long value) => (value % ReplayTransportReader.TimestampModulus + ReplayTransportReader.TimestampModulus) % ReplayTransportReader.TimestampModulus;
        var pictures = Enumerable.Range(0, count).Select(n => new ReplayTransportPicture(n * 188, Mod(start + n * step), n == 0, 1)).ToArray();
        var audio = new List<ReplayTransportAudio>();
        for (long pts = (long)Math.Ceiling(start / 1920d) * 1920; pts < end; pts += 1920)
        {
            audio.Add(new(0, Mod(pts), 1024));
        }
        return new(start / 90000d, end / 90000d, new(188, "metadata-fixture", pictures, audio, [], new byte[] { 1 }, new byte[] { 2 }));
    }
}
