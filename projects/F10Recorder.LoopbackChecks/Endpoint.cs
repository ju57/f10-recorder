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
        volatile int _ms;
        int _activated, _last = -1;
        int _deviceRate;
        internal Action<Endpoint> Opening, Starting;
        internal int ReturnAt = 4000;
        internal int ReturnRate { get; init; } = 48000;
        internal int InitialRate { get; init; } = 48000;
        internal short ReturnChannels { get; init; } = 2;
        internal int Conversions { get; private set; }
        internal bool Late;
        internal void Elapse(int delay) => _ms += delay;
        IntPtr _data;
        int End => scenario == Scenario.Missing ? 4000 : ReturnAt + 1000;
        internal long Qpc => Epoch + _ms * 10000L;

        internal void Advance(int delay)
        {
            if (s_pipeline != null)
            {
                _ms += 10;
                s_pipeline.Step(_ms);
                return;
            }
            if (_ms % 1000 == 0)
            {
                Require(!Owner.Incompatible || Owner.Unavailable, "Incompatible client reported active.");
                States.Add(Owner.Incompatible ? State.Incompatible : Owner.Unavailable ? State.Missing : State.Active);
            }
            Require(Owner._mediaClock == Clock && Math.Abs(SaveClock.PositionAt(Qpc) - _ms / 1000d) < 1e-8,
                "Retry changed the media epoch.");
            Require(_ms < 6100, "Retry loop exceeded the virtual time limit.");
            if (_ms == End + 100 || scenario == Scenario.Stop && _ms == 500)
            {
                Owner.Dispose();
            }
            else
            {
                _ms += delay;
            }
        }

        public int GetDevice(string id, out IMMDevice device)
        {
            Require(id == Selected, "Retried the wrong endpoint.");
            Lookups.Add(_ms);
            device = this;
            if (scenario == Scenario.ReturnBeforeStart && Lookups.Count == 1 ||
                scenario == Scenario.Stop || scenario == Scenario.Missing && _ms == 0 ||
                _ms == 2000 && scenario is not (Scenario.Missing or Scenario.LostAfterMismatch))
            {
                device = null;
                return unchecked((int)0x80070490);
            }
            return 0;
        }

        public int GetId(out string id)
        {
            bool replacement = scenario == Scenario.Missing && _ms == 1000 ||
                s_pipeline?.RecoveryStep != null && _ms == 3000;
            id = replacement ? "opaque-a" : Selected;
            return 0;
        }
        public int GetState(out uint state) { state = 1; return 0; }
        public int GetDataFlow(out int flow) { flow = 0; return 0; }
        public int Activate(ref Guid id, uint context, IntPtr activation, out object result)
        {
            Require(id == typeof(IAudioClient).GUID, "Unexpected activation.");
            result = this;
            return scenario == Scenario.LostAfterMismatch && _ms == 3000 &&
                loss is Invalidated or unchecked((int)0x80070490) ? loss : 0;
        }

        public int GetMixFormat(out IntPtr format)
        {
            bool mismatch = scenario == Scenario.Loss && _ms == 3000 ||
                _ms == 2000 && scenario is Scenario.Missing or Scenario.LostAfterMismatch;
            int rate = mismatch ? 44100 : _ms >= ReturnAt ? ReturnRate : InitialRate;
            short channels = _ms >= ReturnAt ? ReturnChannels : (short)2;
            if (s_pipeline?.RecoveryStep != null && _ms >= 7000)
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
            if (scenario == Scenario.LostAfterMismatch && _ms == 3000)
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
                if (_ms < ReturnAt ? InitialRate == 48000 : ReturnRate == 48000 && ReturnChannels == 2)
                {
                    return unchecked((int)0x88890008);
                }
                Conversions++;
                return 0;
            }
            Require(flags == Loopback && Marshal.ReadInt32(format, 4) == 48000, "Incompatible format admitted.");
            if (_ms == 4000)
            {
                Opening?.Invoke(this);
            }
            return 0;
        }
        public int GetService(ref Guid id, out object service)
        {
            service = this;
            return scenario == Scenario.LostAtService && _ms == 3000 ? loss : 0;
        }
        public int Start()
        {
            if (s_pipeline != null && Starts.Count == 0)
            {
                s_pipeline.Ready();
            }
            Starts.Add(_ms);
            _activated = _ms;
            if (_ms >= 4000 || s_pipeline != null)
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
        int LongPacketStartMs => (_ms / 100 - 1) * 100;
        bool LongPackets => _ms >= 9000 && CrossedPeriods;

        public int GetNextPacketSize(out uint frames)
        {
            frames = 0;
            if (_activated > 0 && _last < _activated)
            {
                Require(Owner.Unavailable, "Recovery reported before the first playback poll.");
            }
            if (s_pipeline != null)
            {
                bool recovery = s_pipeline.RecoveryStep != null;
                if (recovery && _ms is 2000 or 6000)
                {
                    return loss;
                }
                if (LongPackets)
                {
                    if (_ms == 9090 && scenario == Scenario.CrossedPeriods)
                    {
                        // The poll found no packet. Let the input owner run
                        // before returning, crossing the 100 ms boundary by
                        // one sample on the 3 MHz acquisition clock.
                        Advance(10);
                        s_mic.Now += (Frequency + 47999) / 48000;
                        return 0;
                    }
                    if (PollAfterDeadline(_ms))
                    {
                        // This poll starts just after the nominal period
                        // and ends before the device has finished it.
                        return 0;
                    }
                    if (_ms is >= 9100 and < 11100 && _last != LongPacketStartMs)
                    {
                        frames = 4800;
                    }
                    return 0;
                }
                if (_ms != _last && _ms < 11000 && (recovery || _ms is not (>= 8000 and < 10000)))
                {
                    frames = 480;
                }
                return 0;
            }
            if (_ms == 1000 && scenario is not (Scenario.Missing or Scenario.ReturnBeforeStart))
            {
                return scenario is Scenario.LostAfterMismatch or Scenario.BadTimestamp ? Invalidated : loss;
            }
            if (_last != _ms && _ms % 10 == 0 && _ms < End)
            {
                frames = 480;
            }
            return 0;
        }
        public int GetBuffer(out IntPtr ptr, out uint frames, out uint flags, out ulong position, out ulong qpc)
        {
            Require(_data == IntPtr.Zero, "Unreleased packet.");
            // A blocked Start can return a backlog beginning at the original start time.
            if (Starting != null && (_activated == 4000 || s_pipeline != null))
            {
                _last = _last < _activated ? _activated : _last + 10;
            }
            else
            {
                _last = _ms;
            }
            frames = 480;
            if (LongPackets)
            {
                _last = LongPacketStartMs;
                frames = 4800;
            }
            // WASAPI can count native mix frames even when the client
            // receives converted PCM. Include sub-millisecond QPC jitter.
            position = (ulong)(_last - _activated) * (uint)_deviceRate / 1000;
            flags = scenario == Scenario.BadTimestamp && _activated > 0 ? TimestampError : 0;
            qpc = flags == 0 ? (ulong)(Epoch + (_last - (Late && _activated > 0 ? 200 : 0)) * 10000L) : 0;
            if (scenario == Scenario.FutureTimestamp && _activated > 0)
            {
                qpc += 2_500_000;
            }
            if (_deviceRate != 48000 && _last % 20 == 10 && qpc != 0)
            {
                qpc -= 1000;
            }
            _data = ptr = Marshal.AllocCoTaskMem((int)frames * 8);
            if (s_pipeline != null)
            {
                qpc = (ulong)(30_000_000 + _last * 10000L);
                bool recovery = s_pipeline.RecoveryStep != null;
                if (recovery && _last >= 9500)
                {
                    position = (ulong)(_last - 9500) * 48;
                    flags = _last == 9500 ? 1u : 0;
                }
                for (int i = 0; i < frames; i += 480)
                {
                    var samples = recovery
                        ? Markers(_last + i / 48, false, _deviceRate) : Pipeline.Tones(_last, 440, 660);
                    Marshal.Copy(samples, 0, ptr + i * 8, 960);
                }
            }
            else
            {
                Marshal.Copy(Enumerable.Repeat(_ms < 1000 ? .25f : -.5f, 960).ToArray(), 0, ptr, 960);
            }
            return 0;
        }
        public int ReleaseBuffer(uint frames)
        {
            Marshal.FreeCoTaskMem(_data);
            _data = IntPtr.Zero;
            if (scenario == Scenario.BadTimestamp && _activated > 0 && loss != Invalidated)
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
