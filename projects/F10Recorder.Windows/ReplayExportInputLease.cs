namespace F10Recorder;

// Borrowed by each child. Unknown child exit transfers this strong owner to
// ReplayExportProcess's exact-process retention registry; the save must not
// close its immutable sources merely because the synchronous call threw.
internal sealed class ReplayExportInputLease : IDisposable
{
    readonly List<IDisposable> _inputs = [];
    readonly List<IDisposable> _dependencies = [];
    internal IReadOnlyList<IDisposable> Inputs => _inputs;
    internal bool DependenciesClosed => _dependencies.Count == 0;
    internal void Add(IDisposable input) => _inputs.Add(input);
    internal void Depend(IDisposable input) => _dependencies.Add(input);
    internal void ReleaseDependencies()
    {
        foreach (var dependency in _dependencies)
        {
            dependency.Dispose();
        }
        _dependencies.Clear();
    }
    public void Dispose()
    {
        List<Exception> errors = [];
        foreach (var input in _inputs)
        {
            try
            {
                input.Dispose();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }
        if (errors.Count != 0)
        {
            throw new AggregateException("Replay input closure is uncertain.", errors);
        }
        ReleaseDependencies();
    }
}
