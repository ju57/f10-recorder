using Microsoft.Win32.SafeHandles;

namespace F10Recorder;

// A pathname decoder requires a no-delete pin as well as immutable bytes.
// Unknown child exit transfers this owner to ReplayExportProcess's exact-child
// retention registry; neither UI/session disposal nor GC may unpin its input.
internal sealed class ReplayDecodeLease : IDisposable
{
    ReplayPublicationLease _output;
    SafeFileHandle _pin;
    readonly string _path;
    ReplayNativeExportScope _observationOwner;
    bool _observationUsed;
    internal ReplayFileExtent CheckedIdentity => _output.CheckedIdentity;

    internal ReplayDecodeLease(string path, ReplayPublicationLease retainedOutput = null)
    {
        this._path = Path.GetFullPath(path);
        _output = retainedOutput ?? new ReplayPublicationLease(path);
        try
        {
            _pin = _output.PinDecoderPath(path);
        }
        catch
        {
            _output.Dispose();
            throw;
        }
    }

    // Metadata eligibility is separate from successful decode/publication.
    // The native scope borrows this exact immutable reader and pathname pin;
    // it never owns or closes either one.
    internal void BindObservation(ReplayExportRequest request)
    {
        if (request?.NativeFiles == null)
        {
            return;
        }
        if (_observationUsed)
        {
            throw new IOException("Decoder observation is single-use.");
        }
        _observationUsed = true;
        request.NativeFiles.BindDecoderObservation(this, _path);
        _observationOwner = request.NativeFiles;
    }

    internal ReplayFileExtent ObserveReservation(ReplayFileExtent expected)
    {
        if (_pin == null || _pin.IsClosed || _pin.IsInvalid || _output == null
            || !_output.Stream.CanRead || _output.Published)
        {
            throw new IOException("Decoder metadata owner is no longer protected.");
        }
        var actual = ReplayStorage.ObserveInventory(_pin, _output.CheckedIdentity);
        if (actual.Volume != expected.Volume || actual.Identity != expected.Identity
            || actual.AllocationUnit != expected.AllocationUnit || actual.Length != expected.Length
            || actual.Length != _output.CheckedIdentity.Length)
        {
            throw new IOException("Decoder metadata differs from the held output.");
        }
        return actual; // Fresh allocation query, never an inter-callback cache.
    }

    internal void EndObservation(bool uncertain = false)
    {
        // Keep the reference visible until revocation has crossed the scope's
        // observation lock. A concurrent disposer must cross that barrier too.
        var owner = Volatile.Read(ref _observationOwner);
        if (owner == null)
        {
            return;
        }
        owner.EndDecoderObservation(this, uncertain);
        Interlocked.CompareExchange(ref _observationOwner, null, owner);
    }

    internal void VerifyUnchanged()
    {
        var observed = ReplayStorage.ObserveInventory(_pin, _output.CheckedIdentity);
        if (observed.Length != _output.CheckedIdentity.Length)
        {
            throw new IOException("Full decode input extent changed during validation.");
        }
    }

    // Only call after confirmed decoder absence and successful full validation.
    // Dropping the path pin permits rename; the main lease still denies writes.
    internal void TransferTo(ReplayExportRequest request)
    {
        VerifyUnchanged();
        EndObservation();
        _pin.Dispose();
        _pin = null;
        request.FreezeValidatedOutput(_output);
        _output = null;
    }

    public void Dispose()
    {
        EndObservation();
        try
        {
            _pin?.Dispose();
        }
        finally
        {
            _output?.Dispose();
        }
    }
}
