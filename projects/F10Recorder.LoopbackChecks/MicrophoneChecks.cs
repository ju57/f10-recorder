using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    static void CheckMicrophone(string path)
    {
        var clock = new MediaClock(Origin, Frequency, 0, 0);
        var results = new List<string>();
        WorkerMicrophone control = null;
        MicrophoneChoice saved = null;
        Action saving = null;
        void Run(string name, Action<MicrophoneCapture> test, bool allowed = true)
        {
            s_mic = new() { Allowed = allowed };
            saved = null;
            saving = null;
            control = new WorkerMicrophone(MicrophoneDevices);
            control.Start(RecordingProfile.Load(Path.Combine(path, "fresh")), choice => { saved = choice; saving?.Invoke(); });
            Require(s_mic.Activations == 0 &&
                control.ReadStatus().Devices is [{ Id: "capture-A", Name: "Studio input", Default: true }],
                name + " discovery");
            using (var capture = new MicrophoneCapture(control, clock)) test(capture);
            control.Stop();
            Require(s_mic.Starts == s_mic.Stops + (s_mic.Fail == "start" ? 1 : 0), name + " leaked client");
            results.Add(name);
            File.WriteAllText(Path.Combine(path, "microphone.json"), JsonSerializer.Serialize(results));
            s_mic = null;
        }
        void Change(MicrophoneAction action) =>
            control.Change(new(control.State.Revision, action), Stopwatch.GetTimestamp(), default);
        static void Block(MicrophoneCapture capture, long start, float expected, int frames = 480)
        {
            var stereo = Enumerable.Repeat(0.125f, frames * 2).ToArray();
            capture.Mix(stereo, start);
            Require(stereo.All(s => s == expected + 0.125f), "incorrect microphone block at " + start);
        }

        Run("permission at setup", capture =>
        {
            Require(control.State.Access == MicrophoneAccess.Denied && !control.State.Audible, "denied setup");
            s_mic.Allowed = true;
            control.Refresh();
            capture.Poll();
            Require(s_mic.Activations == 0, "passive permission restoration opened microphone");
            saving = () => { capture.Poll(); Require(s_mic.Activations == 0, "opened while persisting"); };
            Change(MicrophoneAction.Enable);
            saving = null;
            capture.Poll();
            Require(s_mic.Starts == 1, "explicit enable");
        }, false);

        foreach (var mismatch in new[] { "identity", "render", "inactive" })
        {
            Run(mismatch, capture =>
            {
                if (mismatch == "identity")
                {
                    s_mic.Id = "capture-B";
                }
                if (mismatch == "render")
                {
                    s_mic.Flow = 0;
                }
                if (mismatch == "inactive")
                {
                    s_mic.Active = 2;
                }
                capture.Poll();
                Require(s_mic.Activations == 0 && capture.Fault == InputFault.Disconnected, mismatch);
            });
        }

        Run("common clock, split packets, silent packet and counter reset", capture =>
        {
            s_mic.Default = false;
            control.Refresh();
            s_mic.Packets.Enqueue((10, 73, 720, .25f, 0));
            s_mic.Packets.Enqueue((25, 793, 240, 1, Silent));
            s_mic.Packets.Enqueue((40, 0, 480, .5f, 1));
            capture.Poll();
            Block(capture, 0, 0);
            Block(capture, 480, .25f);
            Block(capture, 960, .25f, 240);
            Block(capture, 1200, 0, 240);
            Require(control.State.Peak == 0, "silent packet did not report zero");
            Block(capture, 1440, 0);
            Block(capture, 1920, .5f);
            Require(control.State.Peak == .5f && s_mic.Releases == 3, "packet count or peak");
        });

        foreach (int drift in new[] { -1, 1 })
        {
            Run("continuous PCM across clock correction " + drift, capture =>
            {
                for (int i = 0; i <= 120; i++)
                {
                    s_mic.Now = Origin + i * (Frequency / 100);
                    s_mic.Packets.Enqueue((10 * i + (i >= 100 ? drift : 0), (ulong)i * 480, 480, .5f, 0));
                    capture.Poll();
                    if (i > 0)
                    {
                        Block(capture, (i - 1) * 480, .5f);
                    }
                }
                // 1 ms of phase error slews five samples by packet 105.
                int remaining = 480 + drift * 5;
                Block(capture, 120 * 480, .5f, remaining);
                Block(capture, 120 * 480 + remaining, 0);
            });
        }

        foreach (int ppm in new[] { -500, 500 })
        {
            Run($"large microphone packets after return at {ppm} ppm", capture =>
            {
                s_mic.Fail = "lost";
                capture.Poll();
                s_mic.Fail = null;
                s_mic.DeviceRate = 96000;
                s_mic.Now = Origin + Frequency;
                capture.Poll();

                // Toggle amplitude at every 100 ms acquisition boundary.
                // Locate each edge in the stereo mix on the session clock.
                const int radius = 48 * 10;
                var stereo = new float[4 * radius];
                int peak = 0;
                for (int i = 0; i <= 2400; i++)
                {
                    double timeMs = 1000 + i * 100 * (1 + ppm / 1000000.0);
                    int stamp = (int)Math.Round(timeMs);
                    float sample = i % 2 == 0 ? .5f : -.5f;
                    s_mic.Now = Origin + (stamp + 100) * Frequency / 1000;
                    s_mic.Packets.Enqueue((stamp, (ulong)i * 9600, 4800, sample, 0));
                    capture.Poll();
                    if (i == 0)
                    {
                        continue;
                    }
                    Array.Clear(stereo);
                    capture.Mix(stereo, (long)Math.Round(timeMs * 48) - radius);
                    int edge = Array.IndexOf(stereo, sample);
                    Require(edge > 0 && edge % 2 == 0 &&
                        !stereo.AsSpan(0, edge).ContainsAnyExcept(-sample) &&
                        !stereo.AsSpan(edge).ContainsAnyExcept(sample),
                        $"Missing microphone edge at {stamp} ms with {ppm} ppm drift.");
                    peak = Math.Max(peak, Math.Abs(edge / 2 - radius));
                }
                Require(peak < 48 * 8 && control.State.Audible && s_mic.Starts == 2,
                    "Large microphone packets drifted outside the 8 ms clock envelope.");
                Console.WriteLine($"100 ms microphone packets at {ppm} ppm, peak error {peak / 48d:F3} ms.");
            });
        }

        Run("permission revoked with buffered audio", capture =>
        {
            s_mic.Packets.Enqueue((0, 0, 480, 1, 0));
            capture.Poll();
            s_mic.Allowed = false;
            s_mic.Now += Frequency / 4;
            capture.Poll();
            Require(s_mic.Stops == 1 && capture.Fault == InputFault.Denied, "permission not rechecked");
            Block(capture, 0, 0);
            control.Stop();
            Require(saved?.Mode == "disabled", "shutdown lost denial");
        });

        Run("delayed drain across mute and unmute", capture =>
        {
            s_mic.Packets.Enqueue((0, 0, 960, .5f, 0));
            capture.Poll();
            Change(MicrophoneAction.Mute);
            Block(capture, 0, 0);
            capture.Poll();
            s_mic.Now += Frequency / 20;
            Change(MicrophoneAction.Unmute);
            s_mic.Packets.Enqueue((30, 0, 480, .75f, 0));
            s_mic.Packets.Enqueue((40, 480, 960, .25f, 0));
            capture.Poll();
            Block(capture, 480, 0, 1920);
            Block(capture, 2400, .25f);
            Require(s_mic.Starts == 2, "stale capture lease");
        });

        Run("stop during Start", capture =>
        {
            s_mic.DuringStart = control.Stop;
            s_mic.Packets.Enqueue((0, 0, 480, 1, 0));
            capture.Poll();
            Require(s_mic.Reads == 0 && s_mic.Stops == 1, "read after stop");
        });
        Run("mute during release", capture =>
        {
            s_mic.DuringRelease = () => Change(MicrophoneAction.Mute);
            s_mic.Packets.Enqueue((0, 0, 480, 1, 0));
            capture.Poll();
            Block(capture, 0, 0);
            Require(s_mic.Releases == 1 && s_mic.Stops == 1, "stale release");
        });

        foreach (var stage in new[] { "preopen", "activate", "init", "start", "read", "release" })
        {
            Run("denial at " + stage, capture =>
            {
                s_mic.Fail = stage;
                s_mic.Allowed = stage != "preopen";
                s_mic.Packets.Enqueue((0, 0, 480, 1, 0));
                capture.Poll();
                Require(control.State.Access == MicrophoneAccess.Denied && capture.Fault == InputFault.Denied, stage);
                s_mic.Allowed = true;
                control.Refresh();
                capture.Poll();
                Block(capture, 0, 0);
                Require(saved?.Mode == "disabled" && !control.State.Audible && s_mic.Activations <= 1, stage + " revoked");
                control.Refresh();
                Require(control.State.Access == MicrophoneAccess.Available &&
                    control.State.Action == MicrophoneAction.Enable && control.Error?.Contains("denied") == true,
                    stage + " denied access was hidden by a later inventory poll.");
                Change(MicrophoneAction.Enable);
                Require(control.Error == null && saved.Mode == "enabled", stage + " explicit enable retained a stale error.");
            });
        }

        foreach (var action in new[] { MicrophoneAction.Enable, MicrophoneAction.Unmute })
        {
            Run($"denial during {action}", capture =>
            {
                Change(action == MicrophoneAction.Enable ? MicrophoneAction.Disable : MicrophoneAction.Mute);
                saving = () => s_mic.Allowed = false;
                try
                {
                    Change(action);
                    throw new InvalidDataException("A denied microphone was enabled.");
                }
                catch (InvalidOperationException) when (control.State.Access == MicrophoneAccess.Denied)
                {
                    Require(saved?.Mode == "disabled", "Denial was not persisted.");
                }
                saving = null;
                s_mic.Allowed = true;
                control.Refresh();
                capture.Poll();
                Require(control.State.Action == MicrophoneAction.Enable && !control.State.Audible &&
                    control.Error == MicrophoneState.AccessRevoked && s_mic.Activations == 0,
                    $"The access check after {action} lost the reason for disabling the input.");
                Change(MicrophoneAction.Enable);
                Require(control.State.Audible && control.Error == null && saved.Mode == "enabled",
                    "Explicit Enable did not clear the denial.");
            });
        }

        Run("denial after mute", capture =>
        {
            s_mic.Fail = "release";
            s_mic.DuringRelease = () => Change(MicrophoneAction.Mute);
            s_mic.Packets.Enqueue((0, 0, 480, 1, 0));
            capture.Poll();
            control.Refresh();
            Require(saved?.Mode == "disabled" && control.State.Action == MicrophoneAction.Enable, "mute hid permission loss");
        });

        Run("denial while writing mute", capture =>
        {
            using var writing = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            Task mute = null;
            saving = () =>
            {
                writing.Set();
                Require(release.Wait(3000), "worker blocked by native thread");
            };
            s_mic.DuringRelease = () =>
            {
                mute = Task.Run(() => Change(MicrophoneAction.Mute));
                Require(writing.Wait(3000), "mute did not begin");
            };
            s_mic.Fail = "release";
            s_mic.Packets.Enqueue((0, 0, 480, 1, 0));
            try { capture.Poll(); }
            finally { release.Set(); }
            Require(mute.Wait(3000) && saved?.Mode == "disabled", "mute write overwrote permission loss");
            control.Refresh();
            Require(control.State.Action == MicrophoneAction.Enable, "unmute after denial");
        });

        Run("persistent invalidation of an active endpoint", capture =>
        {
            s_mic.Fail = "lost";
            for (int i = 0; i < 200; i++)
            {
                s_mic.Now = Origin + i * (Frequency / 100);
                control.Refresh();
                capture.Poll();
            }
            Require(s_mic.Activations == 2 && s_mic.Stops == 2, "rapid retry after invalidation");
            s_mic.Now = Origin + 2 * Frequency;
            s_mic.Fail = null;
            s_mic.Packets.Enqueue((2000, 0, 480, .5f, 0));
            control.Refresh();
            capture.Poll();
            Block(capture, 96000, .5f);
            Require(s_mic.Activations == 3 && capture.Fault == InputFault.None, "retry did not recover");
        });

        foreach (string failure in new[] { VirtualInput.Busy, VirtualInput.Unplug })
        {
            Run(failure + " while opening", capture =>
            {
                s_mic.Fail = failure;
                capture.Poll();
                control.Refresh();
                Require(capture.Fault == InputFault.Disconnected && !control.State.Audible,
                    "A failed open was marked healthy or permanently blocked.");
                s_mic.Fail = null;
                s_mic.Now += Frequency;
                s_mic.Packets.Enqueue((1000, 0, 480, .5f, 0));
                capture.Poll();
                Require(control.State.Audible && s_mic.Activations == 2, "Ready endpoint did not resume.");
                Block(capture, 48000, .5f);
            });
        }

        Run("format restored in place", capture =>
        {
            s_mic.Fail = "format";
            capture.Poll();
            s_mic.Fail = null;
            s_mic.Now += Frequency - 1;
            control.Refresh();
            capture.Poll();
            Require(s_mic.Activations == 1 && !control.State.Audible && control.Error?.Contains("format") == true,
                "Inventory alone reactivated the microphone.");
            s_mic.Now++;
            s_mic.Packets.Enqueue((1000, 0, 480, .5f, 0));
            control.Refresh();
            capture.Poll();
            Require(s_mic.Activations == 2 && s_mic.Starts == 1 && control.State.Audible && control.Error == null &&
                control.State.Choice.Id == "capture-A" && saved == null, "In-place format recovery failed.");
            Block(capture, 48000, .5f);
        });

        Run("still listed after loss", capture =>
        {
            s_mic.Fail = "lost";
            capture.Poll();
            control.Refresh();
            Require(control.State.Access == MicrophoneAccess.Missing && !control.State.Audible &&
                control.ReadStatus().Devices is [{ Access: MicrophoneAccess.Missing }], "Inventory masked a failed stream.");
            s_mic.Allowed = false;
            control.Refresh();
            s_mic.Allowed = true;
            s_mic.Fail = null;
            s_mic.Now += 2 * Frequency;
            control.Refresh();
            capture.Poll();
            Require(saved?.Mode == "disabled" && s_mic.Starts == 1 && !control.State.Audible,
                "A pending retry bypassed permission restoration.");
        });

        Run("failed reopen never reports an active input", capture =>
        {
            s_mic.Fail = "lost";
            capture.Poll();
            var unavailable = control.State.Revision;
            s_mic.Now += Frequency;
            capture.Poll();
            Require(control.State.Revision == unavailable && !control.State.Audible && s_mic.Activations == 2,
                "A failed retry briefly published an active microphone.");
            s_mic.Fail = null;
            s_mic.Now += Frequency;
            s_mic.DuringStart = () => Change(MicrophoneAction.Disable);
            capture.Poll();
            Require(saved?.Mode == "disabled" && !control.State.Audible && s_mic.Reads == 0 && s_mic.Stops == 3,
                "A retry cleared an intervening disable.");
        });

        foreach (bool cold in new[] { false, true })
        {
            Run(cold ? "cold missing input" : "missing then busy input", capture =>
            {
                if (!cold)
                {
                    Require(control.Attach(true), "Could not attach the microphone.");
                    s_mic.Fail = "lost";
                    capture.Poll();
                }
                s_mic.Active = 2;
                control.Refresh();
                if (cold)
                {
                    Require(control.Attach(true), "Could not attach a missing microphone.");
                }
                Require(control.State.Access == MicrophoneAccess.Missing, "Missing input appeared ready.");
                s_mic.Active = 1;
                s_mic.Fail = VirtualInput.Busy;
                control.Refresh();
                Require(!control.State.Audible && !control.TryAcquire(out _, out _) &&
                    control.ReadStatus().Devices is [{ Access: MicrophoneAccess.Missing }],
                    "The microphone became active before the returning client opened.");
                capture.Poll();
                Require(capture.Fault == InputFault.Disconnected && !control.State.Audible &&
                    s_mic.Activations == (cold ? 1 : 2), "A busy client cleared the warning or delayed the first retry.");
                s_mic.Fail = null;
                s_mic.Now += Frequency;
                s_mic.DuringStart = () => Require(!control.State.Audible, "Starting microphone reported active.");
                s_mic.Packets.Enqueue((1000, 0, 480, .5f, 0));
                control.Refresh();
                var previous = control.ReadStatus();
                capture.Poll();
                Require(control.State.Audible && saved == null, "Returning input did not recover.");
                var restored = control.ReadStatus();
                Require(restored.State.Audible && restored.Error == null &&
                    restored.Devices is [{ Access: MicrophoneAccess.Available }] &&
                    !previous.State.Audible && previous.Devices is [{ Access: MicrophoneAccess.Missing }],
                    "The selector still showed a missing microphone beside an active mute control.");
                Block(capture, 48000, .5f);
                s_mic.Fail = "release";
                s_mic.Packets.Enqueue((1010, 480, 480, .25f, 0));
                capture.Poll();
                var revoked = control.ReadStatus();
                Require(!revoked.State.Audible && revoked.State.Choice.Mode == "disabled" &&
                    revoked.Devices is [{ Access: MicrophoneAccess.Denied }] && revoked.Error != null &&
                    restored.Devices is [{ Access: MicrophoneAccess.Available }],
                    "Native denial changed an older status or left the current selector available.");
                control.Detach();
            });
        }

        foreach (string loss in new[] { "inventory", "lost", "format" })
        {
            Run("return while paused after " + loss, capture =>
            {
                Require(control.Attach(true), "Could not attach the first recording.");
                if (loss == "inventory")
                {
                    s_mic.Active = 2;
                    control.Refresh();
                }
                else
                {
                    // The client fails, but inventory never observes absence.
                    s_mic.Fail = loss;
                    capture.Poll();
                    s_mic.Fail = null;
                }
                Require(control.State.Access == MicrophoneAccess.Missing, "Unplug was missed.");
                control.Detach();
                s_mic.Active = 1;
                control.Refresh();
                control.Refresh();
                Require(control.State.CanMute && control.Error == null &&
                    s_mic.Activations == (loss == "inventory" ? 0 : 1),
                    $"Paused controls require a live microphone after {loss}.");
                Require(control.Attach(true), "Could not resume recording.");
                int starts = loss == "lost" ? 2 : 1;
                for (int i = 0; i < 2; i++)
                {
                    control.Refresh();
                    capture.Poll();
                    Require(!control.State.Audible && !control.TryAcquire(out _, out _) &&
                        control.State.Access == MicrophoneAccess.Missing && s_mic.Starts == starts,
                        "Empty polls confirmed a microphone that returned during pause.");
                }
                s_mic.Packets.Enqueue((0, 0, 480, .25f, 0));
                capture.Poll();
                Require(control.State.Audible && s_mic.Starts == starts && saved == null,
                    "Paused return lost the saved choice.");
                Block(capture, 0, .25f);
                control.Detach();
            });
        }

        Run("loss and format drift on return", capture =>
        {
            s_mic.Fail = "lost";
            capture.Poll();
            Require(control.State.Access == MicrophoneAccess.Missing && control.State.Choice.Mode == "enabled", "loss");
            s_mic.Fail = "format";
            s_mic.Now += Frequency;
            control.Refresh();
            capture.Poll();
            Require(capture.Fault == InputFault.UnsupportedFormat && s_mic.Starts == 1, "format drift");
            Block(capture, 0, 0);
            for (int i = 0; i < 10; i++) { control.Refresh(); capture.Poll(); }
            Require(s_mic.Activations == 2 && control.Error?.Contains("format") == true && !control.State.Audible,
                "status reopened unsupported client");
            s_mic.Active = 2;
            control.Refresh();
            s_mic.Active = 1;
            s_mic.Fail = null;
            s_mic.DeviceRate = 44100;
            control.Refresh();
            s_mic.Packets.Enqueue((1000, 0, 480, .5f, 0));
            s_mic.Packets.Enqueue((1010, 441, 480, .25f, 0));
            capture.Poll();
            Block(capture, 48000, .5f);
            Block(capture, 48480, .25f);
            Require(s_mic.Starts == 2 && control.Error == null, "same device did not recover");
        });

        Run("invalidation while releasing an untrusted timestamp", capture =>
        {
            s_mic.Fail = VirtualInput.UnplugAtRelease;
            s_mic.Packets.Enqueue((0, 0, 480, .25f, TimestampError));
            capture.Poll();
            Require(capture.Fault == InputFault.InvalidPacket && s_mic.Releases == 1 && control.Error != null,
                "Cleanup masked an untrusted microphone timestamp.");
            Block(capture, 0, 0);
        });

        Run("denial while releasing an untrusted timestamp", capture =>
        {
            s_mic.Fail = "release";
            s_mic.Packets.Enqueue((0, 0, 480, .25f, TimestampError));
            capture.Poll();
            control.Refresh();
            Require(capture.Fault == InputFault.Denied && saved?.Mode == "disabled" && s_mic.Releases == 1,
                "A timing error masked permission revocation.");
            Block(capture, 0, 0);
        });

        Run("mixing the first return packet during the next read", capture =>
        {
            s_mic.Fail = "lost";
            capture.Poll();
            s_mic.Fail = null;
            s_mic.Now += Frequency;
            s_mic.DuringStart = () => s_mic.Now += 110 * Frequency / 1000;
            s_mic.Packets.Enqueue((1000, 0, 480, .5f, 0));
            s_mic.Packets.Enqueue((1010, 480, 480, .25f, 0));
            s_mic.DuringRelease = () =>
            {
                if (s_mic.Releases == 1)
                {
                    Require(!control.State.Audible, "Unreleased packet confirmed recovery.");
                }
                else
                {
                    Block(capture, 48000, .5f);
                }
            };
            capture.Poll();
            Require(s_mic.Releases == 2 && control.State.Audible, "First microphone block never reached the mixer.");
            Block(capture, 48480, .25f);
        });

        foreach (int delay in new[] { 250, 450 })
        {
            Run($"catching up after a {delay} ms microphone Start", capture =>
            {
                s_mic.Fail = "lost";
                capture.Poll();
                s_mic.Fail = null;
                s_mic.Now += Frequency;
                s_mic.DuringStart = () =>
                {
                    // The mixer continues undisturbed, 100 ms behind acquisition.
                    for (int ms = 0; ms < delay; ms += 10)
                    {
                        s_mic.Now += Frequency / 100;
                        Block(capture, (900 + ms) * 48, 0);
                        s_mic.Packets.Enqueue((1000 + ms, (ulong)ms * 48, 480, .5f, 0));
                    }
                };
                for (int i = 0; i < 3; i++)
                {
                    capture.Poll();
                }
                Require(control.State.Audible && capture.Fault == InputFault.None && s_mic.Stops == 1 &&
                    s_mic.Reads == delay / 10 && s_mic.Releases == s_mic.Reads, "A draining backlog blocked recovery.");
                for (int ms = delay - 100; ms < delay; ms += 10)
                {
                    Block(capture, (1000 + ms) * 48, .5f);
                }
            });
        }

        Run("stale capture clock after an unplug", capture =>
        {
            s_mic.Fail = "lost";
            capture.Poll();
            s_mic.Fail = null;
            s_mic.Now += Frequency;
            capture.Poll();
            bool reportedRecovery = control.State.Audible;
            // The driver reports a monotonic clock 200 ms behind the session.
            // The mixer is only 100 ms behind. No packet can reach the file.
            for (int i = 0; i < 32; i++)
            {
                s_mic.Now = Origin + Frequency + i * (Frequency / 100);
                s_mic.Packets.Enqueue((800 + i * 10, (ulong)i * 480, 480, .5f, 0));
                capture.Poll();
                Block(capture, (900 + i * 10) * 48, 0);
                reportedRecovery |= control.State.Audible;
            }
            control.Refresh();
            Require(!reportedRecovery && capture.Fault == InputFault.InvalidPacket && s_mic.Reads == s_mic.Releases &&
                s_mic.Stops == 2 && control.Error != null && !control.State.Audible,
                "A retry without a usable timed packet reported recovery or failed to interrupt the input.");
        });

        Run("late reset after valid recovery", capture =>
        {
            s_mic.Fail = "lost";
            capture.Poll();
            s_mic.Now += Frequency;
            s_mic.Fail = null;
            s_mic.Packets.Enqueue((990, 0, 480, .75f, 0));
            s_mic.Packets.Enqueue((1000, 480, 480, .25f, 0));
            capture.Poll();
            Block(capture, 48000, .25f);
            Require(control.State.Audible, "A current packet after a pre-open packet did not recover.");
            for (int i = 0; i < 12; i++)
            {
                s_mic.Now = Origin + Frequency + (i + 21) * (Frequency / 100);
                Block(capture, (1110 + i * 10) * 48, 0);
                s_mic.Packets.Enqueue((1010 + i * 10, (ulong)i * 480, 480, .5f, i == 0 ? 1u : 0));
                capture.Poll();
            }
            Require(!control.State.Audible && capture.Fault == InputFault.InvalidPacket &&
                s_mic.Stops == 2 && s_mic.Reads == s_mic.Releases, "Continuous packets behind delivered audio appeared healthy.");
        });

        Run("invalid capture clock on return", capture =>
        {
            s_mic.Packets.Enqueue((-3000, 0, 480, .5f, 1));
            capture.Poll();
            control.Refresh();
            Require(capture.Fault == InputFault.InvalidPacket && !control.State.Audible && control.Error != null &&
                s_mic.Releases == 1 && s_mic.Stops == 1, "Zero microphone QPC accepted as a healthy silent client.");
            Block(capture, 0, 0);
        });

        Run("future capture clock on reset", capture =>
        {
            s_mic.Packets.Enqueue((0, 0, 480, .5f, 0));
            s_mic.Packets.Enqueue((250, 0, 480, .25f, 1));
            capture.Poll();
            Require(capture.Fault == InputFault.InvalidPacket && s_mic.Releases == 2 &&
                !control.State.Audible && control.Error != null, "A future microphone anchor was trusted.");
            Block(capture, 0, 0);
        });

        foreach (var fault in new[] { "timestamp", "oversize", "nonfinite", "null", "empty" })
        {
            Run(fault, capture =>
            {
                s_mic.Fail = fault;
                s_mic.Packets.Enqueue((0, 0, fault == "oversize" ? 4801 : 480,
                    fault == "nonfinite" ? float.NaN : 1, fault == "timestamp" ? TimestampError : 0));
                capture.Poll();
                Block(capture, 0, 0);
                Require(fault == "empty" ? s_mic.Releases == 0 && capture.Fault == InputFault.None :
                    s_mic.Releases == 1 && capture.Fault == InputFault.InvalidPacket, fault);
            });
        }

        foreach (var fault in new[] { InputFault.InvalidPacket, InputFault.Disconnected, InputFault.Denied })
        {
            Run($"full queue with 1 ms microphone packets then {fault}", capture =>
            {
                s_mic.DuringStart = () => s_mic.Now += 65 * Frequency / 1000;
                for (int i = 0; i < 65; i++)
                {
                    s_mic.Packets.Enqueue((i, (ulong)i * 48, 48, .5f, 0));
                }
                for (int i = 0; i < 5; i++)
                {
                    capture.Poll();
                }
                Require(control.State.Audible && s_mic.Packets.Count == 1 && s_mic.Reads == 64 && s_mic.Releases == 64,
                    "The queue discarded or acquired a microphone packet before space was available.");
                if (fault == InputFault.InvalidPacket)
                {
                    // The mixer never made space. The client's requested
                    // 100 ms of buffering can no longer cover the gap.
                    s_mic.Now = Origin + 164 * Frequency / 1000;
                }
                else
                {
                    s_mic.Fail = fault == InputFault.Disconnected ? "lost" : "denied-poll";
                }
                capture.Poll();
                Require(capture.Fault == fault && !control.State.Audible && s_mic.Stops == 1 &&
                    s_mic.Reads == s_mic.Releases && s_mic.Reads == (fault == InputFault.InvalidPacket ? 65 : 64),
                    "A full microphone queue concealed a stalled mixer, disconnection or denial.");
                Block(capture, 0, 0);
            });
        }

        Run("bounded queue of short microphone packets", capture =>
        {
            s_mic.DuringStart = () => s_mic.Now += Frequency;
            for (int i = 0; i < 65; i++)
            {
                s_mic.Packets.Enqueue((2 * i, (ulong)i * 96, 96, .5f, 0));
            }
            for (int i = 0; i < 5; i++)
            {
                capture.Poll();
            }
            Require(s_mic.Reads == 65 && s_mic.Releases == 65 && capture.Fault == InputFault.InvalidPacket,
                "Unconsumed audio exceeded the packet limit.");
            Block(capture, 0, 0);
        });

        Run("bounded drain and queue", capture =>
        {
            s_mic.DuringStart = () => s_mic.Now += Frequency;
            for (int i = 0; i < 80; i++)
            {
                s_mic.Packets.Enqueue((10 * i, (ulong)i * 480, 480, .5f, 0));
            }
            capture.Poll();
            Require(s_mic.Reads == 16, "unbounded poll");
            for (int i = 0; i < 4; i++)
            {
                capture.Poll();
            }
            Require(s_mic.Reads == 51 && s_mic.Releases == 51 && capture.Fault == InputFault.InvalidPacket, "unbounded queue");
            Block(capture, 0, 0);
        });
        Console.WriteLine("Passed " + results.Count + " virtual microphone scenarios.");
    }
}
