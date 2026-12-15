using System.Diagnostics;

namespace F10Recorder;

// The worker owns device choice and consent. The input adapter supplies immutable
// inventories and normalized samples, never a setting or command from the UI.
internal sealed class WorkerMicrophone(Func<MicrophoneDevice[]> inventory)
{
    readonly object gate = new();
    MicrophoneInput input;
    long frame;
    bool closed;
    volatile bool pending;
    Action<MicrophoneChoice> persist;
    internal MicrophoneDevice[] Devices { get; private set; } = [];
    internal MicrophoneState State { get { lock (gate) return input.State; } }
    internal string Error { get; private set; }

    internal void Start(RecordingProfile profile, Action<MicrophoneChoice> save)
    {
        persist = save;
        Devices = ReadDevices(MicrophoneChoice.From(profile.Settings));
        var choice = MicrophoneChoice.Load(profile, Devices);
        input = new MicrophoneInput(choice);
        input.Observe(Devices, 0);
        // Never create a profile from a poll of the setup screen.
        if (profile.Status.ExistingProfile && profile.Status.CanWrite && !profile.Status.RequiresCorrection &&
            profile.Settings.MicrophoneMode != choice.Mode) Save();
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
                return [];
            return list.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Access failure is never reported as a physical unplug.
            if (ex is IOException) return [];
            var denied = Devices.Select(d => d with { Access = MicrophoneAccess.Denied }).ToList();
            if (selected.Id.Length > 0 && !denied.Any(d => d.Id == selected.Id))
                denied.Add(new(selected.Id, selected.Name, MicrophoneAccess.Denied));
            return denied.ToArray();
        }
    }

    internal void Refresh()
    {
        if (closed) return;
        Devices = ReadDevices(State.Choice);
        bool revoke;
        lock (gate)
        {
            var before = input.State.Choice.Mode;
            input.Observe(Devices, frame);
            revoke = before != input.State.Choice.Mode;
        }
        if (revoke || pending) Save();
    }

    void Save(bool releasing = true)
    {
        try
        {
            persist(State.Choice);
            pending = !releasing;
            Error = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            lock (gate) input.Apply(new(input.State.Revision, MicrophoneAction.Disable), frame);
            pending = true;
            Error = "Microphone disabled. Could not save the microphone preference.";
        }
    }

    internal void Change(MicrophoneCommand command, long issued, CancellationToken token)
    {
        Refresh();
        RequireReady(issued, token);
        lock (gate)
        {
            if (!input.Apply(command, frame)) throw new InvalidOperationException("Microphone state changed. Check the current device.");
            pending = true;
        }
        bool opening = command.TargetMode == "enabled";
        Save(releasing: !opening);
        if (Error != null) throw new IOException(Error);
        if (!opening) return;

        // The disk write may have outlived the request or the access grant.
        // Keep the sample gate shut until both have been checked again.
        Devices = ReadDevices(State.Choice);
        lock (gate)
        {
            input.Observe(Devices, frame);
            if (input.State.Audible && Current(issued, token))
            {
                input.ConfirmOpen(frame);
                pending = false;
                return;
            }
            input.Apply(new(input.State.Revision, MicrophoneAction.Disable), frame);
        }
        Save();
        throw new InvalidOperationException("The microphone could not be enabled. Check access and try again.");
    }

    internal void Select(MicrophoneRevision expected, string id, long issued, CancellationToken token)
    {
        Refresh();
        RequireReady(issued, token);
        lock (gate)
        {
            if (!input.Select(expected, id, Devices, frame))
                throw new InvalidOperationException("Microphone selection changed. Choose an available input.");
            pending = true;
        }
        Save();
        if (pending) throw new IOException(Error);
    }

    void RequireReady(long issued, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (closed || pending || !Current(issued, token))
            throw new InvalidOperationException(Error ?? "The microphone request expired.");
    }

    static bool Current(long issued, CancellationToken token)
    {
        long now = Stopwatch.GetTimestamp();
        return !token.IsCancellationRequested && issued > 0 && issued <= now &&
            Stopwatch.GetElapsedTime(issued, now) < WorkerProtocol.CommandTimeout;
    }

    internal void Mix(Span<float> stereo, long start, ReadOnlySpan<float> mono, long acquiredAt, MicrophoneRevision lease)
    {
        lock (gate)
        {
            if (closed) return;
            input.Mix(stereo, start, mono, acquiredAt, pending ? default : lease);
            frame = checked(start + stereo.Length / 2);
        }
    }

    internal void Stop()
    {
        lock (gate) closed = true;
        if (pending) Save();
    }
}
