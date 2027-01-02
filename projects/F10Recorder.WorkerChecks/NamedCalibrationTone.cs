using System.Runtime.InteropServices;
using System.Text.Json;

namespace F10Recorder;

// Owned by the fixture's STA. No default endpoint, volume control or persistent session.
internal sealed class NamedCalibrationTone : IDisposable
{
    internal const string Recipe = "GDI texture320x180-nearest-scale barcode25000 named-WASAPI-stereo-f32-48k-chirp220-440-1200peak-v1";
    const int Rate = 48000;
    internal const string StereoRecipe = "microphone-witness-left440-right660-1200peak-v1";
    readonly float[] _samples;
    readonly string _recipe;
    readonly string _file, _endpointHash;
    IAudioClient _client;
    IAudioRenderClient _render;
    uint _capacity;
    long _frames;
    int _underruns;
    bool _started;
    sealed record Closure(string Recipe, string EndpointHash, long Frames, uint Queued, int Underruns, bool Stopped);

    internal static float[] Chirp()
    {
        var wave = new float[Rate * 2];
        for (int i = 0; i < Rate; ++i)
        {
            double t = (double)i / Rate, envelope = Math.Min(1, Math.Min(t * 100, (1 - t) * 100));
            wave[2 * i] = wave[2 * i + 1] = (float)(1200.0 / 32768 * envelope * Math.Sin(2 * Math.PI * (220 * t + 110 * t * t)));
        }
        return wave;
    }

    internal static float[] StereoMarkers()
    {
        var wave = new float[Rate * 2];
        for (int i = 0; i < Rate; ++i)
        {
            double phase = 2 * Math.PI * i / Rate;
            wave[2 * i] = (float)(1200.0 / 32768 * Math.Sin(440 * phase));
            wave[2 * i + 1] = (float)(1200.0 / 32768 * Math.Sin(660 * phase));
        }
        return wave;
    }

    NamedCalibrationTone(string root, string id, bool stereoMarkers)
    {
        _samples = stereoMarkers ? StereoMarkers() : Chirp();
        _recipe = stereoMarkers ? StereoRecipe : Recipe;
        _file = Path.Combine(root, "named-tone.json");
        _endpointHash = ReplayReferenceModel.Hash(id);
    }

    internal static NamedCalibrationTone Start(string root, string id, bool stereoMarkers = false)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new IOException("An explicit render endpoint is required.");
        }
        var tone = new NamedCalibrationTone(root, id, stereoMarkers);
        try { tone.Open(id); return tone; }
        catch { tone.Dispose(); throw; }
    }

    static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    void Open(string id)
    {
        _client = OpenClient(id, false, out _capacity, out _);
        Guid iid = typeof(IAudioRenderClient).GUID;
        Check(_client.GetService(ref iid, out object service));
        _render = (IAudioRenderClient)service;
        Pump();
        Check(_client.Start());
        _started = true;
    }

    internal static IAudioClient OpenClient(string id, bool loopback, out uint capacity, out string actual)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new IOException("An explicit render endpoint is required.");
        }
        IAudioClient client = null;
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
        IMMDevice device = null;
        IntPtr format = IntPtr.Zero;
        try
        {
            Check(enumerator.GetDevice(id, out device));
            Check(device.GetId(out actual));
            Check(device.GetState(out uint state));
            Check(((IMMEndpoint)device).GetDataFlow(out int flow));
            if (!LoopbackAudio.SelectedRender(id, actual, state, flow))
            {
                throw new IOException("Render endpoint changed.");
            }
            Guid iid = typeof(IAudioClient).GUID;
            Check(device.Activate(ref iid, 23, IntPtr.Zero, out object audio));
            client = (IAudioClient)audio;
            Check(client.GetMixFormat(out format));
            short tag = Marshal.ReadInt16(format);
            bool floating = tag == 3 || (tag == -2 && Marshal.ReadInt16(format, 16) >= 22
                && Marshal.PtrToStructure<Guid>(format + 24) == new Guid("00000003-0000-0010-8000-00AA00389B71"));
            if (!floating || Marshal.ReadInt16(format, 2) != 2 || Marshal.ReadInt32(format, 4) != Rate
                || Marshal.ReadInt16(format, 12) != 8 || Marshal.ReadInt16(format, 14) != 32)
            {
                throw new IOException("Expected stereo 48 kHz float32 output.");
            }
            Guid session = Guid.NewGuid();
            // Shared, 300 ms. Loopback for the independent observer only.
            Check(client.Initialize(0, loopback ? 0x00020000u : 0x00080000u, 3_000_000, 0, format, ref session));
            Check(client.GetBufferSize(out capacity));
            if (capacity is 0 or > Rate)
            {
                throw new IOException("Unexpected render buffer size.");
            }
            return client;
        }
        catch
        {
            if (client != null)
            {
                Marshal.ReleaseComObject(client);
            }
            throw;
        }
        finally
        {
            Marshal.FreeCoTaskMem(format);
            if (device != null)
            {
                Marshal.ReleaseComObject(device);
            }
            Marshal.ReleaseComObject(enumerator);
        }
    }

    internal void Pump()
    {
        Check(_client.GetCurrentPadding(out uint queued));
        if (_started && queued == 0)
        {
            ++_underruns;
        }
        uint count = checked(_capacity - queued);
        if (count == 0)
        {
            return;
        }
        Check(_render.GetBuffer(count, out IntPtr target));
        bool filled = false;
        try
        {
            int offset = (int)(_frames % Rate), first = Math.Min((int)count, Rate - offset);
            Marshal.Copy(_samples, offset * 2, target, first * 2);
            if (first < count)
            {
                Marshal.Copy(_samples, 0, target + first * 8, ((int)count - first) * 2);
            }
            filled = true;
        }
        finally { Check(_render.ReleaseBuffer(count, filled ? 0u : 2u)); }
        _frames += count;
    }

    public void Dispose()
    {
        if (_client == null)
        {
            return;
        }
        bool stopped = false;
        uint queued = 0;
        try
        {
            if (_started)
            {
                Check(_client.Stop());
                Check(_client.GetCurrentPadding(out queued));
                stopped = true;
            }
        }
        finally
        {
            if (_render != null)
            {
                Marshal.ReleaseComObject(_render);
            }
            Marshal.ReleaseComObject(_client);
            _client = null;
            using var output = new FileStream(_file, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(output, new Closure(_recipe, _endpointHash, _frames, queued, _underruns, stopped));
        }
    }

    internal static void VerifyClosure(string root, string id, bool stereoMarkers = false)
    {
        string path = Path.Combine(root, "named-tone.json");
        using var file = File.OpenRead(path);
        if (file.Length > 4096)
        {
            throw new IOException("Oversized tone record.");
        }
        var result = JsonSerializer.Deserialize<Closure>(file);
        if (result?.Stopped != true || result.EndpointHash != ReplayReferenceModel.Hash(id)
            || result.Recipe != (stereoMarkers ? StereoRecipe : Recipe) || (stereoMarkers && result.Underruns != 0)
            || result.Frames < 60 * Rate + (long)result.Queued)
        {
            throw new IOException("No complete selected-endpoint playback record.");
        }
    }

    // Method slots through the last call used on each WASAPI interface.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void UnusedEnum();
        void UnusedDefault();
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, uint context, IntPtr activation, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void UnusedProperties();
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }
    [ComImport, Guid("1BE09788-6894-4089-8586-9A2A6C265AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMEndpoint { [PreserveSig] int GetDataFlow(out int flow); }
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long duration, long periodicity, IntPtr format, ref Guid session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }
    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint count, out IntPtr target);
        [PreserveSig] int ReleaseBuffer(uint count, uint flags);
    }
}
