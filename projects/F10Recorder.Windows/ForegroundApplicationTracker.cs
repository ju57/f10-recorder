using System;
using System.Diagnostics;
namespace F10Recorder
{
    internal sealed class ForegroundApplicationTracker : IDisposable
    {

        readonly int _excludedProcessId;
        int _uiProcessId;
        IntPtr _lastWindow;
        IntPtr _lastExternalWindow;
        uint _lastExternalProcess;
        internal string ApplicationName
        {
            get; private set;
        }
        internal event Action Changed;
        internal ForegroundApplicationTracker()
        {
            using (var process = Process.GetCurrentProcess())
            {
                _excludedProcessId = process.Id;
            }
            ApplicationName = "Desktop";
            Sample();
        }
        internal string Sample()
        {
            IntPtr window = Native.GetForegroundWindow();
            uint owner;
            if (_lastExternalWindow != IntPtr.Zero &&
                (!Native.IsWindow(_lastExternalWindow) ||
                Native.GetWindowThreadProcessId(_lastExternalWindow, out owner) == 0 || owner != _lastExternalProcess))
            {
                _lastExternalWindow = IntPtr.Zero;
                Update("Desktop");
            }
            if (window == _lastWindow && window != IntPtr.Zero)
            {
                return ApplicationName;
            }
            _lastWindow = window;
            Native.GetWindowThreadProcessId(window, out uint foregroundProcess);
            if (_uiProcessId != 0 && foregroundProcess == _uiProcessId)
            {
                return ApplicationName;
            }
            string name = ApplicationFolders.WindowApplication(window, _excludedProcessId);
            if (name != null)
            {
                _lastExternalWindow = window;
                Native.GetWindowThreadProcessId(window, out _lastExternalProcess);
                Update(name);
            }
            return ApplicationName;
        }
        void Update(string name)
        {
            if (ApplicationName == name)
            {
                return;
            }
            ApplicationName = name;
            var callback = Changed;
            if (callback != null)
            {
                callback();
            }
        }
        public void Dispose()
        {
        }
        internal void ExcludeProcess(int id)
        {
            _uiProcessId = id;
            _lastWindow = IntPtr.Zero;
        }
    }
}
