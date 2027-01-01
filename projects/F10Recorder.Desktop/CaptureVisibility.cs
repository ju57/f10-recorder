using Avalonia.Controls;

namespace F10Recorder;

internal static class CaptureVisibility
{
    static readonly List<WeakReference<Window>> s_windows = [];
    static bool s_exclude = true;
    internal static void Configure(Settings settings, bool known = true)
    {
        bool next = !known || settings == null || settings.CaptureMode != "window";
        if (s_exclude == next)
        {
            return;
        }
        s_exclude = next;
        s_windows.RemoveAll(reference => !reference.TryGetTarget(out _));
        foreach (var reference in s_windows)
        {
            if (reference.TryGetTarget(out var window))
            {
                Apply(window);
            }
        }
    }
    static void Apply(Window window)
    {
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle != IntPtr.Zero)
        {
            WindowStyles.SetCaptureExclusion(handle, s_exclude);
        }
    }
    internal static void Exclude(Window window)
    {
        s_windows.Add(new WeakReference<Window>(window));
        // Apply before Show when the platform handle exists, and again after opening
        // for platforms that defer creation. This changes capture, not input or focus.
        Apply(window);
        window.Opened += (_, _) => Apply(window);
    }
}
