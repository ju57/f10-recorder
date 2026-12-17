using System.Diagnostics;
using System.Runtime.InteropServices;

namespace F10Recorder;

// Test-only, GPU-rendered flip-model source. No capture or product code uses this.
internal sealed partial class GpuPacingSource : IDisposable
{
    IntPtr swap, swap2, device, context, context1, view, wait;
    internal ulong PlaybackSwapAddress => (ulong)swap.ToInt64();
    readonly ClearTarget clear;
    readonly ClearView clearRect;
    readonly Present present;
    readonly Statistics statistics;
    readonly StreamWriter trace;
    readonly CoverTransition cover;
    readonly int width, height;
    static readonly float[][] Colors = [[.03f, .08f, .25f, 1], [.25f, .03f, .08f, 1], [.03f, .25f, .08f, 1], [.25f, .16f, .03f, 1]];
    static readonly float[] White = [1, 1, 1, 1], Black = [0, 0, 0, 1], Gray = [.35f, .35f, .35f, 1];
    internal int RefreshRate { get; }
    internal uint SyncInterval { get; }
    internal bool HardwarePaced { get; }

    readonly NoticeDisplay? display;
    bool resetFullscreen;
    internal GpuPacingSource(IntPtr window, int width, int height, int rate, string directory, CoverTransition cover = null, NoticeDisplay? display = null)
    {
        this.cover = cover;
        this.display = display;
        this.width = width; this.height = height;
        IntPtr mode = Marshal.AllocHGlobal(220);
        try
        {
            for (int i = 0; i < 220; i++) Marshal.WriteByte(mode, i, 0);
            Marshal.WriteInt16(mode, 68, 220);
            if (!EnumDisplaySettings(null, -1, mode)) throw new System.ComponentModel.Win32Exception();
            RefreshRate = Marshal.ReadInt32(mode, 184);
        }
        finally { Marshal.FreeHGlobal(mode); }
        uint interval = (uint)Math.Clamp((int)Math.Round(RefreshRate / (double)rate), 1, 4);
        HardwarePaced = Math.Abs(RefreshRate - rate * interval) <= 2;
        SyncInterval = HardwarePaced ? interval : 1;
        if (display != null)
        {
            // Game-like submission. The fixture clock limits rate independently of v-sync.
            HardwarePaced = false;
            SyncInterval = 0;
        }
        trace = new StreamWriter(Path.Combine(directory, "dxgi-present.csv"));
        string timestamp = cover == null ? "present_return_qpc" : "statistics_observed_qpc";
        trace.WriteLine($"id,{timestamp},statistics_hr,present_count,present_refresh_count,sync_refresh_count,sync_qpc");
        try
        {
            var desc = new SwapDescription { Width = (uint)width, Height = (uint)height, RateDenominator = 1, Format = 28, SampleCount = 1, Usage = 0x20, BufferCount = 2, Window = window, Windowed = 1, Effect = 4, Flags = display?.ChainFlags ?? 64 };
            Marshal.ThrowExceptionForHR(CreateDeviceAndSwapChain(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, ref desc, out swap, out device, out _, out context));
            Guid iid;
            if (display == null)
            {
                iid = new("a8be2ac4-199f-4946-b331-79599fb98de7");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(swap, in iid, out swap2));
                Marshal.ThrowExceptionForHR(Method<SetLatency>(swap2, 31)(swap2, 1));
                wait = Method<GetWait>(swap2, 33)(swap2);
                if (wait == IntPtr.Zero) throw new IOException("Swap-chain frame-latency wait handle is unavailable.");
            }
            else
            {
                // Keep Alt+Enter from invalidating the requested arm or leaving a
                // nominally windowed chain in fullscreen during teardown.
                Guid factoryId = new("7b7166ec-21c7-44ae-b21a-c9ae321ae369");
                Marshal.ThrowExceptionForHR(Method<GetParent>(swap, 6)(swap, ref factoryId, out var factory));
                try { Marshal.ThrowExceptionForHR(Method<MakeWindowAssociation>(factory, 8)(factory, window, 1)); }
                finally { Marshal.Release(factory); }
            }
            if (display?.Fullscreen == true)
            {
                // D3D11 fullscreen cannot use the frame-latency waitable flag. Transition
                // before acquiring a back buffer, then resize as required by flip model.
                resetFullscreen = true;
                SetDisplayState(true);
                Marshal.ThrowExceptionForHR(Method<ResizeBuffers>(swap, 13)(swap, 0, (uint)width, (uint)height, 0, 0));
            }
            iid = new("bb2c6faa-b5fb-4082-8e6b-388b8cfa90e1");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(context, in iid, out context1));
            iid = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Marshal.ThrowExceptionForHR(Method<GetBuffer>(swap, 9)(swap, 0, ref iid, out var texture));
            try { Marshal.ThrowExceptionForHR(Method<CreateView>(device, 9)(device, texture, IntPtr.Zero, out view)); }
            finally { Marshal.Release(texture); }
            clear = Method<ClearTarget>(context, 50); clearRect = Method<ClearView>(context1, 132);
            present = Method<Present>(swap, 8); statistics = Method<Statistics>(swap, 16);
        }
        catch { Dispose(); throw; }
    }
    internal void Draw(long frame)
    {
        if (display == null && WaitForSingleObject(wait, 2000) != 0) throw new IOException("GPU source presentation did not advance.");
        // Keep the background steady during attended notice checks. The stripe and counter still move.
        clear(context, view, Colors[display == null ? (frame / 7) % Colors.Length : 0]);
        var stripe = new Rectangle { Left = (int)(frame * 11 % (width - 96)), Top = 0, Right = (int)(frame * 11 % (width - 96)) + 96, Bottom = height };
        clearRect(context1, view, Gray, ref stripe, 1);
        uint id = (uint)frame & 0xFFFFFF;
        uint checksum = ((id & 255) ^ ((id >> 8) & 255) ^ ((id >> 16) & 255) ^ 0xA7) & 255;
        uint word = id | checksum << 24;
        for (int bit = 0; bit < 32; bit++)
        {
            bool on = (word & 1u << bit) != 0;
            var cell = new Rectangle { Left = 32 + bit * 24, Top = 32, Right = 32 + (bit + 1) * 24, Bottom = 56 };
            clearRect(context1, view, on ? White : Black, ref cell, 1);
            cell.Top = 64; cell.Bottom = 88;
            clearRect(context1, view, on ? Black : White, ref cell, 1);
        }
        int result = present(swap, SyncInterval, display?.PresentFlags ?? 0);
        Marshal.ThrowExceptionForHR(result);
        if (display != null && result != 0) throw new IOException($"Present returned 0x{result:X8}.");
        long returned = System.Diagnostics.Stopwatch.GetTimestamp();
        int hr = statistics(swap, out var stats);
        trace.WriteLine($"{frame},{returned},{hr},{stats.PresentCount},{stats.PresentRefreshCount},{stats.SyncRefreshCount},{stats.SyncQpc}");
        if (frame % 120 == 0) trace.Flush();
    }
    // The marker is the only content on this dedicated surface. Never use
    // Present return time as the observed display timestamp.
    internal void PreparePlaybackCover(Action pump)
    {
        if (cover == null) throw new InvalidOperationException("Missing playback cover transition.");
        cover.Displayed = PresentPlaybackMarker(0, pump, cover, null);
        if (cover.Warmup != null) pump();
        long accepted = Stopwatch.GetTimestamp();
        cover.Warmup?.CheckTime(accepted);
        cover.Accepted = accepted;
    }
    void WaitForMarkerSlot()
    {
        if (WaitForSingleObject(wait, 100) != 0) throw new IOException("Marker swap chain stalled.");
    }

    uint LastPresentCount()
    {
        Marshal.ThrowExceptionForHR(Method<LastPresent>(swap, 17)(swap, out uint count));
        return count;
    }

    DisplaySample SampleDisplay()
    {
        int hr = statistics(swap, out var s);
        return new(hr, s.PresentCount, s.PresentRefreshCount, s.SyncRefreshCount, s.SyncQpc, Stopwatch.GetTimestamp());
    }

    internal long PresentPlaybackMarker(byte marker, PlaybackPresentation timing, PlaybackWait timer) =>
        PresentPlaybackMarker(marker, null, timing, timer);

    void SubmitMarker(byte marker, Action startupPump, PlaybackPresentation transition)
    {
        var warmup = (transition as CoverTransition)?.Warmup;
        if (warmup == null) WaitForMarkerSlot();
        else
        {
            warmup.Run(startupPump, WaitForMarkerSlot, shade => clear(context, view, [shade, shade, shade, 1]),
                () => present(swap, PlaybackWarmup.Interval, 0), LastPresentCount, SampleDisplay, Stopwatch.GetTimestamp);
            startupPump();
        }
        clear(context, view, Black);
        for (int i = 0; i < 5; ++i)
        {
            if ((marker & (16 >> i)) == 0) continue;
            var cell = new Rectangle { Left = 32 * i, Top = 0, Right = 32 * (i + 1), Bottom = 24 };
            clearRect(context1, view, White, ref cell, 1);
        }
        long start = Stopwatch.GetTimestamp();
        warmup?.CheckTime(start);
        transition.Submit = start;
        int result = present(swap, 1, 0);
        transition.PresentReturn = Stopwatch.GetTimestamp();
        transition.PresentResult = result;
        if (result != 0) throw new IOException("Marker presentation unavailable.");
        transition.Expected = LastPresentCount();
    }

    DisplaySample ReadMarker(byte marker, uint expected, bool log)
    {
        var s = SampleDisplay();
        if (log || s.Hr == 0 && s.Count == expected)
            trace.WriteLine($"{marker},{s.Observed},{s.Hr},{s.Count},{s.Displayed},{s.Sampled},{s.Sync}");
        return s;
    }

    // The take samples once per loop, without a synchronous compositor flush.
    uint? previousTimedCount;
    internal Func<long?> SubmitTimedMarker(byte marker, PlaybackPresentation timing)
    {
        SubmitMarker(marker, null, timing);
        if (timing.Expected != (previousTimedCount ?? cover.Expected) + 1)
            throw new IOException("Missing or repeated presentation identity.");
        previousTimedCount = timing.Expected;
        DisplaySample Read(int _) => ReadMarker(marker, timing.Expected.Value, timing.Polls.Queries <= 2);
        return () => PollMarker(marker, timing, Read);
    }

    internal static long? PollMarker(byte marker, PlaybackPresentation timing, Func<int, DisplaySample> read)
    {
        var s = timing.Polls.Query(read, 0);
        timing.FirstQuery ??= s.Observed;
        long start = timing.Submit.Value;
        uint expected = timing.Expected.Value;
        double ms = Stopwatch.GetElapsedTime(start, s.Observed).TotalMilliseconds;
        if (ms < 0 || ms >= PlaybackWait.DisplayDeadlineMs)
            throw new IOException($"Marker {marker} expected present {expected}, last count {s.Count}, " +
                $"refresh {s.Displayed}/{s.Sampled}, HRESULT 0x{s.Hr:X8} after {ms:F1} ms.");
        if (s.Hr != 0 || s.Count < expected) return null;
        return ConfirmMarker(timing, expected, start, s);
    }

    long PresentPlaybackMarker(byte marker, Action startupPump, PlaybackPresentation transition, PlaybackWait timer)
    {
        SubmitMarker(marker, startupPump, transition);
        long start = transition.Submit.Value;
        uint expected = transition.Expected.Value;
        DisplaySample Read(int flushes) => ReadMarker(marker, expected, startupPump != null || flushes < 2);
        void Pause()
        {
            if (startupPump != null) Thread.Sleep(1);
            else timer.PauseForDisplay(start);
        }
        return AwaitDisplay(marker, expected, start, Read, DwmFlush, startupPump, Pause, transition);
    }

    internal readonly record struct DisplaySample(int Hr, uint Count, uint Displayed, uint Sampled, long Sync, long Observed);

    // Only the initial cover precedes acquisition. A timed return to black
    // has the same deadline as a numbered cue. Never resubmit the frame.
    internal static long AwaitDisplay(byte marker, uint expected, long start, Func<int, DisplaySample> read,
        Func<int> flush, Action startupPump, Action pause, PlaybackPresentation timing = null)
    {
        bool startup = marker == 0 && startupPump != null;
        var warmup = startup ? (timing as CoverTransition)?.Warmup : null;
        warmup?.RequireCover(expected, start);
        var polls = startup ? null : timing?.Polls;
        const int startupFlushLimit = 60;
        const double startupDeadlineMs = 1000;
        double nextFlushMs = 0;
        int flushes = 0;
        while (true)
        {
            startupPump?.Invoke();
            var s = polls == null ? read(flushes) : polls.Query(read, flushes);
            if (timing != null) timing.FirstQuery ??= s.Observed;
            double ms = Stopwatch.GetElapsedTime(warmup?.Origin ?? start, s.Observed).TotalMilliseconds;
            if (ms < (startup ? startupDeadlineMs : PlaybackWait.DisplayDeadlineMs))
            {
                if (s.Hr == 0 && s.Count == expected)
                {
                    warmup?.RequireAdvance(s);
                    return ConfirmMarker(timing, expected, start, s);
                }
                // Fast refreshes can exhaust 60 flushes in a fraction of a
                // second. Pace extra startup flushes and keep polling even
                // after the last one. Only the observation deadline expires.
                if (flushes < 2 || (startup && flushes < startupFlushLimit && ms >= nextFlushMs))
                {
                    nextFlushMs = ms + startupDeadlineMs / startupFlushLimit;
                    if (polls == null) Marshal.ThrowExceptionForHR(flush());
                    else polls.Flush(flush);
                    flushes++;
                }
                else if (polls == null) pause();
                else polls.Pause(pause);
                continue;
            }
            throw new IOException($"Marker {marker} expected present {expected}, last count {s.Count}, " +
                $"refresh {s.Displayed}/{s.Sampled}, HRESULT 0x{s.Hr:X8} after {flushes} flushes and {ms:F1} ms.");
        }
    }

    static long ConfirmMarker(PlaybackPresentation timing, uint expected, long start, DisplaySample s)
    {
        long displayed = MarkerTimestamp(expected, s.Count, s.Displayed, s.Sampled, start, s.Sync, s.Observed);
        if (timing != null)
        {
            timing.Refresh = s.Displayed;
            timing.Displayed = displayed;
            timing.Matched = s.Observed;
        }
        return displayed;
    }

    [DllImport("dwmapi.dll")] static extern int DwmFlush();

    internal static long MarkerTimestamp(uint expected, uint actual, uint displayed, uint sampled,
        long submitted, long qpc, long observed)
    {
        if (expected == 0 || expected != actual || displayed == 0 || displayed != sampled
            || submitted <= 0 || qpc < submitted || qpc > observed)
            throw new IOException("DXGI statistics do not identify the displayed marker refresh.");
        return qpc;
    }

    internal bool IsFullscreen()
    {
        Marshal.ThrowExceptionForHR(Method<GetFullscreenState>(swap, 11)(swap, out int state, IntPtr.Zero));
        return state != 0;
    }

    void SetDisplayState(bool fullscreen)
    {
        int hr = Method<SetFullscreenState>(swap, 10)(swap, fullscreen ? 1 : 0, IntPtr.Zero);
        if (hr != 0 || IsFullscreen() != fullscreen)
            throw new IOException($"DXGI fullscreen={fullscreen} was not confirmed (0x{hr:X8}).");
    }

    public void Dispose()
    {
        try
        {
            if (resetFullscreen && swap != IntPtr.Zero) SetDisplayState(false);
        }
        finally
        {
            if (wait != IntPtr.Zero) { CloseHandle(wait); wait = IntPtr.Zero; }
            foreach (var value in new[] { view, context1, context, device, swap2, swap }) if (value != IntPtr.Zero) Marshal.Release(value);
            view = context1 = context = device = swap2 = swap = IntPtr.Zero;
            trace?.Dispose();
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetParent(IntPtr self, ref Guid iid, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MakeWindowAssociation(IntPtr self, IntPtr hwnd, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetFullscreenState(IntPtr self, int fullscreen, IntPtr target);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetFullscreenState(IntPtr self, out int fullscreen, IntPtr target);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ResizeBuffers(IntPtr self, uint count, uint width, uint height, uint format, uint flags);
    static T Method<T>(IntPtr self, int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size));
    [StructLayout(LayoutKind.Sequential)] struct SwapDescription
    {
        public uint Width, Height, RateNumerator, RateDenominator, Format, Scanline, Scaling, SampleCount, SampleQuality, Usage, BufferCount;
        public IntPtr Window; public uint Windowed, Effect, Flags;
    }
    [StructLayout(LayoutKind.Sequential)] struct Rectangle { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct FrameStatistics { public uint PresentCount, PresentRefreshCount, SyncRefreshCount; public long SyncQpc, SyncGpu; }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetBuffer(IntPtr self, uint index, ref Guid iid, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateView(IntPtr self, IntPtr texture, IntPtr desc, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void ClearTarget(IntPtr self, IntPtr view, float[] color);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void ClearView(IntPtr self, IntPtr view, float[] color, ref Rectangle rectangle, uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Present(IntPtr self, uint interval, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Statistics(IntPtr self, out FrameStatistics value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int LastPresent(IntPtr self, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetLatency(IntPtr self, uint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetWait(IntPtr self);
    [DllImport("d3d11.dll", EntryPoint = "D3D11CreateDeviceAndSwapChain")] static extern int CreateDeviceAndSwapChain(IntPtr adapter, uint driver, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, ref SwapDescription desc, out IntPtr swap, out IntPtr device, out uint level, out IntPtr context);
    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool EnumDisplaySettings(string name, int mode, IntPtr value);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
}
