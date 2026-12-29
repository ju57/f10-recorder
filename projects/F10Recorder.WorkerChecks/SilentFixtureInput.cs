#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace F10Recorder;

// One controller owns one fixture at a time. Observe input categories only.
// Never read keyboard payloads or retain pointer coordinates.
internal sealed class SilentFixtureInput : IDisposable
{
    // RAWMOUSE.usButtonFlags also carries RI_MOUSE_WHEEL and RI_MOUSE_HWHEEL.
    const ushort WheelFlags = 0x0400 | 0x0800;

    readonly Thread _thread;
    volatile bool _stopping;
    volatile string? _failure;
    bool _removalFailed;
    long _heartbeat;

    internal SilentFixtureInput()
    {
        _thread = new Thread(Observe) { IsBackground = true, Name = "Silent fixture activity" };
        _thread.Start();
    }

    internal static string? Interruption(uint device, ushort mouseButtons) => device switch
    {
        0 when (mouseButtons & ~WheelFlags) == 0 => null,
        0 => "Mouse button or unknown mouse flags interrupted automatic recording.",
        1 => "Keyboard activity interrupted automatic recording.",
        _ => "Unknown input device during automatic recording."
    };

    internal void WaitBeforeLaunch(Action check)
    {
        var clock = Stopwatch.StartNew();
        while (Interlocked.Read(ref _heartbeat) == 0)
        {
            check();
            if (_failure != null || clock.Elapsed.TotalSeconds >= 3)
            {
                throw new IOException(_failure ?? "Input observer did not start.");
            }
            Thread.Sleep(20);
        }
        var previous = Foreground();
        clock.Restart();
        do
        {
            check();
            Check();
            if (Foreground() != previous)
            {
                throw new IOException("Foreground changed before automatic fixture launch.");
            }
            Thread.Sleep(50);
        } while (clock.Elapsed.TotalSeconds < 5);
        check();
        Check();
        if (Foreground() != previous)
        {
            throw new IOException("Foreground changed at automatic fixture launch.");
        }
    }

    internal void Check()
    {
        if (_failure != null)
        {
            throw new IOException(_failure);
        }
        if (!_thread.IsAlive || Stopwatch.GetElapsedTime(Interlocked.Read(ref _heartbeat)).TotalSeconds > 1)
        {
            throw new IOException("Input observer unavailable.");
        }
    }

    static (nint Window, uint Owner) Foreground()
    {
        nint window = GetForegroundWindow();
        Native.GetWindowThreadProcessId(window, out uint owner);
        if (window == 0 || owner == 0 || !Native.IsWindowVisible(window))
        {
            throw new IOException("Cannot verify foreground before automatic fixture launch.");
        }
        RequireReleased(GetAsyncKeyState);
        return (window, owner);
    }

    // The controller thread has no UI queue. Check current down-state even
    // when the press predates registration. Never query text keys.
    internal static void RequireReleased(Func<Forms.Keys, short> state)
    {
        ReadOnlySpan<Forms.Keys> controls = [
            Forms.Keys.LButton, Forms.Keys.RButton, Forms.Keys.MButton, Forms.Keys.XButton1, Forms.Keys.XButton2,
            Forms.Keys.ShiftKey, Forms.Keys.ControlKey, Forms.Keys.Menu, Forms.Keys.LWin, Forms.Keys.RWin
        ];
        foreach (var control in controls)
        {
            if (state(control) < 0)
            {
                throw new IOException("Mouse button or modifier held before automatic fixture launch.");
            }
        }
    }

    void Observe()
    {
        try
        {
            using var sink = new ActivityWindow(this);
            using var timer = new Forms.Timer { Interval = 50 };
            timer.Tick += (_, _) =>
            {
                Interlocked.Exchange(ref _heartbeat, Stopwatch.GetTimestamp());
                if (_stopping || _failure != null)
                {
                    Forms.Application.ExitThread();
                }
            };
            timer.Start();
            Forms.Application.Run();
        }
        catch (Exception error)
        {
            _failure = "Input observer failed: " + error.GetType().Name;
        }
    }

    internal void Finish()
    {
        Check();
        Dispose();
        if (_failure != null)
        {
            throw new IOException(_failure);
        }
    }

    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }
        _stopping = true;
        if (!_thread.Join(2000))
        {
            throw new IOException("Input observer shutdown unconfirmed.");
        }
        if (_removalFailed)
        {
            throw new IOException("Input observer deregistration failed.");
        }
    }

    sealed class ActivityWindow : Forms.NativeWindow, IDisposable
    {
        readonly SilentFixtureInput _owner;
        const int Input = 0x00ff;
        const uint HeaderOnly = 0x10000005, FullInput = 0x10000003;
        static readonly uint s_headerBytes = (uint)(8 + 2 * IntPtr.Size);

        internal ActivityWindow(SilentFixtureInput owner)
        {
            _owner = owner;
            CreateHandle(new Forms.CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
            if (!Register(0x100, Handle)) // RIDEV_INPUTSINK
            {
                DestroyHandle();
                throw new IOException("Cannot observe mouse and keyboard activity.");
            }
        }

        static bool Register(uint flags, nint target)
        {
            Device[] devices = [new(2, flags, target), new(6, flags, target)];
            return RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<Device>());
        }

        protected override void WndProc(ref Forms.Message message)
        {
            if (message.Msg == Input && _owner._failure == null)
            {
                _owner._failure = ReadActivity(message.LParam);
            }
            base.WndProc(ref message);
        }

        static string? ReadActivity(nint handle)
        {
            uint size = s_headerBytes;
            if (GetRawInputData(handle, HeaderOnly, out var data, ref size, s_headerBytes) != s_headerBytes)
            {
                return "Cannot identify raw input.";
            }
            if (data.Type != 0)
            {
                return Interruption(data.Type, 0);
            }
            size = (uint)Marshal.SizeOf<Packet>();
            if (GetRawInputData(handle, FullInput, out data, ref size, s_headerBytes) != s_headerBytes + 24 || data.Type != 0)
            {
                return "Cannot classify mouse activity.";
            }
            return Interruption(data.Type, data.Buttons);
        }

        public void Dispose()
        {
            bool removed = Register(1, 0); // RIDEV_REMOVE
            DestroyHandle();
            if (!removed)
            {
                _owner._removalFailed = true;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        readonly struct Device(ushort usage, uint flags, nint target)
        {
            readonly ushort _page = 1;
            readonly ushort _usage = usage;
            readonly uint _flags = flags;
            readonly nint _target = target;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Packet
        {
            public uint Type;
            public uint Size;
            public nint Device, Parameter;
            public uint MouseFlagsAndPadding;
            public ushort Buttons, Data;
            public uint RawButtons;
            public int X, Y;
            public uint Extra;
        }

        [DllImport("user32.dll")]
        static extern bool RegisterRawInputDevices(Device[] devices, uint count, uint size);

        [DllImport("user32.dll")]
        static extern uint GetRawInputData(nint handle, uint command, out Packet packet, ref uint size, uint header);
    }

    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(Forms.Keys control);
}
