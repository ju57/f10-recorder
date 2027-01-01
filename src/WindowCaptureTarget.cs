using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace F10Recorder
{
    internal sealed class WindowCaptureChoice
    {
        internal long Handle, ProcessStartedUtcTicks;
        internal int ProcessId;
        internal string Executable, ClassName, Title;
        public override string ToString()
        {
            return Path.GetFileNameWithoutExtension(Executable) + " · " + Title;
        }
    }

    // Sent only on Apply, never in the saved profile or a status response.
    internal sealed record WindowSelection(long Handle, int ProcessId, long ProcessStartedUtcTicks, Guid Marker)
    {
        internal string Property => "F10.Window." + Marker.ToString("N");
    }

    // Stamp the row before displaying it. A click on a stale row must never
    // create a fresh proof for whatever now occupies the original handle.
    internal sealed class WindowPickerItem : IDisposable
    {
        internal WindowCaptureChoice Choice
        {
            get;
        }
        readonly WindowSelection _proof;

        internal WindowPickerItem(WindowCaptureChoice choice)
        {
            Choice = choice;
            if (choice.Handle == 0)
            {
                return;
            }
            try
            {
                _proof = WindowCaptureTarget.Select(choice);
            }
            catch (IOException)
            {
            } // Inaccessible windows stay visible but cannot be applied.
        }

        internal WindowSelection Selection => _proof != null && WindowCaptureTarget.Present(_proof)
            ? _proof :
                throw new IOException("Application unavailable. Refresh windows or choose a window F10 can access.");
        public override string ToString() => Choice + (_proof == null ? " · unavailable" : "");
        public void Dispose() => WindowCaptureTarget.Release(_proof);
    }

    // Window properties disappear on destruction, even if the same process
    // recycles its HWND before the worker can dispatch a destroy notification.
    // As with screenshots, the window owner is inside the same-account trust boundary.
    internal sealed class WindowCaptureTarget : IDisposable
    {
        readonly Settings _settings;
        readonly object _gate = new();
        readonly WindowSelection _bound;
        bool _lost, _disposed, _available;
        long _generation = 1;
        internal string MarkerProperty => _bound?.Property;
        IntPtr _notificationMonitor;

        // Only the worker's bound lifetime may move notifications. Keep the last display
        // for closure notices, even when Windows has already recycled the handle.
        internal string NotificationDisplayName
        {
            get
            {
                if (_bound != null && Present(_bound))
                {
                    var current = Native.WindowMonitor(new IntPtr(_bound.Handle));
                    if (current != IntPtr.Zero && Present(_bound))
                    {
                        _notificationMonitor = current;
                    }
                }
                return Native.MonitorName(_notificationMonitor);
            }
        }

        internal static string RedactHandle(string text) => text.Contains("hwnd", StringComparison.OrdinalIgnoreCase)
            ? Regex.Replace(text, @"(?i)\bhwnd\s*=\s*(?:0x[0-9a-f]+|[+-]?\d+)", "hwnd=[redacted]") : text;

        internal WindowCaptureTarget(Settings config, WindowSelection selection = null)
        {
            _settings = config;
            if (selection == null)
            {
                return;
            }
            var current = Inspect(new IntPtr(selection.Handle));
            if (config.CaptureMode != "window" || !SameWindow(selection, current) ||
                current.ClassName != config.WindowClass ||
                !string.Equals(current.Executable, config.WindowExecutable, StringComparison.OrdinalIgnoreCase))
            {
                throw Changed();
            }
            // The UI can exit immediately after Apply. Establish an independent
            // marker before checking the picker proof one last time.
            _bound = Select(current);
            _notificationMonitor = Native.WindowMonitor(new IntPtr(_bound.Handle));
            if (!Present(selection))
            {
                Release(_bound);
                throw Changed();
            }
        }

        static IOException Changed() => new("Application unavailable. Refresh windows and select the window again.");
        internal static bool Present(WindowSelection proof) => proof.Marker != Guid.Empty &&
            GetProp(new IntPtr(proof.Handle), proof.Property) == new IntPtr(1);

        internal static WindowSelection Select(WindowCaptureChoice choice)
        {
            var proof = new WindowSelection(choice.Handle, choice.ProcessId, choice.ProcessStartedUtcTicks,
                Guid.NewGuid());
            if (!SetProp(new IntPtr(choice.Handle), proof.Property, new IntPtr(1)))
            {
                throw new IOException("Cannot verify this window. Choose a window that F10 can access.");
            }
            try
            {
                var current = Inspect(new IntPtr(choice.Handle));
                if (!SameWindow(proof, current) || current.Title != choice.Title ||
                    current.Executable != choice.Executable || current.ClassName != choice.ClassName)
                {
                    throw Changed();
                }
                return proof;
            }
            catch
            {
                Release(proof);
                throw;
            }
        }

        internal static void Release(WindowSelection proof)
        {
            if (proof != null && Present(proof))
            {
                RemoveProp(new IntPtr(proof.Handle), proof.Property);
            }
        }

        static bool SameWindow(WindowSelection proof, WindowCaptureChoice current) =>
            current != null && current.Handle == proof.Handle && current.ProcessId == proof.ProcessId &&
            current.ProcessStartedUtcTicks == proof.ProcessStartedUtcTicks && Present(proof);

        internal static List<WindowCaptureChoice> List(string executable = null, string className = null)
        {
            var result = new List<WindowCaptureChoice>();
            using (var self = Process.GetCurrentProcess())
            {
                string ownImage = Native.ProcessImagePath((uint)self.Id);
                EnumWindows(delegate (IntPtr window, IntPtr unused)
                {
                    if (result.Count >= (executable == null ? 128 : 2))
                    {
                        return false;
                    }
                    if (!Native.IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero)
                    {
                        return true;
                    }
                    var choice = Inspect(window);
                    if (choice != null && choice.ProcessId != self.Id &&
                        !string.Equals(choice.Executable, ownImage, StringComparison.OrdinalIgnoreCase)
                        &&
                            (executable == null ||
                            string.Equals(choice.Executable, executable, StringComparison.OrdinalIgnoreCase) &&
                            choice.ClassName == className))
                    {
                        result.Add(choice);
                    }
                    return true;
                }, IntPtr.Zero);
            }
            return result.OrderBy(c => c.ToString(), StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        internal static WindowCaptureChoice Inspect(IntPtr window)
        {
            try
            {
                uint pid;
                if (!Native.IsWindow(window) || Native.GetWindowThreadProcessId(window, out pid) == 0)
                {
                    return null;
                }
                string path = Native.ProcessImagePath(pid);
                if (string.IsNullOrEmpty(path))
                {
                    return null;
                }
                var title = new StringBuilder(512);
                GetWindowText(window, title, title.Capacity);
                var name = new StringBuilder(256);
                Native.GetClassName(window, name, name.Capacity);
                if (title.Length == 0 || name.Length == 0)
                {
                    return null;
                }
                using (var process = Process.GetProcessById((int)pid))
                {
                    return new WindowCaptureChoice
                    {
                        Handle = window.ToInt64(),
                        ProcessId = (int)pid,
                        ProcessStartedUtcTicks = process.StartTime.ToUniversalTime().Ticks,
                        Executable = path,
                        ClassName = name.ToString(),
                        Title = title.ToString()
                    };
                }
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }
        internal WindowTargetSnapshot Read()
        {
            lock (_gate)
            {
                if (_disposed || _lost || (_bound != null && !Present(_bound)))
                {
                    _lost = true;
                    return Missing(CapturePhase.TargetClosed,
                        "Application unavailable. Select another window to resume.");
                }
                if (_bound == null)
                {
                    return Missing(CapturePhase.WaitingForTarget,
                        "Select a window in Capture settings. The desktop will not be recorded.");
                }
                var candidates = List(_settings.WindowExecutable, _settings.WindowClass);
                if (candidates.Count > 1)
                {
                    return Missing(CapturePhase.WaitingForTarget,
                        "Multiple matching windows are open. Close the extra windows to resume.");
                }
                if (candidates.Count != 1 || !SameWindow(_bound, candidates[0]))
                {
                    return Missing(CapturePhase.TargetClosed,
                        "Application unavailable. Restore the original window or select another.");
                }
                if (IsIconic(new IntPtr(_bound.Handle)))
                {
                    return Missing(CapturePhase.TargetMinimized,
                        "Application unavailable. Restore the selected window to resume.");
                }
                if (!Present(_bound))
                {
                    return Missing(CapturePhase.TargetClosed, "Application unavailable. Select another window.");
                }
                _available = true;
                return new WindowTargetSnapshot
                {
                    Handle = _bound.Handle,
                    ProcessId = _bound.ProcessId,
                    ProcessStartedUtcTicks = _bound.ProcessStartedUtcTicks,
                    Generation = _generation,
                    ApplicationName = Path.GetFileNameWithoutExtension(_settings.WindowExecutable),
                    Phase = CapturePhase.Starting,
                    Reason = "Preparing capture of the selected window."
                };
            }
        }

        internal WindowTargetSnapshot ReadForScreenshot() => Read();

        WindowTargetSnapshot Missing(CapturePhase phase, string reason)
        {
            if (_available)
            {
                _generation++;
            }
            _available = false;
            return new WindowTargetSnapshot { Phase = phase, Reason = reason, Generation = _generation };
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                Release(_bound);
            }
        }

        delegate bool EnumWindow(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr window,
            StringBuilder text, int maximum);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "SetPropW", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetProp(IntPtr window, string name, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode)] static extern IntPtr GetProp(IntPtr window, string name);
        [DllImport("user32.dll", EntryPoint = "RemovePropW", CharSet = CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr window, string name);
    }
}
