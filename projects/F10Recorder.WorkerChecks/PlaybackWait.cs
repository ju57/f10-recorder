using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace F10Recorder;

// One private high-resolution timer per take. Keep normal polling away from
// transitions and avoid spinning or changing the system timer resolution.
internal sealed class PlaybackWait : IDisposable
{
    internal const int DisplayDeadlineMs = 100;
    const uint HighResolution = 2, SynchronizeAndModify = 0x00100002;
    readonly SafeWaitHandle _timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, HighResolution, SynchronizeAndModify);

    internal PlaybackWait()
    {
        if (_timer.IsInvalid)
        {
            var error = new Win32Exception();
            _timer.Dispose();
            throw error;
        }
    }

    // Ordinary 2 ms sleeps took up to 15.84 ms in the recorded trace.
    // Switch two such intervals early. Still service both audio ports
    // and UI on every step, even inside the final 32 ms.
    internal static long? TimerDelay(long remaining100ns) =>
        remaining100ns > 320000 ? null : Math.Clamp(remaining100ns, 0, 20000);

    // After both flushes, an ordinary 1 ms sleep can hide several refreshes.
    // Recheck the budget from submission just before arming the same timer.
    internal static long DisplayPollDelay(long elapsed100ns) =>
        Math.Clamp(DisplayDeadlineMs * TimeSpan.TicksPerMillisecond - elapsed100ns, 0, TimeSpan.TicksPerMillisecond);

    internal void PauseForDisplay(long submitted) =>
        Pause(DisplayPollDelay(Stopwatch.GetElapsedTime(submitted).Ticks));

    internal void Pause(long remaining100ns)
    {
        long? delay = TimerDelay(remaining100ns);
        if (delay == null) { Thread.Sleep(2); return; }
        if (delay == 0)
        {
            return;
        }
        long relative = -delay.Value;
        if (!SetWaitableTimerEx(_timer, ref relative, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0))
        {
            throw new Win32Exception();
        }
        uint result = WaitForSingleObject(_timer, 100);
        if (result == uint.MaxValue)
        {
            throw new Win32Exception();
        }
        if (result != 0)
        {
            throw new IOException("Playback timer did not signal within 100 ms.");
        }
    }

    public void Dispose() => _timer.Dispose();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetWaitableTimerEx(SafeWaitHandle timer, ref long due, int period, IntPtr callback,
        IntPtr argument, IntPtr wake, uint tolerance);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
}
