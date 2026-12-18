#nullable enable
using System.Runtime.InteropServices;

namespace F10Recorder;

// The measured monitor recipe uses the primary output on adapter zero.
// A retry must not follow the primary designation to another monitor.
internal sealed class MonitorReplayBinding
{
    string? selected;

    // Keep Save on the frozen history until the new session can supply the
    // minimum replay interval. Never span sessions to meet that minimum.
    internal static ReplaySessionId SaveSource(ReplaySessionId? retained, ReplaySessionId current, double buffered)
        => retained.HasValue && !(buffered >= 1 - 1e-9) ? retained.Value : current;

    internal bool Accept(int expected, int actual, string? identity)
    {
        if (expected < 0 || expected != actual || string.IsNullOrWhiteSpace(identity))
            return false;
        selected ??= identity;
        return string.Equals(selected, identity, StringComparison.OrdinalIgnoreCase);
    }

    internal bool Matches(int output)
    {
        int index = Native.PrimaryOutputIndex(out string name);
        var device = new Native.DisplayDevice { Size = (uint)Marshal.SizeOf<Native.DisplayDevice>() };
        const uint interfaceName = 1;
        string? identity = null;
        for (uint i = 0; i < 32; i++)
        {
            if (!Native.EnumDisplayDevices(name, i, ref device, interfaceName))
                return Accept(output, index, identity);
            if ((device.Flags & 1) == 0)
                continue;
            if (identity != null || string.IsNullOrWhiteSpace(device.Identity))
                return false;
            identity = device.Identity;
        }
        return false;
    }
}
