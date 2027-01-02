using System.Diagnostics;

namespace F10Recorder;

// Packet readers borrow the Save owner's storage guard. Keep their owner
// responsive while Windows is extending, writing or flushing the main file.
internal sealed class ReplayGuardedPacketOutput(Stream destination, Action check, long? maximumBytes = null) : Stream
{
    internal const int Capacity = 1024 * 1024;
    readonly byte[] _buffer = new byte[Capacity];
    int _used;
    Task _pending;
    bool _failed;
    long _charged;
    internal bool Joined => _pending == null || _pending.IsCompleted;

    void Run(Func<CancellationToken, Task> operation)
    {
        if (_failed)
        {
            throw new IOException("Packet output has already failed.");
        }
        using var cancellation = new CancellationTokenSource();
        long started = Stopwatch.GetTimestamp();
        // Even issuing an overlapped write can synchronously stall in the OS.
        var token = cancellation.Token;
        _pending = Task.Run(() => operation(token));
        try
        {
            while (!_pending.IsCompleted)
            {
                if (((IAsyncResult)_pending).AsyncWaitHandle.WaitOne(25))
                {
                    break;
                }
                check();
                if (Stopwatch.GetElapsedTime(started).TotalSeconds >= 30)
                {
                    throw new IOException("Packet output I/O deadline exceeded.");
                }
            }
            _pending.GetAwaiter().GetResult();
            _pending = null;
        }
        catch
        {
            _failed = true;
            cancellation.Cancel();
            // An unjoined write keeps the exact stream, buffer and native
            // creator owned. The mux must never close or publish that output.
            if (!_pending.IsCompleted)
            {
                ((IAsyncResult)_pending).AsyncWaitHandle.WaitOne(2000);
            }
            if (_pending.IsFaulted)
            {
                _ = _pending.Exception;
            }
            throw;
        }
    }
    void Drain()
    {
        if (_used == 0)
        {
            return;
        }
        int count = _used;
        Run(token => destination.WriteAsync(_buffer.AsMemory(0, count), token).AsTask());
        _used = 0;
    }
    public override void Write(ReadOnlySpan<byte> bytes)
    {
        if (maximumBytes is long limit)
        {
            if (_charged > limit - bytes.Length || Position > limit - bytes.Length)
            {
                throw new IOException("Private MP4 write ceiling exceeded.");
            }
            _charged += bytes.Length;
        }
        while (!bytes.IsEmpty)
        {
            int count = Math.Min(bytes.Length, _buffer.Length - _used);
            bytes[..count].CopyTo(_buffer.AsSpan(_used));
            _used += count;
            bytes = bytes[count..];
            if (_used == _buffer.Length)
            {
                Drain();
            }
        }
    }
    public override void Write(byte[] bytes, int offset, int count) => Write(bytes.AsSpan(offset, count));
    public override void Flush()
    {
        Drain();
        Run(destination.FlushAsync);
    }
    public override long Position
    {
        get => checked(destination.Position + _used);
        set
        {
            Drain();
            destination.Position = value;
        }
    }
    public override long Length => Math.Max(destination.Length, Position);
    public override long Seek(long offset, SeekOrigin origin)
    {
        Drain();
        return destination.Seek(offset, origin);
    }
    public override bool CanRead => false;
    public override bool CanWrite => destination.CanWrite;
    public override bool CanSeek => destination.CanSeek;
    public override int Read(byte[] bytes, int offset, int count) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
