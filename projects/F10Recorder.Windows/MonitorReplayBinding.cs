#nullable enable
using System.Runtime.InteropServices;

namespace F10Recorder;

// The measured monitor recipe uses the primary output on adapter zero.
// A retry must not follow the primary designation to another monitor.
internal sealed class MonitorReplayBinding
{
    string? _selected;
    nint _monitor;

    internal Native.DesktopRectangle? NotificationDisplay => Native.MonitorBounds(Volatile.Read(ref _monitor));

    // Engine replacement preserves the applied primary selection. Switching
    // away and explicitly selecting the primary again starts a new binding.
    internal static MonitorReplayBinding? ForSelection(Settings settings, MonitorReplayBinding? current) =>
        settings.CaptureMode == "monitor" && settings.DisplayIndex < 0 ? current ?? new MonitorReplayBinding() : null;

    internal bool Accept(int expected, int actual, string? identity)
    {
        if (expected < 0 || expected != actual || string.IsNullOrWhiteSpace(identity))
        {
            return false;
        }
        _selected ??= identity;
        return string.Equals(_selected, identity, StringComparison.OrdinalIgnoreCase);
    }

    internal bool Matches(int output)
    {
        int index = Native.PrimaryOutputIndex(out string name, out nint monitor);
        var device = new Native.DisplayDevice { Size = (uint)Marshal.SizeOf<Native.DisplayDevice>() };
        const uint InterfaceName = 1;
        string? identity = null;
        for (uint i = 0; i < 32; i++)
        {
            if (!Native.EnumDisplayDevices(name, i, ref device, InterfaceName))
            {
                if (!Accept(output, index, identity))
                {
                    return false;
                }
                Volatile.Write(ref _monitor, monitor);
                return true;
            }
            if ((device.Flags & 1) == 0)
            {
                continue;
            }
            if (identity != null || string.IsNullOrWhiteSpace(device.Identity))
            {
                return false;
            }
            identity = device.Identity;
        }
        return false;
    }
}
