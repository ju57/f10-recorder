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
            if (count > 64)
            {
                throw new IOException("Too many microphone endpoints.");
            }
            var result = new List<MicrophoneDevice>();
            for (uint i = 0; i < count; i++)
            {
                IMMDevice device = null;
                try
                {
                    Check(devices.Item(i, out device));
                    Check(device.GetId(out string id));
                    if (!ValidId(id) || !ActiveInput(device))
                    {
                        continue;
                    }
                    result.Add(new(id, FriendlyName(device, "Microphone"),
                        allowed ? MicrophoneAccess.Available : MicrophoneAccess.Denied, id == current));
                }
                catch (COMException)
                { /* Endpoint disappeared during discovery. */
                }
                finally
                {
                    Release(device);
                }
            }
            if (!allowed && result.Count == 0)
            {
                throw new UnauthorizedAccessException();
            }
            return result.ToArray();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or IOException)
        {
            if (!allowed)
            {
                throw new UnauthorizedAccessException("Microphone access unavailable.", ex);
            }
            throw new IOException("Cannot enumerate microphones.", ex);
        }
        finally
        {
            Release(devices);
            Release(enumerator);
        }
    }

    static bool ActiveInput(IMMDevice device)
    {
        Check(device.GetState(out uint state));
        Check(((IMMEndpoint)device).GetDataFlow(out int flow));
        return state == 1 && flow == CaptureFlow;
    }

    internal enum InputFault
    {
        None, Denied, Disconnected, UnsupportedFormat, InvalidPacket, Client
    }

    // Poll and Dispose belong to one input thread. The mixer can run concurrently.
    // No OS calls or waiting for the next packet under the sample lock.
    internal sealed class MicrophoneCapture(WorkerMicrophone control, MediaClock clock,
        Func<bool> stopping = null) : IDisposable
    {
        const int Rate = RecordingRate, MaxFrames = Rate / 10;
        const int PacketsPerPoll = 16;
        const int PacketLimit = 64;
        const int Empty = 0x08890001;
        readonly Thread owner = Thread.CurrentThread;
        readonly object samples = new();
        readonly float[] packet = new float[MaxFrames];
        readonly Queue<(long Start, float[] Data)> queue = new();
        MicrophoneRevision lease;
        AudioPacketClock timing;
        int _deviceRate;
        long? _lateSinceQpc;
        IAudioClient client;
        IAudioCaptureClient reader;
        long earliest, consumed, next, permissionCheck;
        long _bufferedEndSample;
        bool started, disposed;
        internal InputFault Fault
        {
            get; private set;
        }

        internal long BufferedEndSample(MicrophoneRevision expected)
        {
            lock (samples)
            {
                return lease == expected ? _bufferedEndSample : 0;
            }
        }

        // A short device period can fill the packet queue before the time
        // limit. Allow a full drain while the recovery writer wakes up.
        internal bool NeedsDelivery
        {
            get
            {
                lock (samples)
                {
                    return queue.Count >= PacketLimit - PacketsPerPoll;
                }
            }
        }

        bool Current() => stopping?.Invoke() != true &&
            control.TryGetOpenLease(out var now, out _, out _) && now == lease;

        internal void Poll()
        {
            RequireOwner();
            ObjectDisposedException.ThrowIf(disposed, this);
            if (stopping?.Invoke() == true ||
                !control.TryGetOpenLease(out var now, out string id, out long? retryAtQpc))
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
                    if (counter < retryAtQpc)
                    {
                        return;
                    }
                    lock (samples)
                    {
                        lease = now;
                    }
                    if (!Open(id))
                    {
                        Close();
                        return;
                    }
                }
                if (counter >= permissionCheck)
                {
                    if (!MicrophoneAllowed())
                    {
                        throw new UnauthorizedAccessException();
                    }
                    permissionCheck = checked(counter + clock.QpcFrequency / 4);
                }
                bool recovering = retryAtQpc.HasValue;
                // Yield even if a driver reports an endless stream of packets.
                for (int i = 0; i < PacketsPerPoll && Current(); i++)
                {
                    Check(reader.GetNextPacketSize(out uint frames));
                    if (frames == 0 || !Current() || AwaitingMixer(counter) || !Read(ref recovering))
                    {
                        break;
                    }
                }
                if (!Current())
                {
                    Close();
                    return;
                }
                // Empty polls can succeed even on a stalled endpoint.
                if (!recovering)
                {
                    Fault = InputFault.None;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException or
                InvalidCastException or OverflowException or ArgumentException or NotSupportedException)
            {
                Fault = ex switch
                {
                    UnauthorizedAccessException => InputFault.Denied,
                    NotSupportedException => InputFault.UnsupportedFormat,
                    _ when ex.HResult == UnsupportedFormat => InputFault.UnsupportedFormat,
                    _ when DeviceUnavailable(ex.HResult) => InputFault.Disconnected,
                    IOException or OverflowException => InputFault.InvalidPacket,
                    _ => InputFault.Client
                };
                bool retryable = Fault is InputFault.Disconnected or InputFault.UnsupportedFormat;
                string error = Fault switch
                {
                    InputFault.UnsupportedFormat => "Microphone format unavailable. Retrying the selected input.",
                    InputFault.InvalidPacket or
                    InputFault.Client => "Microphone stream failed. Reconnect or select another input.",
                    _ => null
                };
                control.Lost(lease, id, Fault == InputFault.Denied ? MicrophoneAccess.Denied : MicrophoneAccess.Missing,
                    error, retryable ? counter + clock.QpcFrequency : null);
                Close();
            }
        }

        // A 1 ms period can fill all 64 slots before the first block is
        // due. Leave the next packet with WASAPI until the mixer frees a
        // slot. Keep polling for loss and permission changes. Once a full
        // 100 ms client buffer is outstanding, enforce the normal failure
        // path even if the mixer never advanced.
        bool AwaitingMixer(long nowQpc)
        {
            const long clientFrames = ClientBuffer100ns * Rate / 10_000_000;
            lock (samples)
            {
                return queue.Count == PacketLimit && clock.SamplesAtQpc(nowQpc, Rate) - next < clientFrames;
            }
        }

        bool Open(string id)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IntPtr format = default;
            try
            {
                if (!MicrophoneAllowed())
                {
                    throw new UnauthorizedAccessException();
                }
                enumerator = CreateEnumerator();
                Check(enumerator.GetDevice(id, out device));
                Check(device.GetId(out string actual));
                if (!ValidId(id) || actual != id || !ActiveInput(device))
                {
                    throw new COMException("Selected input unavailable.", unchecked((int)0x80070490));
                }
                if (!Current())
                {
                    return false;
                }
                client = Activate(device);
                if (!Current())
                {
                    return false;
                }
                Check(client.GetMixFormat(out format));
                _deviceRate = ReadFormat(format).Rate;
                if (!Current())
                {
                    return false;
                }
                Check(InitializeConverted(client, loopback: false));
                if (!Current())
                {
                    return false;
                }
                Guid iid = typeof(IAudioCaptureClient).GUID;
                Check(client.GetService(ref iid, out object service));
                reader = (IAudioCaptureClient)service;
                if (!Current())
                {
                    return false;
                }
                earliest = Counter();
                _lateSinceQpc = null;
                timing = new AudioPacketClock(Rate);
                Check(client.Start());
                started = true;
                permissionCheck = 0;
                return Current();
            }
            finally
            {
                if (format != default)
                {
                    Marshal.FreeCoTaskMem(format);
                }
                Release(device);
                Release(enumerator);
            }
        }

        bool Read(ref bool recovering)
        {
            int hr = reader.GetBuffer(out IntPtr data, out uint size, out uint flags, out ulong position,
                out ulong reference);
            if (hr == Empty)
            {
                return false;
            }
            Check(hr);
            int count, output, released;
            long first, readQpc;
            int skip;
            try
            {
                if (size is 0 or > MaxFrames || (flags & TimestampError) != 0 || reference is 0 or > long.MaxValue)
                {
                    throw new IOException("Invalid microphone packet or timestamp.");
                }
                readQpc = CheckAcquisitionTime(clock, reference);
                count = (int)size;
                if ((flags & Silent) != 0)
                {
                    Array.Clear(packet, 0, count);
                }
                else
                {
                    if (data == default)
                    {
                        throw new IOException("Missing microphone samples.");
                    }
                    Marshal.Copy(data, packet, 0, count);
                    for (int i = 0; i < count; i++)
                    {
                        if (!float.IsFinite(packet[i]))
                        {
                            throw new IOException("Invalid microphone sample.");
                        }
                    }
                }
                long observation = clock.SamplesAtReferenceTime(reference, Rate);
                var mapped = timing.Map(position, count, observation, true, (flags & 1) != 0, _deviceRate);
                // Follow the target PTS without inserting silence or overwriting
                // adjacent PCM. Preserve the one-sample step for short packets.
                // Longer ones can slew one sample per complete 10 ms of input.
                first = mapped.Boundary ? mapped.Start : next;
                output = count;
                if (count >= 3 && !mapped.Boundary)
                {
                    int limit = Math.Max(1, count / (Rate / 100));
                    output += (int)Math.Clamp(checked(mapped.Start - first), -limit, limit);
                }
                next = checked(first + output);
                // The device timestamps are in 100 ns units even on a different
                // QPC frequency. Discard pre-open samples even on a delayed read.
                decimal delta = (decimal)earliest * Rate / clock.QpcFrequency - (decimal)reference * Rate / 10000000;
                skip = (int)Math.Clamp(Math.Ceiling(delta), 0, count);
                if (first < 0)
                {
                    skip = Math.Max(skip, (int)Math.Min(count, checked(-first)));
                }
            }
            finally
            {
                released = reader.ReleaseBuffer(size);
                // Denial must revoke consent even if the packet was bad.
                // Other cleanup failures must not hide a timing fault.
                if ((uint)released == 0x80070005)
                {
                    Check(released);
                }
            }
            Check(released);
            if (!Current())
            {
                return true;
            }
            var dataCopy = skip >= Math.Min(count, output) ? null :
                Fit(packet.AsSpan(skip, count - skip), output - skip);
            lock (samples)
            {
                if (dataCopy == null || next <= consumed)
                {
                    // A delayed Start can release a long backlog in one
                    // drain. Measure how long reads stay behind, independent
                    // of the amount of old audio discarded while catching up.
                    _lateSinceQpc ??= readQpc;
                    if (readQpc - _lateSinceQpc.Value >= clock.QpcFrequency / 10)
                    {
                        throw new IOException("Microphone packets stayed behind the recording clock.");
                    }
                    return true;
                }
                _lateSinceQpc = null;
                if (queue.Count >= PacketLimit || (queue.TryPeek(out var head) && next - head.Start > Rate / 2))
                {
                    throw new IOException("Microphone queue exceeded its time or packet limit.");
                }
                // The mixer can run during the very next native read. Publish
                // the recovered lease and first usable block together.
                if (recovering)
                {
                    if (!control.ConfirmRecovery(ref lease))
                    {
                        return false;
                    }
                    recovering = false;
                }
                queue.Enqueue((first + skip, dataCopy));
                _bufferedEndSample = next;
            }
            return true;
        }

        static float[] Fit(ReadOnlySpan<float> source, int length)
        {
            if (length == source.Length)
            {
                return source.ToArray();
            }
            var result = new float[length];
            result[^1] = source[^1];
            for (int i = 0; i < length - 1; i++)
            {
                double index = i * (source.Length - 1.0) / (length - 1);
                int left = (int)index;
                double fraction = index - left;
                result[i] = (float)(source[left] * (1 - fraction) +
                    source[Math.Min(left + 1, source.Length - 1)] * fraction);
            }
            return result;
        }

        internal void Mix(Span<float> stereo, long start)
        {
            int frames = stereo.Length / 2;
            if (frames is 0 or > MaxFrames || stereo.Length % 2 != 0 || start < 0)
            {
                throw new ArgumentException("Expected up to 100 ms of stereo playback.");
            }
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
                        item.Data.AsSpan((int)(from - item.Start),
                            (int)(until - from)).CopyTo(mono[(int)(from - start)..]);
                        present = true;
                    }
                    if (until == end && item.Start + item.Data.Length > end)
                    {
                        break;
                    }
                    queue.Dequeue();
                }
                control.Mix(stereo, start, present ? mono : default, start, lease);
                consumed = end;
            }
        }

        void RequireOwner()
        {
            if (Thread.CurrentThread != owner)
            {
                throw new InvalidOperationException("Wrong microphone thread.");
            }
        }

        void Close()
        {
            lock (samples)
            {
                lease = default;
                queue.Clear();
                _bufferedEndSample = 0;
            }
            try
            {
                if (started)
                {
                    client.Stop();
                }
            }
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
