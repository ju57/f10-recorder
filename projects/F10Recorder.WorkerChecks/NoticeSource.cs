#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Forms = System.Windows.Forms;

namespace F10Recorder;

// A fullscreen request and an observed presentation mode are different evidence.
internal readonly record struct NoticeDisplay(string Mode, int Fps)
{
    internal bool Fullscreen => Mode == "fullscreen";
    internal bool Windowed => Mode == "windowed";
    // Creation can permit tearing even when no individual Present requests it.
    internal uint ChainFlags => Mode is "windowed" or "borderless" or "borderless-chain" ? 0x800u : 0u;
    internal uint PresentFlags => Mode is "windowed" or "borderless" ? 0x200u : 0u;

    internal static NoticeDisplay Parse(string mode, string fps)
    {
        if (mode is not ("windowed" or "borderless" or "borderless-chain" or "borderless-zero" or "fullscreen") ||
            !int.TryParse(fps, out int rate) || rate is < 30 or > 240)
        {
            throw new ArgumentException("Expected a supported notice display mode and 30–240 FPS.");
        }
        return new(mode, rate);
    }
}

internal static partial class PacingFixture
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);

    internal static bool StableFocus(bool armed, bool focused, long elapsed, ref long since)
    {
        if (!armed || !focused)
        {
            since = -1;
            return false;
        }
        if (since < 0)
        {
            since = elapsed;
        }
        return elapsed - since >= 100;
    }

    internal static int RunNoticeSource(string directory, NoticeDisplay display, bool manual)
    {
        if (Directory.Exists(directory))
        {
            return 2;
        }
        Directory.CreateDirectory(directory);
        using var log = new StreamWriter(new FileStream(Path.Combine(directory, "source.log"), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        void Note(string message) => log.WriteLine($"{Stopwatch.GetTimestamp()} {message}");
        try
        {
            Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
            var screen = Forms.Screen.PrimaryScreen?.Bounds ?? throw new InvalidOperationException("No primary display is available.");
            using var form = new Forms.Form
            {
                Text = "F10 notice check · Esc to stop",
                StartPosition = Forms.FormStartPosition.Manual,
                FormBorderStyle = display.Windowed ? Forms.FormBorderStyle.FixedSingle : Forms.FormBorderStyle.None,
                MaximizeBox = false,
                Bounds = screen
            };
            if (display.Windowed)
            {
                // Keep the monitor's notification corner over the source.
                form.Bounds = new System.Drawing.Rectangle(screen.Left + screen.Width / 4, screen.Top,
                    screen.Width * 3 / 4, screen.Height * 3 / 4);
            }
            bool stop = false, aborted = false, armed = !manual;
            const string prompt = "Click here to start the F10 test";
            if (manual)
            {
                form.Text = prompt;
                form.Paint += (_, e) =>
                {
                    if (!armed)
                    {
                        Forms.TextRenderer.DrawText(e.Graphics, prompt, form.Font, form.ClientRectangle,
                            form.ForeColor, Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.VerticalCenter);
                    }
                };
                form.MouseUp += (_, e) =>
                {
                    if (armed || e.Button != Forms.MouseButtons.Left || !form.ClientRectangle.Contains(e.Location) ||
                        GetForegroundWindow() != form.Handle)
                    {
                        return;
                    }
                    armed = true;
                    form.Text = "F10 notice check · Esc to stop";
                    Note("manual setup complete");
                };
            }
            form.FormClosing += (_, e) => { stop = true; e.Cancel = true; };
            form.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Forms.Keys.Escape)
                {
                    aborted = stop = true;
                }
            };
            form.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Forms.Keys.O)
                {
                    File.WriteAllText(Path.Combine(directory, "open.request"), "open");
                }
            };
            form.MouseDown += (_, e) =>
            {
                if (!armed)
                {
                    return;
                }
                var point = form.PointToScreen(e.Location);
                Note($"pointer-down screen={point} button={e.Button} x={point.X} y={point.Y}");
            };
            form.Activated += (_, _) => Note("activated");
            form.Deactivate += (_, _) => Note("deactivated");
            form.Resize += (_, _) => Note($"resize {form.WindowState} {form.ClientSize}");
            form.Show();
            if (!manual)
            {
                form.Activate();
            }
            // Window activation can arrive before the foreground handoff completes.
            // Pump only during setup. Never reactivate over another app or relax the
            // foreground checks during the observation.
            var hwnd = form.Handle;
            var startup = Stopwatch.StartNew();
            long focusedSince = -1;
            while (true)
            {
                Forms.Application.DoEvents();
                if (stop)
                {
                    throw new OperationCanceledException("Source closed during startup.");
                }
                long elapsed = startup.ElapsedMilliseconds;
                bool focused = GetForegroundWindow() == hwnd;
                if (elapsed >= (manual ? 8000 : 2000))
                {
                    throw new IOException($"Setup timed out. Armed={armed}, foreground={focused}, minimized={IsIconic(hwnd)}.");
                }
                if (StableFocus(armed, focused, elapsed, ref focusedSince))
                {
                    break;
                }
                Thread.Sleep(10);
            }
            var size = form.ClientSize;
            var origin = form.PointToScreen(System.Drawing.Point.Empty);
            form.LocationChanged += (_, _) => Note("source moved");
            Note($"foreground stable after {startup.ElapsedMilliseconds} ms, size={size}");
            if (size.Width < 832 || size.Height < 240)
            {
                throw new IOException($"Source too small for the counter: {size}.");
            }
            using (var gpu = new GpuPacingSource(hwnd, size.Width, size.Height, display.Fps, directory, display: display))
            {
                Note($"requested={display.Mode} fullscreen={gpu.IsFullscreen()} sync={gpu.SyncInterval} chainFlags={display.ChainFlags} flags={display.PresentFlags} refresh={gpu.RefreshRate}");
                var wait = CreateWaitableTimer(0, null, 2, 0x1F0003);
                if (wait == 0)
                {
                    throw new System.ComponentModel.Win32Exception();
                }
                try
                {
                    using var frames = new StreamWriter(Path.Combine(directory, "frames.csv"));
                    frames.WriteLine("frame,begin_qpc,end_qpc,foreground,minimized,fullscreen");
                    long interval = Stopwatch.Frequency / display.Fps, next = Stopwatch.GetTimestamp();
                    long deadline = next + 18 * Stopwatch.Frequency;
                    for (int id = 1; !stop && Stopwatch.GetTimestamp() < deadline; id++)
                    {
                        Forms.Application.DoEvents();
                        if (stop)
                        {
                            break;
                        }
                        long remaining = next - Stopwatch.GetTimestamp();
                        if (remaining > 0)
                        {
                            long due = -Math.Max(1, remaining * 10000000 / Stopwatch.Frequency);
                            if (!SetWaitableTimer(wait, ref due, 0, 0, 0, 0, 0) || WaitForSingleObject(wait, 1000) != 0)
                            {
                                throw new IOException("Frame clock stalled.");
                            }
                        }
                        long begin = Stopwatch.GetTimestamp();
                        bool foreground = GetForegroundWindow() == hwnd, minimized = IsIconic(hwnd), full = gpu.IsFullscreen();
                        if (minimized || full != display.Fullscreen || form.ClientSize != size || form.Handle != hwnd)
                        {
                            throw new IOException($"Source changed: foreground={foreground} minimized={minimized} fullscreen={full} size={form.ClientSize}");
                        }
                        gpu.Draw(id);
                        frames.WriteLine($"{id},{begin},{Stopwatch.GetTimestamp()},{foreground},{minimized},{full}");
                        if (id == 1)
                        {
                            if (!foreground)
                            {
                                throw new IOException("Source lost foreground before first frame.");
                            }
                            string ready = Path.Combine(directory, "ready.json");
                            File.WriteAllText(ready + ".tmp", JsonSerializer.Serialize(new
                            {
                                pid = Environment.ProcessId,
                                hwnd = hwnd.ToInt64(),
                                display.Mode,
                                display.Fps,
                                left = origin.X,
                                top = origin.Y,
                                width = size.Width,
                                height = size.Height,
                                frequency = Stopwatch.Frequency,
                                swap = gpu.PlaybackSwapAddress,
                                fullscreen = full,
                                chainFlags = display.ChainFlags,
                                flags = display.PresentFlags
                            }));
                            File.Move(ready + ".tmp", ready);
                        }
                        next += interval;
                        if (next < begin - interval)
                        {
                            next = begin + interval;
                        }
                    }
                }
                finally { CloseHandle(wait); }
            }
            Note("swap chain released");
            return stop && !aborted ? 0 : 1;
        }
        catch (Exception error) { Note(error.ToString()); return 1; }
    }
}
