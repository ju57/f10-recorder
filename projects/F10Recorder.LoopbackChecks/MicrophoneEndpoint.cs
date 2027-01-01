using System.Runtime.InteropServices;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    static VirtualInput s_mic;
    const int AccessDenied = unchecked((int)0x80070005);
    const long Frequency = 3_000_000;
    const long Origin = 9_000_000;

    sealed class VirtualInput : IMMDeviceEnumerator, IMMDeviceCollection, IMMDevice, IMMEndpoint,
        IPropertyStore, IAudioClient, IAudioCaptureClient
    {
        internal const string Busy = "busy";
        internal const string Unplug = "unplug";
        internal const string UnplugAtRelease = "unplug-at-release";
        internal long Now = Origin;
        internal bool Allowed = true, Default = true;
        internal string Id = "capture-A", Fail;
        internal int Flow = 1, Activations, Starts, Stops, Reads, Releases;
        internal int DeviceRate = 48000;
        internal uint Active = 1;
        internal Action DuringStart, DuringRelease;
        internal readonly Queue<(int TimeMs, ulong Position, int Frames, float Value, uint Flags)> Packets = new();
        IntPtr _memory;
        Thread _owner;

        public int EnumAudioEndpoints(int f, uint mask, out IMMDeviceCollection list)
        {
            Require(f == 1 && mask == 1, "wrong discovery flow");
            list = this;
            return 0;
        }
        public int GetDefaultAudioEndpoint(int f, int role, out IMMDevice device)
        {
            Require(f == 1 && role == 0, "wrong default");
            device = Default ? this : null;
            return Default ? 0 : unchecked((int)0x80070490);
        }
        public int GetDevice(string id, out IMMDevice device)
        {
            Require(id == "capture-A", "substituted another microphone");
            device = this;
            return 0;
        }
        public int GetCount(out uint count) { count = 1; return 0; }
        public int Item(uint index, out IMMDevice device) { device = this; return 0; }
        public int GetId(out string id) { id = Id; return 0; }
        public int GetState(out uint state) { state = Active; return 0; }
        public int GetDataFlow(out int flow) { flow = Flow; return 0; }
        public int OpenPropertyStore(uint access, out IPropertyStore store) { store = this; return 0; }
        public int GetValue(ref PropertyKey key, out PropVariant value)
        {
            value = new() { Type = 31, Text = Marshal.StringToCoTaskMemUni("Studio input") };
            return 0;
        }
        public int Activate(ref Guid iid, uint context, IntPtr activation, out object result)
        {
            _owner ??= Thread.CurrentThread;
            Require(iid == typeof(IAudioClient).GUID && Thread.CurrentThread == _owner, "wrong activation");
            Activations++;
            result = this;
            return Fail switch
            {
                "activate" => AccessDenied,
                Busy => unchecked((int)0x8889000A),
                Unplug => unchecked((int)0x8889000F),
                _ => 0
            };
        }
        public int Initialize(int mode, uint flags, long duration, long period, IntPtr f, ref Guid session)
        {
            Require(mode == 0 && flags == 0x88000000 && period == 0 && duration == 1000000 &&
                Marshal.ReadInt16(f) == 3 && Marshal.ReadInt16(f, 2) == 1 && Marshal.ReadInt32(f, 4) == 48000 &&
                Marshal.ReadInt32(f, 8) == 192000 && Marshal.ReadInt16(f, 12) == 4 &&
                Marshal.ReadInt16(f, 14) == 32 && Marshal.ReadInt16(f, 16) == 0, "wrong conversion format or loopback");
            return Fail switch { "init" => AccessDenied, "format" => unchecked((int)0x88890008), _ => 0 };
        }
        public int GetService(ref Guid iid, out object service)
        {
            Require(iid == typeof(IAudioCaptureClient).GUID, "wrong service");
            service = this;
            return 0;
        }
        public int Start()
        {
            Starts++;
            DuringStart?.Invoke();
            return Fail == "start" ? AccessDenied : 0;
        }
        public int Stop() { Require(Thread.CurrentThread == _owner && _memory == default, "bad shutdown"); Stops++; return 0; }
        public int GetNextPacketSize(out uint frames)
        {
            frames = Packets.TryPeek(out var next) ? (uint)next.Frames : 0;
            return Fail switch { "lost" => Invalidated, "denied-poll" => AccessDenied, _ => 0 };
        }
        public int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong reference)
        {
            Require(_memory == default && Thread.CurrentThread == _owner, "overlapping buffer or wrong thread");
            Reads++;
            var p = Packets.Dequeue();
            frames = (uint)p.Frames;
            flags = p.Flags;
            position = p.Position;
            reference = (ulong)(30_000_000 + p.TimeMs * 10000L);
            data = default;
            if (Fail == "read")
            {
                return AccessDenied;
            }
            if (Fail == "empty")
            {
                return 0x08890001;
            }
            if ((flags & Silent) == 0 && Fail != "null")
            {
                data = _memory = Marshal.AllocCoTaskMem(p.Frames * 4);
                if (s_pipeline?.RecoveryStep != null)
                {
                    for (int i = 0; i < p.Frames; i += 480)
                    {
                        int time = p.TimeMs + i / 48;
                        int offset = time % 10;
                        var block = Markers(time - offset, true, DeviceRate);
                        Marshal.Copy(block, offset * 48, data + i * 4, Math.Min(480, p.Frames - i));
                    }
                }
                else
                {
                    var samples = s_pipeline != null ? Pipeline.Tones(p.TimeMs, 997) :
                        Enumerable.Repeat(p.Value, p.Frames).ToArray();
                    Marshal.Copy(samples, 0, data, p.Frames);
                }
            }
            return 0;
        }
        public int ReleaseBuffer(uint frames)
        {
            Releases++;
            Marshal.FreeCoTaskMem(_memory);
            _memory = default;
            DuringRelease?.Invoke();
            return Fail == "release" ? AccessDenied : Fail == UnplugAtRelease ? Invalidated : 0;
        }

        public int GetAt(uint index, out PropertyKey key) => throw new NotSupportedException();
        public int RegisterEndpointNotificationCallback(IntPtr c) => throw new NotSupportedException();
        public int UnregisterEndpointNotificationCallback(IntPtr c) => throw new NotSupportedException();
        public int GetBufferSize(out uint f) => throw new NotSupportedException();
        public int GetStreamLatency(out long l) => throw new NotSupportedException();
        public int GetCurrentPadding(out uint f) => throw new NotSupportedException();
        public int IsFormatSupported(int m, IntPtr f, out IntPtr c) => throw new NotSupportedException();
        public int GetMixFormat(out IntPtr f)
        {
            f = FloatMixFormat(DeviceRate, 1);
            return 0;
        }
        public int GetDevicePeriod(out long d, out long m) => throw new NotSupportedException();
        public int Reset() => throw new NotSupportedException();
        public int SetEventHandle(IntPtr h) => throw new NotSupportedException();
    }
}
