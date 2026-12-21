#nullable enable

using System.Diagnostics;
using System.Globalization;

namespace F10Recorder;

// Only the window supervisor calls this between producers. The reader has
// no audio or file sink. A positive observation can only request a fully
// admitted new session on the same verified window.
internal sealed class WindowReturnProbe
{
    const int DeadlineMilliseconds = 1650;
    long? _lastStartQpc;
    WindowTargetSnapshot? _failure;
    bool _admissionDeferred;

    internal bool TryAdmit(ReplayStorageCoordinator storage, string cache, Settings settings, WindowCanvas canvas)
    {
        try
        {
            storage.RequireAdmission(cache, settings.OutputDirectory, settings, canvas);
        }
        catch (ReplayVolumeReservationBusyException) when (!_admissionDeferred)
        {
            // An accepted Save can own the ledger after the producer stops.
            // Open nothing. The next supervisor poll checks the window and
            // storage from scratch. A second conflict reaches the safety hold.
            _admissionDeferred = true;
            return false;
        }
        _admissionDeferred = false;
        return true;
    }

    internal void ProducerAttached()
    {
        _admissionDeferred = false;
        _failure = null;
    }

    internal WindowTargetSnapshot Waiting(WindowTargetSnapshot pending) =>
        _failure?.Generation == pending.Generation ? _failure : pending;

    internal static bool Due(long? lastStartQpc, long nowQpc) => !lastStartQpc.HasValue ||
        Stopwatch.GetElapsedTime(lastStartQpc.Value, nowQpc) >= TimeSpan.FromSeconds(2);

    internal bool Ready => Due(_lastStartQpc, Stopwatch.GetTimestamp());

    internal static string[] Arguments(WindowTargetSnapshot target)
    {
        if (target?.Available != true)
        {
            throw new InvalidOperationException("The selected window is unavailable.");
        }
        string size = FormattableString.Invariant($"width={WindowMotion.Width}:height={WindowMotion.Height}");
        string graph = "gfxcapture=hwnd=" + target.Handle.ToString(CultureInfo.InvariantCulture)
            + ":capture_cursor=0:capture_border=0:" + size + ":resize_mode=scale_aspect:max_framerate=12";
        return
        [
            "-hide_banner", "-nostats", "-loglevel", "quiet", "-f", "lavfi", "-i", graph,
            "-map", "0:v:0", "-an", "-vf", "hwdownload,format=bgra", "-fps_mode", "passthrough",
            "-c:v", "rawvideo", "-threads", "1", "-frames:v",
            WindowMotion.MaximumFrames.ToString(CultureInfo.InvariantCulture), "-flush_packets", "1",
            "-f", "rawvideo", "pipe:1"
        ];
    }

    internal bool Observe(WindowTargetSnapshot expected, WindowMotion motion, Func<bool> current)
    {
        if (!Ready || !current())
        {
            return false;
        }
        using var lease = MediaDependency.OpenVerifiedExecutable(MediaDependency.ExecutablePath);
        using var job = new Native.ProcessJob();
        var args = Arguments(expected);
        if (!current())
        {
            return false;
        }

        // Charge even a failed launch. A successful one gets the full
        // interval after the process has actually started.
        _lastStartQpc = Stopwatch.GetTimestamp();
        using var process = CaptureSession.StartVerifiedProcess(lease, args);
        _lastStartQpc = Stopwatch.GetTimestamp();
        Task<bool>? reading = null;
        bool valid = false;
        bool failedExit = false;
        try
        {
            job.Add(process);
            reading = ReadAsync(process.StandardOutput.BaseStream, motion);
            var deadline = TimeSpan.FromMilliseconds(DeadlineMilliseconds);
            while (!reading.IsCompleted && Stopwatch.GetElapsedTime(_lastStartQpc.Value) < deadline)
            {
                if (!current())
                {
                    return false;
                }
                Thread.Sleep(40);
            }
            // Inspect the exit before asking the reader to stop. A nonzero
            // spontaneous exit is a failure even after a complete static sample.
            failedExit = process.HasExited && process.ExitCode != 0;
            valid = !failedExit && reading.IsCompletedSuccessfully && reading.Result &&
                Stopwatch.GetElapsedTime(_lastStartQpc.Value) < deadline;
        }
        finally
        {
            bool interruptedRead = reading is { IsCompleted: false };
            try
            {
                Stop(process);
            }
            finally
            {
                // Closing the job requests termination. Only the process
                // handle proves exit, even if the graceful stop failed.
                job.Dispose();
                process.WaitForExit();
                if (reading != null)
                {
                    JoinReader(reading, expected.Generation, interruptedRead, failedExit);
                }
            }
        }
        return valid && current();
    }

    internal void JoinReader(Task<bool> reading, long generation, bool interrupted, bool failedExit = false)
    {
        bool failed = failedExit;
        try
        {
            reading.GetAwaiter().GetResult();
        }
        catch (IOException)
        {
            // Stopping a blocked reader can itself break the pipe. A read
            // failure before Stop, including premature EOF, must be reported.
            failed |= !interrupted;
        }
        if (failed && _failure?.Generation != generation)
        {
            // Keep one stable warning until the next producer attaches.
            _failure = new WindowTargetSnapshot
            {
                Generation = generation,
                Phase = CapturePhase.Recovering,
                Reason = "Could not read the selected window. Retrying. You can also minimize and restore it."
            };
        }
    }

    internal static async Task<bool> ReadAsync(Stream output, WindowMotion motion)
    {
        var frame = new byte[WindowMotion.FrameBytes];
        try
        {
            for (int i = 0; i < WindowMotion.MaximumFrames; i++)
            {
                await output.ReadExactlyAsync(frame).ConfigureAwait(false);
                if (motion.Observe(frame, Stopwatch.GetTimestamp()))
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            Array.Clear(frame);
        }
    }

    static void Stop(Process process)
    {
        if (process.HasExited)
        {
            return;
        }
        try
        {
            process.StandardInput.WriteLine("q");
            process.StandardInput.Flush();
        }
        catch (IOException)
        {
            // The producer can close stdin before the process handle signals.
        }
        if (!process.WaitForExit(200))
        {
            process.Kill();
        }
    }
}
