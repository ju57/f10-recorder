using System.Text.Json;

namespace F10Recorder;

// The production status and owner-dispatch seams, with controlled process liveness.
// This route never constructs a recorder, CaptureSession, window or encoder.
internal static class CaptureStatusChecks
{
    const string InterruptionReport = "[Parsed_gfxcapture_0 @ 00000130fb8aea40] F10 window acquisition interrupted";

    static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
    sealed class FailedReader : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException<int>(new IOException("Controlled window pipe failure."));
    }

    static async Task<bool> ReadPicturesAsync(Stream input, WindowMotion motion)
    {
        using var times = new StringReader(string.Join("\n", Enumerable.Range(0, WindowMotion.MaximumFrames)
            .Select(index => FormattableString.Invariant($"{index} {index * TimeSpan.TicksPerSecond / 12} 1/10000000"))) + "\n");
        return await WindowReturnProbe.ReadAsync(input, motion, times).ConfigureAwait(false);
    }

    internal static int Run(string root)
    {
        Directory.CreateDirectory(root);
        var checks = new List<object>();
        int failed = 0;
        void Check(string name, Action body)
        {
            try { body(); checks.Add(new { name, result = "passed" }); }
            catch (Exception ex) { failed++; checks.Add(new { name, result = "failed", error = ex.ToString() }); }
        }
        Check("closed-samples-preserve-bounds-and-cannot-qualify", () =>
        {
            foreach (var sample in Enum.GetValues<WindowRetainedChecks.Sample>())
            {
                bool display = sample == WindowRetainedChecks.Sample.Display;
                bool audio = sample == WindowRetainedChecks.Sample.WindowWithPlayback;
                double last = display ? 21 : 12;
                var info = WindowRetainedChecks.SampleInfo(root, sample, last);
                Require(info.RecordAudio == audio && info.FramesPerSecond == (audio || display ? 60 : 30)
                    && info.BitrateMbps == (audio || display ? 20 : 5) && info.ExcludeInitialSegment &&
                    info.Codec == "h264_nvenc" && info.ReplaySeconds == 60 && info.Extension == ".ts" && !info.SeparateAudio,
                    "Closed sample characteristics changed.");
                foreach (double end in new[] { double.NaN, double.PositiveInfinity, -1, 0, Math.BitIncrement(last), 60 })
                {
                    try
                    {
                        WindowRetainedChecks.SampleInfo(root, sample, end);
                        throw new InvalidOperationException("Out-of-range closed fixture was admitted.");
                    }
                    catch (IOException)
                    {
                        // Require refusal before consulting the closed media.
                    }
                }
                try
                {
                    CaptureSession.OpenRetainedForQualification(info, "controlled", last);
                    throw new InvalidOperationException("Short fixture could qualify.");
                }
                catch (IOException)
                {
                    // A qualification pair still needs at least one full minute.
                }
            }
        });
        Check("window-return-pipe-is-silent-and-bounded", () =>
        {
            long second = System.Diagnostics.Stopwatch.Frequency;
            Require(WindowReturnProbe.Due(null, second) && !WindowReturnProbe.Due(second, second * 3 - 1) &&
                WindowReturnProbe.Due(second, second * 3), "Two-second spacing lost.");
            var target = new WindowTargetSnapshot
            {
                Phase = CapturePhase.Starting, Handle = 123, ProcessId = 44, ProcessStartedUtcTicks = 654, Generation = 7
            };
            var args = WindowReturnProbe.Arguments(target);
            int graph = Array.IndexOf(args, "-i") + 1;
            Require(args.Count(a => a == "-i") == 1 && args[graph] ==
                "gfxcapture=hwnd=123:capture_cursor=0:capture_border=0:width=160:height=90:resize_mode=scale_aspect:max_framerate=12"
                    + (MediaDependency.SupportsWindowEpoch ? ":f10_qpc_pts=1" : "")
                && args.Contains("-an") && args[Array.IndexOf(args, "-frames:v") + 1] == "12"
                && args[^1] == "pipe:1" && !args.Any(a => a.Contains("ddagrab") || a.Contains("hmonitor")),
                "Observation changed source, acquired audio or changed the frame limit.");
            using var motion = new WindowMotion(target);
            var probe = new WindowReturnProbe();
            Require(!probe.Observe(target, motion, () => false) && probe.Ready,
                "A stopped observation launched a reader.");
            using var staticInput = new MemoryStream(new byte[13 * WindowMotion.FrameBytes]);
            var still = ReadPicturesAsync(staticInput, motion);
            Require(!still.GetAwaiter().GetResult() &&
                staticInput.Position == 12 * WindowMotion.FrameBytes, "Read exceeded twelve static pictures.");
            var waiting = new WindowTargetSnapshot { Phase = CapturePhase.WaitingForTarget, Generation = 7 };
            probe.JoinReader(still, 7, interrupted: false);
            Require(probe.Waiting(waiting, WindowCanvas.FullHd) == waiting,
                "A complete static sample was reported as a failure.");
            probe.JoinReader(still, 7, interrupted: false, spontaneousExitCode: 3);
            Require(probe.Waiting(waiting, WindowCanvas.FullHd).Phase == CapturePhase.Recovering,
                "A nonzero spontaneous exit was hidden by a static sample.");
        });
        foreach (int bytes in new[] { 0, WindowMotion.FrameBytes - 1, WindowMotion.FrameBytes })
        {
            Check($"window-return-early-eof-after-{bytes}-bytes", () =>
            {
                using var input = new MemoryStream(new byte[bytes]);
                var waiting = new WindowTargetSnapshot { Phase = CapturePhase.WaitingForTarget, Generation = 7 };
                using var motion = new WindowMotion(waiting);
                var probe = new WindowReturnProbe();
                var early = ReadPicturesAsync(input, motion);
                probe.JoinReader(early, 7, interrupted: true);
                Require(probe.Waiting(waiting, WindowCanvas.FullHd) == waiting,
                    "A deliberate stop raised a false alarm.");
                probe.JoinReader(early, 7, interrupted: false);
                var failed = probe.Waiting(waiting, WindowCanvas.FullHd);
                Require(early.IsFaulted && early.Exception?.InnerException is EndOfStreamException &&
                    !failed.Available && failed.Phase == CapturePhase.Recovering &&
                    failed.Reason.Contains("Could not read the selected window"),
                    "A truncated stream was accepted as an ordinary static sample.");
            });
        }
        Check("window-return-pipe-failure-is-not-still-video", () =>
        {
            using var broken = new FailedReader();
            using var motion = new WindowMotion(new WindowTargetSnapshot { Phase = CapturePhase.Starting });
            var failure = ReadPicturesAsync(broken, motion);
            try
            {
                failure.GetAwaiter().GetResult();
                throw new InvalidOperationException("The pipe hid a read failure as a quiet window.");
            }
            catch (IOException error) when (error.Message == "Controlled window pipe failure.")
            {
                // A failed pipe must reach its owner so recovery can report it.
            }
            var waiting = new WindowTargetSnapshot { Phase = CapturePhase.WaitingForTarget, Generation = 7 };
            var probe = new WindowReturnProbe();
            probe.JoinReader(failure, 7, interrupted: true);
            Require(probe.Waiting(waiting, WindowCanvas.FullHd) == waiting,
                "Stopping a blocked reader raised a false alarm.");
            probe.JoinReader(failure, 7, interrupted: false);
            var warning = probe.Waiting(waiting, WindowCanvas.FullHd);
            Require(warning.Phase == CapturePhase.Recovering && !warning.Available &&
                warning.Reason.Contains("Could not read the selected window"), "The pipe failure was not actionable.");
            probe.JoinReader(ReadPicturesAsync(broken, motion), 7, interrupted: false);
            Require(probe.Waiting(waiting, WindowCanvas.FullHd) == warning, "Retries repeated a read warning.");
            var next = new WindowTargetSnapshot { Phase = CapturePhase.WaitingForTarget, Generation = 8 };
            Require(probe.Waiting(next, WindowCanvas.FullHd) == next, "A new generation inherited the warning.");
            probe.ProducerAttached();
            Require(probe.Waiting(waiting, WindowCanvas.FullHd) == waiting, "A new session inherited the warning.");
        });
        Check("window-return-missing-engine-reports-once-without-launch", () =>
        {
            var target = new WindowTargetSnapshot
            {
                Phase = CapturePhase.Starting, Handle = 123, ProcessId = 44,
                ProcessStartedUtcTicks = 654, Generation = 7
            };
            long? interrupted = null;
            var waiting = WindowReplayProfile.CheckDelivery(target, ref interrupted, true);
            using var motion = new WindowMotion(target);
            var probe = new WindowReturnProbe();
            string previous = MediaDependency.RootDirectory;
            try
            {
                MediaDependency.RootDirectory = Path.Combine(root, Guid.NewGuid().ToString("N"), "absent");
                Require(!probe.Observe(target, motion, () => false) && probe.Ready &&
                    probe.Waiting(waiting, WindowCanvas.FullHd) == waiting,
                    "Pause was treated as a failed reader launch.");
                probe.JoinReader(Task.FromResult(false), 7, interrupted: false, spontaneousExitCode: 3);
                string readMessage = probe.Waiting(waiting, WindowCanvas.FullHd).Reason;
                Require(readMessage.Contains("Could not read the selected window"),
                    "A failed reader did not warn before the engine disappeared.");
                Require(!probe.Observe(target, motion, () => true), "A missing engine supplied motion.");
                var warning = probe.Waiting(waiting, WindowCanvas.FullHd);
                Require(!warning.Available && warning.Phase == CapturePhase.Recovering &&
                    warning.Reason.Contains("Repair recording engine") &&
                    !warning.Reason.Contains("minimize") && !probe.Ready,
                    "A missing engine did not direct the user to repair or retried immediately.");
                Require(!probe.Observe(target, motion, () => true) &&
                    probe.Waiting(waiting, WindowCanvas.FullHd) == warning,
                    "A failed retry repeated the warning.");

                // A translation can give two causes the same title or change its wording.
                warning.Reason = readMessage;
                probe.JoinReader(Task.FromResult(false), 7, interrupted: false, spontaneousExitCode: 3);
                var read = probe.Waiting(waiting, WindowCanvas.FullHd);
                Require(read != warning && read.Reason == readMessage && read.RecoveryWarningId.HasValue &&
                    warning.RecoveryWarningId.HasValue && read.RecoveryWarningId != warning.RecoveryWarningId,
                    "Identical wording masked the change from an engine to a reader failure.");
                var transitions = new List<string>();
                var capture = new CaptureLifecycle(false, transitions.Add);
                capture.SourceUnavailable(warning.Phase, warning.Reason, recoveryWarningId: warning.RecoveryWarningId);
                capture.SourceUnavailable(read.Phase, read.Reason, recoveryWarningId: read.RecoveryWarningId);
                capture.SourceUnavailable(read.Phase, read.Reason, recoveryWarningId: read.RecoveryWarningId);
                Require(transitions.Count == 2, "A change of warning cause was lost or a poll flooded the log.");
                Require(capture.ReadCaptureStatus(presenting: true).RecoveryWarningId == read.RecoveryWarningId,
                    "The supervisor discarded the warning identity.");
                read.Reason = "Translated";
                probe.JoinReader(Task.FromResult(false), 7, interrupted: false, spontaneousExitCode: 3);
                Require(probe.Waiting(waiting, WindowCanvas.FullHd) == read,
                    "Changed wording alone repeated a recovery warning.");
                probe.ProducerAttached();
                Require(probe.Waiting(waiting, WindowCanvas.FullHd) == waiting,
                    "A new producer inherited a launch failure.");
            }
            finally
            {
                MediaDependency.RootDirectory = previous;
            }
        });
        Check("window-return-valid-static-sample-replaces-read-error", () =>
        {
            var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 123, Generation = 7 };
            long? interrupted = null;
            var waiting = WindowReplayProfile.CheckDelivery(target, ref interrupted, true);
            using var motion = new WindowMotion(target);
            var probe = new WindowReturnProbe();
            using var truncated = new MemoryStream();
            probe.JoinReader(ReadPicturesAsync(truncated, motion), 7, interrupted: false);
            var failure = probe.Waiting(waiting, WindowCanvas.FullHd);
            Require(failure.Phase == CapturePhase.Recovering, "Missing initial read error.");
            probe.JoinReader(Task.FromResult(false), 7, interrupted: true);
            Require(probe.Waiting(waiting, WindowCanvas.FullHd) == failure,
                "An interrupted read incorrectly cleared the previous error.");
            using var complete = new MemoryStream(new byte[WindowMotion.MaximumFrames * WindowMotion.FrameBytes]);
            Require(!probe.JoinReader(ReadPicturesAsync(complete, motion), 7,
                    interrupted: false, spontaneousExitCode: 0) &&
                probe.Waiting(waiting, WindowCanvas.FullHd) == waiting && !waiting.Available && interrupted == 7,
                "A complete static retry left a stale error or granted a new session.");
        });
        Check("window-return-exit-decides-after-sample", () =>
        {
            var waiting = new WindowTargetSnapshot { Phase = CapturePhase.WaitingForTarget, Generation = 7 };
            var probe = new WindowReturnProbe();
            var movement = Task.FromResult(true);
            Require(probe.JoinReader(movement, 7, interrupted: false, spontaneousExitCode: 0) &&
                probe.JoinReader(movement, 7, interrupted: false) &&
                !probe.JoinReader(movement, 7, interrupted: true) &&
                probe.Waiting(waiting, WindowCanvas.Native900) == waiting,
                "A clean sample or requested stop was mistaken for a reader failure.");
            Require(!probe.JoinReader(movement, 7, interrupted: false, spontaneousExitCode: 3) &&
                probe.Waiting(waiting, WindowCanvas.Native900).Phase == CapturePhase.Recovering,
                "Movement from a reader that exited with an error was accepted.");
            probe.ProducerAttached();
            using var broken = new FailedReader();
            using var motion = new WindowMotion(waiting);
            var failure = ReadPicturesAsync(broken, motion);
            Require(!probe.JoinReader(failure, 7, interrupted: true, spontaneousExitCode: 0) &&
                probe.Waiting(waiting, WindowCanvas.FullHd).Phase == CapturePhase.Recovering,
                "A spontaneous exit masked an incomplete read during shutdown.");
        });
        Check("window-return-size-precedes-motion-without-clearing-loss", () =>
        {
            var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 123, Generation = 7 };
            var probe = new WindowReturnProbe();
            long? interrupted = null;
            var waiting = WindowReplayProfile.CheckDelivery(target, ref interrupted, true);
            var unsupported = WindowGeometry.Supported(1280, 720);
            var size = probe.Waiting(waiting, unsupported);
            Require(!size.Available && size.Phase == CapturePhase.WaitingForTarget && size.Generation == 7 &&
                size.Reason == WindowReplayProfile.SizeMessage &&
                WindowReplayProfile.ForSession(size, null) == size,
                "A resized source requested movement without a supported canvas.");
            Require(probe.Waiting(waiting, WindowGeometry.Supported(1600, 900)) == waiting &&
                probe.Waiting(waiting, WindowGeometry.Supported(1920, 1080)) == waiting &&
                !WindowReplayProfile.CheckDelivery(target, ref interrupted, false).Available && interrupted == 7,
                "A return to supported dimensions forgot the interruption.");
            probe.JoinReader(Task.FromResult(false), 7, interrupted: false, spontaneousExitCode: 3);
            Require(probe.Waiting(waiting, unsupported).Reason == WindowReplayProfile.SizeMessage &&
                probe.Waiting(waiting, WindowCanvas.FullHd).Phase == CapturePhase.Recovering,
                "The size and read warnings did not follow the observed window.");
        });
        Check("original-window-requires-independent-motion", () =>
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long tick = System.Diagnostics.Stopwatch.Frequency / 1000;
            WindowTargetSnapshot Target() => new()
            {
                Phase = CapturePhase.Starting, Handle = 123, ProcessId = 44, ProcessStartedUtcTicks = 654, Generation = 7
            };
            var original = Target();
            var frame = new byte[WindowMotion.FrameBytes];
            long? interrupted = null;
            Require(!WindowReplayProfile.CheckDelivery(original, ref interrupted, true).Available && interrupted == 7,
                "The first interruption did not latch.");
            bool Accepted(int[] levels, int[] times, int pixels = WindowMotion.Width * WindowMotion.Height, int channel = 0)
            {
                using var pictures = new WindowMotion(original);
                long end = System.Diagnostics.Stopwatch.GetTimestamp();
                Array.Clear(frame);
                for (int i = 0; i < levels.Length; i++)
                {
                    for (int p = 0; p < pixels; p++)
                    {
                        frame[4 * p + channel] = (byte)levels[i];
                    }
                    pictures.Observe(frame, end - (times[^1] - times[i]) * tick, TimeSpan.FromMilliseconds(times[i]));
                }
                return WindowReplayProfile.CheckDelivery(Target(), ref interrupted, false, pictures).Available;
            }

            int[] motion = [0, 40, 80, 120];
            int[] regular = [0, 80, 160, 240];
            Require(!Accepted([0, 0, 0, 0], regular) && !Accepted([0, 0, 0, 120], regular),
                "A static or single late frame allowed launch.");
            Require(!Accepted([0, 40, 80, 0], regular) && !Accepted(motion, [0, 4, 8, 12]) &&
                !Accepted(motion, [0, 80, 160, 1100]), "Old, repeated or burst frames allowed launch.");
            Require(!Accepted(motion, [10, 93, 176, 260]), "A partial read started after acquisition zero.");
            Require(!Accepted(motion, regular, 287) && !Accepted(motion, regular, channel: 3),
                "Small or transparent-only changes allowed launch.");
            using var sample = new WindowMotion(original);
            foreach (int i in Enumerable.Range(0, 4))
            {
                Array.Fill(frame, (byte)motion[i]);
                sample.Observe(frame, now - (240 - regular[i]) * tick, TimeSpan.FromMilliseconds(regular[i]));
            }
            Require(sample.Confirmed(Target(), now), "Four independent pictures failed the motion check.");
            foreach (var replace in new Action<WindowTargetSnapshot>[]
            {
                t => t.Handle++, t => t.ProcessId++, t => t.ProcessStartedUtcTicks++, t => t.Generation++,
                t => t.Phase = CapturePhase.TargetMinimized
            })
            {
                var other = Target();
                replace(other);
                Require(!sample.Confirmed(other, now), "A different or unavailable target consumed motion proof.");
            }
            Require(!sample.Confirmed(Target(), now + 1100 * tick), "Expired evidence allowed launch.");
            Require(Accepted(motion, regular, 288), "The verified original still waited for manual restoration after motion.");
            Require(!WindowReplayProfile.CheckDelivery(original, ref interrupted, false).Available &&
                !WindowReplayProfile.CheckDelivery(original, ref interrupted, true, sample).Available,
                "Uncommitted proof or another interruption erased the original latch.");
        });
        static void RejectTimestamp(string row)
        {
            var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 123, Generation = 7 };
            using var input = new MemoryStream(new byte[WindowMotion.FrameBytes * WindowMotion.MaximumFrames]);
            using var pictures = new WindowMotion(target);
            using var times = new StringReader(row);
            var probe = new WindowReturnProbe();
            var waiting = new WindowTargetSnapshot { Phase = CapturePhase.WaitingForTarget, Generation = 7 };
            Require(!probe.JoinReader(WindowReturnProbe.ReadAsync(input, pictures, times), 7, false) &&
                input.Position == WindowMotion.FrameBytes &&
                probe.Waiting(waiting, WindowCanvas.FullHd).Phase == CapturePhase.Recovering,
                "Unpaired timing did not interrupt the read.");
            Require(row.Length < 64 || times.Peek() == '0', "An oversized input record was consumed.");
        }

        Check("window-return-pairs-input-times-with-raw-pictures", () =>
        {
            var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 123, Generation = 7 };
            var args = WindowReturnProbe.Arguments(target);
            Require(args.Contains("-copyts") && args[Array.IndexOf(args, "-stats_enc_pre") + 1] == "pipe:2" &&
                args[Array.IndexOf(args, "-stats_enc_pre_fmt") + 1] == "{n} {ptsi} {tbi}" &&
                args[Array.IndexOf(args, "-fps_mode") + 1] == "passthrough", "Reader retimed its input.");
            foreach (string row in new[] { "", "0 0 1/12", "1 0 1/10000000", "0 -1 1/10000000", "0 x 1/10000000" })
            {
                RejectTimestamp(row + "\n");
            }
        });
        Check("window-return-limits-timestamp-records", () =>
        {
            foreach (string row in new[] { "0 0 1/10000000", new string('0', 4096) + "\n" })
            {
                RejectTimestamp(row);
            }
        });
        static void SetRegion(byte[] frame, int pixels, int level, int alpha)
        {
            for (int p = 0; p < pixels; p++)
            {
                frame[4 * p] = (byte)level;
                frame[4 * p + 3] = (byte)alpha;
            }
        }

        Check("original-window-resumes-on-sustained-small-updates", () =>
        {
            var target = new WindowTargetSnapshot
            {
                Phase = CapturePhase.Starting, Handle = 123, ProcessId = 44, ProcessStartedUtcTicks = 654, Generation = 7
            };
            long? interrupted = null;
            Require(!WindowReplayProfile.CheckDelivery(target, ref interrupted, true).Available,
                "The stall was not latched.");
            bool Released(int[] levels, int[] acquisitionMilliseconds = null, int deliveryStepMilliseconds = 0)
            {
                var frame = new byte[WindowMotion.FrameBytes];
                long end = System.Diagnostics.Stopwatch.GetTimestamp();
                long step = deliveryStepMilliseconds == 0 ? System.Diagnostics.Stopwatch.Frequency / 12
                    : System.Diagnostics.Stopwatch.Frequency * deliveryStepMilliseconds / 1000;
                long first = end - (levels.Length - 1) * step;
                using var pictures = new WindowMotion(target, first - step);
                var epoch = System.Diagnostics.Stopwatch.GetElapsedTime(0, first);
                for (int i = 0; i < levels.Length; i++)
                {
                    SetRegion(frame, 287, levels[i], i);
                    long delivered = end - (levels.Length - 1 - i) * step;
                    TimeSpan acquired = acquisitionMilliseconds == null
                        ? TimeSpan.FromTicks(i * TimeSpan.TicksPerSecond / 12)
                        : TimeSpan.FromMilliseconds(acquisitionMilliseconds[i]);
                    pictures.Observe(frame, delivered, epoch + acquired);
                }
                return WindowReplayProfile.CheckDelivery(target, ref interrupted, false, pictures).Available;
            }

            Require(!Released([0, 40, 80, 120, 0, 40, 80, 120]), "Repeating old frames released a stall.");
            int[] updates = [0, 40, 80, 120, 160, 200];
            Require(!Released(updates, [0, 83, 166, 166, 333, 416]), "Duplicate input time accepted.");
            Require(!Released(updates, [0, 83, 166, 80, 333, 416]), "Backward input time accepted.");
            Require(!Released(updates, [0, 1, 2, 3, 4, 5]), "Buffered burst looked fresh at the pipe.");
            Require(!Released(updates, [0, 83, 166, 250, 333, 416], deliveryStepMilliseconds: 120),
                "Growing delivery delay went undetected.");
            Require(!Released(updates, deliveryStepMilliseconds: 2), "Rapid replay of old input looked fresh.");
            using (var relative = new WindowMotion(target))
            {
                var old = new byte[WindowMotion.FrameBytes];
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int i = 0; i < 6; i++)
                {
                    SetRegion(old, 287, i * 40, i);
                    relative.Observe(old, now + i * System.Diagnostics.Stopwatch.Frequency / 10,
                        TimeSpan.FromMilliseconds(i * 100));
                }
                Require(!relative.Confirmed(target, now + System.Diagnostics.Stopwatch.Frequency / 2),
                    "A relative clock alone enabled small-motion recovery.");
            }
            Require(!Released(updates, [60, 143, 226, 310, 393, 476]), "An uncorroborated future clock released a stall.");
            Require(!Released([0, 1, 2, 3, 4, 5]), "Subthreshold changes released a stall.");
            Require(!Released([0, 120, 1, 121, 0, 120, 1, 121]),
                "Alpha changes turned a four-picture loop into a return.");
            Require(!Released([0, 120, 0, 121, 0, 122, 0, 123, 0, 120, 0, 121]),
                "A repeating background counted toward six distinct updates.");
            Require(Released([0, 120, 0, 121, 0, 122, 0, 123, 0, 124, 0, 125]) &&
                Released([120, 0, 121, 0, 122, 0, 123, 0, 124, 0, 125, 0]),
                "An unchanged background between bright updates stalled the original window.");
            Require(Released([0, 120, 1, 121, 2, 122]),
                "Alternating distinct bright and dark updates failed to release a stall.");
            Require(Released(updates),
                "Sustained fresh updates confined to the same 287 pixels did not release a stall.");
        });
        Check("window-return-rejects-paced-old-acquisitions", () =>
        {
            var target = new WindowTargetSnapshot
            {
                Phase = CapturePhase.Starting, Handle = 125, ProcessId = 44, ProcessStartedUtcTicks = 654, Generation = 7
            };
            long second = System.Diagnostics.Stopwatch.Frequency;
            long launch = System.Diagnostics.Stopwatch.GetTimestamp() - second;
            long first = launch + second / 5;
            bool Released(TimeSpan acquisitionStart, int pixels = 287)
            {
                using var pictures = new WindowMotion(target, launch);
                var raw = new byte[WindowMotion.FrameBytes];
                for (int i = 0; i < 6; i++)
                {
                    SetRegion(raw, pixels, i * 40, i);
                    var acquired = acquisitionStart + TimeSpan.FromMilliseconds(i * 100);
                    pictures.Observe(raw, first + i * second / 10, acquired);
                }
                return pictures.Confirmed(target, first + second / 2);
            }
            var actual = System.Diagnostics.Stopwatch.GetElapsedTime(0, first);
            Require(!Released(TimeSpan.Zero), "Paced relative input replayed from zero released the stall.");
            Require(!Released(actual - TimeSpan.FromSeconds(2)), "Six old frames from before launch allowed return.");
            Require(!Released(actual - TimeSpan.FromMilliseconds(175)), "Delayed acquisition passed as current.");
            Require(!Released(actual + TimeSpan.FromSeconds(1)), "Acquisition from the future released a stall.");
            Require(!Released(actual - TimeSpan.FromSeconds(2), 288), "Old broad motion released a stall.");
            Require(Released(actual, 288), "Fresh broad motion failed on the native clock.");
            Require(Released(actual), "Fresh native submissions could not resume a stalled source.");
        });
        Check("native-window-loss-precedes-first-encoder-report", () =>
        {
            var progress = new CaptureVideoProgress();
            progress.Launched(System.Diagnostics.Stopwatch.GetTimestamp());
            Require(!progress.ObserveWindowInput(InterruptionReport + " again") &&
                !progress.ObserveWindowInput(InterruptionReport.Replace("gfxcapture", "ddagrab")) &&
                !progress.ObserveWindowInput(InterruptionReport.Replace("00000130fb8aea40", "bad address")) &&
                !progress.Stalled(8), "An unrelated diagnostic halted a slow start.");
            Require(progress.ObserveWindowInput(InterruptionReport) && progress.Stalled(1.2) &&
                progress.PollDelayMilliseconds(1.2) == 0,
                "No confirmed loss while the selected window stopped before the first encoder report.");
            progress.Observe(30, 1.3);
            Require(progress.Stalled(1.3), "A late encoder count erased confirmed native input loss.");
            var running = new CaptureVideoProgress();
            running.Observe(5, 1);
            Require(running.ObserveWindowInput(InterruptionReport) && running.Stalled(1.2),
                "A buffered frame overrode the native interruption.");
        });
        Check("window-input-loss-during-audio-connection", () =>
        {
            var target = new WindowTargetSnapshot
            {
                Phase = CapturePhase.Starting, Handle = 123, ProcessId = 24, ProcessStartedUtcTicks = 123, Generation = 7
            };
            var binding = new WindowReplayBinding();
            var progress = new CaptureVideoProgress();
            var capture = new CaptureLifecycle(false, _ => { });
            Require(capture.TryBeginAttempt("Starting", out var attempt), "Could not start the original window.");
            bool SourceValid() => binding.CheckLaunch(target, target, capture, attempt, progress.WindowInputLost);
            Require(SourceValid(), "Slow audio connection alone stopped an available source.");
            Require(progress.ObserveWindowInput(InterruptionReport), "Native signal missed.");
            try
            {
                SourceValid();
                throw new InvalidOperationException("The audio connection kept waiting after window acquisition stopped.");
            }
            catch (WindowLaunchInterruptedException loss)
            {
                loss.ReportLoss();
            }
            var status = capture.ReadCaptureStatus();
            Require(status.Phase == CapturePhase.WaitingForTarget && !status.Ready && !capture.IsCurrent(attempt),
                "Startup loss was not published before producer cleanup.");
            Require(binding.InterruptedGeneration == target.Generation && !binding.CheckDelivery(target, false).Available,
                "The next launch bypassed motion proof after a startup stall.");
            binding.ResetDelivery();
            Require(binding.CheckDelivery(target, false).Available, "An explicit restart could not clear the stall.");
        });
        Check("unconfirmed-video-launch-is-feedback-only", () =>
        {
            var progress = new CaptureVideoProgress();
            long second = System.Diagnostics.Stopwatch.Frequency;
            long launch = 5 * second;
            Require(progress.PendingStartQpc(launch) == null, "A session that never launched announced a wait.");
            progress.Launched(launch);
            Require(progress.PendingStartQpc(launch + second - 1) == null, "Premature video wait.");
            Require(progress.PendingStartQpc(launch + second) == launch &&
                progress.PendingStartQpc(launch + 8 * second) == launch && !progress.Stalled(8),
                "A silent producer stayed invisible or waiting forced an early stop.");
            progress.Observe(0, 8);
            progress.Observe(0, 8.25);
            Require(progress.PendingStartQpc(launch + 9 * second) == launch && !progress.Stalled(9.24),
                "Zero reports cleared the warning or changed the stall deadline.");
            progress.Observe(1, 9.25);
            Require(progress.PendingStartQpc(launch + 10 * second) == null && !progress.Stalled(10.74) &&
                progress.Stalled(10.75), "The first frame left a warning or defeated normal stall detection.");
            var prompt = new CaptureVideoProgress();
            prompt.Launched(launch);
            prompt.Observe(3, .25);
            Require(prompt.PendingStartQpc(launch + second) == null, "A prompt start displayed a false warning.");
        });
        Check("window-diagnostics-redact-source-handles", () =>
        {
            const string error = "gfxcapture=hwnd=123456:fps=30 failed (HWND = 0xffc)";
            Require(WindowCaptureTarget.RedactHandle(error) == "gfxcapture=hwnd=[redacted]:fps=30 failed (hwnd=[redacted])",
                "Capture diagnostics disclosed a window handle or lost the surrounding message.");
        });
        Check("selected-window-lifetime-across-recovery", () =>
        {
            static WindowTargetSnapshot Source(long handle = 9, int pid = 5, long birth = 100, long generation = 1) =>
                new() { Phase = CapturePhase.Starting, Handle = handle, ProcessId = pid,
                    ProcessStartedUtcTicks = birth, Generation = generation, ApplicationName = "same" };
            var binding = new WindowReplayBinding();
            Require(!binding.Verify(null).Available && !binding.Verify(Source(pid: 0)).Available &&
                !binding.Verify(Source(birth: 0)).Available && !binding.Verify(Source(generation: 0)).Available,
                "Incomplete acquisition identity was admitted.");
            var initial = Source();
            Require(binding.Verify(initial).Available, "Valid selection rejected.");
            var lost = new WindowTargetSnapshot { Phase = CapturePhase.TargetMinimized, Generation = 2 };
            Require(binding.Verify(lost) == lost, "Loss phase was replaced.");
            foreach (var other in new[] { Source(handle: 10), Source(pid: 6), Source(birth: 101), Source(handle: 10, generation: 2) })
            {
                Require(!ScreenshotCapture.SameTarget(initial, other), "Replacement passed launch admission.");
                var rejected = binding.Verify(other);
                Require(rejected.Phase == CapturePhase.TargetClosed && rejected.Handle == 0,
                    "Replacement reached acquisition after loss.");
            }
            var restored = Source(generation: 2);
            Require(!ScreenshotCapture.SameTarget(initial, restored) && binding.Verify(restored).Available,
                "Restoration must permit a fresh session only.");
            Require(new WindowReplayBinding().Verify(Source(handle: 10)).Available, "New selection inherited old binding.");
        });
        Check("capture-retry-leaves-time-for-supported-return", () =>
        {
            Require(ReplayEngine.RetryDelaySeconds(0) == 0 && ReplayEngine.RetryDelaySeconds(1) == 2,
                "A clean reset or first retry changed its delay.");
            foreach (int failures in new[] { 2, 3, 4, 5, 6, 32, int.MaxValue })
            {
                int delay = ReplayEngine.RetryDelaySeconds(failures);
                Require(delay == 4, $"After {failures} failures the supervisor waits {delay} s before retrying.");
            }
        });
        Check("restored-window-cannot-override-pause", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            Require(capture.TryBeginAttempt("Starting", out var original), "Initial attempt rejected.");
            capture.AttachProcess(original, () => true);
            capture.Publish(original, CapturePhase.Buffering, "Active", true);
            Require(capture.ReadCaptureStatus().Ready, "Missing initial readiness.");
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            capture.Pause(true);
            capture.Restart(environmentChange: true);
            capture.CompleteReset(capture.ResetRequest);
            capture.Publish(original, CapturePhase.Buffering, "Late frame", true);
            Require(!capture.TryBeginAttempt("Restored", out _) &&
                capture.ReadCaptureStatus() is { Phase: CapturePhase.Paused, Ready: false },
                "Restoration started acquisition during pause.");
            capture.Pause(false);
            capture.CompleteReset(capture.ResetRequest);
            Require(capture.TryBeginAttempt("Resuming", out var fresh) && fresh != original,
                "Resume did not start a fresh attempt.");
            capture.Publish(original, CapturePhase.Buffering, "Old buffer", true);
            Require(!capture.ReadCaptureStatus().Ready, "Resume reused retired readiness.");
            capture.AttachProcess(fresh, () => true);
            capture.Publish(fresh, CapturePhase.Buffering, "Fresh buffer", true);
            Require(capture.ReadCaptureStatus().Ready, "Fresh output after resume was rejected.");
        });
        Check("failed-encoder-after-motion-keeps-delay-and-needs-new-evidence", () =>
        {
            var binding = new WindowReplayBinding();
            var target = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 123, ProcessId = 24,
                ProcessStartedUtcTicks = 1234, Generation = 7 };
            Require(!binding.CheckDelivery(target, true).Available, "Missing first stall.");
            using var motion = new WindowMotion(target);
            var frame = new byte[WindowMotion.FrameBytes];
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long tick = System.Diagnostics.Stopwatch.Frequency / 1000;
            for (int i = 0; i < 4; i++)
            {
                Array.Fill(frame, (byte)(40 * i));
                motion.Observe(frame, now - (3 - i) * 80 * tick, TimeSpan.FromMilliseconds(i * 80));
            }
            Require(binding.CheckDelivery(target, false, motion).Available, "Fresh input did not permit a launch.");
            // No producer attached. A second startup failure must wait four
            // seconds even when another silent observation is already due.
            binding.DelayEncoderRetry(1000, 2);
            binding.BeforeLaunch(target, 1100, false, out int firstMilliseconds);
            binding.BeforeLaunch(target, 3100, false, out int dueMilliseconds);
            var pending = binding.BeforeLaunch(target, 5000, false, out int readyMilliseconds);
            Require(firstMilliseconds == 100 && dueMilliseconds == 100 && readyMilliseconds == 0 &&
                !pending.Available && binding.InterruptedGeneration == target.Generation,
                "The motion gate cleared the retry or reused prior proof.");
            binding.DelayEncoderRetry(6000, 3);
            var lost = new WindowTargetSnapshot { Phase = CapturePhase.TargetMinimized, Generation = 7 };
            Require(binding.BeforeLaunch(lost, 6100, false, out int delayMilliseconds) == lost && delayMilliseconds == 0,
                "A genuine minimize waited for the encoder retry.");
        });
        Check("encoder-backoff-does-not-block-window-loss", () =>
        {
            var binding = new WindowReplayBinding();
            foreach (int failures in new[] { 1, 2, 3, 4, 5, 25 })
            {
                const long StartMilliseconds = 1_000_000;
                long deadline = StartMilliseconds + (failures == 1 ? 2 : 4) * 1000;
                binding.DelayEncoderRetry(StartMilliseconds, failures);
                Require(binding.RetryWaitMilliseconds(StartMilliseconds, true, false) == 100 &&
                    binding.RetryWaitMilliseconds(deadline - 1, true, false) == 1 &&
                    binding.RetryWaitMilliseconds(deadline, true, false) == 0,
                    "Healthy target lost the encoder retry deadline.");
                binding.DelayEncoderRetry(StartMilliseconds, failures);
                Require(binding.RetryWaitMilliseconds(StartMilliseconds + 100, false, false) == 0 &&
                    binding.RetryWaitMilliseconds(StartMilliseconds + 200, true, false) == 0,
                    "Source loss or the original's return waited for the old encoder retry.");
                binding.DelayEncoderRetry(StartMilliseconds, failures);
                Require(binding.RetryWaitMilliseconds(StartMilliseconds + 100, true, true) == 0,
                    "Pause or restart did not supersede the retry.");
            }
        });
        Check("window-launch-loss-survives-recovery-cleanup", () =>
        {
            var original = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 9,
                ProcessId = 5, ProcessStartedUtcTicks = 100, Generation = 1, ApplicationName = "same" };
            var binding = new WindowReplayBinding();
            binding.Verify(original);
            var restored = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 9,
                ProcessId = 5, ProcessStartedUtcTicks = 100, Generation = 2, ApplicationName = "same" };
            var replacement = new WindowTargetSnapshot { Phase = CapturePhase.Starting, Handle = 10,
                ProcessId = 5, ProcessStartedUtcTicks = 100, Generation = 1, ApplicationName = "same" };
            var minimized = new WindowTargetSnapshot { Phase = CapturePhase.TargetMinimized, Reason = "Minimized" };
            void Lose(WindowTargetSnapshot observed, CapturePhase phase,
                Action<CaptureLifecycle> command = null, string expectedMessage = null)
            {
                var capture = new CaptureLifecycle(false, _ => { });
                Require(capture.TryBeginAttempt("Starting", out var attempt), "Attempt refused.");
                Require(binding.CheckLaunch(original, original, capture, attempt), "Original window rejected.");
                try
                {
                    binding.CheckLaunch(original, observed, capture, attempt: attempt);
                    throw new InvalidOperationException("Launch admitted a changed window.");
                }
                catch (WindowLaunchInterruptedException loss)
                {
                    Require(capture.IsCurrent(attempt), "Loss was published before ReportLoss.");
                    command?.Invoke(capture);
                    loss.ReportLoss();
                    Require(!capture.IsCurrent(attempt), "Launch loss left the attempt live.");
                    capture.Publish(attempt, CapturePhase.Recovering, "Retry", false);
                    capture.EndAttempt(attempt);
                    var status = capture.ReadCaptureStatus();
                    Require(status.Phase == phase && !status.Ready, "Launch cleanup overwrote loss or a newer command.");
                    if (expectedMessage != null)
                    {
                        Require(status.Message == expectedMessage, "Stale loss changed the expected status.");
                    }
                }
            }
            Lose(minimized, CapturePhase.TargetMinimized, expectedMessage: "Minimized");
            Lose(replacement, CapturePhase.TargetClosed);
            Lose(restored, CapturePhase.WaitingForTarget);
            Lose(new WindowTargetSnapshot { Phase = CapturePhase.WaitingForTarget, Reason = "Ambiguous" }, CapturePhase.WaitingForTarget);
            Lose(minimized, CapturePhase.Stopped, capture => capture.Close());
            Lose(minimized, CapturePhase.Paused, capture => capture.Pause(true));
            Lose(minimized, CapturePhase.Starting, capture => capture.Restart());
            Lose(minimized, CapturePhase.Starting, capture =>
                Require(capture.TryBeginAttempt("New", out _), "New attempt refused."), "New");
            Require(binding.Verify(restored).Available, "A fresh attempt cannot resume the original window.");
        });
        Check("delayed-ready-after-pause", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            var queue = new Queue<Action>();
            var owner = new RecorderDispatch(queue.Enqueue);
            var dispatch = owner.NextGeneration();
            CaptureStatus delivered = null;
            capture.CaptureStatusChanged += () => dispatch(() => delivered = capture.ReadCaptureStatus());
            Require(capture.TryBeginAttempt("Starting", out var attempt), "Capture did not start.");
            capture.AttachProcess(attempt, () => true);
            capture.Publish(attempt, CapturePhase.Buffering, "Ready", true);
            capture.Pause(true);
            queue.Dequeue()();
            Require(delivered.Phase == CapturePhase.Paused && !delivered.Ready, "A queued update revived readiness after pause.");
        });
        Check("read-rejects-exited-process-but-cannot-restore-readiness", () =>
        {
            bool alive = true;
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out var attempt);
            capture.AttachProcess(attempt, () => alive);
            var progress = new CaptureVideoProgress();
            progress.Observe(1, 0.1);
            capture.Publish(attempt, CapturePhase.Buffering, "Advancing", true, progress.LastAdvanceQpc);
            Require(capture.ReadCaptureStatus().Ready, "Supervisor did not establish readiness.");
            alive = false;
            Require(!capture.ReadCaptureStatus().Ready, "Read advertised readiness after process exit.");
            Require(!capture.AllowsReplaySave, "Exit allowed live admission before the source cutoff.");
            alive = true;
            Require(!capture.ReadCaptureStatus().Ready, "Process liveness restored readiness without supervisor evidence.");
            Require(capture.InterruptionQpc.HasValue, "Process liveness alone cleared the cutoff.");
            long? firstExit = capture.InterruptionQpc;
            progress.Observe(1, 0.2);
            capture.Publish(attempt, CapturePhase.Buffering, "Late sample", true, progress.LastAdvanceQpc);
            Require(!capture.ReadCaptureStatus().Ready && !capture.AllowsReplaySave &&
                capture.InterruptionQpc == firstExit, "An old frame count cleared the cutoff.");
            progress.Observe(2, 0.3);
            capture.Publish(attempt, CapturePhase.Buffering, "Fresh advancing evidence", true, progress.LastAdvanceQpc);
            Require(capture.ReadCaptureStatus().Ready, "Fresh supervisor evidence was rejected.");
            Require(capture.AllowsReplaySave, "Fresh supervisor evidence did not restore eligibility.");
            Require(capture.InterruptionQpc == null, "A successful probe and fresh progress retained the old cutoff.");
        });
        Check("retired-attempt-cannot-publish-after-restart", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out var old);
            capture.AttachProcess(old, () => true);
            capture.Publish(old, CapturePhase.Buffering, "Old ready", true);
            capture.Restart();
            Require(!capture.ReadCaptureStatus().Ready, "Restart did not immediately clear readiness.");
            capture.TryBeginAttempt("New attempt", out var current);
            capture.AttachProcess(current, () => true);
            capture.Publish(current, CapturePhase.Buffering, "Current ready", true);
            capture.Publish(old, CapturePhase.Recovering, "Old error", false);
            capture.Publish(old, CapturePhase.Buffering, "Old ready", true);
            Require(capture.ReadCaptureStatus().Message == "Current ready", "Retired attempt replaced current status.");
        });
        Check("source-loss-rebind-and-shutdown-reject-late-publication", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out var old);
            capture.AttachProcess(old, () => true);
            capture.Publish(old, CapturePhase.Buffering, "Ready", true);
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            capture.Publish(old, CapturePhase.Buffering, "Retained process must not revive capture", true);
            Require(capture.ReadCaptureStatus().Phase == CapturePhase.TargetMinimized, "Retained source revived capture.");
            Require(capture.AllowsReplaySave && !capture.IsCurrent(old), "Minimizing blocked retained footage.");
            capture.TryBeginAttempt("Rebinding", out var rebound);
            Require(capture.AllowsReplaySave, "Fresh session remained blocked.");
            capture.AttachProcess(rebound, () => true);
            capture.Publish(rebound, CapturePhase.Buffering, "Rebound", true);
            Require(capture.ReadCaptureStatus().Ready, "Fresh rebound was rejected.");
            capture.Close();
            capture.Publish(rebound, CapturePhase.Recovering, "Late error", false);
            Require(capture.ReadCaptureStatus().Phase == CapturePhase.Stopped && !capture.ReadCaptureStatus().Ready, "Shutdown accepted a late update.");
            Require(!capture.TryBeginAttempt("Too late", out _), "Shutdown admitted a new attempt.");
            Require(!capture.AllowsReplaySave, "Shutdown admitted retained footage.");
        });
        Check("display-warning-distinguishes-a-failed-retry-between-polls", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out _);
            capture.SourceUnavailable(CapturePhase.Recovering, "Display unavailable.", producerInterrupted: true);
            var first = capture.ReadCaptureStatus();
            capture.TryBeginAttempt("Retry", out var retry);
            capture.Publish(retry, CapturePhase.Recovering, "Choose Repair recording engine.", false);
            var second = capture.ReadCaptureStatus();
            Require(first.RecoveryWarningId.HasValue && second.RecoveryWarningId.HasValue &&
                first.RecoveryWarningId != second.RecoveryWarningId,
                "The failed launch inherited dismissal of the previous display failure.");
            capture.Publish(retry, CapturePhase.Recovering, "Translated", false);
            Require(capture.ReadCaptureStatus().RecoveryWarningId == second.RecoveryWarningId,
                "Changing text within the same failure repeated the warning.");
        });
        Check("retirement-wait-is-independent-of-display-text", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.WaitForHistoryRetirement();
            string sameMessage = capture.ReadCaptureStatus(presenting: true).Message;
            capture.SourceUnavailable(CapturePhase.TargetMinimized, sameMessage);
            int changes = 0;
            capture.CaptureStatusChanged += () => changes++;
            capture.WaitForHistoryRetirement();
            Require(capture.ReadCaptureStatus(presenting: true) is { Phase: CapturePhase.Recovering, Ready: false }
                && changes == 1 && capture.AllowsReplaySave,
                "Equal display text suppressed a new retirement wait or blocked retained history.");
            capture.WaitForHistoryRetirement();
            Require(changes == 1, "A repeated retirement poll published another warning.");
            Require(capture.TryBeginAttempt("Fresh attempt", out var current) &&
                !capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss,
                "A duplicate poll invented another interruption.");
            capture.WaitForHistoryRetirement();
            Require(capture.IsCurrent(current), "A late retirement poll invalidated the new producer.");
            capture.Pause(true);
            capture.WaitForHistoryRetirement();
            Require(capture.ReadCaptureStatus().Phase == CapturePhase.Paused,
                "A retirement poll overwrote voluntary Pause.");
        });
        Check("only-presentation-consumes-a-completed-source-interruption", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out _);
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            capture.TryBeginAttempt("Rebinding", out var rebound);
            capture.AttachProcess(rebound, () => true);
            capture.Publish(rebound, CapturePhase.Buffering, "Rebound", true);
            Require(capture.ReadCaptureStatus() is { Ready: true, EarlierSourceLoss: false } &&
                capture.ReadCaptureStatus(presenting: true) is { Ready: true, EarlierSourceLoss: true } &&
                capture.ReadCaptureStatus(presenting: true) is { Ready: true, EarlierSourceLoss: false },
                "The next current status must carry the interruption exactly once to the owner.");
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            capture.Pause(true);
            capture.Pause(false);
            Require(!capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss,
                "A completed owner Pause was followed by an obsolete interruption.");
        });
        foreach (bool minimize in new[] { false, true })
        {
            Check(minimize ? "minimized-window-during-reset" : "available-window-during-reset", () =>
            {
                var capture = new CaptureLifecycle(false, _ => { });
                capture.TryBeginAttempt("Starting", out var attempt);
                capture.AttachProcess(attempt, () => true);
                capture.Publish(attempt, CapturePhase.Buffering, "Buffering", true);
                capture.Restart(environmentChange: true);
                long reset = capture.ResetRequest;
                if (minimize)
                {
                    capture.AcknowledgeUnavailableEnvironmentChange(reset);
                }
                var target = new WindowTargetSnapshot
                {
                    Handle = 123, Generation = 7,
                    Phase = minimize ? CapturePhase.TargetMinimized : CapturePhase.Starting
                };
                var checkedTarget = WindowReplayProfile.ForSession(target, activeGeneration: 7);
                var expected = minimize ? ReplaySourceLoss.Window : ReplaySourceLoss.Interruption;
                Require(checkedTarget.Available != minimize &&
                    WindowTargetSnapshot.LossCause(checkedTarget.Phase) == expected,
                    "An environment reset was mistaken for a window observation.");
                capture.WindowChanged(checkedTarget, 7, producerInterrupted: true);
                Require(capture.RestartPending != minimize, "An observation consumed an unrelated reset.");
                capture.CompleteReset(reset);
                capture.TryBeginAttempt("Retry", out _);
                var presentation = capture.ReadCaptureStatus(presenting: true);
                Require(presentation is { EarlierSourceLoss: true, Phase: CapturePhase.Starting, Ready: false } &&
                    presentation.EarlierLoss?.WindowLoss == minimize &&
                    !capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss,
                    "A display reset erased the window interruption before delivery.");
            });
        }
        Check("window-return-between-supervisor-reads", () =>
        {
            static WindowTargetSnapshot Original(long generation) => new()
            {
                Phase = CapturePhase.Starting, Handle = 71, ProcessId = 42, ProcessStartedUtcTicks = 123,
                Generation = generation, Reason = "Checking the original."
            };
            foreach (bool attached in new[] { false, true })
            {
                var binding = new WindowReplayBinding();
                var start = binding.Verify(Original(7));
                var capture = new CaptureLifecycle(false, _ => { });
                Require(capture.TryBeginAttempt("Starting", out var attempt), "Attempt refused.");
                if (attached)
                {
                    capture.AttachProcess(attempt, () => true);
                    capture.Publish(attempt, CapturePhase.Buffering, "Buffering", true);
                }
                // A screenshot read saw the missing window. It returned
                // before launch verification or the next producer poll.
                var restored = binding.Verify(Original(8));
                Require(restored.Available, "The original was rejected.");
                capture.WindowChanged(restored, start.Generation, producerInterrupted: attached);
                Require(!capture.IsCurrent(attempt) && !capture.ReadCaptureStatus().Ready, "Old producer survived.");
                var warnings = new List<RecorderNotice>();
                var notices = new RecorderNotifications(item => warnings.Add(WorkerEvent.Notice(item).ToNotice()));
                var current = capture.ReadCaptureStatus(presenting: true);
                DeliverStatus(notices, current);
                DeliverStatus(notices, capture.ReadCaptureStatus(presenting: true));
                Require(current.Phase == CapturePhase.Starting && current.Message == restored.Reason &&
                    warnings is [{ WindowLoss: true, WarningId: not null, Message: RecorderNotifications.InterruptionDetail }],
                    "A restored window lost its interruption identity or displayed stale instructions.");
            }
        });
        Check("late-window-failure-before-next-owner-read", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Original window", out var attempt);
            capture.AttachProcess(attempt, () => true);
            capture.Publish(attempt, CapturePhase.Buffering, "Buffering", true);
            capture.SourceUnavailable(CapturePhase.Recovering, "Audio pipe failed.", producerInterrupted: true);
            capture.EndAttempt(attempt);
            capture.TryBeginAttempt("Checking original window", out _);
            Require(capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss &&
                !capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss,
                "The next attempt erased a producer failure before its first presentation.");
        });
        Check("explicit-intent-precedes-window-interruption", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out _);
            capture.Restart(environmentChange: true);
            capture.Restart();
            capture.SourceUnavailable(CapturePhase.TargetClosed, "Stale window", producerInterrupted: true);
            Require(capture.ReadCaptureStatus(presenting: true) is
                { Phase: CapturePhase.Starting, EarlierSourceLoss: false } && capture.RestartPending,
                "A late observation overwrote an explicit restart.");
            capture.Pause(true);
            capture.SourceUnavailable(CapturePhase.TargetClosed, "Stale window", producerInterrupted: true);
            Require(capture.ReadCaptureStatus(presenting: true) is
                { Phase: CapturePhase.Paused, EarlierSourceLoss: false }, "A late interruption overrode Pause.");
        });
        Check("pause-resume-blocks-the-retained-timeline-until-reset", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Starting", out _);
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            capture.Pause(true);
            Require(!capture.AllowsReplaySave, "Pause admitted an unconfirmed live timeline.");
            capture.Pause(false);
            Require(!capture.AllowsReplaySave, "Resume admitted the previous timeline before reset.");
            capture.TryBeginAttempt("Rebinding", out _);
            Require(capture.AllowsReplaySave, "Fresh session remained blocked after Resume.");
        });
        Check("worker-reply-with-held-storage", () =>
        {
            var reply = new WorkerStatus
            {
                CanSave = true,
                Phase = CapturePhase.Recovering,
                Metrics = new RecorderMetrics { ReplayStorageSafetyHeld = true, BufferedSeconds = 2 }
            };
            Require(!reply.ForClient().CanSave, "A durable stop advertised the retained session before Pause.");
            reply.Ready = true;
            reply.Phase = CapturePhase.Buffering;
            reply.State = "Buffering · 2s · F10 to save";
            var held = reply.ForClient();
            Require(held is { Ready: false, CanSave: false, Paused: false, Phase: CapturePhase.Paused } &&
                held.State == "Storage safety hold. New replay saves are blocked." &&
                reply.State == "Buffering · 2s · F10 to save",
                "Contradictory status exposed a healthy session during a hold.");
            reply.Ready = false;
            reply.Phase = CapturePhase.Recovering;
            reply.Metrics.ReplayStorageSafetyHeld = false;
            Require(reply.ForClient().CanSave, "An ordinary source loss hid completed footage.");
        });
        Check("paused-worker-reply-requires-consistent-closure-and-buffer-evidence", () =>
        {
            var status = new WorkerStatus { Phase = CapturePhase.Paused, Paused = true, CanSave = true };
            Require(!status.ForClient().CanSave, "Missing pause metrics allowed Save.");
            // A drain can finish between collecting metrics and checking admission.
            status.Metrics = new RecorderMetrics();
            Require(!status.ForClient().CanSave, "A zero-history reply advertised Save.");
            status.Metrics.BufferedSeconds = 2;
            status.Metrics.CaptureProcessId = 42;
            Require(!status.ForClient().CanSave, "A live producer appeared eligible during pause.");
            status.Metrics.CaptureProcessId = 0;
            status.Metrics.ReplayStorageSafetyHeld = true;
            Require(!status.ForClient().CanSave, "A storage hold appeared eligible during pause.");
            status.Metrics.ReplayStorageSafetyHeld = false;
            Require(status.ForClient().CanSave && !status.ForClient().Ready, "Confirmed paused history was hidden.");
            status.Ready = true;
            Require(status.ForClient() is { Ready: false, CanSave: false, State: "Replay paused." },
                "Contradictory readiness survived a paused reply.");
            status.Phase = CapturePhase.Buffering;
            status.State = "Buffering · 2s · F10 to save";
            Require(status.ForClient() is { Phase: CapturePhase.Paused, State: "Replay paused.", CanSave: false },
                "A stale buffering message contradicted Pause.");
            status.Phase = CapturePhase.Paused;
            status.Ready = false;
            status.CanSave = false;
            Require(!status.ForClient().CanSave, "Metrics alone admitted a paused request.");
        });
        Check("transition-history-survives-delayed-delivery-without-progress-spam", () =>
        {
            var log = new List<string>();
            var capture = new CaptureLifecycle(false, log.Add);
            capture.TryBeginAttempt("Starting", out var attempt);
            capture.AttachProcess(attempt, () => true);
            capture.Publish(attempt, CapturePhase.Buffering, "1 second", true);
            Require(log.Count > 0, "Capture transitions were not logged.");
            int before = log.Count;
            for (int i = 2; i < 20; i++)
            {
                capture.Publish(attempt, CapturePhase.Buffering, i + " seconds", true);
            }
            Require(log.Count == before, "Buffer duration updates flooded transition history.");
            capture.Publish(attempt, CapturePhase.Recovering, "Temporary failure", false);
            capture.Publish(attempt, CapturePhase.Buffering, "Recovered", true);
            Require(log.Count == before + 2, "Brief recovery history was lost.");
        });
        Check("reset-with-unavailable-source-and-newer-command", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.Restart(); var request = capture.ResetRequest;
            capture.CompleteReset(request);
            capture.SourceUnavailable(CapturePhase.WaitingForTarget, "No window");
            Require(capture.ReadCaptureStatus().Phase == CapturePhase.WaitingForTarget, "Completed reset hid source loss.");
            capture.Restart(); request = capture.ResetRequest;
            capture.Pause(true);
            capture.CompleteReset(request);
            Require(capture.RestartPending && capture.ReadCaptureStatus().Phase == CapturePhase.Paused, "Old cleanup acknowledged a newer command.");
        });
        Check("only-saved-notice-carries-the-matching-file", () =>
        {
            var saved = new SavedReplay("selected.mp4", Guid.NewGuid());
            var item = new RecorderNotice("Replay saved", "Gap", NotificationKind.ReplaySaved, 5000, saved);
            var wire = WorkerEvent.Notice(item);
            Require(wire.ToNotice() == item, "Lost the replay request or interval message in transit.");
            var other = item with { Kind = NotificationKind.ReplayFailed };
            Require(WorkerEvent.Notice(other).PublishedReplay == null, "A failure offered a file.");
            wire.NotificationKind = (int)NotificationKind.TargetWarning;
            Require(wire.ToNotice().Saved == null, "A different notification inherited a replay action.");
        });
        Check("recovery-survives-same-batch-save-result", () =>
        {
            var cards = new Dictionary<NotificationKind, string>();
            var notices = new RecorderNotifications(item =>
            {
                var slot = item.Kind == NotificationKind.TargetWarning ? item.Kind : NotificationKind.Info;
                cards[slot] = item.Title;
            });
            notices.CaptureChanged(CapturePhase.Recovering, "Display unavailable.", false, false,
                new Settings(), true);
            notices.SaveFinished("controlled.mp4", true);
            Require(cards.GetValueOrDefault(NotificationKind.TargetWarning) == "Recording is recovering" &&
                cards.GetValueOrDefault(NotificationKind.Info) == "Replay saved",
                "A successful save replaced the display outage warning.");
        });
        Check("queued-loss-belongs-to-selected-window", () =>
        {
            var original = Guid.NewGuid();
            var replacement = Guid.NewGuid();
            var loss = new WorkerEvent { Kind = "notification", WarningScope = original };
            var saved = new WorkerEvent { Kind = "saved" };
            Require(loss.AppliesTo(original) && !loss.AppliesTo(replacement) && saved.AppliesTo(replacement),
                "A queued loss followed another selection or a Save result disappeared.");
            var events = Enumerable.Range(1, 16).Select(i => new WorkerEvent
            {
                Sequence = i, Kind = "notification", WarningScope = original
            }).ToList();
            saved.Sequence = 17;
            events.Add(saved);
            Require(RecorderWorker.ReadEvents(events, 0, original).Length == 16 &&
                RecorderWorker.ReadEvents(events, 0, replacement).SequenceEqual(new[] { saved }) &&
                RecorderWorker.ReadEvents(events, saved.Sequence, replacement).Length == 0 &&
                RecorderWorker.ReadEvents(events, -1, replacement).Length == 0,
                "Old losses blocked pagination, replayed at attach or duplicated a Save.");
            string wire = JsonSerializer.Serialize(loss, WorkerProtocol.Json);
            Require(!wire.Contains(nameof(WorkerEvent.WarningScope), StringComparison.Ordinal),
                "A server-only queue tag escaped into the event payload.");
        });
        Check("discard-ended-window-warnings-on-manual-commands-only", () =>
        {
            var notices = new RecorderNotifications(_ => { });
            var saved = new WorkerEvent { Kind = "saved", Sequence = 2 };
            WorkerEvent[] Pending() =>
            [
                new() { Kind = "notification", Sequence = 1, WarningScope = notices.WarningScope },
                saved
            ];
            WorkerEvent[] Read(WorkerEvent[] events) => RecorderWorker.ReadEvents(events, 0, notices.WarningScope);
            var prior = Pending();
            notices.CaptureChanged(CapturePhase.Starting, "Display changed", false, false,
                new Settings { CaptureMode = "window" }, true);
            Require(Read(prior).SequenceEqual(prior), "An automatic return lost the window warning.");
            notices.ResetConfirmation();
            Require(Read(prior).SequenceEqual([saved]), "A queued loss survived explicit restart.");
            var next = Pending();
            notices.PauseChanged(true);
            notices.PauseChanged(false);
            Require(Read(next).SequenceEqual([saved]), "A queued loss survived Pause and Resume.");
            Require(Read(Pending()).Length == 2, "The new warning or saved result vanished.");
        });
        Check("screenshot-guard-follows-warning-lifetime", () =>
        {
            var notices = new RecorderNotifications(_ => { });
            long second = System.Diagnostics.Stopwatch.Frequency;
            var id = Guid.NewGuid();
            notices.ProtectWarning(id, second);
            notices.CaptureChanged(CapturePhase.Buffering, "Automatic return", true, false,
                new Settings { CaptureMode = "window" }, true);
            notices.ProtectWarning(id, 2 * second);
            Require(notices.ProtectsWarning(3 * second - 1) && !notices.ProtectsWarning(3 * second),
                "Automatic return or a reminder moved the two-second deadline.");
            notices.ProtectWarning(Guid.NewGuid(), 3 * second);
            notices.ResetConfirmation();
            Require(!notices.ProtectsWarning(3 * second), "A retired warning blocked the new selection.");
            notices.ProtectWarning(id, 4 * second);
            notices.PauseChanged(true);
            notices.PauseChanged(false);
            Require(!notices.ProtectsWarning(4 * second), "A resumed source inherited screenshot exclusion.");
            notices.ProtectWarning(null, 5 * second);
            Require(notices.ProtectsWarning(5 * second), "The current source lost the screenshot guard.");
        });
        Check("screenshot-cancellation-preserves-untagged-reply-isolation", () =>
        {
            using var interrupted = new CancellationTokenSource();
            var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tagged = RecorderWorker.WaitForScreenshotAsync(ack.Task, "cancelled", interrupted.Token);
            var legacy = RecorderWorker.WaitForScreenshotAsync(ack.Task, null, interrupted.Token);
            interrupted.Cancel();
            Require(!legacy.IsCompleted, "An untagged acknowledgement could release a newer request.");
            ack.SetResult();
            legacy.GetAwaiter().GetResult();
            var timedOut = RecorderWorker.WaitForScreenshotAsync(Task.FromException(new TimeoutException()), null,
                interrupted.Token);
            foreach (var request in new[] { tagged, timedOut })
            {
                try
                {
                    request.GetAwaiter().GetResult();
                    throw new IOException("Cancelled preparation succeeded.");
                }
                catch (OperationCanceledException error) when (error.CancellationToken == interrupted.Token)
                {
                    // The host can report interruption without suggesting a restart.
                }
            }
        });
        Check("notice-exit-timeout-keeps-screenshot-blocked-with-recovery", () =>
        {
            int reads = 0, rejected = 0;
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    RecorderWorker.WaitForScreenshotAsync(Task.FromException(new TimeoutException())).GetAwaiter().GetResult();
                    reads++;
                }
                catch (IOException error) when (error.InnerException is TimeoutException &&
                    error.Message.Contains("Reopen F10", StringComparison.Ordinal))
                {
                    rejected++;
                }
            }
            Require(rejected == 2 && reads == 0, "A notice timeout lost the recovery action or permitted an image read.");
            RecorderWorker.WaitForScreenshotAsync(Task.CompletedTask).GetAwaiter().GetResult();
        });
        Check("automatic-window-return-keeps-first-confirmation-only", () =>
        {
            var titles = new List<string>();
            var notices = new RecorderNotifications(item => titles.Add(item.Title));
            var settings = new Settings { CaptureMode = "window" };
            void Observe(CapturePhase phase) =>
                notices.CaptureChanged(phase, "state", phase == CapturePhase.Buffering, false, settings, true);
            Observe(CapturePhase.Buffering);
            for (int i = 0; i < 2; i++)
            {
                if (i == 1)
                {
                    Observe(CapturePhase.Starting); // A display change preceded the second minimize.
                }
                Observe(CapturePhase.TargetMinimized);
                Observe(CapturePhase.Starting);
                Observe(CapturePhase.Buffering);
            }
            notices.ReportInterruption();
            Observe(CapturePhase.Starting);
            Observe(CapturePhase.Buffering);
            Observe(CapturePhase.Recovering);
            Observe(CapturePhase.Buffering);
            notices.SaveFinished("clip.mp4", true);
            Require(titles.SequenceEqual(new[] { "Replay recording active", "Selected window minimized",
                "Selected window minimized", "Recording was interrupted", "Recording is recovering",
                "Replay recording recovered", "Replay saved" }),
                "Automatic return repeated confirmation or suppressed a warning or Save.");
            titles.Clear();
            Observe(CapturePhase.TargetMinimized);
            notices.ResetConfirmation();
            Observe(CapturePhase.Starting);
            Observe(CapturePhase.Buffering);
            notices.PauseChanged(true);
            notices.PauseChanged(false);
            Observe(CapturePhase.Buffering);
            Require(titles.SequenceEqual(new[] { "Selected window minimized", "Replay recording active", "Replay recording paused",
                "Starting replay recording", "Replay recording active" }), "Explicit recording confirmation missing.");
        });
        Check("typed-recovery-notification-does-not-parse-message", () =>
        {
            var titles = new List<string>();
            var notices = new RecorderNotifications(item => titles.Add(item.Title));
            notices.CaptureChanged(CapturePhase.Recovering, "Encoder exited", false, false, new Settings(), true);
            notices.CaptureChanged(CapturePhase.Buffering, "Advancing", true, false, new Settings(), true);
            Require(titles.SequenceEqual(new[] { "Recording is recovering", "Replay recording recovered" }), "Typed recovery lost its notices.");
            titles.Clear();
            notices = new RecorderNotifications(item => titles.Add(item.Title));
            notices.CaptureChanged(CapturePhase.Starting, "Recovering: arbitrary display text", false, false, new Settings(), true);
            Require(titles.Count == 0, "English display text changed the notification phase.");
        });
        void Delayed(string name, Action<CaptureLifecycle> invalidate, CapturePhase expected)
        {
            Check(name, () =>
            {
                var capture = new CaptureLifecycle(false, _ => { });
                var queue = new Queue<Action>();
                var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
                CaptureStatus delivered = null;
                capture.CaptureStatusChanged += () => dispatch(() => delivered = capture.ReadCaptureStatus());
                capture.TryBeginAttempt("Starting", out var attempt); capture.AttachProcess(attempt, () => true);
                queue.Clear();
                capture.Publish(attempt, CapturePhase.Buffering, "Ready", true);
                invalidate(capture);
                queue.Dequeue()(); // Deliver the notification queued by Ready itself.
                Require(delivered.Phase == expected && !delivered.Ready, "Delayed Ready replaced the current state.");
                capture.Publish(attempt, CapturePhase.Starting, "Late starting", false);
                capture.Publish(attempt, CapturePhase.Buffering, "Late ready", true);
                while (queue.TryDequeue(out var next))
                {
                    next();
                }
                Require(delivered.Phase == expected && !delivered.Ready, "Late publication replaced current status.");
            });
        }
        Delayed("delayed-ready-after-pause-resume", c => { c.Pause(true); c.Pause(false); }, CapturePhase.Starting);
        Delayed("delayed-ready-after-restart", c => c.Restart(), CapturePhase.Starting);
        Delayed("delayed-ready-after-source-loss", c => c.SourceUnavailable(CapturePhase.TargetClosed, "Closed"), CapturePhase.TargetClosed);
        Delayed("delayed-ready-after-shutdown", c => c.Close(), CapturePhase.Stopped);
        static void DeliverStatus(RecorderNotifications notices, CaptureStatus current)
        {
            if (current.EarlierSourceLoss)
            {
                notices.ReportInterruption(current.EarlierLoss);
            }
            notices.CaptureChanged(current.Phase, current.Message, current.Ready, false, new Settings(), true,
                newTargetLoss: current.NewTargetLoss);
        }

        foreach (bool discovery in new[] { false, true })
        {
            Check(discovery ? "repeated-discovery-failure-stays-dismissed" : "repeated-probe-failure-stays-dismissed", () =>
            {
                var capture = new CaptureLifecycle(false, _ => { });
                var id = Guid.NewGuid();
                void Fail()
                {
                    if (discovery)
                    {
                        capture.DiscoveryFailed(0, "Discovery failed.");
                    }
                    else
                    {
                        capture.SourceUnavailable(CapturePhase.Recovering, "Probe failed.", recoveryWarningId: id);
                    }
                }
                Fail();
                var first = capture.ReadCaptureStatus(presenting: true);
                Fail();
                Require(first.RecoveryWarningId.HasValue && first.RecoveryWarningId == capture.ReadCaptureStatus().RecoveryWarningId,
                    "The same failed probe acquired a different identity.");
                capture.Restart(environmentChange: true);
                Require(capture.ReadCaptureStatus().Phase == CapturePhase.Recovering &&
                    capture.AcknowledgeUnavailableEnvironmentChange(capture.ResetRequest),
                    "A display reset prematurely cleared a probe or discovery failure.");
                Fail();
                Require(capture.ReadCaptureStatus().RecoveryWarningId == first.RecoveryWarningId,
                    "A display reset renewed a probe or discovery failure.");
                Require(capture.TryBeginAttempt("Starting", out _), "Retry was refused.");
                Require(!capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss,
                    "A repeated failure renewed a delivered warning after a retry.");
            });
        }
        Check("new-probe-failure-retains-identity-through-retry", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.SourceUnavailable(CapturePhase.Recovering, "Probe failed.", recoveryWarningId: Guid.NewGuid());
            capture.ReadCaptureStatus(presenting: true);
            var id = Guid.NewGuid();
            capture.SourceUnavailable(CapturePhase.Recovering, "Probe failed.", recoveryWarningId: id);
            Require(capture.TryBeginAttempt("Retry", out _), "Retry after a second failure was refused.");
            var events = new List<RecorderNotice>();
            var notices = new RecorderNotifications(item => events.Add(WorkerEvent.Notice(item).ToNotice()));
            DeliverStatus(notices, capture.ReadCaptureStatus(presenting: true));
            DeliverStatus(notices, capture.ReadCaptureStatus(presenting: true));
            Require(events.Count == 1 && !events[0].WindowLoss && events[0].WarningId == id,
                "A new probe failure disappeared, lost its identity or became a window failure.");
        });
        Check("new-retirement-wait-has-a-new-identity", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.WaitForHistoryRetirement();
            var first = capture.ReadCaptureStatus(presenting: true).RecoveryWarningId;
            capture.TryBeginAttempt("Starting", out var attempt);
            capture.EndAttempt(attempt);
            capture.WaitForHistoryRetirement();
            var next = capture.ReadCaptureStatus(presenting: true).RecoveryWarningId;
            Require(first.HasValue && next.HasValue && first != next,
                "A different retirement wait inherited the old dismissal.");
        });
        Check("confirmed-loss-survives-reader-failure", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.SourceUnavailable(CapturePhase.WaitingForTarget, "Video stopped.", producerInterrupted: true);
            var warning = capture.ReadCaptureStatus().RecoveryWarningId;
            capture.SourceUnavailable(CapturePhase.Recovering, "Reader failed.", recoveryWarningId: Guid.NewGuid());
            var status = capture.ReadCaptureStatus(presenting: true);
            Require(status is { Phase: CapturePhase.Recovering, EarlierSourceLoss: true } &&
                warning.HasValue && status.EarlierLoss is { WindowLoss: true } loss && warning == loss.WarningId,
                "The pending loss disappeared behind the failed return probe.");
            var delivered = new List<RecorderNotice>();
            DeliverStatus(new RecorderNotifications(n => delivered.Add(WorkerEvent.Notice(n).ToNotice())), status);
            Require(delivered.Count(n => n.WindowLoss && n.WarningId == warning) == 1,
                "The worker event lost the original outage identity.");
            Require(!capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss,
                "The pending loss repeated on a second presentation read.");
            var generic = new CaptureLifecycle(false, _ => { });
            generic.SourceUnavailable(CapturePhase.Recovering, "Encoder", producerInterrupted: true);
            Require(generic.ReadCaptureStatus(presenting: true).EarlierLoss is not { WindowLoss: true },
                "Generic failure alone implied a window loss.");
        });
        CapturePhase[] windowLossPhases =
        [
            CapturePhase.TargetMinimized,
            CapturePhase.TargetClosed,
            CapturePhase.WaitingForTarget
        ];
        Check("window-loss-identity-per-outage", () =>
        {
            foreach (var phase in windowLossPhases)
            {
                var capture = new CaptureLifecycle(false, _ => { });
                capture.SourceUnavailable(phase, "Unavailable.");
                var first = capture.ReadCaptureStatus(presenting: true);
                capture.SourceUnavailable(phase, "Unavailable.");
                Require(first.RecoveryWarningId.HasValue && first.RecoveryWarningId == capture.ReadCaptureStatus().RecoveryWarningId,
                    "No stable warning identity for " + phase);
                Require(capture.TryBeginAttempt("Starting", out _), "Retry was refused.");
                capture.SourceUnavailable(phase, "Unavailable.");
                var second = capture.ReadCaptureStatus(presenting: true);
                Require(second.NewTargetLoss && second.RecoveryWarningId.HasValue && second.RecoveryWarningId != first.RecoveryWarningId,
                    "A second loss inherited the previous warning before Buffering.");
            }
        });
        Check("short-window-loss-before-owner-dispatch", () =>
        {
            var queue = new Queue<Action>();
            var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
            var capture = new CaptureLifecycle(false, _ => { });
            var warnings = new List<string>();
            var notices = new RecorderNotifications(item =>
            {
                if (item.Kind == NotificationKind.TargetWarning)
                {
                    var delivered = WorkerEvent.Notice(item).ToNotice();
                    Require(delivered.WindowLoss, "The confirmed window loss became a generic recorder fault.");
                    warnings.Add(delivered.Title);
                }
            });
            capture.TryBeginAttempt("Original", out _);
            capture.CaptureStatusChanged += () => dispatch(() =>
            {
                var current = capture.ReadCaptureStatus(presenting: true);
                Require(current.Phase == CapturePhase.Starting && current.Message == "Restoring",
                    "An ended outage replaced the latest status.");
                DeliverStatus(notices, current);
            });
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Still minimized");
            capture.TryBeginAttempt("Restoring", out _);
            Require(!capture.ReadCaptureStatus().Ready, "A query revived readiness.");
            while (queue.TryDequeue(out var next))
            {
                next();
            }
            Require(warnings.SequenceEqual(new[] { "Recording was interrupted" }),
                "The owner lost, duplicated or misrepresented a brief window interruption.");
        });
        Check("owner-window-loss-delivery-is-once-only", () =>
        {
            foreach (var phase in windowLossPhases)
            {
                var capture = new CaptureLifecycle(false, _ => { });
                capture.SourceUnavailable(phase, "Unavailable");
                var live = capture.ReadCaptureStatus(presenting: true);
                Require(live.Phase == phase && live.NewTargetLoss, "A fresh loss did not accompany its current status.");
                capture.SourceUnavailable(phase, "Still unavailable");
                capture.TryBeginAttempt("Retry", out var attempt);
                Require(!capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss, "An already delivered loss was repeated on return.");

                capture.SourceUnavailable(phase, "Unavailable again", attempt: attempt);
                capture.TryBeginAttempt("Return", out var rebound);
                capture.AttachProcess(rebound, () => true);
                capture.Publish(rebound, CapturePhase.Buffering, "Fresh video", true);
                Require(capture.ReadCaptureStatus().Ready && !capture.ReadCaptureStatus().NewTargetLoss,
                    "An ordinary status query consumed a presentation event.");
                Require(capture.ReadCaptureStatus(presenting: true) is { Ready: true, Phase: CapturePhase.Buffering, EarlierSourceLoss: true } &&
                    !capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss, "Brief loss was lost, repeated or changed fresh readiness.");
                capture.SourceUnavailable(phase, "Stale", attempt: attempt);
                Require(!capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss, "A retired attempt queued another interruption.");
            }
        });
        Check("display-reset-cannot-renew-an-unavailable-window", () =>
        {
            foreach (var phase in windowLossPhases)
            {
                foreach (bool pollReset in new[] { false, true })
                {
                    var capture = new CaptureLifecycle(false, _ => { });
                    var delivered = new List<RecorderNotice>();
                    var notices = new RecorderNotifications(delivered.Add);
                    capture.SourceUnavailable(phase, "Unavailable");
                    var first = capture.ReadCaptureStatus(presenting: true);
                    DeliverStatus(notices, first);
                    Require(first.NewTargetLoss && first.RecoveryWarningId.HasValue && delivered.Count == 1,
                        "The original outage did not warn.");
                    capture.Restart(environmentChange: true);
                    long previous = capture.ResetRequest;
                    if (pollReset)
                    {
                        DeliverStatus(notices, capture.ReadCaptureStatus(presenting: true));
                    }
                    capture.Restart(environmentChange: true);
                    Require(!capture.AllowsReplaySave && !capture.AcknowledgeUnavailableEnvironmentChange(previous) &&
                        capture.AcknowledgeUnavailableEnvironmentChange(capture.ResetRequest) && capture.AllowsReplaySave,
                        "A display reset consumed the wrong request or lost retained Save.");
                    capture.SourceUnavailable(phase, "Unavailable");
                    var repeated = capture.ReadCaptureStatus(presenting: true);
                    DeliverStatus(notices, repeated);
                    Require(!repeated.Ready && !repeated.NewTargetLoss && !repeated.EarlierSourceLoss &&
                        repeated.Phase == phase && repeated.RecoveryWarningId == first.RecoveryWarningId && delivered.Count == 1,
                        $"A display reset renewed {phase} with poll={pollReset}, warnings={delivered.Count}.");
                    Require(capture.TryBeginAttempt("Restored", out _), "The original window could not return.");
                    capture.SourceUnavailable(phase, "Unavailable");
                    var again = capture.ReadCaptureStatus(presenting: true);
                    DeliverStatus(notices, again);
                    Require(again.NewTargetLoss && again.RecoveryWarningId.HasValue &&
                        again.RecoveryWarningId != first.RecoveryWarningId && delivered.Count == 2,
                        "A genuine second outage was suppressed after display reset.");
                }
            }
        });
        Check("undelivered-window-loss-during-display-reset", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Unavailable");
            var id = capture.ReadCaptureStatus().RecoveryWarningId;
            capture.Restart(environmentChange: true);
            var pending = capture.ReadCaptureStatus(presenting: true);
            Require(pending is { Phase: CapturePhase.TargetMinimized, Ready: false, NewTargetLoss: true } &&
                id.HasValue && pending.RecoveryWarningId == id && capture.RestartPending &&
                !capture.ReadCaptureStatus(presenting: true).NewTargetLoss,
                "The pending loss was dropped, renewed or reported as a return.");
            Require(capture.AcknowledgeUnavailableEnvironmentChange(capture.ResetRequest), "Display reset could not settle.");
            capture.SourceUnavailable(CapturePhase.TargetClosed, "Closed");
            var closed = capture.ReadCaptureStatus(presenting: true);
            Require(closed.NewTargetLoss && closed.RecoveryWarningId.HasValue && closed.RecoveryWarningId != id,
                "A real change from minimized to closed was suppressed.");
        });
        Check("two-minimizations-with-rebound-between-polls", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            var titles = new List<string>();
            var notices = new RecorderNotifications(item => titles.Add(item.Title));
            void Poll()
            {
                var current = capture.ReadCaptureStatus(presenting: true);
                DeliverStatus(notices, current);
            }
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            Poll();
            capture.TryBeginAttempt("Restoring", out _);
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            Poll();
            capture.SourceUnavailable(CapturePhase.TargetMinimized, "Minimized");
            Poll();
            Require(titles.SequenceEqual(new[] { "Selected window minimized", "Selected window minimized" }),
                "A new minimize was suppressed or a persistent loss produced duplicate warnings.");
        });
        Check("owner-window-loss-respects-newer-commands", () =>
        {
            foreach (var command in new Action<CaptureLifecycle>[]
            {
                c =>
                {
                    c.Pause(true);
                    c.Pause(false);
                },
                c => c.Restart(),
                c => c.Close()
            })
            {
                var capture = new CaptureLifecycle(false, _ => { });
                capture.SourceUnavailable(CapturePhase.TargetMinimized, "Unavailable");
                command(capture);
                Require(!capture.ReadCaptureStatus(presenting: true).EarlierSourceLoss, "A newer command replayed an old loss.");
            }
            var changed = new CaptureLifecycle(false, _ => { });
            changed.SourceUnavailable(CapturePhase.TargetMinimized, "Unavailable");
            changed.Restart(environmentChange: true);
            Require(changed.ReadCaptureStatus() is { Phase: CapturePhase.TargetMinimized, Ready: false } &&
                changed.TryBeginAttempt("Restored before delivery", out _),
                "A display change announced a return before the next attempt.");
            Require(changed.ReadCaptureStatus(presenting: true).EarlierSourceLoss, "A display change swallowed the loss.");
        });
        Check("old-engine-and-disposed-owner-do-not-even-read-status", () =>
        {
            var queue = new Queue<Action>(); var owner = new RecorderDispatch(queue.Enqueue);
            int reads = 0;
            var old = owner.NextGeneration(); old(() => reads += 100);
            var current = owner.NextGeneration(); current(() => reads++);
            while (queue.TryDequeue(out var next))
            {
                next();
            }
            Require(reads == 1, "An old engine callback was consumed.");
            current(() => reads++); owner.Dispose();
            while (queue.TryDequeue(out var next))
            {
                next();
            }
            Require(reads == 1, "A disposed owner consumed a callback.");
        });
        Check("late-initialization-and-cleanup-cannot-touch-replacement", () =>
        {
            var capture = new CaptureLifecycle(false, _ => { });
            capture.TryBeginAttempt("Old initialization", out var old);
            capture.Restart();
            Require(!capture.AttachProcess(old, () => true), "Retired initialization attached its process.");
            capture.TryBeginAttempt("New initialization", out var current);
            capture.AttachProcess(current, () => true);
            Require(!capture.ReadCaptureStatus().Ready, "Liveness established readiness before supervisor evidence.");
            capture.Publish(current, CapturePhase.Buffering, "Current", true);
            capture.EndAttempt(old);
            capture.Publish(old, CapturePhase.Recovering, "Old initialization failed", false);
            Require(capture.ReadCaptureStatus().Ready && capture.ReadCaptureStatus().Message == "Current", "Old attempt altered replacement status.");
        });
        Check("process-exit-at-delivery-logs-once-and-probe-failure-is-nonready", () =>
        {
            var log = new List<string>(); bool alive = true;
            var capture = new CaptureLifecycle(false, log.Add);
            var queue = new Queue<Action>(); var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
            CaptureStatus delivered = null;
            capture.CaptureStatusChanged += () => dispatch(() => delivered = capture.ReadCaptureStatus());
            capture.TryBeginAttempt("Starting", out var attempt); capture.AttachProcess(attempt, () => alive);
            queue.Clear(); capture.Publish(attempt, CapturePhase.Buffering, "Ready", true);
            int before = log.Count; alive = false;
            while (queue.TryDequeue(out var next))
            {
                next();
            }
            for (int i = 0; i < 10; i++)
            {
                Require(!capture.ReadCaptureStatus().Ready, "Read revived readiness.");
            }
            Require(!delivered.Ready && log.Count == before + 1, "Exit was missed or logged repeatedly.");
            long? exitQpc = capture.InterruptionQpc;
            Require(exitQpc.HasValue && !capture.RestartPending, "The observed exit was missed or requested a reset.");
            capture.Restart(environmentChange: true);
            Require(capture.InterruptionQpc == exitQpc, "A later topology change moved the cutoff.");
            capture.TryBeginAttempt("Retry", out attempt);
            Require(capture.InterruptionQpc == null, "A new attempt inherited the previous cutoff.");
            capture.AttachProcess(attempt, () => throw new System.ComponentModel.Win32Exception("Unavailable process"));
            capture.Publish(attempt, CapturePhase.Buffering, "Cannot verify", true);
            long? rejectedAt = capture.InterruptionQpc;
            Require(rejectedAt.HasValue, "The rejected first ready publication missed its cutoff.");
            Require(!capture.ReadCaptureStatus().Ready, "Probe failure advertised readiness.");
            Require(capture.InterruptionQpc == rejectedAt, "The next poll moved the first failed publication.");
        });
        Check("latest-status-skips-ended-recovery-but-retains-history", () =>
        {
            var titles = new List<string>(); var log = new List<string>(); var queue = new Queue<Action>();
            var capture = new CaptureLifecycle(false, log.Add);
            var notices = new RecorderNotifications(item => titles.Add(item.Title));
            var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
            capture.CaptureStatusChanged += () => dispatch(() =>
            {
                var status = capture.ReadCaptureStatus();
                notices.CaptureChanged(status.Phase, status.Message, status.Ready, false, new Settings(), true);
            });
            capture.TryBeginAttempt("Starting", out var attempt); capture.AttachProcess(attempt, () => true);
            capture.Publish(attempt, CapturePhase.Recovering, "Brief error", false);
            capture.Publish(attempt, CapturePhase.Buffering, "Advancing", true);
            while (queue.TryDequeue(out var next))
            {
                next();
            }
            Require(titles.SequenceEqual(new[] { "Replay recording active" }), "Ended recovery appeared after queue catch-up or readiness notice repeated.");
            Require(log.Any(line => line.Contains("phase=Recovering")), "Skipped recovery disappeared from history.");
        });
        Check("pause-confirmations-and-ordered-save-results-remain-events", () =>
        {
            var queue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
            var dispatch = new RecorderDispatch(queue.Enqueue).NextGeneration();
            var titles = new List<string>();
            var notices = new RecorderNotifications(item => titles.Add(item.Title));
            var capture = new CaptureLifecycle(false, _ => { });
            capture.CaptureStatusChanged += () => dispatch(() => capture.ReadCaptureStatus());
            var saves = new ReplaySaveNotifications();
            var completed = new ReplaySaveResult(true, "saved.mp4", null, 2000, 1);
            var a = saves.Observe(Task.FromResult(completed), () => dispatch(notices.SaveStarted), (m, ok) => dispatch(() => notices.SaveFinished(m, ok)));
            var b = saves.Observe(Task.FromResult(completed), () => dispatch(notices.SaveStarted), (m, ok) => dispatch(() => notices.SaveFinished(m, ok)));
            capture.Pause(true); dispatch(() => notices.PauseChanged(true));
            capture.Pause(false); dispatch(() => notices.PauseChanged(false));
            Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            while (queue.TryDequeue(out var next))
            {
                next();
            }
            Require(titles.Where(t => t == "Saving replay…" || t == "Replay saved").SequenceEqual(new[] { "Saving replay…", "Replay saved", "Saving replay…", "Replay saved" }), "Save events were coalesced or reordered.");
            Require(titles.Contains("Replay recording paused") && titles.Contains("Starting replay recording"), "Pause confirmations were coalesced.");
        });
        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new
        {
            result = failed == 0 ? "passed" : "failed", checks,
            effects = new { ui = false, capture = false, gpu = false, engineLaunch = false, startupWrites = false }
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Capture status: {checks.Count - failed}/{checks.Count} passed. {root}");
        return failed == 0 ? 0 : 1;
    }
}
