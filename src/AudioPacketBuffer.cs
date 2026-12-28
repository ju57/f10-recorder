using System;
using System.Collections.Generic;
using System.IO;

namespace F10Recorder
{
    // Bounded native packet delivery, independently testable without an endpoint.
    // A device boundary/real inactivity may need silence; clock jitter may not.
    internal sealed class AudioPacketBuffer
    {
        sealed class Packet
        {
            internal long Start;
            internal byte[] Data;
            internal bool Boundary;
            internal int Skip;
        }
        readonly Queue<Packet> packets = new Queue<Packet>();
        readonly AudioPacketClock clock;
        readonly TimestampedAudio transport;
        readonly Action<byte[], int, int, long> mix;
        readonly int rate, align;
        readonly long initial;
        readonly byte[] silence;
        byte[] microphone;
        readonly bool unsigned;
        long written, idleEnd;
        bool emittedIdle;

        internal AudioPacketBuffer(Stream output, int sampleRate, int channels, string format, long initialSample,
            Action<byte[], int, int, long> mix = null, AudioTrackLayout layout = AudioTrackLayout.Mixed)
        {
            if (layout == AudioTrackLayout.Separate)
            {
                if (mix == null)
                {
                    throw new ArgumentNullException(nameof(mix));
                }
                microphone = Array.Empty<byte>();
            }
            this.mix = mix;
            rate = sampleRate;
            int bytes = format == "u8" ? 1 : format == "s16le" ? 2 : format == "s24le" ? 3 : 4;
            align = checked(bytes * channels);
            clock = new AudioPacketClock(rate);
            transport = new TimestampedAudio(output, rate, channels, format, layout);
            initial = written = Math.Max(0, initialSample);
            unsigned = format == "u8";
            silence = new byte[Math.Max(align, (rate / 100) * align)];
            FillSilence(silence);
        }

        internal void Add(byte[] data, ulong devicePosition, long qpcSample, uint flags, bool timestampValid,
            int deviceRate = 0, long? retryStartSample = null)
        {
            if (data == null || data.Length == 0 || data.Length % align != 0)
            {
                throw new IOException("Invalid native PCM payload.");
            }
            // Some loopback endpoints pause their device frame counter while
            // idle. Once idle PCM has been emitted, a trustworthy QPC must
            // reanchor resumed audio even if the counter resumes contiguously.
            var time = clock.Map(devicePosition, data.Length / align, qpcSample, timestampValid,
                (flags & 1) != 0 || (emittedIdle && packets.Count == 0), deviceRate);
            emittedIdle = false;
            // Only the first drain of a blocked Start can overlap the
            // recovery writer's silence. Validate even the discarded prefix
            // on the acquisition clock. Preserve any still-undelivered tail.
            int skip = 0;
            if (retryStartSample.HasValue && timestampValid && time.Start >= retryStartSample.Value && time.Start < idleEnd)
            {
                if (idleEnd - time.Start >= data.Length / align)
                {
                    return;
                }
                skip = (int)(idleEnd - time.Start);
            }
            if ((flags & 2) != 0)
            {
                FillSilence(data);
            }
            packets.Enqueue(new Packet
            {
                Start = time.Start,
                Data = data,
                Boundary = time.Boundary,
                Skip = skip
            });
            if (packets.Count > 1000)
            {
                throw new IOException("Audio output cannot keep up with capture.");
            }
        }

        internal void Advance(long target, long? microphoneEndSample = null, long idleMarginSamples = 0)
        {
            if (target - Math.Max(written, initial) > rate * 2L)
            {
                throw new IOException("Audio capture fell behind the system clock; capture must restart.");
            }
            // A 100 ms microphone period can become readable just after
            // playback is due. Give the input owner 20 ms after the end
            // of each slice to poll. Never wait on the driver here.
            long readyEndSample = Math.Max(microphoneEndSample ?? long.MaxValue, target - rate / 50);
            while (packets.TryPeek(out var packet) && packet.Start + packet.Skip <= target)
            {
                int frames = packet.Data.Length / align;
                int offset = packet.Start < 0
                    ? Math.Max(packet.Skip, (int)Math.Min(frames, -packet.Start)) : packet.Skip;
                if (offset == frames)
                {
                    packets.Dequeue();
                    continue;
                }
                long start = packet.Start + offset;
                if (start < idleEnd)
                {
                    throw new IOException("Native audio arrived after its idle range was emitted; capture must restart.");
                }
                // A long render packet can span more microphone packets than
                // the input queue holds. Deliver it at the same cadence as
                // idle PCM so the input can refill between mixer calls. Split
                // the last two slices evenly to avoid a tiny final PTS step.
                int count = frames - offset;
                int period = silence.Length / align;
                if (microphoneEndSample.HasValue && count > period)
                {
                    count = Math.Min(period, count / 2);
                }
                if (start + count > readyEndSample)
                {
                    break;
                }
                if (packet.Boundary)
                {
                    WriteSilence(start);
                }
                WritePacket(packet.Data, offset * align, count * align, start);
                written = start + count;
                packet.Skip = offset + count;
                packet.Boundary = false;
                if (packet.Skip == frames)
                {
                    packets.Dequeue();
                }
            }
            // Only inferred idle time needs a margin. A queued boundary
            // already locates the next packet on the acquisition clock.
            long silenceTarget = packets.Count == 0 ? target - idleMarginSamples :
                packets.Peek().Boundary ? Math.Min(target, packets.Peek().Start) : written;
            silenceTarget = Math.Min(silenceTarget, readyEndSample);
            if (silenceTarget > written)
            {
                WriteSilence(silenceTarget);
                idleEnd = written;
                // Padding before an already queued resume does not establish
                // another idle transition. Its acquisition anchor is known.
                emittedIdle = packets.Count == 0;
            }
        }

        void WritePacket(byte[] playback, int offset, int count, long start)
        {
            if (microphone == null)
            {
                mix?.Invoke(playback, offset, count, start);
            }
            else
            {
                // The input mixer adds only authorized samples. Start at silence
                // for every packet, including overlaps and disabled intervals.
                if (microphone.Length < count)
                {
                    microphone = new byte[count];
                }
                else
                {
                    Array.Clear(microphone, 0, count);
                }
                mix(microphone, 0, count, start);
            }
            transport.WriteAcquired(playback, offset, count, start, microphone);
        }

        void WriteSilence(long end)
        {
            while (written < end)
            {
                int count = (int)Math.Min(end - written, silence.Length / align);
                if (mix != null && microphone == null)
                {
                    // This scratch block is reused, including immediately after mute.
                    Array.Clear(silence, 0, count * align);
                    if (unsigned)
                    {
                        FillSilence(silence);
                    }
                }
                WritePacket(silence, 0, count * align, written);
                written += count;
            }
        }
        void FillSilence(byte[] data)
        {
            if (unsigned)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    data[i] = 128;
                }
            }
        }
    }
}
