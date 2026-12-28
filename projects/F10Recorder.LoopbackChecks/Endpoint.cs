using System.Runtime.InteropServices;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    // The test devices supply the native mix independently of the
    // recorder's request for a particular client format.
    static IntPtr FloatMixFormat(int rate, short channels)
    {
        IntPtr format = Marshal.AllocCoTaskMem(18);
        Marshal.WriteInt16(format, 0, 3);
        Marshal.WriteInt16(format, 2, channels);
        Marshal.WriteInt32(format, 4, rate);
        Marshal.WriteInt32(format, 8, rate * channels * 4);
        Marshal.WriteInt16(format, 12, (short)(channels * 4));
        Marshal.WriteInt16(format, 14, 32);
        Marshal.WriteInt16(format, 16, 0);
        return format;
    }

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
        int _deviceRate;
        internal Action<Endpoint> Opening, Starting;
        internal int ReturnAt = 4000;
        internal int ReturnRate { get; init; } = 48000;
        internal int InitialRate { get; init; } = 48000;
        internal short ReturnChannels { get; init; } = 2;
        internal int Conversions { get; private set; }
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
            if (scenario == Scenario.ReturnBeforeStart && Lookups.Count == 1 ||
                scenario == Scenario.Stop || scenario == Scenario.Missing && ms == 0 ||
                ms == 2000 && scenario is not (Scenario.Missing or Scenario.LostAfterMismatch))
            {
                device = null;
                return unchecked((int)0x80070490);
            }
            return 0;
        }

        public int GetId(out string id)
        {
            bool replacement = scenario == Scenario.Missing && ms == 1000 ||
                pipeline?.RecoveryStep != null && ms == 3000;
            id = replacement ? "opaque-a" : Selected;
            return 0;
        }
        public int GetState(out uint state) { state = 1; return 0; }
        public int GetDataFlow(out int flow) { flow = 0; return 0; }
        public int Activate(ref Guid id, uint context, IntPtr activation, out object result)
        {
            Require(id == typeof(IAudioClient).GUID, "Unexpected activation.");
            result = this;
            return scenario == Scenario.LostAfterMismatch && ms == 3000 &&
                loss is Invalidated or unchecked((int)0x80070490) ? loss : 0;
        }

        public int GetMixFormat(out IntPtr format)
        {
            bool mismatch = scenario == Scenario.Loss && ms == 3000 ||
                ms == 2000 && scenario is Scenario.Missing or Scenario.LostAfterMismatch;
            int rate = mismatch ? 44100 : ms >= ReturnAt ? ReturnRate : InitialRate;
            short channels = ms >= ReturnAt ? ReturnChannels : (short)2;
            if (pipeline?.RecoveryStep != null && ms >= 7000)
            {
                rate = 48000;
                channels = 2;
            }
            _deviceRate = rate;
            format = FloatMixFormat(rate, channels);
            return 0;
        }

        public int Initialize(int mode, uint flags, long duration, long periodicity, IntPtr format, ref Guid session)
        {
            if (scenario == Scenario.LostAfterMismatch && ms == 3000)
            {
                return loss;
            }
            if (flags == 0x88020000)
            {
                Require(mode == 0 && duration == 1000000 && periodicity == 0 &&
                    Marshal.ReadInt16(format) == 3 && Marshal.ReadInt16(format, 2) == 2 &&
                    Marshal.ReadInt32(format, 4) == 48000 && Marshal.ReadInt32(format, 8) == 384000 &&
                    Marshal.ReadInt16(format, 12) == 8 && Marshal.ReadInt16(format, 14) == 32 &&
                    Marshal.ReadInt16(format, 16) == 0, "Conversion changed the negotiated playback format.");
                if (ms < ReturnAt ? InitialRate == 48000 : ReturnRate == 48000 && ReturnChannels == 2)
                {
                    return unchecked((int)0x88890008);
                }
                Conversions++;
                return 0;
            }
            Require(flags == Loopback && Marshal.ReadInt32(format, 4) == 48000, "Incompatible format admitted.");
            if (ms == 4000) Opening?.Invoke(this);
            return 0;
        }
        public int GetService(ref Guid id, out object service)
        {
            service = this;
            return scenario == Scenario.LostAtService && ms == 3000 ? loss : 0;
        }
        public int Start()
        {
            if (pipeline != null && Starts.Count == 0)
            {
                pipeline.Ready();
            }
            Starts.Add(ms);
            activated = ms;
            if (ms >= 4000 || pipeline != null)
            {
                Starting?.Invoke(this);
            }
            return 0;
        }
        internal Func<int> OnStop;
        public int Stop() { Stops++; return OnStop?.Invoke() ?? 0; }

        internal bool CrossedPeriods => scenario is Scenario.CrossedPeriods or Scenario.LongRenderPeriod;
        internal bool PollAfterDeadline(int timeMs) =>
            timeMs == 9200 || timeMs == 9100 && scenario == Scenario.LongRenderPeriod;
        int LongPacketStartMs => (ms / 100 - 1) * 100;
        bool LongPackets => ms >= 9000 && CrossedPeriods;

        public int GetNextPacketSize(out uint frames)
        {
            frames = 0;
            if (activated > 0 && last < activated)
            {
                Require(Owner.Unavailable, "Recovery reported before the first playback poll.");
            }
            if (pipeline != null)
            {
                bool recovery = pipeline.RecoveryStep != null;
                if (recovery && ms is 2000 or 6000)
                {
                    return loss;
                }
                if (LongPackets)
                {
                    if (ms == 9090 && scenario == Scenario.CrossedPeriods)
                    {
                        // The poll found no packet. Let the input owner run
                        // before returning, crossing the 100 ms boundary by
                        // one sample on the 3 MHz acquisition clock.
                        Advance(10);
                        mic.Now += (Frequency + 47999) / 48000;
                        return 0;
                    }
                    if (PollAfterDeadline(ms))
                    {
                        // This poll starts just after the nominal period
                        // and ends before the device has finished it.
                        return 0;
                    }
                    if (ms is >= 9100 and < 11100 && last != LongPacketStartMs)
                    {
                        frames = 4800;
                    }
                    return 0;
                }
                if (ms != last && ms < 11000 && (recovery || ms is not (>= 8000 and < 10000)))
                {
                    frames = 480;
                }
                return 0;
            }
            if (ms == 1000 && scenario is not (Scenario.Missing or Scenario.ReturnBeforeStart))
            {
                return scenario is Scenario.LostAfterMismatch or Scenario.BadTimestamp ? Invalidated : loss;
            }
            if (last != ms && ms % 10 == 0 && ms < End) frames = 480;
            return 0;
        }
        public int GetBuffer(out IntPtr ptr, out uint frames, out uint flags, out ulong position, out ulong qpc)
        {
            Require(data == IntPtr.Zero, "Unreleased packet.");
            // A blocked Start can return a backlog beginning at the original start time.
            if (Starting != null && (activated == 4000 || pipeline != null))
            {
                last = last < activated ? activated : last + 10;
            }
            else
            {
                last = ms;
            }
            frames = 480;
            if (LongPackets)
            {
                last = LongPacketStartMs;
                frames = 4800;
            }
            // WASAPI can count native mix frames even when the client
            // receives converted PCM. Include sub-millisecond QPC jitter.
            position = (ulong)(last - activated) * (uint)_deviceRate / 1000;
            flags = scenario == Scenario.BadTimestamp && activated > 0 ? TimestampError : 0;
            qpc = flags == 0 ? (ulong)(Epoch + (last - (Late && activated > 0 ? 200 : 0)) * 10000L) : 0;
            if (scenario == Scenario.FutureTimestamp && activated > 0)
            {
                qpc += 2_500_000;
            }
            if (_deviceRate != 48000 && last % 20 == 10 && qpc != 0)
            {
                qpc -= 1000;
            }
            data = ptr = Marshal.AllocCoTaskMem((int)frames * 8);
            if (pipeline != null)
            {
                qpc = (ulong)(30_000_000 + last * 10000L);
                bool recovery = pipeline.RecoveryStep != null;
                if (recovery && last >= 9500)
                {
                    position = (ulong)(last - 9500) * 48;
                    flags = last == 9500 ? 1u : 0;
                }
                for (int i = 0; i < frames; i += 480)
                {
                    var samples = recovery
                        ? Markers(last + i / 48, false, _deviceRate) : Pipeline.Tones(last, 440, 660);
                    Marshal.Copy(samples, 0, ptr + i * 8, 960);
                }
            }
            else Marshal.Copy(Enumerable.Repeat(ms < 1000 ? .25f : -.5f, 960).ToArray(), 0, ptr, 960);
            return 0;
        }
        public int ReleaseBuffer(uint frames)
        {
            Marshal.FreeCoTaskMem(data);
            data = IntPtr.Zero;
            if (scenario == Scenario.BadTimestamp && activated > 0 && loss != Invalidated)
            {
                return loss;
            }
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
