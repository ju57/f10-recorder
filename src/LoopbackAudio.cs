using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace F10Recorder
{
    // Timestamped PCM from the selected rendering endpoint on one fixed transport.
    // Start transfers ownership of the output stream; Dispose closes it to unblock writes.
    public sealed partial class LoopbackAudio : IDisposable
    {
        private const uint Loopback = 0x00020000;
        private const uint ConvertPcm = 0x80000000;
        private const uint HighQuality = 0x08000000;
        private const long ClientBuffer100ns = 1_000_000;
        private const long IdleMargin100ns = 200_000;
        private const int RecordingRate = 48000;
        private static readonly MixFormat s_recordingFormat = new(RecordingRate, 2, 2 * sizeof(float), "f32le");
        private const int UnsupportedFormat = unchecked((int)0x88890008);
        private const uint Silent = 0x00000002;
        private const uint TimestampError = 0x00000004;
        private readonly object _gate = new object();
        private readonly int _blockAlign;
        private volatile bool _stopping;
        private volatile Exception _failure;
        private Stream _destination;
        private Thread _worker;
        private bool _disposed;
        private MediaClock _mediaClock;
        private WorkerMicrophone _microphone;
        private AudioTrackLayout _trackLayout;

        public int SampleRate
        {
            get; private set;
        }
        public int Channels
        {
            get; private set;
        }
        public string FfmpegFormat
        {
            get; private set;
        }
        public string EndpointId
        {
            get; private set;
        }
        // Storage admission binds the mix observed at launch, even when the
        // client can convert it. Reopening must not change this snapshot.
        internal (int Rate, int Channels, string Format) LaunchFormat
        {
            get;
        }
        public Exception Failure
        {
            get
            {
                return _failure;
            }
        }
        internal bool ProducerAbsent
        {
            get
            {
                lock (_gate)
                {
                    return _worker == null || !_worker.IsAlive;
                }
            }
        }

        private volatile bool _unavailable;
        internal bool Unavailable => _unavailable;
        // Availability can recover between qualification polls. Retain the
        // fact that this session had to substitute silence at least once.
        private volatile bool _playbackInterrupted;
        internal bool ContinuousPlayback => !_playbackInterrupted && !_unavailable && !_incompatible;
        private volatile bool _incompatible;
        internal bool Incompatible => _incompatible;

        // Qualification tools still require a real format, never the silence fallback.
        public LoopbackAudio() : this("", true)
        {
        }
        internal LoopbackAudio(string selectedId, bool requireDevice = false, bool recording = false)
        {
            MixFormat mix = null;
            EndpointId = selectedId;
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IntPtr format = IntPtr.Zero;
            try
            {
                enumerator = CreateEnumerator();
                if (requireDevice && selectedId == "")
                {
                    EndpointId = DefaultId(enumerator);
                }
                device = OpenRenderDevice(enumerator, EndpointId);
                if (device != null)
                {
                    client = Activate(device);
                    Check(client.GetMixFormat(out format));
                    mix = ReadFormat(format);
                }
            }
            catch (COMException ex) when (!requireDevice && DeviceUnavailable(ex.ErrorCode))
            {
                // Start with the existing silent transport while the selected device is unavailable.
            }
            catch (NotSupportedException) when (!requireDevice)
            {
                _incompatible = true;
            }
            finally
            {
                if (format != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(format);
                }
                Release(client);
                Release(device);
                Release(enumerator);
            }
            if (mix == null && requireDevice)
            {
                throw new IOException("No active playback device.");
            }
            _playbackInterrupted = _unavailable = mix == null;
            // Probes must still see the native mix. A recording starts with the
            // same transport whether or not its selected endpoint is present.
            var launch = mix ?? s_recordingFormat;
            LaunchFormat = (launch.Rate, launch.Channels, launch.Format);
            var transport = recording ? s_recordingFormat : launch;
            SampleRate = transport.Rate;
            Channels = transport.Channels;
            FfmpegFormat = transport.Format;
            _blockAlign = transport.BlockAlign;
            if (mix != null && !MatchesStream(mix))
            {
                _playbackInterrupted = true;
            }
        }

        // A selected device can vanish during lookup or remain busy or
        // unready during activation. Retry only known availability failures.
        private static bool DeviceUnavailable(int result) =>
            DeviceLost(result) || (uint)result is 0x80070490 or 0x8889000A or 0x8889000F;

        private static bool DeviceLost(int result) =>
            (uint)result is 0x88890004 or 0x88890026 or 0x88890010;

        public void Start(Stream output)
        {
            Start(output, MediaClock.Capture());
        }
        internal void Start(Stream output, MediaClock clock, WorkerMicrophone input = null,
            AudioTrackLayout layout = AudioTrackLayout.Mixed)
        {
            if (output == null)
            {
                throw new ArgumentNullException("output");
            }
            if (clock == null)
            {
                throw new ArgumentNullException("clock");
            }
            if (!output.CanWrite)
            {
                throw new ArgumentException("Audio output must be writable.", "output");
            }
            if (!Enum.IsDefined(layout))
            {
                throw new ArgumentOutOfRangeException(nameof(layout));
            }
            if (layout == AudioTrackLayout.Separate && (input == null || !MatchesStream(s_recordingFormat)))
            {
                throw new NotSupportedException("Separate tracks require a microphone controller and 48 kHz stereo float playback.");
            }
            lock (_gate)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException("LoopbackAudio");
                }
                if (_worker != null)
                {
                    throw new InvalidOperationException("Loopback audio has already started.");
                }
                _destination = output;
                _mediaClock = clock;
                _microphone = input;
                _trackLayout = layout;
                _worker = new Thread(Run);
                _worker.IsBackground = true;
                _worker.Name = "F10 WASAPI loopback";
                _worker.SetApartmentState(ApartmentState.MTA);
                _worker.Start();
            }
        }


        public void Dispose()
        {
            Thread join;
            Stream close;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                _stopping = true;
                join = _worker;
                close = _destination;
            }
            // NamedPipeServerStream.Dispose interrupts a synchronous blocked write.
            try
            {
                close?.Dispose();
            }
            catch (Exception error)
            {
                // CaptureSession retains its pipe for final disposal. Worker exit
                // alone says nothing about whether this close succeeded.
                ReportCleanup(ref s_closeReported, "destination close", error.HResult);
            }
            if (join != null && join != Thread.CurrentThread)
            {
                join.Join(1500);
            }
        }

        private static long Counter()
        {
            if (!QueryPerformanceCounter(out long ticks))
            {
                throw new IOException("Audio clock unavailable.");
            }
            return ticks;
        }

        private long Position() => _mediaClock.SamplesAtQpc(Counter(), SampleRate);

        private static long CheckAcquisitionTime(MediaClock clock, ulong reference100ns)
        {
            // A reset has no adjacent counter to corroborate it. Arrival
            // can reject an impossible future anchor, never supply a PTS.
            long now = Counter();
            double now100ns = now * (10000000.0 / clock.QpcFrequency);
            if (reference100ns > now100ns + AudioPacketClock.MaximumErrorMilliseconds * 10000L)
            {
                throw new IOException("Audio packet has an invalid timestamp in the future. Capture must restart.");
            }
            return now;
        }

        private void Run()
        {
            try
            {
                using var track = MicrophoneTrack.Start(this, _microphone);
                var buffer = new AudioPacketBuffer(_destination, SampleRate, Channels, FfmpegFormat,
                    Math.Max(0, Position()), track?.Mixer, _trackLayout);
                bool retrying = false;
                while (!_stopping)
                {
                    long? retryAtSample = RunPlaybackClient(buffer, track, retrying);
                    if (_stopping || _failure != null || !retryAtSample.HasValue)
                    {
                        break;
                    }
                    retrying = true;
                    // Keep the original mux stream and common epoch through a known absence.
                    while (!_stopping && Position() < retryAtSample.Value)
                    {
                        buffer.Advance(Math.Max(0, Position() - SampleRate / 10), track?.BufferedEndSample);
                        WaitForAudio(10);
                    }
                }
            }
            catch (Exception error)
            {
                if (!_stopping)
                {
                    _failure ??= error;
                }
            }
        }

        // The WASAPI thread can block during setup or teardown.
        // During a return or with a microphone already producing data, FFmpeg
        // still needs PCM to keep polling video. This thread exclusively owns
        // the buffer until the worker joins it, including on failed opens.
        private sealed class ReopenDelivery : IDisposable
        {
            readonly ManualResetEventSlim _finished = new(false);
            readonly Thread _writer;
            long _startSample = long.MaxValue;

            internal ReopenDelivery(LoopbackAudio owner, AudioPacketBuffer buffer, MicrophoneTrack track)
            {
                long opening = owner.Position();
                long maxDelay = 3L * owner.SampleRate / 10;
                _writer = new Thread(() =>
                {
                    try
                    {
                        while (!owner._stopping && !_finished.IsSet)
                        {
                            long now = owner.Position();
                            long cushion = owner.SampleRate / 10;
                            long target = Math.Max(0, now - cushion);
                            // Short microphone packets can reach the count
                            // limit first. Keep the usual cushion for the
                            // rest of this attempt once space runs low.
                            if (track?.NeedsDelivery == true)
                            {
                                maxDelay = cushion;
                            }
                            // Preserve short Start backlogs, but never stop the
                            // mixer indefinitely. Leave 200 ms of headroom in
                            // the microphone's 500 ms queue for scheduling.
                            if (now - opening > maxDelay)
                            {
                                owner._playbackInterrupted = owner._unavailable = true;
                            }
                            long limit = Math.Max(Volatile.Read(ref _startSample), now - maxDelay);
                            buffer.Advance(Math.Min(target, limit), track?.BufferedEndSample);
                            if (_finished.Wait(10))
                            {
                                break;
                            }
                        }
                    }
                    catch (Exception error)
                    {
                        if (!owner._stopping)
                        {
                            owner._failure = error;
                        }
                    }
                })
                {
                    IsBackground = true,
                    Name = "F10 playback recovery"
                };
                _writer.Start();
            }

            internal void BeforeStart(long sample) => Volatile.Write(ref _startSample, sample);

            public void Dispose()
            {
                _finished.Set();
                // The worker stays a live producer until this join completes.
                // Owner.Dispose closes the output to interrupt a blocked write.
                _writer.Join();
                _finished.Dispose();
            }
        }

        // Return the retry deadline on the recording clock, or null on shutdown.
        private long? RunPlaybackClient(AudioPacketBuffer buffer, MicrophoneTrack track, bool retrying)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr format = IntPtr.Zero;
            bool started = false;
            ReopenDelivery delivery = null;

            long? ScheduleRetry(bool formatMismatch)
            {
                if (_stopping || _failure != null)
                {
                    return null;
                }
                _playbackInterrupted = _unavailable = true;
                _incompatible = formatMismatch;
                long retry = Position() + SampleRate;
                // A failed client can block in Stop or COM release. Keep
                // delivery running through teardown, including a failed open.
                delivery ??= new ReopenDelivery(this, buffer, track);
                return retry;
            }

            try
            {
                long opening = retrying ? Counter() : 0;
                long? retryStartSample = null;
                // A missing device can return between the format probe and
                // this first activation. A slow cold open also owes the
                // already running microphone an active mixer.
                if (retrying || _unavailable || _microphone != null)
                {
                    delivery = new ReopenDelivery(this, buffer, track);
                }
                enumerator = CreateEnumerator();
                device = OpenRenderDevice(enumerator, EndpointId);
                if (device == null)
                {
                    return ScheduleRetry(formatMismatch: false);
                }
                client = Activate(device);
                Check(client.GetMixFormat(out format));
                MixFormat mix;
                try
                {
                    mix = ReadFormat(format);
                }
                catch (NotSupportedException)
                {
                    return ScheduleRetry(formatMismatch: true);
                }
                int deviceRate = mix.Rate;
                if (!InitializePlayback(client, mix, format))
                {
                    return ScheduleRetry(formatMismatch: true);
                }
                if (_stopping || _failure != null)
                {
                    return null;
                }
                Guid captureId = typeof(IAudioCaptureClient).GUID;
                object service;
                Check(client.GetService(ref captureId, out service));
                capture = (IAudioCaptureClient)service;

                if (_stopping || _failure != null)
                {
                    return null;
                }
                long start = Counter();
                long sample = _mediaClock.SamplesAtQpc(start, SampleRate);
                if (delivery != null)
                {
                    retryStartSample = sample;
                    delivery.BeforeStart(sample);
                }
                Check(client.Start());
                started = true;
                string timing = retrying ? "; retry begin QPC=" + opening + "; start returned QPC=" + Counter() : "";
                Log.Write("Audio clock: session QPC=" + _mediaClock.QpcEpoch + "; client start QPC=" + start
                    + "; sample offset=" + sample + "; delivery cushion=100ms" + timing);
                delivery?.Dispose();
                delivery = null;
                if (_stopping || _failure != null)
                {
                    return null;
                }
                _incompatible = false;
                CaptureEndpoint(capture, buffer, track, deviceRate, retryStartSample);
                return null;
            }
            catch (COMException ex) when (DeviceUnavailable(ex.ErrorCode))
            {
                // A loss during activation supersedes a prior format warning.
                return ScheduleRetry(formatMismatch: false);
            }
            finally
            {
                using var duringCleanup = delivery;
                if (started && client != null)
                {
                    int result;
                    try
                    {
                        result = client.Stop();
                    }
                    catch (Exception error)
                    {
                        result = error.HResult;
                    }
                    if (result < 0 && !DeviceLost(result))
                    {
                        ReportCleanup(ref s_stopReported, "endpoint stop", result);
                    }
                }
                if (format != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(format);
                }
                Release(capture);
                Release(client);
                Release(device);
                Release(enumerator);
            }
        }

        private void CaptureEndpoint(IAudioCaptureClient capture, AudioPacketBuffer buffer, MicrophoneTrack track,
            int deviceRate, long? retryStartSample)
        {
            var packets = new PlaybackPackets(buffer, _mediaClock, SampleRate, deviceRate);
            // Hold output 100 ms behind capture so packet jitter does not erase real sound.
            long cushion = SampleRate / 10;
            // Neither the engine period nor previous packet lengths bound
            // the next packet. Reserve 20 ms for ordinary variation before
            // inferring idle time, including on the very first empty poll.
            long margin = IdleMargin100ns * SampleRate / 10_000_000;
            while (!_stopping)
            {
                // An empty poll cannot establish silence for time that
                // elapsed during the call. A full-period packet may have
                // become readable before the capture thread resumed.
                long deliverySample = Math.Max(0, Position() - cushion);
                uint frames;
                Check(capture.GetNextPacketSize(out frames));
                while (frames > 0 && !_stopping)
                {
                    IntPtr data;
                    uint flags;
                    ulong devicePosition, qpc;
                    Check(capture.GetBuffer(out data, out frames, out flags, out devicePosition, out qpc));
                    int released;
                    try
                    {
                        if (frames > SampleRate * 2)
                        {
                            throw new IOException("Unexpectedly large audio packet.");
                        }
                        if (frames > 0 && (flags & TimestampError) == 0)
                        {
                            CheckAcquisitionTime(_mediaClock, qpc);
                        }
                        int bytes = checked((int)frames * _blockAlign);
                        byte[] copy = new byte[bytes];
                        if ((flags & Silent) == 0 && bytes > 0)
                        {
                            if (data == IntPtr.Zero)
                            {
                                throw new IOException("Audio packet has no sample data.");
                            }
                            Marshal.Copy(data, copy, 0, bytes);
                        }
                        if (frames > 0)
                        {
                            packets.Add(copy, devicePosition, qpc, flags, retryStartSample);
                        }
                    }
                    // Do not turn a clock failure into an ordinary unplug
                    // if releasing the same packet reports invalidation.
                    finally
                    {
                        released = capture.ReleaseBuffer(frames);
                    }
                    Check(released);
                    Check(capture.GetNextPacketSize(out frames));
                }

                retryStartSample = null;
                buffer.Advance(deliverySample, track?.BufferedEndSample, idleMarginSamples: margin);
                if (_unavailable)
                {
                    // The first drain must succeed before clearing the warning.
                    _unavailable = false;
                }
                WaitForAudio(5);
            }
        }

        internal bool MatchesStream(int rate, int channels, int align, string format) =>
            rate == SampleRate && channels == Channels && align == _blockAlign && format == FfmpegFormat;

        private bool MatchesStream(MixFormat mix) =>
            MatchesStream(mix.Rate, mix.Channels, mix.BlockAlign, mix.Format);

        private bool InitializePlayback(IAudioClient client, MixFormat mix, IntPtr format)
        {
            int result;
            if (MatchesStream(mix))
            {
                Guid session = Guid.Empty;
                result = client.Initialize(0, Loopback, ClientBuffer100ns, 0, format, ref session);
            }
            else
            {
                // A returning client can differ from the open PCM stream. Request the
                // established schema explicitly. Never reinterpret native bytes.
                if (!MatchesStream(s_recordingFormat))
                {
                    return false;
                }
                _playbackInterrupted = true;
                result = InitializeConverted(client, loopback: true);
            }
            if (result == UnsupportedFormat)
            {
                return false;
            }
            Check(result);
            return true;
        }

        // Shared-mode WASAPI owns channel mapping and rate conversion. The
        // timestamp and frame counter still come from the capture client.
        private static int InitializeConverted(IAudioClient client, bool loopback)
        {
            short channels = loopback ? (short)s_recordingFormat.Channels : (short)1;
            short align = (short)(channels * sizeof(float));
            IntPtr format = Marshal.AllocCoTaskMem(18);
            try
            {
                Marshal.WriteInt16(format, 0, 3); // WAVE_FORMAT_IEEE_FLOAT
                Marshal.WriteInt16(format, 2, channels);
                Marshal.WriteInt32(format, 4, RecordingRate);
                Marshal.WriteInt32(format, 8, RecordingRate * align);
                Marshal.WriteInt16(format, 12, align);
                Marshal.WriteInt16(format, 14, 32);
                Marshal.WriteInt16(format, 16, 0);
                Guid session = Guid.Empty;
                uint flags = ConvertPcm | HighQuality | (loopback ? Loopback : 0);
                return client.Initialize(0, flags, ClientBuffer100ns, 0, format, ref session);
            }
            finally
            {
                Marshal.FreeCoTaskMem(format);
            }
        }

        // One client per activation. The transport and epoch survive device loss,
        // but the new client's position counter must be anchored independently.
        internal sealed class PlaybackPackets(AudioPacketBuffer buffer, MediaClock clock, int rate, int deviceRate = 0)
        {
            bool _first = true;

            internal void Add(byte[] data, ulong devicePosition, ulong qpc, uint flags, long? retryStartSample = null)
            {
                bool valid = (flags & TimestampError) == 0 && qpc is > 0 and <= long.MaxValue;
                buffer.Add(data, devicePosition, valid ? clock.SamplesAtReferenceTime(qpc, rate) : 0,
                    _first ? flags | 1U : flags, valid, deviceRate, retryStartSample);
                _first = false;
            }
        }

        private sealed record MixFormat(int Rate, int Channels, int BlockAlign, string Format);

        private static MixFormat ReadFormat(IntPtr pointer)
        {
            if (pointer == IntPtr.Zero)
            {
                throw new IOException("Audio output returned no mix format.");
            }
            int tag = (ushort)Marshal.ReadInt16(pointer, 0);
            int channels = (ushort)Marshal.ReadInt16(pointer, 2);
            int rate = Marshal.ReadInt32(pointer, 4);
            int align = (ushort)Marshal.ReadInt16(pointer, 12);
            int bits = (ushort)Marshal.ReadInt16(pointer, 14);
            if (tag == 0xFFFE)
            {
                if ((ushort)Marshal.ReadInt16(pointer, 16) < 22)
                {
                    throw new IOException("Invalid extensible audio mix format.");
                }
                Guid subformat = (Guid)Marshal.PtrToStructure(IntPtr.Add(pointer, 24), typeof(Guid));
                if (subformat == new Guid("00000001-0000-0010-8000-00aa00389b71"))
                {
                    tag = 1;
                }
                else if (subformat == new Guid("00000003-0000-0010-8000-00aa00389b71"))
                {
                    tag = 3;
                }
                else
                {
                    throw new NotSupportedException("The audio mix format is not PCM or IEEE float.");
                }
            }
            string raw = null;
            if (tag == 3 && bits == 32)
            {
                raw = "f32le";
            }
            if (tag == 1 && bits == 8)
            {
                raw = "u8";
            }
            if (tag == 1 && bits == 16)
            {
                raw = "s16le";
            }
            if (tag == 1 && bits == 24)
            {
                raw = "s24le";
            }
            if (tag == 1 && bits == 32)
            {
                raw = "s32le";
            }
            if (raw == null || channels < 1 || channels > 32 || rate < 8000 || rate > 384000 ||
                align != channels * (bits / 8))
            {
                throw new NotSupportedException("Unsupported audio output mix format.");
            }
            return new MixFormat(rate, channels, align, raw);
        }

        private static IAudioClient Activate(IMMDevice device)
        {
            Guid id = typeof(IAudioClient).GUID;
            object client;
            Check(device.Activate(ref id, 23, IntPtr.Zero, out client));
            return (IAudioClient)client;
        }
        private static void Check(int result)
        {
            if (result < 0)
            {
                Marshal.ThrowExceptionForHR(result);
            }
        }
        private static void Release(object instance)
        {
            if (instance == null)
            {
                return;
            }
            try
            {
                ReleaseReference(instance);
            }
            catch (Exception error)
            {
                ReportCleanup(ref s_releaseReported, "interface release", error.HResult);
            }
        }

        // Reopens and device polling can repeat the same failure indefinitely.
        // Keep cleanup diagnostics separate from the primary transport outcome.
        private static int s_closeReported, s_stopReported, s_releaseReported;

        private static void ReportCleanup(ref int reported, string operation, int result)
        {
            if (Interlocked.Exchange(ref reported, 1) == 0)
            {
                Log.Write($"Audio {operation} failed (0x{result:X8}). Cleanup uncertain.");
            }
        }

        // Method order and PreserveSig match the native COM vtables exactly.
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice endpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr callback);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr callback);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid id, uint context, IntPtr activation,
                [MarshalAs(UnmanagedType.IUnknown)] out object result);
            [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }
        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig]
            int Initialize(int shareMode, uint flags, long duration, long periodicity, IntPtr format,
                ref Guid session);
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
        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig]
            int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition,
                out ulong qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint frames);
            [PreserveSig] int GetNextPacketSize(out uint frames);
        }
    }
}
