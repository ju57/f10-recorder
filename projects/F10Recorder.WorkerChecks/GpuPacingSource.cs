using System.Diagnostics;
using System.Runtime.InteropServices;

namespace F10Recorder;

// Test-only, GPU-rendered flip-model source. No capture or product code uses this.
internal sealed partial class GpuPacingSource : IDisposable
{
    IntPtr _swap, _swap2, _device, _context, _context1, _view, _wait;
    internal ulong PlaybackSwapAddress => (ulong)_swap.ToInt64();
    readonly ClearTarget _clear;
    readonly ClearView _clearRect;
    readonly Present _present;
    readonly Statistics _statistics;
    readonly StreamWriter _trace;
    readonly CoverTransition _cover;
    readonly int _width, _height;
    static readonly float[][] s_colors = [[.03f, .08f, .25f, 1], [.25f, .03f, .08f, 1], [.03f, .25f, .08f, 1], [.25f, .16f, .03f, 1]];
    static readonly float[] s_white = [1, 1, 1, 1], s_black = [0, 0, 0, 1], s_gray = [.35f, .35f, .35f, 1];
    internal int RefreshRate { get; }
    internal uint SyncInterval { get; }
    internal bool HardwarePaced { get; }

    readonly NoticeDisplay? _display;
    bool _resetFullscreen;
    internal GpuPacingSource(IntPtr window, int width, int height, int rate, string directory, CoverTransition cover = null, NoticeDisplay? display = null)
    {
        this._cover = cover;
        this._display = display;
        this._width = width; this._height = height;
        IntPtr mode = Marshal.AllocHGlobal(220);
        try
        {
            for (int i = 0; i < 220; i++)
            {
                Marshal.WriteByte(mode, i, 0);
            }
            Marshal.WriteInt16(mode, 68, 220);
            if (!EnumDisplaySettings(null, -1, mode))
            {
                throw new System.ComponentModel.Win32Exception();
            }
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
        _trace = new StreamWriter(Path.Combine(directory, "dxgi-present.csv"));
        string timestamp = cover == null ? "present_return_qpc" : "statistics_observed_qpc";
        _trace.WriteLine($"id,{timestamp},statistics_hr,present_count,present_refresh_count,sync_refresh_count,sync_qpc");
        try
        {
            var desc = new SwapDescription { Width = (uint)width, Height = (uint)height, RateDenominator = 1, Format = 28, SampleCount = 1, Usage = 0x20, BufferCount = 2, Window = window, Windowed = 1, Effect = 4, Flags = display?.ChainFlags ?? 64 };
            Marshal.ThrowExceptionForHR(CreateDeviceAndSwapChain(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, ref desc, out _swap, out _device, out _, out _context));
            Guid iid;
            if (display == null)
            {
                iid = new("a8be2ac4-199f-4946-b331-79599fb98de7");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(_swap, in iid, out _swap2));
                Marshal.ThrowExceptionForHR(Method<SetLatency>(_swap2, 31)(_swap2, 1));
                _wait = Method<GetWait>(_swap2, 33)(_swap2);
                if (_wait == IntPtr.Zero)
                {
                    throw new IOException("Swap-chain frame-latency wait handle is unavailable.");
                }
            }
            else
            {
                // Keep Alt+Enter from invalidating the requested arm or leaving a
                // nominally windowed chain in fullscreen during teardown.
                Guid factoryId = new("7b7166ec-21c7-44ae-b21a-c9ae321ae369");
                Marshal.ThrowExceptionForHR(Method<GetParent>(_swap, 6)(_swap, ref factoryId, out var factory));
                try { Marshal.ThrowExceptionForHR(Method<MakeWindowAssociation>(factory, 8)(factory, window, 1)); }
                finally { Marshal.Release(factory); }
            }
            if (display?.Fullscreen == true)
            {
                // D3D11 fullscreen cannot use the frame-latency waitable flag. Transition
                // before acquiring a back buffer, then resize as required by flip model.
                _resetFullscreen = true;
                SetDisplayState(true);
                Marshal.ThrowExceptionForHR(Method<ResizeBuffers>(_swap, 13)(_swap, 0, (uint)width, (uint)height, 0, 0));
            }
            iid = new("bb2c6faa-b5fb-4082-8e6b-388b8cfa90e1");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(_context, in iid, out _context1));
            iid = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Marshal.ThrowExceptionForHR(Method<GetBuffer>(_swap, 9)(_swap, 0, ref iid, out var texture));
            try { Marshal.ThrowExceptionForHR(Method<CreateView>(_device, 9)(_device, texture, IntPtr.Zero, out _view)); }
            finally { Marshal.Release(texture); }
            _clear = Method<ClearTarget>(_context, 50); _clearRect = Method<ClearView>(_context1, 132);
            _present = Method<Present>(_swap, 8); _statistics = Method<Statistics>(_swap, 16);
        }
        catch { Dispose(); throw; }
    }
    internal void Draw(long frame)
    {
        if (_display == null && WaitForSingleObject(_wait, 2000) != 0)
        {
            throw new IOException("GPU source presentation did not advance.");
        }
        // Keep the background steady during attended notice checks. The stripe and counter still move.
        _clear(_context, _view, s_colors[_display == null ? (frame / 7) % s_colors.Length : 0]);
        var stripe = new Rectangle { Left = (int)(frame * 11 % (_width - 96)), Top = 0, Right = (int)(frame * 11 % (_width - 96)) + 96, Bottom = _height };
        _clearRect(_context1, _view, s_gray, ref stripe, 1);
        uint id = (uint)frame & 0xFFFFFF;
        uint checksum = ((id & 255) ^ ((id >> 8) & 255) ^ ((id >> 16) & 255) ^ 0xA7) & 255;
        uint word = id | checksum << 24;
        for (int bit = 0; bit < 32; bit++)
        {
            bool on = (word & 1u << bit) != 0;
            var cell = new Rectangle { Left = 32 + bit * 24, Top = 32, Right = 32 + (bit + 1) * 24, Bottom = 56 };
            _clearRect(_context1, _view, on ? s_white : s_black, ref cell, 1);
            cell.Top = 64; cell.Bottom = 88;
            _clearRect(_context1, _view, on ? s_black : s_white, ref cell, 1);
        }
        int result = _present(_swap, SyncInterval, _display?.PresentFlags ?? 0);
        Marshal.ThrowExceptionForHR(result);
        if (_display != null && result != 0)
        {
            throw new IOException($"Present returned 0x{result:X8}.");
        }
        long returned = System.Diagnostics.Stopwatch.GetTimestamp();
        int hr = _statistics(_swap, out var stats);
        _trace.WriteLine($"{frame},{returned},{hr},{stats.PresentCount},{stats.PresentRefreshCount},{stats.SyncRefreshCount},{stats.SyncQpc}");
        if (frame % 120 == 0)
        {
            _trace.Flush();
        }
    }
    // The marker is the only content on this dedicated surface. Never use
    // Present return time as the observed display timestamp.
    internal void PreparePlaybackCover(Action pump)
    {
        if (_cover == null)
        {
            throw new InvalidOperationException("Missing playback cover transition.");
        }
        _cover.Displayed = PresentPlaybackMarker(0, pump, _cover, null);
        if (_cover.Warmup != null)
        {
            pump();
        }
        long accepted = Stopwatch.GetTimestamp();
        _cover.Warmup?.CheckTime(accepted);
        _cover.Accepted = accepted;
    }
    void WaitForMarkerSlot()
    {
        if (WaitForSingleObject(_wait, 100) != 0)
        {
            throw new IOException("Marker swap chain stalled.");
        }
    }

    uint LastPresentCount()
    {
        Marshal.ThrowExceptionForHR(Method<LastPresent>(_swap, 17)(_swap, out uint count));
        return count;
    }

    DisplaySample SampleDisplay()
    {
        int hr = _statistics(_swap, out var s);
        return new(hr, s.PresentCount, s.PresentRefreshCount, s.SyncRefreshCount, s.SyncQpc, Stopwatch.GetTimestamp());
    }

    internal long PresentPlaybackMarker(byte marker, PlaybackPresentation timing, PlaybackWait timer) =>
        PresentPlaybackMarker(marker, null, timing, timer);

    void SubmitMarker(byte marker, Action startupPump, PlaybackPresentation transition)
    {
        var warmup = (transition as CoverTransition)?.Warmup;
        if (warmup == null)
        {
            WaitForMarkerSlot();
        }
        else
        {
            warmup.Run(startupPump, WaitForMarkerSlot, shade => _clear(_context, _view, [shade, shade, shade, 1]),
                () => _present(_swap, PlaybackWarmup.Interval, 0), LastPresentCount, SampleDisplay, Stopwatch.GetTimestamp);
            startupPump();
        }
        _clear(_context, _view, s_black);
        for (int i = 0; i < 5; ++i)
        {
            if ((marker & (16 >> i)) == 0)
            {
                continue;
            }
            var cell = new Rectangle { Left = 32 * i, Top = 0, Right = 32 * (i + 1), Bottom = 24 };
            _clearRect(_context1, _view, s_white, ref cell, 1);
        }
        long start = Stopwatch.GetTimestamp();
        warmup?.CheckTime(start);
        transition.Submit = start;
        int result = _present(_swap, 1, 0);
        transition.PresentReturn = Stopwatch.GetTimestamp();
        transition.PresentResult = result;
        if (result != 0)
        {
            throw new IOException("Marker presentation unavailable.");
        }
        transition.Expected = LastPresentCount();
    }

    DisplaySample ReadMarker(byte marker, uint expected, bool log)
    {
        var s = SampleDisplay();
        if (log || s.Hr == 0 && s.Count == expected)
        {
            _trace.WriteLine($"{marker},{s.Observed},{s.Hr},{s.Count},{s.Displayed},{s.Sampled},{s.Sync}");
        }
        return s;
    }

    // The take samples once per loop, without a synchronous compositor flush.
    uint? _previousTimedCount;
    internal Func<long?> SubmitTimedMarker(byte marker, PlaybackPresentation timing)
    {
        SubmitMarker(marker, null, timing);
        if (timing.Expected != (_previousTimedCount ?? _cover.Expected) + 1)
        {
            throw new IOException("Missing or repeated presentation identity.");
        }
        _previousTimedCount = timing.Expected;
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
        {
            throw new IOException($"Marker {marker} expected present {expected}, last count {s.Count}, " +
                $"refresh {s.Displayed}/{s.Sampled}, HRESULT 0x{s.Hr:X8} after {ms:F1} ms.");
        }
        if (s.Hr != 0 || s.Count < expected)
        {
            return null;
        }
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
            if (startupPump != null)
            {
                Thread.Sleep(1);
            }
            else
            {
                timer.PauseForDisplay(start);
            }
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
            if (timing != null)
            {
                timing.FirstQuery ??= s.Observed;
            }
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
                    if (polls == null)
                    {
                        Marshal.ThrowExceptionForHR(flush());
                    }
                    else
                    {
                        polls.Flush(flush);
                    }
                    flushes++;
                }
                else if (polls == null)
                {
                    pause();
                }
                else
                {
                    polls.Pause(pause);
                }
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
        {
            throw new IOException("DXGI statistics do not identify the displayed marker refresh.");
        }
        return qpc;
    }

    internal bool IsFullscreen()
    {
        Marshal.ThrowExceptionForHR(Method<GetFullscreenState>(_swap, 11)(_swap, out int state, IntPtr.Zero));
        return state != 0;
    }

    void SetDisplayState(bool fullscreen)
    {
        int hr = Method<SetFullscreenState>(_swap, 10)(_swap, fullscreen ? 1 : 0, IntPtr.Zero);
        if (hr != 0 || IsFullscreen() != fullscreen)
        {
            throw new IOException($"DXGI fullscreen={fullscreen} was not confirmed (0x{hr:X8}).");
        }
    }

    public void Dispose()
    {
        try
        {
            if (_resetFullscreen && _swap != IntPtr.Zero)
            {
                SetDisplayState(false);
            }
        }
        finally
        {
            if (_wait != IntPtr.Zero) { CloseHandle(_wait); _wait = IntPtr.Zero; }
            foreach (var value in new[] { _view, _context1, _context, _device, _swap2, _swap })
            {
                if (value != IntPtr.Zero)
                {
                    Marshal.Release(value);
                }
            }
            _view = _context1 = _context = _device = _swap2 = _swap = IntPtr.Zero;
            _trace?.Dispose();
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
