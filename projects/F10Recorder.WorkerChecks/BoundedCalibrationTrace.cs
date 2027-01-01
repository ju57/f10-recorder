using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace F10Recorder;

// Artifact I/O must never delay a fresh native storage observation. A full or
// failed queue invalidates the experiment; no row is dropped to preserve a pass.
internal sealed class BoundedCalibrationTrace : IDisposable
{
    const int MaximumRowBytes = 8192;
    readonly long _maximumBytes;
    readonly BlockingCollection<byte[]> _rows;
    readonly int _capacity;
    readonly Thread _writer;
    readonly ManualResetEventSlim _ready = new();
    string _failure;
    long _enqueued, _written, _bytes, _persistedBytes;
    int _maximumPending, _completed, _disposed;
    double _maximumWriteMilliseconds;
    internal sealed record TraceReceipt(long enqueued, long written, long bytes, long persistedBytes, int maximumPending,
        double maximumWriteMilliseconds, string failure, bool writerAbsent, int capacity, int maximumRowBytes, long maximumBytes, bool final);
    TraceReceipt _finalReceipt;
    internal string Failure => Volatile.Read(ref _failure);
    internal double MaximumWriteMilliseconds => Volatile.Read(ref _maximumWriteMilliseconds);
    internal object Receipt => Volatile.Read(ref _finalReceipt) ?? Snapshot(false);
    TraceReceipt Snapshot(bool final) => new(Interlocked.Read(ref _enqueued), Interlocked.Read(ref _written),
        Interlocked.Read(ref _bytes), Interlocked.Read(ref _persistedBytes), _maximumPending,
        MaximumWriteMilliseconds, Failure, !_writer.IsAlive, _capacity, MaximumRowBytes, _maximumBytes, final);
    void FreezeReceipt() => Interlocked.CompareExchange(ref _finalReceipt, Snapshot(true), null);

    internal BoundedCalibrationTrace(string path, Func<Stream> open = null, int capacity = 1024, long maximumBytes = 64L * 1024 * 1024)
    {
        if (capacity is < 1 or > 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }
        if (maximumBytes is < 1 or > 3221225472L)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        }
        this._capacity = capacity;
        this._maximumBytes = maximumBytes;
        _rows = new(capacity);
        _writer = new Thread(() =>
        {
            try
            {
                using var output = open?.Invoke() ?? new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                _ready.Set();
                foreach (byte[] row in _rows.GetConsumingEnumerable())
                {
                    var timer = Stopwatch.StartNew();
                    output.Write(row); output.Flush();
                    _maximumWriteMilliseconds = Math.Max(_maximumWriteMilliseconds, timer.Elapsed.TotalMilliseconds);
                    Interlocked.Add(ref _persistedBytes, row.Length); Interlocked.Increment(ref _written);
                }
            }
            catch (Exception error) { Interlocked.CompareExchange(ref _failure, error.Message, null); }
            finally { _ready.Set(); }
        }) { IsBackground = true, Name = "bounded-calibration-trace-writer" };
        _writer.Start();
        if (!_ready.Wait(5000) || Failure != null)
        {
            Complete();
            if (!_writer.Join(3000))
            {
                throw new IOException("Failed trace writer initialization did not stop within three seconds.");
            }
            _rows.Dispose(); _ready.Dispose();
            throw new IOException(Failure ?? "Trace writer initialization timed out.");
        }
    }

    internal void Append(string row)
    {
        if (Failure != null || Volatile.Read(ref _completed) != 0)
        {
            throw new IOException(Failure ?? "Trace writer is closed.");
        }
        byte[] data = Encoding.UTF8.GetBytes(row + Environment.NewLine);
        if (data.Length > MaximumRowBytes || Interlocked.Read(ref _bytes) + data.Length > _maximumBytes)
        {
            throw Fail("Calibration trace exceeded its admitted row/total byte limit.");
        }
        if (!_rows.TryAdd(data))
        {
            throw Fail("Calibration trace writer queue is full; no observation row may be dropped.");
        }
        Interlocked.Add(ref _bytes, data.Length); Interlocked.Increment(ref _enqueued);
        _maximumPending = Math.Max(_maximumPending, _rows.Count);
        if (Failure != null)
        {
            throw new IOException(Failure);
        }
    }
    IOException Fail(string message)
    {
        Interlocked.CompareExchange(ref _failure, message, null);
        return new IOException(Failure);
    }
    void Complete()
    {
        if (Interlocked.Exchange(ref _completed, 1) == 0)
        {
            _rows.CompleteAdding();
        }
    }
    internal void CompleteAndCheck()
    {
        Complete();
        if (!_writer.Join(3000))
        {
            throw Fail("Calibration trace writer did not drain within three seconds.");
        }
        if (Failure != null || Interlocked.Read(ref _enqueued) != Interlocked.Read(ref _written)
            || Interlocked.Read(ref _bytes) != Interlocked.Read(ref _persistedBytes))
        {
            var error = Fail("Calibration trace persistence is incomplete.");
            FreezeReceipt();
            throw error;
        }
        FreezeReceipt();
    }
    public void Dispose()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }
        try { CompleteAndCheck(); }
        finally
        {
            if (!_writer.IsAlive && Interlocked.Exchange(ref _disposed, 1) == 0) { _rows.Dispose(); _ready.Dispose(); }
        }
    }
}
