using System.Runtime.InteropServices;

namespace F10Recorder;

public sealed record PlaybackDevice(string Id, string Name, bool IsDefault);

public sealed partial class LoopbackAudio
{
    // Called after storage preflight for an active worker or on an explicit
    // settings commit. Loading a paused profile does not consult the hardware.
    internal static void PreselectPlayback(Settings settings)
    {
        if (!settings.SystemAudio || settings.PlaybackEndpointId.Length != 0)
        {
            return;
        }
        try
        {
            var initial = PlaybackDevices().FirstOrDefault(d => d.IsDefault);
            if (initial == null)
            {
                return;
            }
            settings.PlaybackEndpointId = initial.Id;
            settings.PlaybackEndpointName = initial.Name;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            Log.Write("Playback selection unavailable.");
        }
    }

    // Query metadata only. A device can disappear between enumeration and Item.
    public static PlaybackDevice[] PlaybackDevices()
    {
        IMMDeviceEnumerator enumerator = null;
        IMMDeviceCollection devices = null;
        try
        {
            enumerator = CreateEnumerator();
            string current = DefaultId(enumerator);
            Check(enumerator.EnumAudioEndpoints(0, 1, out devices)); // active render endpoints
            Check(devices.GetCount(out uint count));
            var result = new List<PlaybackDevice>();
            for (uint i = 0; i < count; i++)
            {
                IMMDevice device = null;
                try
                {
                    Check(devices.Item(i, out device));
                    Check(device.GetId(out string id));
                    if (ValidId(id))
                    {
                        result.Add(new(id, FriendlyName(device), current == id));
                    }
                }
                catch (COMException)
                { /* Reconcile disappearing devices on the next refresh. */
                }
                finally
                {
                    Release(device);
                }
            }
            return result.ToArray();
        }
        finally
        {
            Release(devices);
            Release(enumerator);
        }
    }

    // Render signal for the Audio page, independent of recorder activity. No
    // loopback client, sample delivery or Windows volume writes are involved.
    public static float? PlaybackPeak(string id)
    {
        if (!ValidId(id))
        {
            return null;
        }
        IMMDeviceEnumerator enumerator = null;
        IMMDevice device = null;
        object meter = null;
        try
        {
            enumerator = CreateEnumerator();
            device = OpenRenderDevice(enumerator, id);
            if (device == null)
            {
                return null;
            }
            Guid iid = typeof(IAudioMeterInformation).GUID;
            Check(device.Activate(ref iid, 23, IntPtr.Zero, out meter));
            Check(((IAudioMeterInformation)meter).GetPeakValue(out float peak));
            return float.IsFinite(peak) ? Math.Clamp(peak, 0, 1) : null;
        }
        finally
        {
            Release(meter);
            Release(device);
            Release(enumerator);
        }
    }

    static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 2048 && !id.Any(char.IsControl);

    static string DefaultId(IMMDeviceEnumerator enumerator, int flow = 0)
    {
        IMMDevice device = null;
        try
        {
            int hr = enumerator.GetDefaultAudioEndpoint(flow, 0, out device);
            if (hr == unchecked((int)0x80070490))
            {
                return "";
            }
            Check(hr);
            Check(device.GetId(out string id));
            return id;
        }
        finally
        {
            Release(device);
        }
    }

    // Even a manually edited profile must never activate a capture endpoint.
    static IMMDevice OpenRenderDevice(IMMDeviceEnumerator enumerator, string id)
    {
        if (!ValidId(id))
        {
            return null;
        }
        IMMDevice device = null;
        try
        {
            int hr = enumerator.GetDevice(id, out device);
            if (hr == unchecked((int)0x80070490))
            {
                return null;
            }
            Check(hr);
            Check(device.GetId(out string actual));
            Check(device.GetState(out uint state));
            Check(((IMMEndpoint)device).GetDataFlow(out int flow));
            if (!SelectedRender(id, actual, state, flow))
            {
                return null;
            }
            var result = device;
            device = null;
            return result;
        }
        finally
        {
            Release(device);
        }
    }

    internal static bool SelectedRender(string expected, string actual, uint state, int flow) =>
        state == 1 && flow == 0 && ValidId(expected) && string.Equals(expected, actual, StringComparison.Ordinal);

    static string FriendlyName(IMMDevice device, string fallback = "Playback device")
    {
        IPropertyStore properties = null;
        var key = new PropertyKey { Format = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
        var value = new PropVariant();
        try
        {
            Check(device.OpenPropertyStore(0, out properties));
            Check(properties.GetValue(ref key, out value));
            string name = value.Type == 31 ? Marshal.PtrToStringUni(value.Text) : null;
            return !string.IsNullOrWhiteSpace(name) && name.Length <= 512 && !name.Any(char.IsControl)
                ? name : fallback;
        }
        finally
        {
            PropVariantClear(ref value);
            Release(properties);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Text;
    }

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }
    [ComImport, Guid("1BE09788-6894-4089-8586-9A2A6C265AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMEndpoint
    {
        [PreserveSig] int GetDataFlow(out int flow);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
