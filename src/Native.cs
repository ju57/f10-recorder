using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace F10Recorder
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        struct FileInformation
        {
            internal uint Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
            internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out FileInformation information);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFinalPathNameByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, System.Text.StringBuilder path, uint length, uint flags);
        // Win32 callers can run under an app host without a longPathAware manifest.
        internal static string FullPathForNativeOpen(string path)
        {
            string full = System.IO.Path.GetFullPath(path);
            if (full.Length < 260 || full.StartsWith(@"\\?\", StringComparison.Ordinal)
                || full.StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                return full;
            }
            return full.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + full.Substring(2) : @"\\?\" + full;
        }
        internal static string FinalDirectoryPath(string path)
        {
            using (var file = CreateFile(FullPathForNativeOpen(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
            {
                return FinalDirectoryPath(file);
            }
        }
        internal static string FinalDirectoryPath(Microsoft.Win32.SafeHandles.SafeFileHandle file)
        {
            var name = new System.Text.StringBuilder(256);
            uint length = file.IsInvalid ? 0 : GetFinalPathNameByHandle(file, name, (uint)name.Capacity, 0);
            // Required length includes NUL on insufficient buffer.
            if (length >= name.Capacity && length <= 32768)
            {
                name.EnsureCapacity(checked((int)length));
                length = GetFinalPathNameByHandle(file, name, (uint)name.Capacity, 0);
            }
            if (length == 0 || length >= name.Capacity)
            {
                throw new System.ComponentModel.Win32Exception();
            }
            string final = name.ToString();
            if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                return @"\\" + final.Substring(8);
            }
            return final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final.Substring(4) : final;
        }
        internal static Microsoft.Win32.SafeHandles.SafeFileHandle AnchorDirectory(string path)
        {
            var file = CreateFile(FullPathForNativeOpen(path), 0x81, 3, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
            if (file.IsInvalid)
            {
                file.Dispose();
                throw new System.ComponentModel.Win32Exception();
            }
            return file;
        }
        internal static string DirectoryIdentity(string path)
        {
            using (var file = CreateFile(FullPathForNativeOpen(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
            {
                return DirectoryIdentity(file);
            }
        }
        internal static string DirectoryIdentity(Microsoft.Win32.SafeHandles.SafeFileHandle file)
        {
            FileInformation info;
            if (file.IsInvalid || !GetFileInformationByHandle(file, out info))
            {
                throw new System.ComponentModel.Win32Exception();
            }
            return info.Volume.ToString("X8") + ":" + info.IndexHigh.ToString("X8") + info.IndexLow.ToString("X8");
        }
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterHotKey(IntPtr hWnd, int id,
            uint modifiers, uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")]
        internal static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x,
            int y, int width, int height, uint flags);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(IntPtr window,
            out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int GetClassName(IntPtr window,
            System.Text.StringBuilder name, int maximum);
        [DllImport("user32.dll")] internal static extern IntPtr GetShellWindow();
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit,
            uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr process, uint flags, System.Text.StringBuilder path, ref uint size);
        internal static string ProcessImagePath(uint processId)
        {
            IntPtr process = OpenProcess(0x1000, false, processId);
            if (process == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                var path = new System.Text.StringBuilder(32768);
                uint length = (uint)path.Capacity;
                return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
            }
            finally
            {
                CloseHandle(process);
            }
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr FindWindow(string className,
            string title);
        [DllImport("user32.dll")]
        internal static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam,
            IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool CreateHardLink(string link, string existing, IntPtr reserved);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info,
            uint size);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int Enumerate(IntPtr self, uint index,
            out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetDescription(IntPtr self,
            out OutputDescription description);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OutputDescription
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public int Left, Top, Right, Bottom;
            [MarshalAs(UnmanagedType.Bool)] public bool Attached;
            public int Rotation;
            public IntPtr Monitor;
        }
        static T Method<T>(IntPtr self, int slot) where T : class
        {
            return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self),
                slot * IntPtr.Size), typeof(T)) as T;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct DisplayDevice
        {
            internal uint Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Description;
            internal uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Identity;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Key;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice display,
            uint flags);
        // FFmpeg ddagrab uses adapter 0. Match its outputs to Windows' actual primary display.
        internal static int PrimaryOutputIndex() => PrimaryOutputIndex(out _, out _);

        internal static int PrimaryOutputIndex(out string primary, out IntPtr monitor)
        {
            int index = FindOutput(-1, out primary, out monitor);
            if (index < 0)
            {
                throw new InvalidOperationException("Primary display is not attached to adapter 0. Select a display index in Settings.");
            }
            return index;
        }

        // A display index is an output on DXGI adapter zero, not an index into the UI's screen list.
        internal static IntPtr OutputMonitor(int index)
        {
            try
            {
                FindOutput(index, out _, out IntPtr monitor);
                return monitor;
            }
            catch (Exception ex) when (ex is COMException or ArgumentException or UnauthorizedAccessException)
            {
                // A failed placement lookup must not interrupt capture during a topology change.
                return IntPtr.Zero;
            }
        }

        static int FindOutput(int index, out string primary, out IntPtr monitor)
        {
            monitor = IntPtr.Zero;
            IntPtr factory = IntPtr.Zero, adapter = IntPtr.Zero;
            try
            {
                Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid, out factory));
                Marshal.ThrowExceptionForHR(Method<Enumerate>(factory, 12)(factory, 0, out adapter));
                primary = index < 0 ? PrimaryDisplayName() : null;
                for (uint i = 0; i < 32; i++)
                {
                    if (Method<Enumerate>(adapter, 7)(adapter, i, out IntPtr output) < 0)
                    {
                        break;
                    }
                    try
                    {
                        Marshal.ThrowExceptionForHR(Method<GetDescription>(output, 7)(output, out var description));
                        if (description.Attached && (index < 0 ? description.DeviceName == primary : i == index))
                        {
                            monitor = description.Monitor;
                            return (int)i;
                        }
                    }
                    finally
                    {
                        Marshal.Release(output);
                    }
                }
                return -1;
            }
            finally
            {
                if (adapter != IntPtr.Zero)
                {
                    Marshal.Release(adapter);
                }
                if (factory != IntPtr.Zero)
                {
                    Marshal.Release(factory);
                }
            }
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct DesktopPoint
        {
            public int X, Y;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct DesktopRectangle
        {
            public int Left, Top, Right, Bottom;
            public int Width
            {
                get
                {
                    return Right - Left;
                }
            }
            public int Height
            {
                get
                {
                    return Bottom - Top;
                }
            }
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MonitorInformation
        {
            public int Size;
            public DesktopRectangle Bounds, WorkArea;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        }
        [DllImport("user32.dll")]
        internal static extern bool GetWindowRect(IntPtr window,
            out DesktopRectangle rectangle);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(DesktopPoint point, uint flags);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)] static extern bool GetMonitorInformation(IntPtr monitor, ref MonitorInformation info);
        static MonitorInformation Monitor(IntPtr handle)
        {
            var info = new MonitorInformation();
            info.Size = Marshal.SizeOf(typeof(MonitorInformation));
            if (!GetMonitorInformation(handle, ref info))
            {
                throw new System.ComponentModel.Win32Exception();
            }
            return info;
        }
        static string PrimaryDisplayName()
        {
            return Monitor(MonitorFromPoint(new DesktopPoint(), 1)).DeviceName;
        }
        internal static DesktopRectangle DisplayBounds(IntPtr window) => Monitor(WindowMonitor(window)).Bounds;
        internal static bool TryWindowDisplay(IntPtr window, out DesktopRectangle bounds, out string name)
        {
            // The window or output can disappear between the two native reads.
            var info = new MonitorInformation { Size = Marshal.SizeOf<MonitorInformation>() };
            IntPtr monitor = MonitorFromWindow(window, 0);
            bool found = monitor != IntPtr.Zero && GetMonitorInformation(monitor, ref info);
            bounds = info.Bounds;
            name = info.DeviceName;
            return found;
        }

        internal static IntPtr WindowMonitor(IntPtr window) => MonitorFromWindow(window, 2);

        // A GDI display name is shared across the worker and UI even when their
        // coordinate systems differ. Resolve pixels only in the displaying process.
        internal static string DisplayNameAt(int x, int y) =>
            MonitorName(MonitorFromPoint(new DesktopPoint { X = x, Y = y }, 0));

        internal static string MonitorName(IntPtr monitor)
        {
            var info = new MonitorInformation { Size = Marshal.SizeOf<MonitorInformation>() };
            return monitor != IntPtr.Zero && GetMonitorInformation(monitor, ref info) ? info.DeviceName : null;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimit
        {
            public long PerProcess, PerJob;
            public uint Flags;
            public UIntPtr Min, Max;
            public uint Active;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters
        {
            public ulong R, W, O, RB, WB, OB;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimit
        {
            public BasicLimit Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }
        internal sealed class ProcessJob : IDisposable
        {
            IntPtr _handle;
            internal string Name
            {
                get;
            }
            public ProcessJob(bool recoverable = false)
            {
                Name = recoverable ? ReplayProducerProof.JobPrefix + Guid.NewGuid().ToString("N") : null;
                _handle = CreateJobObject(IntPtr.Zero, Name);
                if (_handle == IntPtr.Zero)
                {
                    throw new System.ComponentModel.Win32Exception();
                }
                if (Name != null && Marshal.GetLastWin32Error() == 183)
                {
                    CloseHandle(_handle);
                    _handle = IntPtr.Zero;
                    throw new System.IO.IOException("Producer job name already exists.");
                }
                var info = new ExtendedLimit();
                info.Basic.Flags = 0x2000;
                IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(info));
                try
                {
                    Marshal.StructureToPtr(info, p, false);
                    if (!SetInformationJobObject(_handle, 9, p, (uint)Marshal.SizeOf(info)))
                    {
                        throw new System.ComponentModel.Win32Exception();
                    }
                }
                catch
                {
                    CloseHandle(_handle);
                    _handle = IntPtr.Zero;
                    throw;
                }
                finally
                {
                    Marshal.FreeHGlobal(p);
                }
            }
            public void Add(Process process)
            {
                if (!AssignProcessToJobObject(_handle, process.Handle))
                {
                    throw new System.ComponentModel.Win32Exception();
                }
            }
            public void Dispose()
            {
                if (_handle != IntPtr.Zero)
                {
                    CloseHandle(_handle);
                    _handle = IntPtr.Zero;
                }
            }
        }
    }
}
