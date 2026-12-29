using System.Runtime.InteropServices;

namespace F10Recorder;

internal static class WindowStyles
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern nint Get(nint window, int index);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowDisplayAffinity(nint window,
        uint affinity);
    public static bool ExcludeFromCapture(nint window) => SetCaptureExclusion(window, true);
    public static bool SetCaptureExclusion(nint window, bool exclude)
    {
        // Earlier Windows versions turn this value into an opaque capture mask.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            return false;
        }
        if (SetWindowDisplayAffinity(window, exclude ? 0x11u : 0u))
        {
            return true;
        }
        Log.Write("UI capture exclusion could not be applied; Win32 error " + Marshal.GetLastWin32Error());
        return false;
    }
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

    internal static bool InitializeNotice(nint window)
    {
        const uint alpha = 2;
        // A layered HWND needs an explicit alpha before its first show. Avalonia
        // handles the content fade independently of this native opacity.
        return window != 0 && SetLayeredWindowAttributes(window, 0, byte.MaxValue, alpha);
    }

    const uint NoActivate = 0x08000000, ToolWindow = 0x80, Layered = 0x80000, Transparent = 0x20;

    // Windows passes mouse input through a layered window with WS_EX_TRANSPARENT.
    // Preserve Avalonia's other flags, including visibility and topmost state.
    internal static (uint, uint) Passive(uint style, uint extendedStyle) =>
        (style, extendedStyle | NoActivate | ToolWindow | Layered | Transparent);
}
