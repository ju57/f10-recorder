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
    const string EngineWarning = "Recording engine unavailable. Choose Repair recording engine from the tray menu.";
    const string ReaderWarning = "Could not read the selected window. Retrying. You can also minimize and restore it.";
    long? _lastStartQpc;
    enum FailureKind
    {
        Engine,
        Read
    }
    (FailureKind Kind, WindowTargetSnapshot Status)? _failure;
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

    internal WindowTargetSnapshot Waiting(WindowTargetSnapshot pending, WindowCanvas? canvas)
    {
        if (!canvas.HasValue)
        {
            return WindowReplayProfile.WaitingForSize(pending.Generation);
        }
        return _failure is { } failure && failure.Status.Generation == pending.Generation
            ? failure.Status : pending;
    }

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
        if (MediaDependency.SupportsWindowEpoch)
        {
            graph += ":f10_qpc_pts=1";
        }
        return
        [
            "-hide_banner", "-nostats", "-loglevel", "quiet", "-copyts", "-f", "lavfi", "-i", graph,
            "-map", "0:v:0", "-an", "-vf", "hwdownload,format=bgra", "-fps_mode", "passthrough",
            // Input timing, before encoder or muxer rounding. Keep stderr
            // exclusively for one flushed timestamp record per raw picture.
            "-stats_enc_pre", "pipe:2", "-stats_enc_pre_fmt", "{n} {ptsi} {tbi}",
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
        var args = Arguments(expected);
        // Charge even an unavailable engine. Only a successful launch
        // moves the start of the interval forward.
        _lastStartQpc = Stopwatch.GetTimestamp();
        MediaDependency.ExecutableLease lease;
        try
        {
            lease = MediaDependency.OpenVerifiedExecutable(MediaDependency.ExecutablePath);
        }
        catch (Exception error) when (IsLaunchFailure(error))
        {
            ReportFailure(expected.Generation, FailureKind.Engine);
            return false;
        }
        using (lease)
        {
            // Verification clears the repair instruction. Only a complete
            // read can clear an acquisition error on the same window.
            if (_failure?.Kind == FailureKind.Engine)
            {
                _failure = null;
            }
            Native.ProcessJob job;
            try
            {
                job = new Native.ProcessJob();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ReportFailure(expected.Generation);
                return false;
            }
            using (job)
            {
                return current() && ObserveVerified(lease, job, args, expected.Generation, motion, current);
            }
        }
    }

    static bool IsLaunchFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

    bool ObserveVerified(MediaDependency.ExecutableLease lease, Native.ProcessJob job, string[] args,
        long generation, WindowMotion motion, Func<bool> current)
    {
        Process? process = null;
        Task<bool>? reading = null;
        bool inTime;
        bool moved = false;
        try
        {
            try
            {
                process = CaptureSession.StartVerifiedProcess(lease, args);
                _lastStartQpc = Stopwatch.GetTimestamp();
                job.Add(process);
                reading = ReadAsync(process.StandardOutput.BaseStream, motion, process.StandardError);
            }
            catch (Exception error) when (IsLaunchFailure(error))
            {
                ReportFailure(generation);
                return false;
            }
            var deadline = TimeSpan.FromMilliseconds(DeadlineMilliseconds);
            while (!reading.IsCompleted && Stopwatch.GetElapsedTime(_lastStartQpc.Value) < deadline)
            {
                if (!current())
                {
                    return false;
                }
                Thread.Sleep(40);
            }
            inTime = reading.IsCompleted && Stopwatch.GetElapsedTime(_lastStartQpc.Value) < deadline;
        }
        finally
        {
            if (process != null)
            {
                using (process)
                {
                    using (process.StandardOutput)
                    {
                        using (process.StandardError)
                        {
                            moved = StopAndJoin(process, job, reading, generation);
                        }
                    }
                }
            }
        }
        return inTime && moved && current();
    }

    bool StopAndJoin(Process process, Native.ProcessJob job, Task<bool>? reading, long generation)
    {
        bool interrupted = reading is { IsCompleted: false };
        bool requested = false;
        bool moved = false;
        try
        {
            requested = RequestStop(process);
        }
        finally
        {
            // Closing the job requests termination. Only the handle proves
            // exit. Decide after joining, including an exit seen at Stop.
            job.Dispose();
            process.WaitForExit();
            if (reading != null)
            {
                moved = JoinReader(reading, generation, interrupted, requested ? null : process.ExitCode);
            }
        }
        return moved;
    }

    internal bool JoinReader(Task<bool> reading, long generation, bool interrupted, int? spontaneousExitCode = null)
    {
        bool failed = spontaneousExitCode is not (null or 0);
        bool moved = false;
        try
        {
            moved = reading.GetAwaiter().GetResult();
        }
        catch (IOException)
        {
            // A requested stop can itself break a blocked pipe. An exit
            // before that request cannot explain away a short read.
            failed |= !interrupted || spontaneousExitCode.HasValue;
        }
        if (failed)
        {
            ReportFailure(generation);
        }
        else
            if (!interrupted && _failure?.Status.Generation == generation)
            {
                // Reading twelve static pictures proves the pipe works, but
                // only motion can allow the supervisor to seek a new session.
                _failure = null;
            }
        return moved && !interrupted && !failed;
    }

    void ReportFailure(long generation, FailureKind kind = FailureKind.Read)
    {
        if (_failure is { } previous && previous.Status.Generation == generation && previous.Kind == kind)
        {
            return;
        }
        _failure = (kind, new WindowTargetSnapshot
        {
            Generation = generation,
            Phase = CapturePhase.Recovering,
            RecoveryWarningId = Guid.NewGuid(),
            Reason = kind == FailureKind.Engine ? EngineWarning : ReaderWarning
        });
    }

    // One 2-digit index, a signed-64-bit positive time, the fixed time
    // base and the line ending. Never read a whole unknown line first.
    static async Task<string> ReadTimestampAsync(TextReader input, char[] record)
    {
        for (int i = 0; i < record.Length; i++)
        {
            if (await input.ReadAsync(record.AsMemory(i, 1)).ConfigureAwait(false) == 0)
            {
                throw new IOException("Incomplete window acquisition timestamp.");
            }
            if (record[i] == '\n')
            {
                int length = i > 0 && record[i - 1] == '\r' ? i - 1 : i;
                return new string(record, 0, length);
            }
        }
        throw new IOException("Window acquisition timestamp is too long.");
    }

    internal static async Task<bool> ReadAsync(Stream output, WindowMotion motion, TextReader timestamps)
    {
        var line = new char[40];
        var frame = new byte[WindowMotion.FrameBytes];
        try
        {
            for (int i = 0; i < WindowMotion.MaximumFrames; i++)
            {
                await output.ReadExactlyAsync(frame).ConfigureAwait(false);
                string record = await ReadTimestampAsync(timestamps, line).ConfigureAwait(false);
                var fields = record.Split(' ');
                if (fields is not [var index, var pts, "1/10000000"] ||
                    index != i.ToString(CultureInfo.InvariantCulture) ||
                    !long.TryParse(pts, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks))
                {
                    throw new IOException("Missing or invalid window acquisition timestamp.");
                }
                if (motion.Observe(frame, Stopwatch.GetTimestamp(), TimeSpan.FromTicks(ticks)))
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

    static bool RequestStop(Process process)
    {
        bool sent = false;
        try
        {
            using var input = process.StandardInput;
            if (process.HasExited)
            {
                return false;
            }
            input.WriteLine("q");
            input.Flush();
            sent = true;
        }
        catch (IOException)
        {
            // The producer can close stdin before the process handle signals.
        }
        if (!process.WaitForExit(200))
        {
            process.Kill();
            return true;
        }
        return sent;
    }
}
