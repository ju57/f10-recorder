namespace F10Recorder;

// Owner-thread dispatch and engine lifetime fencing; knows no capture rules.
internal sealed class RecorderDispatch(Action<Action> post)
{
    int _generation;
    bool _disposed;
    internal Action<Action> NextGeneration()
    {
        int current = ++_generation;
        return action => post(() =>
        {
            if (!_disposed && _generation == current)
            {
                action();
            }
        });
    }
    internal void Dispose() => _disposed = true;
    internal void PostAcceptedOutcome(Action outcome) => post(() =>
    {
        if (!_disposed)
        {
            outcome();
        }
    });
}
