using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace F10Recorder
{
    // Timestamped PCM from the selected rendering endpoint's shared mix format.
    // Start transfers ownership of the output stream; Dispose closes it to unblock writes.
    public sealed partial class LoopbackAudio : IDisposable
    {
        private const uint Loopback = 0x00020000;
        private const uint Silent = 0x00000002;
        private const uint TimestampError = 0x00000004;
        private readonly object gate = new object();
        private readonly int blockAlign;
        private volatile bool stopping;
        private volatile Exception failure;
        private Stream destination;
        private Thread worker;
        private bool disposed;
        private MediaClock mediaClock;
        private WorkerMicrophone microphone;
        private AudioTrackLayout trackLayout;

        public int SampleRate { get; private set; }
        public int Channels { get; private set; }
        public string FfmpegFormat { get; private set; }
        public string EndpointId { get; private set; }
        public Exception Failure { get { return failure; } }
        internal bool ProducerAbsent { get { lock (gate) return worker == null || !worker.IsAlive; } }

        private volatile bool unavailable;
        internal bool Unavailable => unavailable;
        // Availability can recover between qualification polls. Retain the
        // fact that this session had to substitute silence at least once.
        private volatile bool playbackInterrupted;
        internal bool ContinuousPlayback => !playbackInterrupted && !unavailable && !incompatible;
        private volatile bool incompatible;
        internal bool Incompatible => incompatible;

        // Qualification tools still require a real format, never the silence fallback.
        public LoopbackAudio() : this("", true) { }
        internal LoopbackAudio(string selectedId, bool requireDevice = false)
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
                if (requireDevice && selectedId == "") EndpointId = DefaultId(enumerator);
                device = OpenRenderDevice(enumerator, EndpointId);
                if (device != null)
                {
                    client = Activate(device);
                    Check(client.GetMixFormat(out format));
                    mix = ReadFormat(format);
                }
            }
            catch (COMException ex) when (!requireDevice && DeviceLost(ex)) { }
            catch (NotSupportedException) when (!requireDevice) { incompatible = true; }
            finally
            {
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                Release(client);
                Release(device);
                Release(enumerator);
            }
            if (mix == null && requireDevice) throw new IOException("No active playback device.");
            playbackInterrupted = unavailable = mix == null;
            SampleRate = mix?.Rate ?? 48000;
            Channels = mix?.Channels ?? 2;
            FfmpegFormat = mix?.Format ?? "f32le";
            blockAlign = mix?.BlockAlign ?? 8;
        }

        // Device invalidation, resource invalidation or audio service stopped.
        // Clock uncertainty and transport errors must still fail capture.
        private static bool DeviceLost(COMException error) =>
            DeviceLost(error.ErrorCode);

        private static bool DeviceLost(int result) =>
            (uint)result is 0x88890004 or 0x88890026 or 0x88890010;

        public void Start(Stream output)
        {
            Start(output, MediaClock.Capture());
        }
        internal void Start(Stream output, MediaClock clock, WorkerMicrophone input = null,
            AudioTrackLayout layout = AudioTrackLayout.Mixed)
        {
            if (output == null) throw new ArgumentNullException("output");
            if (clock == null) throw new ArgumentNullException("clock");
            if (!output.CanWrite) throw new ArgumentException("Audio output must be writable.", "output");
            if (!Enum.IsDefined(layout)) throw new ArgumentOutOfRangeException(nameof(layout));
            if (layout == AudioTrackLayout.Separate && (input == null || !MatchesStream(48000, 2, 8, "f32le")))
                throw new NotSupportedException("Separate tracks require a microphone controller and 48 kHz stereo float playback.");
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("LoopbackAudio");
                if (worker != null) throw new InvalidOperationException("Loopback audio has already started.");
                destination = output;
                mediaClock = clock;
                microphone = input;
                trackLayout = layout;
                worker = new Thread(Run);
                worker.IsBackground = true;
                worker.Name = "F10 WASAPI loopback";
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
            }
        }


        public void Dispose()
        {
            Thread join;
            Stream close;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                stopping = true;
                join = worker;
                close = destination;
            }
            // NamedPipeServerStream.Dispose interrupts a synchronous blocked write.
            try { close?.Dispose(); }
            catch (Exception error)
            {
                // CaptureSession retains its pipe for final disposal. Worker exit
                // alone says nothing about whether this close succeeded.
                ReportCleanup(ref closeReported, "destination close", error.HResult);
            }
            if (join != null && join != Thread.CurrentThread) join.Join(1500);
        }

        private static long Counter()
        {
            if (!QueryPerformanceCounter(out long ticks)) throw new IOException("Audio clock unavailable.");
            return ticks;
        }

        private long Position() => mediaClock.SamplesAtQpc(Counter(), SampleRate);

        private void Run()
        {
            try
            {
                using var track = MicrophoneTrack.Start(this, microphone);
                var buffer = new AudioPacketBuffer(destination, SampleRate, Channels, FfmpegFormat,
                    Math.Max(0, Position()), track?.Mixer, trackLayout);
                bool retrying = false;
                while (!stopping)
                {
                    try { CaptureEndpoint(buffer, retrying); }
                    catch (COMException ex) when (DeviceLost(ex))
                    {
                        // A retry can lose the endpoint before reading its new mix.
                        // The previous format mismatch no longer describes this failure.
                        incompatible = false;
                    }
                    if (stopping || failure != null) break;
                    retrying = true;
                    // Keep the original mux stream and common epoch through a known absence.
                    playbackInterrupted = unavailable = true;
                    long retry = Position() + SampleRate;
                    while (!stopping && Position() < retry)
                    {
                        buffer.Advance(Math.Max(0, Position() - SampleRate / 10));
                        WaitForAudio(10);
                    }
                }
            }
            catch (Exception error) { if (!stopping) failure ??= error; }
        }

        // During a retry, the WASAPI thread may block in device setup. FFmpeg
        // still needs PCM to keep polling video. This thread exclusively owns
        // the buffer until the worker joins it, including on failed opens.
        private sealed class ReopenDelivery : IDisposable
        {
            readonly ManualResetEventSlim finished = new(false);
            readonly Thread writer;
            long limit = long.MaxValue;

            internal ReopenDelivery(LoopbackAudio owner, AudioPacketBuffer buffer)
            {
                writer = new Thread(() =>
                {
                    try
                    {
                        while (!owner.stopping && !finished.IsSet)
                        {
                            long target = Math.Max(0, owner.Position() - owner.SampleRate / 10);
                            buffer.Advance(Math.Min(target, Volatile.Read(ref limit)));
                            if (finished.Wait(10)) break;
                        }
                    }
                    catch (Exception error) { if (!owner.stopping) owner.failure = error; }
                }) { IsBackground = true, Name = "F10 playback recovery" };
                writer.Start();
            }

            // Start can deliver a backlog. Never mark time after its call
            // boundary silent before the new client has been drained.
            internal void BeforeStart(long sample) => Volatile.Write(ref limit, sample);

            public void Dispose()
            {
                finished.Set();
                // The worker stays a live producer until this join completes.
                // Owner.Dispose closes the output to interrupt a blocked write.
                writer.Join();
                finished.Dispose();
            }
        }

        private void CaptureEndpoint(AudioPacketBuffer buffer, bool retrying)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr format = IntPtr.Zero;
            bool started = false;
            try
            {
                long opening = retrying ? Counter() : 0;
                using (var delivery = retrying ? new ReopenDelivery(this, buffer) : null)
                {
                    enumerator = CreateEnumerator();
                    device = OpenRenderDevice(enumerator, EndpointId);
                    if (device == null) { incompatible = false; return; }
                    client = Activate(device);
                    Check(client.GetMixFormat(out format));
                    MixFormat mix;
                    try { mix = ReadFormat(format); }
                    catch (NotSupportedException) { incompatible = true; return; }
                    incompatible = !MatchesStream(mix.Rate, mix.Channels, mix.BlockAlign, mix.Format);
                    if (incompatible) return; // Do not change the open stream or restart healthy video.
                    Guid session = Guid.Empty;
                    Check(client.Initialize(0, Loopback, 1000000, 0, format, ref session));
                    if (stopping || failure != null) return;
                    Guid captureId = typeof(IAudioCaptureClient).GUID;
                    object service;
                    Check(client.GetService(ref captureId, out service));
                    capture = (IAudioCaptureClient)service;

                    if (stopping || failure != null) return;
                    long start = Counter();
                    long sample = mediaClock.SamplesAtQpc(start, SampleRate);
                    delivery?.BeforeStart(sample);
                    Check(client.Start());
                    started = true;
                    string timing = retrying ? "; retry begin QPC=" + opening + "; start returned QPC=" + Counter() : "";
                    Log.Write("Audio clock: session QPC=" + mediaClock.QpcEpoch + "; client start QPC=" + start
                        + "; sample offset=" + sample + "; delivery cushion=100ms" + timing);
                }
                if (stopping || failure != null) return;
                unavailable = false;
                var packets = new PlaybackPackets(buffer, mediaClock, SampleRate);
                // Hold output 100 ms behind capture so packet jitter does not erase real sound.
                long cushion = SampleRate / 10;
                while (!stopping)
                {
                    uint frames;
                    Check(capture.GetNextPacketSize(out frames));
                    while (frames > 0 && !stopping)
                    {
                        IntPtr data;
                        uint flags;
                        ulong devicePosition, qpc;
                        Check(capture.GetBuffer(out data, out frames, out flags, out devicePosition, out qpc));
                        try
                        {
                            if (frames > SampleRate * 2)
                                throw new IOException("Unexpectedly large audio packet.");
                            int bytes = checked((int)frames * blockAlign);
                            byte[] copy = new byte[bytes];
                            if ((flags & Silent) == 0 && bytes > 0)
                            {
                                if (data == IntPtr.Zero) throw new IOException("Audio packet has no sample data.");
                                Marshal.Copy(data, copy, 0, bytes);
                            }
                            if (frames > 0) packets.Add(copy, devicePosition, qpc, flags);
                        }
                        finally { Check(capture.ReleaseBuffer(frames)); }
                        Check(capture.GetNextPacketSize(out frames));
                    }

                    buffer.Advance(Math.Max(0, Position() - cushion));
                    WaitForAudio(5);
                }
            }
            finally
            {
                if (started && client != null)
                {
                    int result;
                    try { result = client.Stop(); }
                    catch (Exception error) { result = error.HResult; }
                    if (result < 0 && !DeviceLost(result))
                    {
                        ReportCleanup(ref stopReported, "endpoint stop", result);
                    }
                }
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                Release(capture);
                Release(client);
                Release(device);
                Release(enumerator);
            }
        }

        internal bool MatchesStream(int rate, int channels, int align, string format) =>
            rate == SampleRate && channels == Channels && align == blockAlign && format == FfmpegFormat;

        // One client per activation. The transport and epoch survive device loss,
        // but the new client's position counter must be anchored independently.
        internal sealed class PlaybackPackets(AudioPacketBuffer buffer, MediaClock clock, int rate)
        {
            bool first = true;

            internal void Add(byte[] data, ulong devicePosition, ulong qpc, uint flags)
            {
                bool valid = (flags & TimestampError) == 0 && qpc != 0;
                buffer.Add(data, devicePosition, valid ? clock.SamplesAtReferenceTime(qpc, rate) : 0,
                    first ? flags | 1U : flags, valid);
                first = false;
            }
        }

        private sealed class MixFormat { public int Rate, Channels, BlockAlign; public string Format; }

        private static MixFormat ReadFormat(IntPtr pointer)
        {
            if (pointer == IntPtr.Zero) throw new IOException("Audio output returned no mix format.");
            int tag = (ushort)Marshal.ReadInt16(pointer, 0);
            int channels = (ushort)Marshal.ReadInt16(pointer, 2);
            int rate = Marshal.ReadInt32(pointer, 4);
            int align = (ushort)Marshal.ReadInt16(pointer, 12);
            int bits = (ushort)Marshal.ReadInt16(pointer, 14);
            if (tag == 0xFFFE)
            {
                if ((ushort)Marshal.ReadInt16(pointer, 16) < 22)
                    throw new IOException("Invalid extensible audio mix format.");
                Guid subformat = (Guid)Marshal.PtrToStructure(IntPtr.Add(pointer, 24), typeof(Guid));
                if (subformat == new Guid("00000001-0000-0010-8000-00aa00389b71")) tag = 1;
                else if (subformat == new Guid("00000003-0000-0010-8000-00aa00389b71")) tag = 3;
                else throw new NotSupportedException("The audio mix format is not PCM or IEEE float.");
            }
            string raw = null;
            if (tag == 3 && bits == 32) raw = "f32le";
            if (tag == 1 && bits == 8) raw = "u8";
            if (tag == 1 && bits == 16) raw = "s16le";
            if (tag == 1 && bits == 24) raw = "s24le";
            if (tag == 1 && bits == 32) raw = "s32le";
            if (raw == null || channels < 1 || channels > 32 || rate < 8000 || rate > 384000 || align != channels * (bits / 8))
                throw new NotSupportedException("Unsupported audio output mix format.");
            return new MixFormat { Rate = rate, Channels = channels, BlockAlign = align, Format = raw };
        }

        private static IAudioClient Activate(IMMDevice device)
        {
            Guid id = typeof(IAudioClient).GUID;
            object client;
            Check(device.Activate(ref id, 23, IntPtr.Zero, out client));
            return (IAudioClient)client;
        }
        private static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }
        private static void Release(object instance)
        {
            if (instance == null) return;
            try { ReleaseReference(instance); }
            catch (Exception error)
            {
                ReportCleanup(ref releaseReported, "interface release", error.HResult);
            }
        }

        // Reopens and device polling can repeat the same failure indefinitely.
        // Keep cleanup diagnostics separate from the primary transport outcome.
        private static int closeReported, stopReported, releaseReported;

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
            [PreserveSig] int Activate(ref Guid id, uint context, IntPtr activation, [MarshalAs(UnmanagedType.IUnknown)] out object result);
            [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }
        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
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
        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint frames);
            [PreserveSig] int GetNextPacketSize(out uint frames);
        }
    }
}
