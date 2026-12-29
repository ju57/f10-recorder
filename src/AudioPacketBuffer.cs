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
        readonly Queue<Packet> _packets = new Queue<Packet>();
        readonly AudioPacketClock _clock;
        readonly TimestampedAudio _transport;
        readonly Action<byte[], int, int, long> _mix;
        readonly int _rate, _align;
        readonly long _initial;
        readonly byte[] _silence;
        byte[] _microphone;
        readonly bool _isUnsigned;
        long _written, _idleEnd;
        bool _hasEmittedIdle;

        internal AudioPacketBuffer(Stream output, int sampleRate, int channels, string format, long initialSample,
            Action<byte[], int, int, long> mix = null, AudioTrackLayout layout = AudioTrackLayout.Mixed)
        {
            if (layout == AudioTrackLayout.Separate)
            {
                if (mix == null)
                {
                    throw new ArgumentNullException(nameof(mix));
                }
                _microphone = Array.Empty<byte>();
            }
            _mix = mix;
            _rate = sampleRate;
            int bytes = format == "u8" ? 1 : format == "s16le" ? 2 : format == "s24le" ? 3 : 4;
            _align = checked(bytes * channels);
            _clock = new AudioPacketClock(_rate);
            _transport = new TimestampedAudio(output, _rate, channels, format, layout);
            _initial = _written = Math.Max(0, initialSample);
            _isUnsigned = format == "u8";
            _silence = new byte[Math.Max(_align, (_rate / 100) * _align)];
            FillSilence(_silence);
        }

        internal void Add(byte[] data, ulong devicePosition, long qpcSample, uint flags, bool timestampValid,
            int deviceRate = 0, long? retryStartSample = null)
        {
            if (data == null || data.Length == 0 || data.Length % _align != 0)
            {
                throw new IOException("Invalid native PCM payload.");
            }
            // Some loopback endpoints pause their device frame counter while
            // idle. Once idle PCM has been emitted, a trustworthy QPC must
            // reanchor resumed audio even if the counter resumes contiguously.
            var time = _clock.Map(devicePosition, data.Length / _align, qpcSample, timestampValid,
                (flags & 1) != 0 || (_hasEmittedIdle && _packets.Count == 0), deviceRate);
            _hasEmittedIdle = false;
            // Only the first drain of a blocked Start can overlap the
            // recovery writer's silence. Validate even the discarded prefix
            // on the acquisition clock. Preserve any still-undelivered tail.
            int skip = 0;
            if (retryStartSample.HasValue && timestampValid && time.Start >= retryStartSample.Value && time.Start < _idleEnd)
            {
                if (_idleEnd - time.Start >= data.Length / _align)
                {
                    return;
                }
                skip = (int)(_idleEnd - time.Start);
            }
            if ((flags & 2) != 0)
            {
                FillSilence(data);
            }
            _packets.Enqueue(new Packet
            {
                Start = time.Start,
                Data = data,
                Boundary = time.Boundary,
                Skip = skip
            });
            if (_packets.Count > 1000)
            {
                throw new IOException("Audio output cannot keep up with capture.");
            }
        }

        internal void Advance(long target, long? microphoneEndSample = null, long idleMarginSamples = 0)
        {
            if (target - Math.Max(_written, _initial) > _rate * 2L)
            {
                throw new IOException("Audio capture fell behind the system clock; capture must restart.");
            }
            // A 100 ms microphone period can become readable just after
            // playback is due. Give the input owner 20 ms after the end
            // of each slice to poll. Never wait on the driver here.
            long readyEndSample = Math.Max(microphoneEndSample ?? long.MaxValue, target - _rate / 50);
            while (_packets.TryPeek(out var packet) && packet.Start + packet.Skip <= target)
            {
                int frames = packet.Data.Length / _align;
                int offset = packet.Start < 0
                    ? Math.Max(packet.Skip, (int)Math.Min(frames, -packet.Start)) : packet.Skip;
                if (offset == frames)
                {
                    _packets.Dequeue();
                    continue;
                }
                long start = packet.Start + offset;
                if (start < _idleEnd)
                {
                    throw new IOException("Native audio arrived after its idle range was emitted; capture must restart.");
                }
                // A long render packet can span more microphone packets than
                // the input queue holds. Deliver it at the same cadence as
                // idle PCM so the input can refill between mixer calls. Split
                // the last two slices evenly to avoid a tiny final PTS step.
                int count = frames - offset;
                int period = _silence.Length / _align;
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
                WritePacket(packet.Data, offset * _align, count * _align, start);
                _written = start + count;
                packet.Skip = offset + count;
                packet.Boundary = false;
                if (packet.Skip == frames)
                {
                    _packets.Dequeue();
                }
            }
            // Only inferred idle time needs a margin. A queued boundary
            // already locates the next packet on the acquisition clock.
            long silenceTarget = _packets.Count == 0 ? target - idleMarginSamples :
                _packets.Peek().Boundary ? Math.Min(target, _packets.Peek().Start) : _written;
            silenceTarget = Math.Min(silenceTarget, readyEndSample);
            if (silenceTarget > _written)
            {
                WriteSilence(silenceTarget);
                _idleEnd = _written;
                // Padding before an already queued resume does not establish
                // another idle transition. Its acquisition anchor is known.
                _hasEmittedIdle = _packets.Count == 0;
            }
        }

        void WritePacket(byte[] playback, int offset, int count, long start)
        {
            if (_microphone == null)
            {
                _mix?.Invoke(playback, offset, count, start);
            }
            else
            {
                // The input mixer adds only authorized samples. Start at silence
                // for every packet, including overlaps and disabled intervals.
                if (_microphone.Length < count)
                {
                    _microphone = new byte[count];
                }
                else
                {
                    Array.Clear(_microphone, 0, count);
                }
                _mix(_microphone, 0, count, start);
            }
            _transport.WriteAcquired(playback, offset, count, start, _microphone);
        }

        void WriteSilence(long end)
        {
            while (_written < end)
            {
                int count = (int)Math.Min(end - _written, _silence.Length / _align);
                if (_mix != null && _microphone == null)
                {
                    // This scratch block is reused, including immediately after mute.
                    Array.Clear(_silence, 0, count * _align);
                    if (_isUnsigned)
                    {
                        FillSilence(_silence);
                    }
                }
                WritePacket(_silence, 0, count * _align, _written);
                _written += count;
            }
        }
        void FillSilence(byte[] data)
        {
            if (_isUnsigned)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    data[i] = 128;
                }
            }
        }
    }
}
