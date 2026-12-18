using System.Runtime.InteropServices;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    // One virtual render device. Unexpected discovery, default or name
    // lookups fail instead of allowing an accidental fallback.
    sealed class Endpoint(Scenario scenario, int loss) :
        IMMDeviceEnumerator, IMMDevice, IMMEndpoint, IAudioClient, IAudioCaptureClient
    {
        internal readonly MediaClock Clock = new(Epoch, 10_000_000, 1_000_000_000, 0);
        internal ReplaySaveClock SaveClock;
        internal readonly List<int> Lookups = [], Starts = [];
        internal readonly List<State> States = [];
        internal LoopbackAudio Owner;
        internal int Stops;
        internal int WriterReads;
        volatile int ms;
        int activated, last = -1;
        internal Action<Endpoint> Opening, Starting;
        internal int ReturnAt = 4000;
        internal bool Late;
        internal void Elapse(int delay) => ms += delay;
        IntPtr data;
        int End => scenario == Scenario.Missing ? 4000 : ReturnAt + 1000;
        internal long Qpc => Epoch + ms * 10000L;

        internal void Advance(int delay)
        {
            if (pipeline != null)
            {
                ms += 10;
                pipeline.Step(ms);
                return;
            }
            if (ms % 1000 == 0)
            {
                Require(!Owner.Incompatible || Owner.Unavailable, "Incompatible client reported active.");
                States.Add(Owner.Incompatible ? State.Incompatible : Owner.Unavailable ? State.Missing : State.Active);
            }
            Require(Owner.mediaClock == Clock && Math.Abs(SaveClock.PositionAt(Qpc) - ms / 1000d) < 1e-8,
                "Retry changed the media epoch.");
            Require(ms < 6100, "Retry loop exceeded the virtual time limit.");
            if (ms == End + 100 || scenario == Scenario.Stop && ms == 500) Owner.Dispose();
            else ms += delay;
        }

        public int GetDevice(string id, out IMMDevice device)
        {
            Require(id == Selected, "Retried the wrong endpoint.");
            Lookups.Add(ms);
            device = this;
            if (scenario == Scenario.Stop || scenario == Scenario.Missing && ms == 0 ||
                ms == 2000 && scenario is not (Scenario.Missing or Scenario.LostAfterMismatch))
            {
                device = null;
                return unchecked((int)0x80070490);
            }
            return 0;
        }

        public int GetId(out string id)
        {
            id = scenario == Scenario.Missing && ms == 1000 ? "opaque-a" : Selected;
            return 0;
        }
        public int GetState(out uint state) { state = 1; return 0; }
        public int GetDataFlow(out int flow) { flow = 0; return 0; }
        public int Activate(ref Guid id, uint context, IntPtr activation, out object result)
        {
            Require(id == typeof(IAudioClient).GUID, "Unexpected activation.");
            result = this;
            return scenario == Scenario.LostAfterMismatch && ms == 3000 ? Invalidated : 0;
        }

        public int GetMixFormat(out IntPtr format)
        {
            bool mismatch = scenario == Scenario.Loss && ms == 3000 ||
                ms == 2000 && scenario is Scenario.Missing or Scenario.LostAfterMismatch;
            int rate = mismatch ? 44100 : 48000;
            format = Marshal.AllocCoTaskMem(18);
            Marshal.WriteInt16(format, 0, 3);
            Marshal.WriteInt16(format, 2, 2);
            Marshal.WriteInt32(format, 4, rate);
            Marshal.WriteInt32(format, 8, rate * 8);
            Marshal.WriteInt16(format, 12, 8);
            Marshal.WriteInt16(format, 14, 32);
            Marshal.WriteInt16(format, 16, 0);
            return 0;
        }

        public int Initialize(int mode, uint flags, long duration, long periodicity, IntPtr format, ref Guid session)
        {
            Require(flags == Loopback && Marshal.ReadInt32(format, 4) == 48000, "Incompatible format admitted.");
            if (ms == 4000) Opening?.Invoke(this);
            return 0;
        }
        public int GetService(ref Guid id, out object service) { service = this; return 0; }
        public int Start()
        {
            if (pipeline != null) pipeline.Ready();
            Starts.Add(ms);
            activated = ms;
            if (ms >= 4000) Starting?.Invoke(this);
            return 0;
        }
        internal Func<int> OnStop;
        public int Stop() { Stops++; return OnStop?.Invoke() ?? 0; }

        public int GetNextPacketSize(out uint frames)
        {
            frames = 0;
            if (pipeline != null)
            {
                if (ms != last && ms < 11000 && ms is not (>= 8000 and < 10000)) frames = 480;
                return 0;
            }
            if (ms == 1000 && scenario != Scenario.Missing) return loss;
            if (last != ms && ms % 10 == 0 && ms < End) frames = 480;
            return 0;
        }
        public int GetBuffer(out IntPtr ptr, out uint frames, out uint flags, out ulong position, out ulong qpc)
        {
            Require(data == IntPtr.Zero, "Unreleased packet.");
            // A blocked Start can return a backlog beginning at the original start time.
            last = Starting != null && activated == 4000 ? Math.Max(activated, last + 10) : ms;
            frames = 480;
            position = (ulong)(last - activated) * 48;
            flags = scenario == Scenario.BadTimestamp && activated > 0 ? TimestampError : 0;
            qpc = flags == 0 ? (ulong)(Epoch + (last - (Late && activated > 0 ? 200 : 0)) * 10000L) : 0;
            data = ptr = Marshal.AllocCoTaskMem(3840);
            if (pipeline != null)
            {
                qpc = (ulong)(30_000_000 + ms * 10000L);
                Marshal.Copy(Pipeline.Tones(ms, 440, 660), 0, ptr, 960);
            }
            else Marshal.Copy(Enumerable.Repeat(ms < 1000 ? .25f : -.5f, 960).ToArray(), 0, ptr, 960);
            return 0;
        }
        public int ReleaseBuffer(uint frames)
        {
            Marshal.FreeCoTaskMem(data);
            data = IntPtr.Zero;
            return 0;
        }

        public int EnumAudioEndpoints(int f, uint m, out IMMDeviceCollection d) => throw new NotSupportedException();
        public int GetDefaultAudioEndpoint(int f, int r, out IMMDevice e) => throw new NotSupportedException();
        public int RegisterEndpointNotificationCallback(IntPtr c) => throw new NotSupportedException();
        public int UnregisterEndpointNotificationCallback(IntPtr c) => throw new NotSupportedException();
        public int OpenPropertyStore(uint a, out IPropertyStore p) => throw new NotSupportedException();
        public int GetBufferSize(out uint f) => throw new NotSupportedException();
        public int GetStreamLatency(out long l) => throw new NotSupportedException();
        public int GetCurrentPadding(out uint f) => throw new NotSupportedException();
        public int IsFormatSupported(int m, IntPtr f, out IntPtr c) => throw new NotSupportedException();
        public int GetDevicePeriod(out long d, out long m) => throw new NotSupportedException();
        public int Reset() => throw new NotSupportedException();
        public int SetEventHandle(IntPtr h) => throw new NotSupportedException();
    }
}
