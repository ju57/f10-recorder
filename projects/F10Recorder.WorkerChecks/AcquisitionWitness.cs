#nullable enable
namespace F10Recorder;

// Only bytes received before publication starts can prove overlap. A frame's
// decoded counter must also be painted after acceptance, excluding old backlog.
internal sealed class AcquisitionWitness
{
    internal sealed record Prefix(int Segment, long Received, byte[] Payload);
    readonly Dictionary<int, MemoryStream> _buffers = [];
    readonly List<(int Segment, int Length, long Received)> _observations = [];

    internal void Record(int index, ReadOnlySpan<byte> payload, long received)
    {
        lock (_buffers)
        {
            if (!_buffers.TryGetValue(index, out var buffer))
            {
                _buffers.Add(index, buffer = new());
            }
            if (_observations.Count >= 65536 || buffer.Length + payload.Length > 8 << 20)
            {
                throw new IOException("Private segment witness capacity reached.");
            }
            buffer.Write(payload);
            _observations.Add((index, (int)buffer.Length, received));
        }
    }

    internal Prefix[] During(long accepted, long publicationStarted)
    {
        lock (_buffers)
        {
            return _observations.Where(row => row.Received > accepted && row.Received < publicationStarted)
                .GroupBy(row => row.Segment)
                .Select(group => group.Last())
                .OrderByDescending(row => row.Received)
                .Take(3)
                .Select(row => new Prefix(row.Segment, row.Received,
                    _buffers[row.Segment].GetBuffer().AsSpan(0, row.Length / 188 * 188).ToArray()))
                .ToArray();
        }
    }
}
