using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace F10Recorder;

internal static partial class PacingFixture
{
    internal static void Run(string data, int fps, string mode)
    {
        Forms.Application.EnableVisualStyles();
        uint previous = SetThreadExecutionState(0x80000003);
        if (previous == 0)
        {
            throw new System.ComponentModel.Win32Exception();
        }
        try
        {
            using var window = new Pattern(data, fps, mode);
            if (mode != "legacy")
            {
                window.RunPaced();
            }
            else
            {
                Forms.Application.Run(window);
            }
        }
        finally { SetThreadExecutionState(previous); }
    }
    sealed class Pattern : Forms.Form
    {
        readonly string _data;
        readonly int _fps;
        readonly bool _paced;
        readonly Forms.Timer _timer;
        readonly StreamWriter _trace;
        readonly Drawing.Font _font = new("Segoe UI", 24);
        readonly Drawing.Brush[] _colors = [Drawing.Brushes.DarkBlue, Drawing.Brushes.DarkRed, Drawing.Brushes.DarkGreen, Drawing.Brushes.DarkGoldenrod];
        long _frame, _next;
        bool _periodSet;
        GpuPacingSource _gpu;
        readonly bool _frozen;
        internal Pattern(string directory, int rate, string mode)
        {
            _data = directory; _fps = rate; _paced = mode != "legacy";
            _frozen = mode == "dxgi-static";
            Directory.CreateDirectory(_data);
            _trace = new StreamWriter(Path.Combine(_data, "render.csv")); _trace.WriteLine("id,render_begin_qpc,commit_return_qpc");
            Text = "F10 frame pacing controlled source"; FormBorderStyle = Forms.FormBorderStyle.None;
            StartPosition = Forms.FormStartPosition.Manual; Bounds = Forms.Screen.PrimaryScreen.Bounds; TopMost = true; DoubleBuffered = true;
            KeyPreview = true;
            KeyDown += (_, e) =>
            {
                if (e.KeyCode == Forms.Keys.Escape)
                {
                    Close();
                }
            };
            if (_paced)
            {
                _periodSet = TimeBeginPeriod(1) == 0;
                if (!_periodSet)
                {
                    throw new IOException("Fixture timer-resolution request failed.");
                }
            }
            _timer = new Forms.Timer { Interval = 16 };
            _timer.Tick += (_, _) => Pulse(Stopwatch.GetTimestamp());
            Shown += (_, _) =>
            {
                if (mode.StartsWith("dxgi"))
                {
                    _gpu = new GpuPacingSource(Handle, ClientSize.Width, ClientSize.Height, _fps, _data);
                }
                _next = Stopwatch.GetTimestamp();
                if (!_paced)
                {
                    _timer.Start();
                }
                File.WriteAllText(Path.Combine(_data, "pacing-ready.json"), JsonSerializer.Serialize(new { width = Bounds.Width, height = Bounds.Height, pid = Environment.ProcessId, fps = _fps, mode, qpc_frequency = Stopwatch.Frequency, timer_resolution_requested = _periodSet, display_refresh_hz = _gpu?.RefreshRate, present_sync_interval = _gpu?.SyncInterval, scheduler = _gpu?.HardwarePaced == true ? "DXGI frame-latency wait handle and hardware presentation interval" : _paced ? "high-resolution waitable timer and QPC deadlines" : "WinForms 16ms timer" }));
            };
        }
        void Pulse(long begin)
        {
            _frame++;
            if (_gpu != null)
            {
                _gpu.Draw(_frame);
            }
            else
            {
                Refresh();
                int result = DwmFlush();
                if (result != 0)
                {
                    throw new IOException("Compositor flush failed: " + result);
                }
            }
            _trace.WriteLine($"{_frame},{begin},{Stopwatch.GetTimestamp()}");
            if (_frame % _fps == 0)
            {
                _trace.Flush();
            }
        }
        internal void RunPaced()
        {
            IntPtr wait = CreateWaitableTimer(IntPtr.Zero, null, 2, 0x1F0003);
            if (wait == IntPtr.Zero)
            {
                throw new System.ComponentModel.Win32Exception();
            }
            try
            {
                Show(); Activate();
                long interval = Stopwatch.Frequency / _fps;
                while (!IsDisposed && Visible)
                {
                    Forms.Application.DoEvents();
                    if (IsDisposed || !Visible)
                    {
                        break;
                    }
                    if (_frozen && _frame >= _fps)
                    {
                        Thread.Sleep(10);
                        continue;
                    }
                    long remaining = _next - Stopwatch.GetTimestamp();
                    if (remaining > 0 && _gpu?.HardwarePaced != true)
                    {
                        long due = -Math.Max(1, remaining * 10000000 / Stopwatch.Frequency);
                        if (!SetWaitableTimer(wait, ref due, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0) || WaitForSingleObject(wait, 1000) != 0)
                        {
                            throw new System.ComponentModel.Win32Exception();
                        }
                    }
                    Pulse(Stopwatch.GetTimestamp()); _next += interval;
                    if (_next < Stopwatch.GetTimestamp() - interval)
                    {
                        _next = Stopwatch.GetTimestamp() + interval;
                    }
                }
            }
            finally { CloseHandle(wait); }
        }
        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            if (_gpu != null)
            {
                return;
            }
            base.OnPaint(e);
            // Full-screen spatial motion plus a loss-resistant 24-bit frame ID,
            // checksum byte and inverted second barcode row.
            for (int y = 0; y < ClientSize.Height; y += 64)
            {
                for (int x = -64; x < ClientSize.Width; x += 64)
                {
                    e.Graphics.FillRectangle(_colors[((x + 64) / 64 + y / 64 + _frame / 7) % _colors.Length], x + (int)(_frame * 11 % 64), y, 64, 64);
                }
            }
            uint id = (uint)_frame & 0xFFFFFF;
            uint checksum = ((id & 255) ^ ((id >> 8) & 255) ^ ((id >> 16) & 255) ^ 0xA7) & 255;
            uint word = id | (checksum << 24);
            for (int bit = 0; bit < 32; bit++)
            {
                bool on = (word & (1u << bit)) != 0;
                e.Graphics.FillRectangle(on ? Drawing.Brushes.White : Drawing.Brushes.Black, 32 + bit * 24, 32, 24, 24);
                e.Graphics.FillRectangle(on ? Drawing.Brushes.Black : Drawing.Brushes.White, 32 + bit * 24, 64, 24, 24);
            }
            e.Graphics.FillRectangle(Drawing.Brushes.Black, 24, 112, 1000, 96);
            e.Graphics.DrawString($"Controlled frame source · {_fps} FPS · frame {_frame}", _font, Drawing.Brushes.White, 32, 128);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _gpu?.Dispose(); _timer?.Dispose(); _trace?.Dispose(); _font?.Dispose();
                if (_periodSet)
                {
                    TimeEndPeriod(1);
                    _periodSet = false;
                }
            }
            base.Dispose(disposing);
        }
    }
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")] static extern uint TimeBeginPeriod(uint period);
    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")] static extern uint TimeEndPeriod(uint period);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)] static extern IntPtr CreateWaitableTimer(IntPtr attributes, string name, uint flags, uint access);
    [DllImport("kernel32.dll", EntryPoint = "SetWaitableTimerEx", SetLastError = true)] static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr callback, IntPtr argument, IntPtr wake, uint tolerance);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint SetThreadExecutionState(uint flags);
}
