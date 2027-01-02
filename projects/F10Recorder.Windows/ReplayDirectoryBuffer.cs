using System.Buffers;

namespace F10Recorder;

// Scratch memory only: every native query still reads fresh directory data.
// Parsing always uses Size, even if the pool supplies a larger backing array.
internal sealed class ReplayDirectoryBuffer : IDisposable
{
    internal const int Size = 65536;
    readonly ArrayPool<byte> _pool;
    byte[] _buffer;
    internal ReplayDirectoryBuffer(ArrayPool<byte> pool = null)
    {
        this._pool = pool ?? ArrayPool<byte>.Shared;
        _buffer = this._pool.Rent(Size);
    }
    internal byte[] Bytes => _buffer ?? throw new ObjectDisposedException(nameof(ReplayDirectoryBuffer));
    internal void Prepare() => Bytes.AsSpan(0, Size).Clear();
    public void Dispose()
    {
        var returned = Interlocked.Exchange(ref _buffer, null);
        if (returned != null)
        {
            _pool.Return(returned, clearArray: true);
        }
    }
}
