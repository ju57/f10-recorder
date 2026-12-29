using System.Runtime.CompilerServices;
using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;

namespace F10Recorder;

internal sealed record ReplayTransportPicture(long PacketOffset, long Pts, bool Idr, int Slices,
    string CodedSha256 = null, string PacketSha256 = null);
internal sealed record ReplayTransportAudio(long PacketOffset, long Pts, int Samples);
internal sealed record ReplayTransportAudioFrame(long Pts, int Bytes, string PayloadSha256);
internal sealed record ReplayTransportTiming(long Offset, long Value, bool Pcr);
internal sealed record ReplayTransportIndex(long Bytes, string Sha256,
    IReadOnlyList<ReplayTransportPicture> Pictures, IReadOnlyList<ReplayTransportAudio> Audio,
    IReadOnlyList<ReplayTransportTiming> Timing, ReadOnlyMemory<byte> Sps, ReadOnlyMemory<byte> Pps,
    IReadOnlyList<ReplayTransportAudioFrame> AudioFrames = null)
{
    // Only the explicit dual-track reader can supply this lane.
    internal ReplayTransportAudioTrack Microphone
    {
        get; init;
    }
}

// Keep this distinct from ReplayTransportIndex. An exporter expecting a mix
// must never consume the first stream of a two-track source by accident.
internal sealed record ReplayTransportAudioTrack(IReadOnlyList<ReplayTransportAudio> Packets,
    IReadOnlyList<ReplayTransportAudioFrame> Frames);
internal sealed record ReplaySeparateTransportIndex(long Bytes, string Sha256,
    IReadOnlyList<ReplayTransportPicture> Pictures, ReplayTransportAudioTrack SystemAudio,
    ReplayTransportAudioTrack Microphone, IReadOnlyList<ReplayTransportTiming> Timing,
    ReadOnlyMemory<byte> Sps, ReadOnlyMemory<byte> Pps)
{
    internal ReplayTransportIndex ForPacketExport() =>
        new(Bytes, Sha256, Pictures, SystemAudio.Packets, Timing, Sps, Pps, SystemAudio.Frames)
        {
            Microphone = this.Microphone
        };
}

// This never certifies decoded pictures/samples or permits publication. VCL
// hashes bind coded source bytes for the proposed closed-output integrity gate;
// they do not prove the source bitstream can decode. The normal publication
// gate compares the final output with source proof; qualification fully decodes.
// One protected read computes SHA and indexes TS/PES/H264/AAC together. The
// caller owns the immutable source lease, storage checks and export lifetime.
internal static class ReplayTransportReader
{
    internal const long TimestampModulus = 1L << 33;
    const int PacketBytes = 188, MaximumRecords = 65536;

    internal static ReplayTransportIndex ReadForExport(Stream source, long expectedBytes, int fps,
        bool audio, AudioTrackLayout layout, Action check) => layout switch
        {
            AudioTrackLayout.Mixed => Read(source, expectedBytes, fps, audio, check),
            AudioTrackLayout.Separate when audio => ReadSeparate(source, expectedBytes, fps, check).ForPacketExport(),
            _ => throw new IOException("Invalid replay input audio layout.")
        };

    internal static ReplayTransportIndex Read(Stream source, long expectedBytes, int fps,
        bool audio, Action checkStorage = null)
    {
        using var scanner = new Scanner(fps, audio ? 1 : 0, checkStorage);
        string hash = Scan(source, expectedBytes, scanner, checkStorage);
        return new(expectedBytes, hash, scanner.Pictures.ToArray(), scanner.Primary?.Packets.ToArray() ?? [],
            scanner.Timing.ToArray(), scanner.Sps, scanner.Pps, scanner.Primary?.Frames.ToArray() ?? []);
    }

    internal static ReplaySeparateTransportIndex ReadSeparate(Stream source, long expectedBytes, int fps,
        Action checkStorage = null)
    {
        using var scanner = new Scanner(fps, 2, checkStorage);
        string hash = Scan(source, expectedBytes, scanner, checkStorage);
        return new(expectedBytes, hash, scanner.Pictures.ToArray(), scanner.Primary.Snapshot(),
            scanner.Mic.Snapshot(), scanner.Timing.ToArray(), scanner.Sps, scanner.Pps);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static string Scan(Stream source, long expectedBytes, Scanner scanner, Action checkStorage)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || expectedBytes <= 0 || expectedBytes % PacketBytes != 0 || expectedBytes > 536870912)
        {
            throw new IOException("Replay transport input is not a bounded complete TS chunk.");
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(PacketBytes * 1024);
        long bytes = 0, packetOffset = 0, checkedAt = Stopwatch.GetTimestamp();
        int pending = 0;
        try
        {
            checkStorage?.Invoke();
            while (true)
            {
                int read = source.Read(buffer, pending, buffer.Length - pending);
                if (read == 0)
                {
                    break;
                }
                hash.AppendData(buffer, pending, read);
                bytes = checked(bytes + read);
                if (bytes > expectedBytes)
                {
                    throw new IOException("Protected replay transport input grew.");
                }
                int count = pending + read, complete = count / PacketBytes * PacketBytes;
                for (int offset = 0; offset < complete; offset += PacketBytes)
                {
                    scanner.Packet(buffer.AsSpan(offset, PacketBytes), packetOffset);
                    packetOffset += PacketBytes;
                    if (Stopwatch.GetElapsedTime(checkedAt).TotalMilliseconds >= 100)
                    {
                        checkStorage?.Invoke();
                        checkedAt = Stopwatch.GetTimestamp();
                    }
                }
                pending = count - complete;
                if (pending != 0)
                {
                    Buffer.BlockCopy(buffer, complete, buffer, 0, pending);
                }
            }
            if (bytes != expectedBytes || pending != 0)
            {
                throw new IOException("Protected replay transport input is truncated.");
            }
            scanner.Complete();
            checkStorage?.Invoke();
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    static long Pts(ReadOnlySpan<byte> value)
    {
        if (value.Length < 5 || (value[0] & 1) == 0 || (value[2] & 1) == 0 || (value[4] & 1) == 0)
        {
            throw new IOException("Replay PES timestamp markers are invalid.");
        }
        return ((long)(value[0] >> 1 & 7) << 30) | ((long)value[1] << 22)
            | ((long)(value[2] >> 1) << 15) | ((long)value[3] << 7) | (uint)(value[4] >> 1);
    }

    sealed class Scanner : IDisposable
    {
        readonly int _step;
        readonly int _audioTracks;
        readonly Dictionary<int, int> _counters = [];
        readonly NalScanner _nals;
        readonly ReplayAvcPictureLayout _layout = new();
        internal readonly AudioScanner Primary, Mic;
        bool _hasPat, _hasPmt, _isVideoActive;
        int _program = -1;
        long _videoOffset, _videoPts;
        int _pcrs, _videoPesBytes, _videoPesExpected;
        internal readonly List<ReplayTransportPicture> Pictures = [];
        internal readonly List<ReplayTransportTiming> Timing = [];
        internal byte[] Sps, Pps;

        internal Scanner(int fps, int audioTracks, Action checkStorage)
        {
            if (fps <= 0 || 90000 % fps != 0)
            {
                throw new NotSupportedException("Replay transport frame clock is unsupported.");
            }
            _step = 90000 / fps;
            _audioTracks = audioTracks;
            if (audioTracks >= 1)
            {
                Primary = new();
            }
            if (audioTracks == 2)
            {
                Mic = new();
            }
            _nals = new NalScanner((type, bytes) =>
            {
                byte[] previous = type == 7 ? Sps : Pps;
                if (previous != null && !previous.AsSpan().SequenceEqual(bytes))
                {
                    throw new NotSupportedException("Replay H264 parameter-set changes require the correctness-first exporter.");
                }
                _layout.Configuration(type, bytes);
                if (type == 7)
                {
                    Sps = bytes;
                }
                else
                {
                    Pps = bytes;
                }
            }, bytes => _layout.Picture(bytes), checkStorage);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void Packet(ReadOnlySpan<byte> packet, long offset)
        {
            if (packet[0] != 0x47 || (packet[1] & 0x80) != 0 || (packet[3] & 0xc0) != 0)
            {
                throw new IOException("Replay TS synchronization, error or scrambling flags are invalid.");
            }
            int pid = ((packet[1] & 31) << 8) | packet[2];
            if (pid == 258 && Mic == null)
            {
                throw new IOException("Unexpected replay microphone stream.");
            }
            if (pid is not (0 or 17 or 256 or 257 or 258 or 4096 or 8191))
            {
                throw new NotSupportedException("Replay TS PID layout requires the correctness-first exporter.");
            }
            int control = packet[3] >> 4 & 3;
            if (control == 0)
            {
                throw new IOException("Replay TS payload control is invalid.");
            }
            bool payload = (control & 1) != 0, adaptation = (control & 2) != 0;
            int start = 4;
            bool discontinuity = false;
            if (adaptation)
            {
                int length = packet[4];
                start += length + 1;
                if (start > PacketBytes)
                {
                    throw new IOException("Replay TS adaptation field is truncated.");
                }
                if (length != 0)
                {
                    discontinuity = (packet[5] & 0x80) != 0;
                    if ((packet[5] & 15) != 0)
                    {
                        throw new NotSupportedException("Replay extended adaptation clocks require the existing exporter.");
                    }
                    if ((packet[5] & 0x10) != 0)
                    {
                        if (length < 7 || (packet[10] & 0x7e) != 0x7e || ((packet[10] & 1) << 8 | packet[11]) > 299)
                        {
                            throw new IOException("Replay PCR field is invalid.");
                        }
                        if (pid != 256)
                        {
                            throw new NotSupportedException("Replay PCR outside the declared video clock PID is unsupported.");
                        }
                        long clock = ((long)packet[6] << 25) | ((long)packet[7] << 17)
                            | ((long)packet[8] << 9) | ((long)packet[9] << 1) | (uint)(packet[10] >> 7);
                        AddTiming(new(offset + 6, clock, true));
                        _pcrs++;
                    }
                }
            }
            if (discontinuity)
            {
                _counters.Remove(pid);
            }
            if (pid != 8191 && payload)
            {
                int counter = packet[3] & 15;
                if (_counters.TryGetValue(pid, out int expected) && counter != expected)
                {
                    throw new IOException("Replay TS continuity is broken.");
                }
                _counters[pid] = (counter + 1) & 15;
            }
            if (!payload || start == PacketBytes)
            {
                return;
            }
            bool begin = (packet[1] & 0x40) != 0;
            ReadOnlySpan<byte> data = packet[start..];
            if (pid is 0 or 4096)
            {
                if (begin)
                {
                    Psi(pid, data);
                }
                return;
            }
            if (pid is not (256 or 257 or 258))
            {
                return;
            }
            var audio = pid == 258 ? Mic : Primary;
            if (pid != 256 && audio == null)
            {
                throw new IOException("Unexpected replay audio stream.");
            }
            if (begin)
            {
                if (pid == 256)
                {
                    CompleteVideo();
                }
                else
                {
                    audio.Complete();
                }
                if (data.Length < 14 || data[0] != 0 || data[1] != 0 || data[2] != 1 || (data[6] & 0xc0) != 0x80
                    || (data[6] & 0x30) != 0 || data[3] != (pid == 256 ? 0xe0 : 0xc0))
                {
                    throw new IOException("Replay PES header is invalid or split.");
                }
                int flags = data[7] >> 6, headerBytes = 9 + data[8];
                if (flags is not (2 or 3) || headerBytes > data.Length || headerBytes < (flags == 3 ? 19 : 14))
                {
                    throw new IOException("Replay PES timing header is incomplete.");
                }
                if ((data[9] >> 4) != flags || flags == 3 && (data[14] >> 4) != 1)
                {
                    throw new IOException("Replay PES timestamp prefix is invalid.");
                }
                if ((data[7] & 63) != 0 || headerBytes != (flags == 3 ? 19 : 14))
                {
                    throw new NotSupportedException("Replay extended PES headers require the existing exporter.");
                }
                long pts = Pts(data[9..]);
                AddTiming(new(offset + start + 9, pts, false));
                if (flags == 3)
                {
                    long dts = Pts(data[14..]);
                    AddTiming(new(offset + start + 14, dts, false));
                    if (dts != pts)
                    {
                        throw new NotSupportedException("Replay B-picture timing requires the correctness-first exporter.");
                    }
                }
                if (pid == 256)
                {
                    _isVideoActive = true;
                    _videoOffset = offset;
                    _videoPts = pts;
                    int pesLength = (data[4] << 8) | data[5];
                    if (pesLength != 0 && pesLength < headerBytes - 6)
                    {
                        throw new IOException("Replay video PES length is invalid.");
                    }
                    _videoPesExpected = pesLength == 0 ? -1 : pesLength - (headerBytes - 6);
                    _videoPesBytes = 0;
                }
                else
                {
                    int pesLength = (data[4] << 8) | data[5];
                    if (pesLength == 0 || pesLength < headerBytes - 6)
                    {
                        throw new IOException("Replay AAC PES length is invalid.");
                    }
                    audio.Begin(offset, pts, pesLength - (headerBytes - 6));
                }
                data = data[headerBytes..];
            }
            if (pid == 256)
            {
                if (!_isVideoActive)
                {
                    throw new IOException("Replay video begins inside a PES packet.");
                }
                _videoPesBytes = checked(_videoPesBytes + data.Length);
                if (_videoPesExpected >= 0 && _videoPesBytes > _videoPesExpected)
                {
                    throw new IOException("Replay video PES exceeds its declared payload.");
                }
                _nals.Feed(data);
            }
            else
            {
                audio.Feed(data);
            }
        }

        void AddTiming(ReplayTransportTiming timing)
        {
            if (Timing.Count >= MaximumRecords)
            {
                throw new IOException("Replay TS timing index exceeds its bound.");
            }
            Timing.Add(timing);
        }

        void CompleteVideo()
        {
            if (!_isVideoActive)
            {
                return;
            }
            if (_videoPesExpected >= 0 && _videoPesBytes != _videoPesExpected)
            {
                throw new IOException("Replay video PES is incomplete.");
            }
            _nals.Complete();
            if (Pictures.Count == 0 && (!_nals.Idr || Sps == null || Pps == null))
            {
                throw new IOException("Replay chunk does not start with an independent configured IDR.");
            }
            if (Pictures.Count >= 14400)
            {
                throw new IOException("Replay picture index exceeds its bound.");
            }
            if (Pictures.Count != 0 && ((_videoPts - Pictures[^1].Pts + TimestampModulus) % TimestampModulus) != _step)
            {
                throw new NotSupportedException("Replay picture clock requires the correctness-first exporter.");
            }
            Pictures.Add(new(_videoOffset, _videoPts, _nals.Idr, _nals.Slices, _nals.CodedSha256, _nals.PacketSha256));
            _nals.Reset();
            _isVideoActive = false;
        }

        public void Dispose() => _nals.Dispose();

        internal void Complete()
        {
            CompleteVideo();
            Primary?.Complete();
            Mic?.Complete();
            if (!_hasPat || !_hasPmt || Pictures.Count == 0 || _pcrs == 0 || Primary?.Packets.Count == 0 ||
                Mic?.Packets.Count == 0)
            {
                throw new IOException("Replay TS is missing complete program, clock, video or audio information.");
            }
            // PES grouping differs with encoded size. Compare the actual AAC
            // timeline. Each individual's contiguity was checked at every PES.
            if (Mic != null && (Primary.Frames.Count != Mic.Frames.Count || Primary.Frames[0].Pts != Mic.Frames[0].Pts))
            {
                throw new IOException("Replay audio tracks have different sample coverage.");
            }
        }

        void Psi(int pid, ReadOnlySpan<byte> payload)
        {
            int start = payload[0] + 1;
            if (start + 3 > payload.Length)
            {
                throw new IOException("Replay PSI pointer is invalid.");
            }
            var section = payload[start..];
            int length = 3 + (((section[1] & 15) << 8) | section[2]);
            if (length > section.Length)
            {
                throw new NotSupportedException("Multi-packet replay PSI requires the correctness-first exporter.");
            }
            section = section[..length];
            if (section.Length < 12 || Crc(section) != 0)
            {
                throw new IOException("Replay PSI CRC is invalid.");
            }
            if ((section[1] & 0xf0) != 0xb0 || (section[5] & 0xc0) != 0xc0 || section[6] > section[7])
            {
                throw new IOException("Replay PSI syntax/reserved/section fields are invalid.");
            }
            if ((section[5] & 1) == 0 || section[6] != 0 || section[7] != 0)
            {
                throw new NotSupportedException("Replay future or multisection program tables require the existing exporter.");
            }
            if (pid == 0)
            {
                if (section[0] != 0 || section.Length != 16 || (section[8] == 0 && section[9] == 0)
                    || (((section[10] & 31) << 8) | section[11]) != 4096)
                {
                    throw new NotSupportedException("Replay PAT program layout is unsupported.");
                }
                if ((section[10] & 0xe0) != 0xe0)
                {
                    throw new IOException("Replay PAT reserved PID bits are invalid.");
                }
                int identity = (section[8] << 8) | section[9];
                if (_program >= 0 && _program != identity)
                {
                    throw new NotSupportedException("Replay program identity changed.");
                }
                _program = identity;
                _hasPat = true;
                return;
            }
            if (!_hasPat || ((section[3] << 8) | section[4]) != _program)
            {
                throw new IOException("Replay PMT does not match its current PAT program.");
            }
            if (section[0] != 2 || section.Length < 16 || (((section[8] & 31) << 8) | section[9]) != 256)
            {
                throw new NotSupportedException("Replay PMT clock layout is unsupported.");
            }
            if ((section[8] & 0xe0) != 0xe0 || (section[10] & 0xf0) != 0xf0)
            {
                throw new IOException("Replay PMT reserved bits are invalid.");
            }
            int position = 12 + (((section[10] & 15) << 8) | section[11]);
            bool video = false;
            int audio = 0;
            while (position < section.Length - 4)
            {
                if (position + 5 > section.Length - 4)
                {
                    throw new IOException("Replay PMT stream descriptor is truncated.");
                }
                if ((section[position + 1] & 0xe0) != 0xe0 || (section[position + 3] & 0xf0) != 0xf0)
                {
                    throw new IOException("Replay PMT stream reserved bits are invalid.");
                }
                int identity = ((section[position + 1] & 31) << 8) | section[position + 2];
                if (section[position] == 27 && identity == 256 && !video)
                {
                    video = true;
                }
                else if (section[position] == 15)
                {
                    // Reject a schema mismatch before exact fallback can map the declared layout.
                    if (audio >= _audioTracks || identity != 257 + audio)
                    {
                        throw new IOException("Replay AAC track count or order differs from the declared layout.");
                    }
                    audio++;
                }
                else
                {
                    throw new NotSupportedException("Replay PMT codec layout is unsupported.");
                }
                position += 5 + (((section[position + 3] & 15) << 8) | section[position + 4]);
            }
            if (position != section.Length - 4 || !video || audio != _audioTracks)
            {
                throw new IOException("Replay PMT stream coverage is incomplete.");
            }
            _hasPmt = true;
        }

        static uint Crc(ReadOnlySpan<byte> bytes)
        {
            uint crc = uint.MaxValue;
            foreach (byte value in bytes)
            {
                crc ^= (uint)value << 24;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc << 1) ^ ((crc & 0x80000000) != 0 ? 0x04c11db7u : 0);
                }
            }
            return crc;
        }
    }

    sealed class NalScanner(Action<int, byte[]> configuration, Action<byte[]> picture,
        Action checkStorage) : IDisposable
    {
        int _zeros, _type = -1;
        bool _hasPrefix, _hasAud;
        readonly List<byte> _parameter = [];
        readonly List<byte> _header = [];
        readonly IncrementalHash _codedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        readonly IncrementalHash _packetHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        readonly byte[] _codedBuffer = ArrayPool<byte>.Shared.Rent(65536);
        int _codedPending;
        long _hashCheckedAt = Stopwatch.GetTimestamp();
        internal string CodedSha256;
        internal string PacketSha256;
        long _nalBytes;
        internal bool Idr;
        internal int Slices;
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void Feed(ReadOnlySpan<byte> bytes)
        {
            int position = 0;
            while (position < bytes.Length)
            {
                if (_type >= 0 && _type is not (7 or 8 or 9) && (_type is not (1 or 5) || _header.Count >= 64) &&
                    _zeros == 0)
                {
                    int next = bytes[position..].IndexOf((byte)0);
                    Hash(bytes.Slice(position, next < 0 ? bytes.Length - position : next));
                    if (next < 0)
                    {
                        return;
                    }
                    position += next;
                }
                byte value = bytes[position++];
                if (value == 0)
                {
                    _zeros++;
                    continue;
                }
                if (value == 1 && _zeros >= 2)
                {
                    FinishNal();
                    _type = -1;
                    _hasPrefix = true;
                    _zeros = 0;
                    continue;
                }
                if (_type < 0)
                {
                    if (!_hasPrefix || (value & 0x80) != 0 || (value & 31) == 0)
                    {
                        throw new IOException("Replay H264 AnnexB header is invalid.");
                    }
                    _type = value & 31;
                    _hasPrefix = false;
                    if (_type is 6 or 9 or 12 && (value & 0x60) != 0)
                    {
                        throw new IOException("Replay AVC non-reference metadata has invalid reference flags.");
                    }
                    if (!_hasAud && _type != 9)
                    {
                        throw new NotSupportedException("Replay AVC PES must begin with an access-unit delimiter.");
                    }
                    if (_type == 9)
                    {
                        if (_hasAud)
                        {
                            throw new NotSupportedException("Replay AVC PES contains more than one access unit.");
                        }
                        _hasAud = true;
                    }
                    if (_type is 1 or 5)
                    {
                        if (Slices != 0)
                        {
                            throw new NotSupportedException("Replay AVC multiple slices/pictures per PES require the existing exporter.");
                        }
                        bool idr = _type == 5;
                        Idr = idr;
                        Slices++;
                    }
                    else if (_type is not (6 or 7 or 8 or 9 or 12))
                    {
                        throw new NotSupportedException("Replay AVC extension/end/partition NAL layout requires the existing exporter.");
                    }
                    if (Slices != 0 && _type is 6 or 7 or 8)
                    {
                        throw new NotSupportedException("Replay AVC metadata after a picture requires the existing exporter.");
                    }
                    if (_type is 7 or 8)
                    {
                        _parameter.Add(value);
                    }
                    if (_type is 1 or 5 or 9)
                    {
                        _header.Add(value);
                    }
                    HashByte(value);
                }
                else if (_type is 7 or 8)
                {
                    if (_parameter.Count + _zeros + 1 > 65536)
                    {
                        throw new IOException("Replay H264 configuration exceeds its bound.");
                    }
                    for (int n = 0; n < _zeros; n++)
                    {
                        _parameter.Add(0);
                    }
                    _parameter.Add(value);
                    HashZeros(_zeros);
                    HashByte(value);
                }
                else if (_type is 1 or 5 or 9)
                {
                    for (int n = 0; n < _zeros && _header.Count < 64; n++)
                    {
                        _header.Add(0);
                    }
                    if (_header.Count < 64)
                    {
                        _header.Add(value);
                    }
                    HashZeros(_zeros);
                    HashByte(value);
                }
                else
                {
                    HashZeros(_zeros);
                    HashByte(value);
                }
                _zeros = 0;
            }
        }
        void FinishNal()
        {
            if (_type is 7 or 8)
            {
                configuration(_type, _parameter.ToArray());
                _parameter.Clear();
            }
            if (_type is 1 or 5)
            {
                picture(_header.ToArray());
            }
            if (_type >= 0)
            {
                FlushHash();
                byte[] digest = _codedHash.GetHashAndReset();
                ReplayCodedPacketHash.Append(_packetHash, _nalBytes, digest);
                _nalBytes = 0;
                if (_type is 1 or 5)
                {
                    CodedSha256 = Convert.ToHexString(digest);
                }
            }
            if (_type == 9 && (_header.Count != 2 || (_header[1] & 31) != 16))
            {
                throw new IOException("Replay AVC access-unit delimiter is invalid.");
            }
            _header.Clear();
        }
        internal void Complete()
        {
            FinishNal();
            if (!_hasAud || Slices != 1 || _hasPrefix)
            {
                throw new IOException("Replay PES has no complete supported primary picture.");
            }
            PacketSha256 = Convert.ToHexString(_packetHash.GetHashAndReset());
        }
        // AnnexB start codes and trailing_zero_8bits are container framing, not
        // VCL bytes. Pending zeros are committed only when followed by a coded
        // nonzero byte. The final MP4 comparison must use this same canonical
        // trailing-zero rule; it may not hash only the parsed picture header.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Hash(ReadOnlySpan<byte> bytes)
        {
            _nalBytes = checked(_nalBytes + bytes.Length);
            while (!bytes.IsEmpty)
            {
                int count = Math.Min(bytes.Length, _codedBuffer.Length - _codedPending);
                bytes[..count].CopyTo(_codedBuffer.AsSpan(_codedPending));
                _codedPending += count;
                bytes = bytes[count..];
                if (_codedPending == _codedBuffer.Length)
                {
                    FlushHash();
                }
            }
        }
        void HashByte(byte value)
        {
            _nalBytes++;
            _codedBuffer[_codedPending++] = value;
            if (_codedPending == _codedBuffer.Length)
            {
                FlushHash();
            }
        }
        void HashZeros(int count)
        {
            _nalBytes = checked(_nalBytes + count);
            // A deferred run can span many TS packets. Do not commit a large
            // run inside one Packet call without reaching the caller's guard.
            if (count >= _codedBuffer.Length)
            {
                checkStorage?.Invoke();
                _hashCheckedAt = Stopwatch.GetTimestamp();
            }
            while (count > 0)
            {
                int take = Math.Min(count, _codedBuffer.Length - _codedPending);
                _codedBuffer.AsSpan(_codedPending, take).Clear();
                _codedPending += take;
                count -= take;
                if (_codedPending == _codedBuffer.Length)
                {
                    FlushHash();
                }
            }
        }
        void FlushHash()
        {
            if (_codedPending == 0)
            {
                return;
            }
            _codedHash.AppendData(_codedBuffer, 0, _codedPending);
            _codedPending = 0;
            if (Stopwatch.GetElapsedTime(_hashCheckedAt).TotalMilliseconds >= 100)
            {
                checkStorage?.Invoke();
                _hashCheckedAt = Stopwatch.GetTimestamp();
            }
        }
        internal void Reset()
        {
            _zeros = 0;
            _type = -1;
            _hasPrefix = false;
            _hasAud = false;
            Idr = false;
            Slices = 0;
            CodedSha256 = null;
            PacketSha256 = null;
            _parameter.Clear();
            _header.Clear();
        }
        public void Dispose()
        {
            _codedHash.Dispose();
            _packetHash.Dispose();
            ArrayPool<byte>.Shared.Return(_codedBuffer);
        }
    }

    sealed class AudioScanner
    {
        readonly AdtsScanner _adts;
        internal readonly List<ReplayTransportAudio> Packets = [];
        internal readonly List<ReplayTransportAudioFrame> Frames = [];
        long _offset, _pts;
        int _remaining;
        bool _isActive;

        internal AudioScanner()
        {
            _adts = new AdtsScanner((number, bytes, digest) =>
            {
                if (Frames.Count >= MaximumRecords)
                {
                    throw new IOException("Replay AAC frame evidence exceeds its bound.");
                }
                Frames.Add(new((_pts + number * 1920L) % TimestampModulus, bytes, digest));
            });
        }

        internal void Begin(long offset, long pts, int length)
        {
            _offset = offset;
            _pts = pts;
            _remaining = length;
            _isActive = true;
        }

        internal void Feed(ReadOnlySpan<byte> data)
        {
            if (!_isActive)
            {
                throw new IOException("Replay audio begins inside a PES packet.");
            }
            _remaining -= data.Length;
            if (_remaining < 0)
            {
                throw new IOException("Replay AAC PES exceeds its declared payload.");
            }
            _adts.Feed(data);
        }

        internal void Complete()
        {
            if (!_isActive)
            {
                return;
            }
            if (_remaining != 0)
            {
                throw new IOException("Replay AAC PES is incomplete.");
            }
            int samples = _adts.Complete();
            if (Packets.Count >= 14400)
            {
                throw new IOException("Replay audio index exceeds its bound.");
            }
            if (Packets.Count != 0 && _pts != (Packets[^1].Pts +
                Packets[^1].Samples * 90000L / 48000) % TimestampModulus)
            {
                throw new IOException("Replay AAC sample clock has a gap or overlap.");
            }
            Packets.Add(new(_offset, _pts, samples));
            _isActive = false;
        }

        internal ReplayTransportAudioTrack Snapshot() => new(Packets.ToArray(), Frames.ToArray());
    }

    sealed class AdtsScanner(Action<int, int, string> frame)
    {
        readonly byte[] _header = new byte[7];
        readonly byte[] _coded = new byte[8192];
        int _headerBytes, _remaining, _samples, _codedBytes, _crcBytes;
        internal void Feed(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                if (_remaining != 0)
                {
                    int count = Math.Min(_remaining, data.Length), skip = Math.Min(_crcBytes, count);
                    data.Slice(skip, count - skip).CopyTo(_coded.AsSpan(_codedBytes));
                    _codedBytes += count - skip;
                    _crcBytes -= skip;
                    _remaining -= count;
                    data = data[count..];
                    if (_remaining == 0)
                    {
                        if (_codedBytes == 0)
                        {
                            throw new IOException("Replay AAC frame has no coded payload.");
                        }
                        frame(_samples / 1024 - 1, _codedBytes, Convert.ToHexString(SHA256.HashData(_coded.AsSpan(0,
                            _codedBytes))));
                        _codedBytes = 0;
                    }
                    continue;
                }
                int copy = Math.Min(7 - _headerBytes, data.Length);
                data[..copy].CopyTo(_header.AsSpan(_headerBytes));
                _headerBytes += copy;
                data = data[copy..];
                if (_headerBytes != 7)
                {
                    continue;
                }
                if (_header[0] != 255 || (_header[1] & 0xf6) != 0xf0 || ((_header[2] >> 2) & 15) is 13 or 14 or 15)
                {
                    throw new IOException("Replay ADTS synchronization, layer or sample-rate index is invalid.");
                }
                if (_header[2] >> 6 != 1 || ((_header[2] >> 2) & 15) != 3
                    || (((_header[2] & 1) << 2) | (_header[3] >> 6)) != 2 || (_header[6] & 3) != 0)
                {
                    throw new NotSupportedException("Replay audio is not single-block AAC-LC48k stereo.");
                }
                int length = ((_header[3] & 3) << 11) | (_header[4] << 3) | (_header[5] >> 5);
                _crcBytes = (_header[1] & 1) != 0 ? 0 : 2;
                if (length <= 7 + _crcBytes)
                {
                    throw new IOException("Replay ADTS length is invalid.");
                }
                _remaining = length - 7;
                _headerBytes = 0;
                _samples = checked(_samples + 1024);
            }
        }
        internal int Complete()
        {
            if (_headerBytes != 0 || _remaining != 0 || _samples == 0)
            {
                throw new IOException("Replay AAC frame is incomplete across its PES boundary.");
            }
            int result = _samples;
            _samples = 0;
            return result;
        }
    }
}
