using System.Runtime.InteropServices;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    const int CaptureFlow = 1;

    internal static MicrophoneDevice[] MicrophoneDevices()
    {
        IMMDeviceEnumerator enumerator = null;
        IMMDeviceCollection devices = null;
        bool allowed = MicrophoneAllowed();
        try
        {
            enumerator = CreateEnumerator();
            string current = DefaultId(enumerator, CaptureFlow);
            Check(enumerator.EnumAudioEndpoints(CaptureFlow, 1, out devices));
            Check(devices.GetCount(out uint count));
            if (count > 64) throw new IOException("Too many microphone endpoints.");
            var result = new List<MicrophoneDevice>();
            for (uint i = 0; i < count; i++)
            {
                IMMDevice device = null;
                try
                {
                    Check(devices.Item(i, out device));
                    Check(device.GetId(out string id));
                    if (!ValidId(id) || !ActiveInput(device)) continue;
                    result.Add(new(id, FriendlyName(device, "Microphone"),
                        allowed ? MicrophoneAccess.Available : MicrophoneAccess.Denied, id == current));
                }
                catch (COMException) { /* Endpoint disappeared during discovery. */ }
                finally { Release(device); }
            }
            if (!allowed && result.Count == 0) throw new UnauthorizedAccessException();
            return result.ToArray();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or IOException)
        {
            if (!allowed) throw new UnauthorizedAccessException("Microphone access unavailable.", ex);
            throw new IOException("Cannot enumerate microphones.", ex);
        }
        finally { Release(devices); Release(enumerator); }
    }

    static bool ActiveInput(IMMDevice device)
    {
        Check(device.GetState(out uint state));
        Check(((IMMEndpoint)device).GetDataFlow(out int flow));
        return state == 1 && flow == CaptureFlow;
    }

    internal enum InputFault { None, Denied, Disconnected, UnsupportedFormat, InvalidPacket, Client }

    // Poll and Dispose belong to one input thread. The mixer can run concurrently.
    // No OS calls or waiting for the next packet under the sample lock.
    internal sealed class MicrophoneCapture(WorkerMicrophone control, MediaClock clock, Func<bool> stopping = null) : IDisposable
    {
        const int Rate = 48000, MaxFrames = Rate / 10;
        const uint ConvertPcm = 0x80000000, HighQuality = 0x08000000;
        const int Empty = 0x08890001;
        readonly Thread owner = Thread.CurrentThread;
        readonly object samples = new();
        readonly float[] packet = new float[MaxFrames];
        readonly Queue<(long Start, float[] Data)> queue = new();
        MicrophoneRevision lease;
        AudioPacketClock timing;
        IAudioClient client;
        IAudioCaptureClient reader;
        long earliest, consumed, next, permissionCheck, retryAt;
        string retryId;
        bool started, disposed;
        internal InputFault Fault { get; private set; }

        bool Current() => stopping?.Invoke() != true && control.TryAcquire(out var now, out _) && now == lease;

        internal void Poll()
        {
            RequireOwner();
            ObjectDisposedException.ThrowIf(disposed, this);
            if (stopping?.Invoke() == true || !control.TryAcquire(out var now, out string id))
            {
                Close();
                return;
            }
            long counter = 0;
            try
            {
                counter = Counter();
                if (now != lease)
                {
                    Close();
                    // A driver can remain listed as active after invalidation.
                    // Bound same-endpoint retries independently of UI polling.
                    if (retryId == id && counter < retryAt) return;
                    retryId = null;
                    lock (samples) lease = now;
                    if (!Open(id)) { Close(); return; }
                    Fault = InputFault.None;
                }
                if (counter >= permissionCheck)
                {
                    if (!MicrophoneAllowed()) throw new UnauthorizedAccessException();
                    permissionCheck = checked(counter + clock.QpcFrequency / 4);
                }
                // Yield even if a driver reports an endless stream of packets.
                for (int i = 0; i < 16 && Current(); i++)
                {
                    Check(reader.GetNextPacketSize(out uint frames));
                    if (frames == 0 || !Current() || !Read()) break;
                }
                if (!Current()) Close();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException or
                InvalidCastException or OverflowException or ArgumentException or NotSupportedException)
            {
                Fault = ex switch
                {
                    UnauthorizedAccessException => InputFault.Denied,
                    _ when ex.HResult == unchecked((int)0x88890008) => InputFault.UnsupportedFormat,
                    _ when ex.HResult is unchecked((int)0x80070490) or unchecked((int)0x88890004)
                        or unchecked((int)0x88890026) or unchecked((int)0x88890010) => InputFault.Disconnected,
                    IOException or OverflowException => InputFault.InvalidPacket,
                    _ => InputFault.Client
                };
                if (Fault == InputFault.Disconnected)
                {
                    retryId = id;
                    retryAt = counter + clock.QpcFrequency;
                }
                string error = Fault switch
                {
                    InputFault.UnsupportedFormat => "Microphone format unavailable. Reconnect or select another input.",
                    InputFault.InvalidPacket or InputFault.Client => "Microphone stream failed. Reconnect or select another input.",
                    _ => null
                };
                control.Lost(lease, id, Fault == InputFault.Denied ? MicrophoneAccess.Denied : MicrophoneAccess.Missing, error);
                Close();
            }
        }

        bool Open(string id)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IntPtr format = default;
            try
            {
                if (!MicrophoneAllowed()) throw new UnauthorizedAccessException();
                enumerator = CreateEnumerator();
                Check(enumerator.GetDevice(id, out device));
                Check(device.GetId(out string actual));
                if (!ValidId(id) || actual != id || !ActiveInput(device))
                    throw new COMException("Selected input unavailable.", unchecked((int)0x80070490));
                if (!Current()) return false;
                client = Activate(device);
                if (!Current()) return false;

                // Shared WASAPI conversion to mono IEEE float, never loopback.
                // WAVEFORMATEX, cbSize = 0. No reinterpretation of a native mix format.
                format = Marshal.AllocCoTaskMem(18);
                Marshal.WriteInt16(format, 0, 3);
                Marshal.WriteInt16(format, 2, 1);
                Marshal.WriteInt32(format, 4, Rate);
                Marshal.WriteInt32(format, 8, Rate * sizeof(float));
                Marshal.WriteInt16(format, 12, sizeof(float));
                Marshal.WriteInt16(format, 14, 32);
                Marshal.WriteInt16(format, 16, 0);
                Guid session = Guid.Empty;
                Check(client.Initialize(0, ConvertPcm | HighQuality, 1000000, 0, format, ref session));
                if (!Current()) return false;
                Guid iid = typeof(IAudioCaptureClient).GUID;
                Check(client.GetService(ref iid, out object service));
                reader = (IAudioCaptureClient)service;
                if (!Current()) return false;
                earliest = Counter();
                timing = new AudioPacketClock(Rate);
                Check(client.Start());
                started = true;
                permissionCheck = 0;
                return Current();
            }
            finally
            {
                if (format != default) Marshal.FreeCoTaskMem(format);
                Release(device);
                Release(enumerator);
            }
        }

        bool Read()
        {
            int hr = reader.GetBuffer(out IntPtr data, out uint size, out uint flags, out ulong position, out ulong reference);
            if (hr == Empty) return false;
            Check(hr);
            int count, output;
            long first;
            int skip;
            try
            {
                if (size is 0 or > MaxFrames || (flags & TimestampError) != 0 || reference > long.MaxValue)
                    throw new IOException("Invalid microphone packet or timestamp.");
                count = (int)size;
                if ((flags & Silent) != 0) Array.Clear(packet, 0, count);
                else
                {
                    if (data == default) throw new IOException("Missing microphone samples.");
                    Marshal.Copy(data, packet, 0, count);
                    for (int i = 0; i < count; i++)
                        if (!float.IsFinite(packet[i])) throw new IOException("Invalid microphone sample.");
                }
                long observation = clock.SamplesAtReferenceTime(reference, Rate);
                var mapped = timing.Map(position, count, observation, true, (flags & 1) != 0);
                // Map supplies a target PTS, not a cut point. On continuous
                // input slew by at most one sample per packet without inserting
                // silence or overwriting adjacent PCM. Only a boundary can jump.
                first = mapped.Boundary ? mapped.Start : next;
                output = count;
                if (count >= 3 && !mapped.Boundary)
                    output += mapped.Start.CompareTo(first);
                next = checked(first + output);
                // The device timestamps are in 100 ns units even on a different
                // QPC frequency. Discard pre-open samples even on a delayed read.
                decimal delta = (decimal)earliest * Rate / clock.QpcFrequency - (decimal)reference * Rate / 10000000;
                skip = (int)Math.Clamp(Math.Ceiling(delta), 0, count);
                if (first < 0) skip = Math.Max(skip, (int)Math.Min(count, checked(-first)));
            }
            finally { Check(reader.ReleaseBuffer(size)); }
            if (skip >= Math.Min(count, output) || !Current()) return true;
            var dataCopy = Fit(packet.AsSpan(skip, count - skip), output - skip);
            lock (samples)
            {
                if (next <= consumed) return true;
                if (queue.Count >= 64 || (queue.TryPeek(out var head) && next - head.Start > Rate / 2))
                    throw new IOException("Microphone queue exceeded its time or packet limit.");
                queue.Enqueue((first + skip, dataCopy));
            }
            return true;
        }

        static float[] Fit(ReadOnlySpan<float> source, int length)
        {
            if (length == source.Length) return source.ToArray();
            var result = new float[length];
            result[^1] = source[^1];
            for (int i = 0; i < length - 1; i++)
            {
                double index = i * (source.Length - 1.0) / (length - 1);
                int left = (int)index;
                double fraction = index - left;
                result[i] = (float)(source[left] * (1 - fraction) + source[Math.Min(left + 1, source.Length - 1)] * fraction);
            }
            return result;
        }

        internal void Mix(Span<float> stereo, long start)
        {
            int frames = stereo.Length / 2;
            if (frames is 0 or > MaxFrames || stereo.Length % 2 != 0 || start < 0)
                throw new ArgumentException("Expected up to 100 ms of stereo playback.");
            Span<float> mono = stackalloc float[frames];
            mono.Clear();
            bool present = false;
            long end = checked(start + frames);
            lock (samples)
            {
                while (queue.TryPeek(out var item) && item.Start < end)
                {
                    long from = Math.Max(start, item.Start);
                    long until = Math.Min(end, item.Start + item.Data.Length);
                    if (until > from)
                    {
                        item.Data.AsSpan((int)(from - item.Start), (int)(until - from)).CopyTo(mono[(int)(from - start)..]);
                        present = true;
                    }
                    if (until == end && item.Start + item.Data.Length > end) break;
                    queue.Dequeue();
                }
                control.Mix(stereo, start, present ? mono : default, start, lease);
                consumed = end;
            }
        }

        void RequireOwner()
        {
            if (Thread.CurrentThread != owner) throw new InvalidOperationException("Wrong microphone thread.");
        }

        void Close()
        {
            lock (samples)
            {
                lease = default;
                queue.Clear();
            }
            try { if (started) client.Stop(); }
            finally
            {
                started = false;
                Release(reader);
                Release(client);
                reader = null;
                client = null;
            }
        }

        public void Dispose()
        {
            RequireOwner();
            disposed = true;
            Close();
        }
    }
}
