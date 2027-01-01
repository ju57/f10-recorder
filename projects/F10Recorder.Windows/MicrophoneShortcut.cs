using System.Diagnostics;

namespace F10Recorder;

internal enum MicrophoneShortcutStatus
{
    Inactive, Ready, Conflict, Unavailable
}

// Owned by the worker message loop. A queued toggle belongs to the revision
// which was visible when it was pressed, never a later selection or grant.
internal sealed class MicrophoneShortcut(WorkerMicrophone input, Func<int, uint, uint, bool> register,
    Func<int, bool> unregister, Func<long> milliseconds) : IDisposable
{
    internal const int Id = 4;
    const uint Alt = 1, F2 = 0x71, NoRepeat = 0x4000;
    internal MicrophoneShortcutStatus Status
    {
        get; private set;
    }
    MicrophoneRevision _revision;
    long _since;
    bool _owned, _disposed, _dispatching;

    internal static bool Assigned(Settings s) =>
        s.SaveKey == F2 && s.SaveModifiers == Alt || s.OverlayKey == F2 && s.OverlayModifiers == Alt ||
        s.ScreenshotKey == F2 && s.ScreenshotModifiers == Alt;

    internal void Validate(Settings next)
    {
        if (_owned && Assigned(next))
        {
            throw new InvalidOperationException("Alt+F2 is in use for microphone mute. Choose another shortcut.");
        }
    }

    internal void Sync(Settings settings, bool active, bool retry = false)
    {
        if (_disposed)
        {
            return;
        }
        var state = input.State;
        bool conflict = Assigned(settings);
        if (!active || !settings.SystemAudio || conflict || !state.CanMix ||
            state.Choice.Mode is not ("enabled" or "muted"))
        {
            Release();
            Status = conflict ? MicrophoneShortcutStatus.Conflict : MicrophoneShortcutStatus.Inactive;
            return;
        }
        if (!_owned)
        {
            if (!retry && Status == MicrophoneShortcutStatus.Unavailable && _revision == state.Revision)
            {
                return;
            }
            _owned = register(Id, Alt | NoRepeat, F2);
            _since = milliseconds();
        }
        Status = _owned ? MicrophoneShortcutStatus.Ready : MicrophoneShortcutStatus.Unavailable;
        if (_revision != state.Revision || retry)
        {
            _since = milliseconds();
        }
        _revision = state.Revision;
    }

    internal bool Dispatch(nint id, nint payload, uint messageTime)
    {
        if (_disposed || _dispatching || !_owned || Status != MicrophoneShortcutStatus.Ready ||
            id != Id || payload != (nint)((F2 << 16) | Alt))
        {
            return false;
        }
        long now = milliseconds();
        // MSG.time wraps at 32 bits. Subtract before widening to reconstruct
        // the original press, including the time spent waiting in the queue.
        uint age = unchecked((uint)now - messageTime);
        if (age >= WorkerProtocol.CommandTimeout.TotalMilliseconds || now - age <= _since)
        {
            return false;
        }
        var state = input.State;
        if (_revision != state.Revision || !state.CanMix ||
            state.Choice.Mode is not ("enabled" or "muted"))
        {
            return false;
        }
        var action = state.Choice.Mode == "enabled" ? MicrophoneAction.Mute : MicrophoneAction.Unmute;
        long issued = Stopwatch.GetTimestamp() - age * Stopwatch.Frequency / 1000;
        _dispatching = true;
        try
        {
            input.Change(new(_revision, action), issued, CancellationToken.None);
            return true;
        }
        finally
        {
            // Reject duplicates and presses queued while a preference write ran.
            _since = milliseconds();
            _revision = input.State.Revision;
            _dispatching = false;
        }
    }

    void Release()
    {
        if (_owned && unregister(Id))
        {
            _owned = false;
        }
        _revision = default;
    }

    public void Dispose()
    {
        _disposed = true;
        Status = MicrophoneShortcutStatus.Inactive;
        Release();
    }
}
