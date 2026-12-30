#nullable enable
namespace F10Recorder;

// Commands are one-shot markers for this host. Only the reader touches disk.
internal sealed class DesktopCommands : IDisposable
{
    readonly PeriodicTimer _timer = new(TimeSpan.FromMilliseconds(20));
    readonly Task _reader;
    volatile bool _save;
    volatile bool _close;

    internal bool Save => _save;
    internal bool Close => _close;

    internal DesktopCommands(string directory)
    {
        _reader = Task.Run(async () =>
        {
            string save = Path.Combine(directory, "save");
            string close = Path.Combine(directory, "close");
            while (await _timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                bool closing = File.Exists(close);
                _save = _save || File.Exists(save);
                if (closing)
                {
                    _close = true;
                    return;
                }
            }
        });
    }

    public void Dispose()
    {
        _timer.Dispose();
        _reader.WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
    }
}

// Single dispatcher producer. Chain the writes so a later receipt can never
// become visible before its predecessor. The controller bounds host lifetime.
internal sealed class DesktopEvidence
{
    Task _tail = Task.CompletedTask;
    Task _focus = Task.CompletedTask;
    int _count;
    bool _closed;

    internal void Enqueue(Action write)
    {
        // Up to 80 warning transitions plus the four named receipts.
        if (_closed || ++_count > 84)
        {
            throw new IOException("Desktop evidence limit or closure reached.");
        }
        var previous = _tail;
        _tail = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            write();
        });
    }

    internal bool Faulted => _tail.IsFaulted;

    internal void Check(bool tookFocus, string directory)
    {
        if (tookFocus)
        {
            // This signal cannot depend on the success of the receipt queue.
            _focus = Task.Run(() => File.Create(Path.Combine(directory, "focus-violation")).Dispose());
            throw new IOException("Private Desktop took focus.");
        }
        if (Faulted && _tail.Exception is { } failure)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure.GetBaseException());
        }
    }

    internal Task DrainAsync()
    {
        _closed = true;
        return Task.WhenAll(_focus, _tail);
    }
}
