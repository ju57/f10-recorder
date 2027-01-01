using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace F10Recorder;

// The segmenter streams one completed CSV entry on stdout beside progress records.
// Only this owner publishes the bounded on-disk list; its readers share the gate.
// No reader ever races a producer-owned MoveFileEx replacement of segments.csv.
internal sealed class ReplayManifestStream
{
    internal static string[] OutputArguments() => ["-segment_list", "pipe:1", "-segment_list_type", "csv", "-segment_list_size", "0"];
    readonly object _gate = new();
    readonly string _directory, _manifest;
    readonly int _maximumEntries;
    readonly Regex _entry;
    readonly Queue<string> _lines = new();
    readonly Func<string, string, List<Segment>> _read;
    readonly Action<long> _beforePublish;
    readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Exception _failure;
    long _lastIndex = -1;
    double _lastStart = -1, _lastEnd = -1;

    internal ReplayManifestStream(string directory, string extension, int maximumEntries,
        Func<string, string, List<Segment>> read = null, Action<long> beforePublish = null)
    {
        if (maximumEntries is < 1 or > 4000 || extension is not (".ts" or ".mkv"))
        {
            throw new ArgumentException("Invalid bounded replay manifest format.");
        }
        this._directory = Path.GetFullPath(directory);
        _manifest = Path.Combine(this._directory, "segments.csv");
        this._maximumEntries = maximumEntries;
        this._read = read ?? ReplaySelection.Read;
        this._beforePublish = beforePublish;
        _entry = new Regex("^(chunk-([0-9]{9})" + Regex.Escape(extension) +
            "),([0-9]+(?:\\.[0-9]+)?),([0-9]+(?:\\.[0-9]+)?)$", RegexOptions.CultureInvariant);
    }

    internal bool Accept(string line)
    {
        if (line == null || (!line.StartsWith("chunk-", StringComparison.Ordinal) && !line.Contains(',')))
        {
            return false;
        }
        // Never block a history reader on a pending transport pipe. The normal
        // publication gate below rechecks completion and sequence after drain.
        if (_beforePublish != null && line.Length <= 256 && !_completed.Task.IsCompleted)
        {
            var candidate = _entry.Match(line);
            if (candidate.Success)
            {
                try
                {
                    _beforePublish(long.Parse(candidate.Groups[2].Value, CultureInfo.InvariantCulture));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException
                    or ArgumentException or OverflowException)
                {
                    lock (_gate)
                    {
                        _failure ??= error;
                    }
                    return true;
                }
            }
        }
        lock (_gate)
        {
            if (_failure != null)
            {
                return true;
            }
            try
            {
                if (_completed.Task.IsCompleted || line.Length > 256)
                {
                    throw new IOException("Unexpected replay manifest entry after stream completion or above the line limit.");
                }
                var match = _entry.Match(line);
                if (!match.Success)
                {
                    throw new IOException("Malformed completed replay segment entry.");
                }
                long index = long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                double start = double.Parse(match.Groups[3].Value,
                    CultureInfo.InvariantCulture), end = double.Parse(match.Groups[4].Value,
                    CultureInfo.InvariantCulture);
                if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start
                    || index <= _lastIndex || start < _lastStart || end <= _lastEnd)
                {
                    throw new IOException("Completed replay segment identity/timeline did not progress.");
                }
                _lines.Enqueue(line);
                while (_lines.Count > _maximumEntries)
                {
                    _lines.Dequeue();
                }
                string text = string.Join('\n', _lines) + "\n";
                if (Encoding.UTF8.GetByteCount(text) > 1_048_576)
                {
                    throw new IOException("Replay manifest exceeds its bounded publication size.");
                }
                string temporary = _manifest + ".tmp";
                File.WriteAllText(temporary, text, new UTF8Encoding(false));
                ReplaceList(temporary, _manifest, File.Move);
                _lastIndex = index;
                _lastStart = start;
                _lastEnd = end;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                OverflowException)
            {
                _failure = ex;
            }
        }
        return true;
    }

    internal static void ReplaceList(string staged, string destination, Action<string, string, bool> move)
    {
        try
        {
            move(staged, destination, true);
        }
        catch (UnauthorizedAccessException error) when (error.HResult == unchecked((int)0x80070005))
        {
            // Windows can return access denied while a reader still has the old name open.
            // Retry the same atomic move once, without sleeping or deleting either file.
            move(staged, destination, true);
        }
    }

    internal List<Segment> Read()
    {
        lock (_gate)
        {
            CheckHealthy();
            var segments = _read(_manifest, _directory);
            // The live reader tolerates a missing list and an incomplete
            // last line. Once stdout closes we know what was published,
            // even if Pause preceded the first maintenance observation.
            if (_completed.Task.IsCompleted && _lines.Count > 0 &&
                (segments.Count != _lines.Count || segments[^1].Start != _lastStart || segments[^1].End != _lastEnd))
            {
                throw new IOException("The closed replay list no longer matches the published recording history.");
            }
            return segments;
        }
    }
    internal void Complete() => _completed.TrySetResult();
    internal void WaitForCompletion(int milliseconds)
    {
        if (!_completed.Task.Wait(milliseconds))
        {
            var error = new IOException("Completed replay segment metadata did not drain before the shutdown deadline.");
            Interlocked.CompareExchange(ref _failure, error, null);
            throw error;
        }
        CheckHealthy();
    }
    internal void CheckHealthy()
    {
        lock (_gate)
        {
            if (_failure != null)
            {
                throw new IOException("Replay manifest publication failed; footage is retained.", _failure);
            }
        }
    }
}
