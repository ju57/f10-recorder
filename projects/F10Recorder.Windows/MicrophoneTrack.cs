using System.Runtime.InteropServices;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    // One owner per capture clock, independent of render-client retries.
    // The playback writer never waits for WASAPI activation or a microphone packet.
    sealed class MicrophoneTrack(LoopbackAudio playback, WorkerMicrophone control) : IDisposable
    {
        Thread owner;
        volatile bool finished;
        volatile MicrophoneCapture capture;
        Action<byte[], int, int, long> calibration;
        long cursor;

        bool Stopping() => finished || playback._stopping || playback._failure != null;

        internal static MicrophoneTrack Start(LoopbackAudio playback, WorkerMicrophone control)
        {
            if (control == null)
            {
                return null;
            }
            bool supported = playback.MatchesStream(s_recordingFormat);
            if (!control.Attach(supported))
            {
                return null;
            }
            var track = new MicrophoneTrack(playback, control);
            try
            {
                track.calibration = control.SelectCalibrationMixer(supported, playback._trackLayout);
                // Unsupported playback owns only the warning. A calibration
                // mixer owns the second lane without opening any input device.
                if (!supported || track.calibration != null)
                {
                    return track;
                }
                track.owner = new Thread(track.Run) { IsBackground = true, Name = "F10 WASAPI microphone" };
                track.owner.SetApartmentState(ApartmentState.MTA);
                track.owner.Start();
                return track;
            }
            catch
            {
                control.Detach();
                throw;
            }
        }

        void Run()
        {
            try
            {
                using var input = new MicrophoneCapture(control, playback._mediaClock, Stopping);
                capture = input;
                while (!Stopping())
                {
                    input.Poll();
                    if (!Stopping())
                    {
                        WaitForMicrophone();
                    }
                }
            }
            catch (Exception ex)
            {
                // Unexpected device failures are local to the optional source.
                if (!Stopping() && control.TryAcquire(out var lease, out var id))
                {
                    control.Lost(lease, id, ex is UnauthorizedAccessException ? MicrophoneAccess.Denied :
                        MicrophoneAccess.Missing, "Microphone stopped. Restart capture to try again.");
                }
                Log.Write("Microphone input stopped: " + ex.GetType().Name);
            }
            finally
            {
                capture = null;
            }
        }

        internal Action<byte[], int, int, long> Mixer => calibration ?? (owner == null ? null : Mix);
        internal bool NeedsDelivery => capture?.NeedsDelivery == true;
        internal long? BufferedEndSample => owner != null && control.TryGetOpenLease(out var revision, out _, out _)
            ? capture?.BufferedEndSample(revision) ?? 0 : null;

        internal void Mix(byte[] data, int offset, int count, long start)
        {
            var input = capture;
            if (input == null || Stopping())
            {
                return;
            }
            var stereo = MemoryMarshal.Cast<byte, float>(data.AsSpan(offset, count));
            // Playback PTS can advance by slightly less than a packet. Keep the
            // original PTS and all render bytes. Never reuse consumed mic frames.
            int overlap = (int)Math.Clamp(cursor - start, 0, stereo.Length / 2);
            stereo = stereo[(2 * overlap)..];
            start += overlap;
            while (!stereo.IsEmpty)
            {
                int samples = Math.Min(stereo.Length, 2 * 4800);
                input.Mix(stereo[..samples], start);
                cursor = start += samples / 2;
                stereo = stereo[samples..];
            }
        }

        public void Dispose()
        {
            finished = true;
            // Keep the playback producer observable until both owners have left.
            owner?.Join();
            control.Detach();
        }
    }
}
