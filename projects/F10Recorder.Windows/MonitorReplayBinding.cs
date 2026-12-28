#nullable enable
using System.Runtime.InteropServices;

namespace F10Recorder;

internal readonly record struct PrimaryMonitor(int Output, nint Handle, string? Identity);
internal readonly record struct MonitorScreenshot(int Output, Func<bool> StillSelected);

// The measured monitor recipe uses the primary output on adapter zero.
// A retry must not follow the primary designation to another monitor.
internal sealed class MonitorReplayBinding
{
    string? _selected;
    nint _monitor;

    internal string? NotificationDisplayName => Native.MonitorName(Volatile.Read(ref _monitor));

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
        var selected = Interlocked.CompareExchange(ref _selected, identity, null);
        return selected == null || string.Equals(selected, identity, StringComparison.OrdinalIgnoreCase);
    }

    internal bool Matches(int output)
    {
        var primary = ReadPrimary();
        if (!Accept(output, primary.Output, primary.Identity))
        {
            return false;
        }
        Volatile.Write(ref _monitor, primary.Handle);
        return true;
    }

    internal MonitorScreenshot PrepareScreenshot(Func<PrimaryMonitor>? readPrimary = null)
    {
        readPrimary ??= ReadPrimary;
        var requested = readPrimary();
        // A paused profile may have no producer yet. Pin this request without
        // letting a screenshot select or replace the replay's monitor.
        bool IsSelected(PrimaryMonitor current)
        {
            string? selected = Volatile.Read(ref _selected);
            return requested.Output >= 0 && current.Output == requested.Output &&
                requested.Handle != 0 && current.Handle == requested.Handle &&
                !string.IsNullOrWhiteSpace(requested.Identity) &&
                string.Equals(requested.Identity, current.Identity, StringComparison.OrdinalIgnoreCase) &&
                (selected == null || string.Equals(selected, current.Identity, StringComparison.OrdinalIgnoreCase));
        }
        if (!IsSelected(requested))
        {
            throw new IOException("The selected display is unavailable. No screenshot was saved.");
        }
        return new MonitorScreenshot(requested.Output, () => IsSelected(readPrimary()));
    }

    static PrimaryMonitor ReadPrimary()
    {
        int index = Native.PrimaryOutputIndex(out string name, out nint monitor);
        var device = new Native.DisplayDevice { Size = (uint)Marshal.SizeOf<Native.DisplayDevice>() };
        const uint InterfaceName = 1;
        string? identity = null;
        for (uint i = 0; i < 32; i++)
        {
            if (!Native.EnumDisplayDevices(name, i, ref device, InterfaceName))
            {
                return new PrimaryMonitor(index, monitor, identity);
            }
            if ((device.Flags & 1) == 0)
            {
                continue;
            }
            if (identity != null || string.IsNullOrWhiteSpace(device.Identity))
            {
                return default;
            }
            identity = device.Identity;
        }
        return default;
    }
}

// Explicit output indices are independent of primary replay admission.
// The display change event can arrive before DXGI enumerates the new output.
internal sealed class IndexedNotificationDisplay(Func<int, nint> resolve)
{
    nint _monitor;
    int _index;
    long _retryAtTickMs;

    internal void Invalidate()
    {
        _monitor = 0;
        _retryAtTickMs = 0;
    }

    internal string? Read(int index, long nowTickMs)
    {
        if (index != _index)
        {
            Invalidate();
            _index = index;
        }
        string? name = Native.MonitorName(_monitor);
        if (name != null || nowTickMs < _retryAtTickMs)
        {
            return name;
        }
        _monitor = resolve(index);
        name = Native.MonitorName(_monitor);
        _retryAtTickMs = name == null ? nowTickMs + 500 : 0;
        return name;
    }
}
