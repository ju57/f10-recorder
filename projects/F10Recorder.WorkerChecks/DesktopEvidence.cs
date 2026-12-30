#nullable enable
namespace F10Recorder;

// Single dispatcher producer. Chain the writes so a later receipt can never
// become visible before its predecessor. The controller bounds host lifetime.
internal sealed class DesktopEvidence
{
    Task _tail = Task.CompletedTask;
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

    internal void Check()
    {
        if (_tail.Exception is { } failure)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure.GetBaseException());
        }
    }

    internal Task DrainAsync()
    {
        _closed = true;
        return _tail;
    }
}
