using System.Diagnostics;

namespace F10Recorder;

// The worker owns device choice and consent. The input adapter supplies immutable
// inventories and normalized samples, never a setting or command from the UI.
internal sealed class WorkerMicrophone(Func<MicrophoneDevice[]> inventory)
{
    readonly object _gate = new();
    MicrophoneInput _input;
    long _frame;
    bool _closed;
    bool _attached;
    // Missing until a usable packet arrives. A fresh physical return can
    // try immediately. A failure on a still-listed endpoint has a deadline.
    long? _retryAtQpc;
    bool _confirmOnAttach;
    bool _accessRevoked;
    volatile bool _pending;
    Action<MicrophoneChoice> _persist;
    RecordingProfile _firstSetup;
    Dictionary<string, string> _setupInputs;
    MicrophoneDevice[] Devices { get; set; } = [];
    internal MicrophoneState State
    {
        get
        {
            lock (_gate)
            {
                return _input.State;
            }
        }
    }
    internal bool Attached
    {
        get
        {
            lock (_gate)
            {
                return _attached;
            }
        }
    }
    // The isolated calibration controller observes the final microphone-only
    // lane synchronously. Ordinary workers have no observer.
    internal Action<ReadOnlySpan<float>, long> CalibrationSamples
    {
        get; init;
    }
    // Supplied only by the isolated calibration helper. No settings or IPC
    // select this source. A generated case must never start a native client.
    internal Action<byte[], int, int, long> CalibrationMixer
    {
        private get; init;
    }
    internal Action<byte[], int, int, long> SelectCalibrationMixer(bool supported, AudioTrackLayout layout)
    {
        if (CalibrationMixer != null && (!supported || layout != AudioTrackLayout.Separate ||
            CalibrationSamples == null || !Attached))
        {
            throw new IOException("Invalid calibration microphone transport.");
        }
        return CalibrationMixer;
    }
    string _saveError, _inputError;
    internal string Error
    {
        get
        {
            lock (_gate)
            {
                return _saveError ?? _inputError ?? (_accessRevoked ? MicrophoneState.AccessRevoked : null);
            }
        }
    }

    // Called on the inventory owner. A native packet can confirm a return
    // or revoke access between discovery and the worker's status reply.
    // Publish the label, controls and warning from one revision. Never edit
    // a list already handed to a previous reply.
    internal (MicrophoneState State, MicrophoneDevice[] Devices, string Error) ReadStatus()
    {
        lock (_gate)
        {
            var state = _input.State;
            var devices = Devices;
            for (int i = 0; i < devices.Length; i++)
            {
                if (devices[i].Id == state.Choice.Id && devices[i].Access != state.Access)
                {
                    devices = devices.ToArray();
                    devices[i] = devices[i] with
                    {
                        Access = state.Access
                    };
                    break;
                }
            }
            return (state, devices, Error);
        }
    }

    internal bool Attach(bool playbackSupported)
    {
        lock (_gate)
        {
            if (_closed || _attached)
            {
                return false;
            }
            // Report the stream format even when no microphone thread will run.
            // Keep this separate from access and the user's saved preference.
            _frame = 0;
            _input.ResetTimeline(unsupportedPlayback: !playbackSupported);
            if (_confirmOnAttach && _input.State.Audible)
            {
                // Idle controls can use discovery alone. The recording must
                // wait for usable audio from the returned client.
                _confirmOnAttach = false;
                _input.Observe([], _frame);
                _retryAtQpc = 0;
            }
            _attached = true;
            return true;
        }
    }

    internal void Detach()
    {
        lock (_gate)
        {
            _attached = false;
            _frame = 0;
            _input.ResetTimeline();
            if (_retryAtQpc.HasValue)
            {
                // This recording no longer has an input thread to confirm
                // a retry. The next inventory can restore idle controls.
                // Permanent failures and consent revocations stay in force.
                _retryAtQpc = null;
                _inputError = null;
            }
        }
    }

    // State is also visible while the worker is saving a preference. Only this
    // snapshot authorizes a client to acquire samples for that revision.
    internal bool TryAcquire(out MicrophoneRevision revision, out string id) =>
        TryGetOpenLease(out revision, out id, out long? retryAtQpc) && retryAtQpc == null;

    static bool CanRecover(MicrophoneState state) => state.Access == MicrophoneAccess.Missing &&
        state.Choice.Mode == "enabled" && !state.UnsupportedPlayback;

    // Permission to retry the same client is not permission to mix. The
    // selector and meter stay unavailable until the new client supplies audio.
    internal bool TryGetOpenLease(out MicrophoneRevision revision, out string id, out long? retryAtQpc)
    {
        lock (_gate)
        {
            var state = _input.State;
            revision = state.Revision;
            id = state.Choice.Id;
            retryAtQpc = CanRecover(state) ? _retryAtQpc : null;
            return !_closed && !_pending && (state.Audible || retryAtQpc.HasValue);
        }
    }

    internal bool ConfirmRecovery(ref MicrophoneRevision revision)
    {
        lock (_gate)
        {
            var state = _input.State;
            if (_closed || _pending || !_retryAtQpc.HasValue || state.Revision != revision || !CanRecover(state))
            {
                return false;
            }
            _retryAtQpc = null;
            _inputError = null;
            _input.Observe([new(state.Choice.Id, state.Choice.Name, MicrophoneAccess.Available)], _frame);
            revision = _input.State.Revision;
            return true;
        }
    }

    // Called on the input thread. Immediately invalidate buffered samples.
    // Only the worker thread writes preferences, on its next refresh or stop.
    internal void Lost(MicrophoneRevision revision, string id, MicrophoneAccess access, string error,
        long? retryAtQpc = null)
    {
        lock (_gate)
        {
            var state = _input.State;
            if (_closed || state.Choice.Id != id || revision.Session != state.Revision.Session)
            {
                return;
            }
            // A denial applies to the selected device even across a concurrent
            // mute. A stale packet or transport fault carries no such authority.
            if (access != MicrophoneAccess.Denied &&
                (_pending || revision != state.Revision || !state.Audible && !_retryAtQpc.HasValue))
            {
                return;
            }
            _retryAtQpc = access == MicrophoneAccess.Missing ? retryAtQpc : null;
            // A native client can be denied while the next inventory still
            // says Available. Preserve the reason for the disabled choice.
            _accessRevoked |= access == MicrophoneAccess.Denied;
            _inputError = error;
            _input.Observe([new(state.Choice.Id, state.Choice.Name, access)], _frame);
            _pending = access == MicrophoneAccess.Denied;
        }
    }

    internal void Start(RecordingProfile profile, Action<MicrophoneChoice> save)
    {
        _persist = save;
        if (profile.IsFirstSetup)
        {
            _firstSetup = profile;
            _setupInputs = new(StringComparer.Ordinal);
        }
        UpdateDevices(MicrophoneChoice.From(profile.Settings));
        var choice = MicrophoneChoice.Load(profile, Devices);
        _input = new MicrophoneInput(choice);
        _input.Observe(Devices, 0);
        _accessRevoked = _input.State.Access == MicrophoneAccess.Denied &&
            profile.Status.ExistingProfile && profile.Settings.MicrophoneMode != choice.Mode;
        // Never create a profile from a poll of the setup screen.
        if (profile.Status.Outcome == "current" && profile.Status.ExistingProfile && profile.Status.CanWrite &&
            profile.Settings.MicrophoneMode != choice.Mode)
        {
            Save();
        }
    }

    MicrophoneDevice[] ReadDevices(MicrophoneChoice selected)
    {
        try
        {
            var list = inventory();
            if (list == null || list.Length > 64 ||
                list.Any(d => d == null || string.IsNullOrWhiteSpace(d.Id) || d.Id.Length > 2048 ||
                    d.Name is not { Length: > 0 and <= 512 } || d.Name.Any(char.IsControl) ||
                    d.Id.Any(char.IsControl) || !Enum.IsDefined(d.Access)) ||
                list.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count() != list.Length)
            {
                return [];
            }
            if (list.Length > 0 && list.All(d => d.Access == MicrophoneAccess.Denied) &&
                selected.Id.Length > 0 && !list.Any(d => d.Id == selected.Id))
            {
                return [.. list, new(selected.Id, selected.Name, MicrophoneAccess.Denied)];
            }
            return list.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Access failure is never reported as a physical unplug.
            if (ex is IOException)
            {
                return [];
            }
            var denied = Devices.Select(d => d with { Access = MicrophoneAccess.Denied }).ToList();
            if (selected.Id.Length > 0 && !denied.Any(d => d.Id == selected.Id))
            {
                denied.Add(new(selected.Id, selected.Name, MicrophoneAccess.Denied));
            }
            return denied.ToArray();
        }
    }

    void UpdateDevices(MicrophoneChoice selected)
    {
        Devices = ReadDevices(selected);
        if (_firstSetup == null)
        {
            return;
        }
        if (!_firstSetup.IsFirstSetup)
        {
            _firstSetup = null;
            _setupInputs = null;
            return;
        }

        // A setup draft can outlive several inventory polls. Remember only
        // identities the worker offered, never an old access grant.
        foreach (var device in Devices)
        {
            if (_setupInputs.Count >= 64 && !_setupInputs.ContainsKey(device.Id))
            {
                var absent = _setupInputs.Keys.FirstOrDefault(id => !Devices.Any(d => d.Id == id));
                if (absent == null)
                {
                    continue;
                }
                _setupInputs.Remove(absent);
            }
            _setupInputs[device.Id] = device.Name;
        }
    }

    internal void Refresh()
    {
        if (_closed)
        {
            return;
        }
        UpdateDevices(State.Choice);
        bool revoke;
        lock (_gate)
        {
            var before = _input.State;
            bool returning = _attached && CalibrationMixer == null && CanRecover(before);
            if (_inputError != null || _retryAtQpc.HasValue || returning)
            {
                // Inventory can keep listing an invalidated client. Only the
                // input owner retries. Physical removal or denial supersedes it.
                int index = Array.FindIndex(Devices, d => d.Id == _input.State.Choice.Id);
                if (index < 0 || Devices[index].Access != MicrophoneAccess.Available)
                {
                    _inputError = null;
                    _retryAtQpc = null;
                }
                else
                {
                    if (returning && _inputError == null && !_retryAtQpc.HasValue)
                    {
                        // Keep the gate shut while a physically returned input
                        // opens. An older client may still be leaving Start.
                        _input.InvalidateSamples(_frame);
                        _retryAtQpc = 0;
                    }
                    Devices[index] = Devices[index] with
                    {
                        Access = MicrophoneAccess.Missing
                    };
                }
            }
            _input.Observe(Devices, _frame);
            if (CalibrationMixer == null && (!_attached || before.UnsupportedPlayback))
            {
                _confirmOnAttach = _input.State.CanMute &&
                    (_confirmOnAttach || before.Access == MicrophoneAccess.Missing);
            }
            revoke = before.Choice.Mode != _input.State.Choice.Mode;
            _accessRevoked |= revoke;
        }
        if (revoke || _pending)
        {
            Save();
        }
    }

    void Save(bool releasing = true)
    {
        try
        {
            while (true)
            {
                var choice = State.Choice;
                _persist(choice);
                lock (_gate)
                {
                    // A denial during the write supersedes its old preference.
                    // The input thread can only revoke, never enable.
                    if (choice != _input.State.Choice)
                    {
                        continue;
                    }
                    _pending = !releasing;
                    _saveError = null;
                    return;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            lock (_gate)
            {
                _input.Apply(new(_input.State.Revision, MicrophoneAction.Disable), _frame);
            }
            _pending = true;
            _saveError = "Microphone disabled. Could not save the microphone preference.";
        }
    }

    // Called with gate held after applying an explicit choice. Suspend
    // capture while saving and discard retries for the previous revision.
    void BeginChoiceSave()
    {
        _retryAtQpc = null;
        _confirmOnAttach = false;
        _inputError = null;
        _pending = true;
    }

    internal void Change(MicrophoneCommand command, long issued, CancellationToken token)
    {
        Refresh();
        RequireReady(issued, token);
        lock (_gate)
        {
            if (_input.State.UnsupportedPlayback && command?.TargetMode == "enabled")
            {
                throw new InvalidOperationException(MicrophoneState.PlaybackRequirement);
            }
            if (!_input.Apply(command, _frame))
            {
                throw new InvalidOperationException("Microphone state changed. Check the current device.");
            }
            BeginChoiceSave();
        }
        bool opening = command.TargetMode == "enabled";
        Save(releasing: !opening);
        if (_saveError != null)
        {
            throw new IOException(_saveError);
        }
        if (!opening)
        {
            return;
        }

        // The disk write may have outlived the request or the access grant.
        // Keep the sample gate shut until both have been checked again.
        UpdateDevices(State.Choice);
        lock (_gate)
        {
            _input.Observe(Devices, _frame);
            _accessRevoked |= _input.State.Access == MicrophoneAccess.Denied;
            if (_input.State.Audible && Current(issued, token))
            {
                _input.InvalidateSamples(_frame);
                _accessRevoked = false;
                _pending = false;
                return;
            }
            _input.Apply(new(_input.State.Revision, MicrophoneAction.Disable), _frame);
        }
        Save();
        throw new InvalidOperationException("The microphone could not be enabled. Check access and try again.");
    }

    internal void Select(MicrophoneRevision expected, string id, long issued, CancellationToken token,
        bool setup = false)
    {
        Refresh();
        RequireReady(issued, token);
        lock (_gate)
        {
            var choices = Devices;
            if (setup && id != null && _setupInputs != null && _setupInputs.TryGetValue(id, out var name) &&
                !Devices.Any(d => d.Id == id))
            {
                choices = [new(id, name, MicrophoneAccess.Missing)];
            }
            if (!_input.Select(expected, id, choices, _frame))
            {
                throw new InvalidOperationException("Microphone selection changed. Choose an available input.");
            }
            _accessRevoked = false;
            BeginChoiceSave();
        }
        Save();
        if (_pending)
        {
            throw new IOException(Error);
        }
    }

    void RequireReady(long issued, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_closed || _pending || !Current(issued, token))
        {
            throw new InvalidOperationException(Error ?? "The microphone request expired.");
        }
    }

    static bool Current(long issued, CancellationToken token)
    {
        long now = Stopwatch.GetTimestamp();
        return !token.IsCancellationRequested && issued > 0 && issued <= now &&
            Stopwatch.GetElapsedTime(issued, now) < WorkerProtocol.CommandTimeout;
    }

    internal void Mix(Span<float> stereo, long start, ReadOnlySpan<float> mono, long acquiredAt,
        MicrophoneRevision lease)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }
            _input.Mix(stereo, start, mono, acquiredAt, _pending ? default : lease);
            if (_attached)
            {
                CalibrationSamples?.Invoke(stereo, start);
            }
            _frame = checked(start + stereo.Length / 2);
        }
    }

    internal void Stop()
    {
        lock (_gate)
        {
            _closed = true;
        }
        if (_pending)
        {
            Save();
        }
    }
}
