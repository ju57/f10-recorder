using System.Runtime.InteropServices;

namespace F10Recorder;

// The offline loopback checks compile the same capture loop with a virtual
// endpoint and clock. The recorder always uses these Windows operations.
public sealed partial class LoopbackAudio
{
    static void ReleaseReference(object instance)
    {
        if (Marshal.IsComObject(instance))
        {
            Marshal.ReleaseComObject(instance);
        }
    }

    static IMMDeviceEnumerator CreateEnumerator() =>
        (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));

    [DllImport("kernel32.dll")]
    static extern bool QueryPerformanceCounter(out long value);

    static void WaitForAudio(int milliseconds) => Thread.Sleep(milliseconds);
    static void WaitForMicrophone() => Thread.Sleep(5);
}
