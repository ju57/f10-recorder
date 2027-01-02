using System.Security.Cryptography;

namespace F10Recorder;

// Read only the writer's completed list. Never discover chunks by globbing,
// touch the open tail or hash files in the timing loop.
internal sealed class PlaybackRecoverySegments(string directory, bool excludeInitial = false)
{
    internal sealed record Closed(string File, double Start, double End, long Bytes, string Sha256);
    readonly List<(string Path, double Start, double End, long Bytes, DateTime Write)> _seen = [];
    long _advanced;

    internal bool Observe(IReadOnlyList<Segment> list, long timestamp, long frequency)
    {
        // ReplayCache excludes the native startup chunk even when the CSV
        // still lists it. No later omission is allowed.
        int first = excludeInitial ? 1 : 0;
        if (frequency <= 0 || timestamp <= 0 || list.Count < _seen.Count || list.Count > 64)
        {
            throw new InvalidDataException("Invalid retained history");
        }
        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i];
            string path = Path.Combine(directory, $"chunk-{i:D9}.ts");
            if (s.Path != path || !double.IsFinite(s.Start) || !double.IsFinite(s.End)
                || s.Start < 0 || s.End <= s.Start || s.End > 60
                || Math.Abs(s.Start - (i == 0 ? 0 : list[i - 1].End)) > 1d / 60)
            {
                throw new InvalidDataException("Noncontiguous closed segments");
            }
            if (i < _seen.Count)
            {
                var previous = _seen[i];
                if ((previous.Path, previous.Start, previous.End) != (path, s.Start, s.End))
                {
                    throw new InvalidDataException("Changed closed segment");
                }
                continue;
            }
            if (i < first)
            {
                _seen.Add((path, s.Start, s.End, 0, default));
                continue;
            }
            var file = new FileInfo(path);
            if (!file.Exists || file.Length <= 0 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidDataException("Missing closed segment");
            }
            _seen.Add((path, s.Start, s.End, file.Length, file.LastWriteTimeUtc));
            _advanced = timestamp;
        }
        return _seen.Count > first && timestamp >= _advanced && (timestamp - _advanced) / (double)frequency <= 1.5;
    }

    // Only the owner calls this after a normal worker join. A file inventory
    // establishes coverage for the decoder, never picture or audio validity.
    internal Closed[] Seal(IReadOnlyList<Segment> final, bool joined, bool producerAbsent, double through, double from = 0)
    {
        int first = excludeInitial ? 1 : 0;
        if (!joined || !producerAbsent || !double.IsFinite(through) || !double.IsFinite(from)
            || through <= from || _seen.Count <= first || _seen[first].Start > from)
        {
            throw new InvalidDataException("Unconfirmed recovery closure");
        }
        Observe(final, System.Diagnostics.Stopwatch.GetTimestamp(), System.Diagnostics.Stopwatch.Frequency);
        if (_seen[^1].End < through)
        {
            throw new InvalidDataException("Incomplete recovery coverage");
        }
        return _seen.Skip(first).Select(s =>
        {
            TrustedStorage.ValidateFile(s.Path);
            using var file = File.Open(s.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length is <= 0 or > 32000000 || file.Length != s.Bytes || File.GetLastWriteTimeUtc(s.Path) != s.Write)
            {
                throw new InvalidDataException("Closed file changed");
            }
            return new Closed(Path.GetFileName(s.Path), s.Start, s.End, file.Length,
                Convert.ToHexString(SHA256.HashData(file)));
        }).ToArray();
    }
}
