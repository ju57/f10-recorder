using System.Runtime.InteropServices;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    // Use the Windows Runtime ABI so the recorder can keep its existing Windows
    // target. CheckAccess never requests permission or displays a consent prompt.
    static bool MicrophoneAllowed()
    {
        const string type = "Windows.Security.Authorization.AppCapabilityAccess.AppCapability";
        const string name = "microphone";
        IntPtr className = default, capabilityName = default, factory = default, capability = default;
        bool initialized = false;
        try
        {
            Check(RoInitialize(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA ? 0 : 1));
            initialized = true;
            Check(WindowsCreateString(type, type.Length, out className));
            Check(WindowsCreateString(name, name.Length, out capabilityName));
            Guid iid = new("7C353E2A-46EE-44E5-AF3D-6AD3FC49BD22");
            Check(RoGetActivationFactory(className, ref iid, out factory));
            // IInspectable has six slots. IAppCapabilityStatics.Create follows
            // two request methods. IAppCapability.CheckAccess follows three members.
            Check(Method<CreateCapability>(factory, 8)(factory, capabilityName, out capability));
            Check(Method<CheckAccess>(capability, 9)(capability, out int status));
            return status == 4; // AppCapabilityAccessStatus.Allowed
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or
            InvalidCastException or TypeLoadException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            if (capability != default)
            {
                Marshal.Release(capability);
            }
            if (factory != default)
            {
                Marshal.Release(factory);
            }
            if (capabilityName != default)
            {
                WindowsDeleteString(capabilityName);
            }
            if (className != default)
            {
                WindowsDeleteString(className);
            }
            if (initialized)
            {
                RoUninitialize();
            }
        }
    }

    static T Method<T>(IntPtr instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    delegate int CreateCapability(IntPtr factory, IntPtr name, out IntPtr capability);
    delegate int CheckAccess(IntPtr capability, out int status);

    [DllImport("combase.dll")] static extern int RoInitialize(int type);
    [DllImport("combase.dll")] static extern void RoUninitialize();
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int WindowsCreateString(string text, int length, out IntPtr value);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr value);
}
