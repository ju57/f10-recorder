namespace F10Recorder;

internal enum MicrophoneAccess
{
    Missing,
    Denied,
    Available
}
// Zero is the default when an action is absent on the wire. It must never grant consent.
internal enum MicrophoneAction
{
    Invalid,
    Enable,
    Mute,
    Unmute,
    Disable
}

internal sealed record MicrophoneDevice(string Id, string Name, MicrophoneAccess Access, bool Default = false);
internal sealed record MicrophoneChoice(string Id, string Name, string Mode)
{
    internal static MicrophoneChoice Load(RecordingProfile profile, IReadOnlyList<MicrophoneDevice> devices)
    {
        Settings s = profile.Settings;
        // A missing state document or an interrupted migration is not a new account.
        if (profile.IsFirstSetup)
        {
            var defaults = devices.Where(d => d.Default).Take(2).ToArray();
            if (defaults is [var first] && !string.IsNullOrWhiteSpace(first.Id))
            {
                return new(first.Id, first.Name, first.Access == MicrophoneAccess.Available ? "enabled" : "disabled");
            }
        }
        bool denied = devices.Any(d => d.Id == s.MicrophoneEndpointId && d.Access == MicrophoneAccess.Denied);
        return From(s, denied || profile.Status.Outcome != "current");
    }

    internal static MicrophoneChoice From(Settings settings, bool revoke = false) =>
        new(settings.MicrophoneEndpointId, settings.MicrophoneEndpointName,
            revoke || settings.MicrophoneEndpointId.Length == 0 ? "disabled" : settings.MicrophoneMode);

    internal void Store(Settings settings)
    {
        settings.MicrophoneEndpointId = Id;
        settings.MicrophoneEndpointName = Name;
        settings.MicrophoneMode = Mode;
    }
}

internal readonly record struct MicrophoneRevision(Guid Session, long Number);
internal sealed record MicrophoneCommand(MicrophoneRevision Expected, MicrophoneAction Action)
{
    internal string TargetMode => Action switch
    {
        MicrophoneAction.Mute => "muted",
        MicrophoneAction.Disable => "disabled",
        MicrophoneAction.Enable or MicrophoneAction.Unmute => "enabled",
        _ => null
    };
}
internal sealed record MicrophoneState(MicrophoneRevision Revision, MicrophoneChoice Choice,
    MicrophoneAccess Access, float? Peak, bool UnsupportedPlayback = false)
{
    internal const string PlaybackRequirement = "Microphone mixing requires 48 kHz stereo float playback.";
    internal const string AccessRevoked = "Windows denied microphone access. Check access and enable the microphone in Audio.";
    internal bool CanMix => !UnsupportedPlayback && Access == MicrophoneAccess.Available;
    internal bool CanMute => Access == MicrophoneAccess.Available && Choice.Mode == "enabled";
    internal bool Audible => CanMix && Choice.Mode == "enabled";
    internal MicrophoneAction Action => Choice.Mode switch
    {
        "enabled" => MicrophoneAction.Mute,
        "muted" => MicrophoneAction.Unmute,
        _ => MicrophoneAction.Enable
    };
}

// Owned by a single worker. Commands, input changes and mixing are serialized on its
// audio timeline. A capture lease must be taken before collecting samples, never
// reconstructed at delivery time from the current status.
internal sealed class MicrophoneInput
{
    readonly Guid session = Guid.NewGuid();
    long revision, allowedFrom, nextFrame;
    MicrophoneChoice choice;
    MicrophoneAccess access;
    bool unsupportedPlayback;
    float? peak;

    internal MicrophoneInput(MicrophoneChoice saved) => choice = saved;
    internal MicrophoneState State => new(new(session, revision), choice, access, peak, unsupportedPlayback);

    internal bool Select(MicrophoneRevision expected, string id, IReadOnlyList<MicrophoneDevice> devices, long frame)
    {
        if (expected != State.Revision || string.IsNullOrWhiteSpace(id) || id == choice.Id)
        {
            return false;
        }
        var selected = devices.SingleOrDefault(d => d.Id == id);
        if (selected == null)
        {
            return false;
        }
        Transition(new(id, selected.Name, "disabled"), selected.Access, frame);
        return true;
    }

    internal void Observe(IReadOnlyList<MicrophoneDevice> devices, long frame)
    {
        var device = devices.SingleOrDefault(d => d.Id == choice.Id && choice.Id.Length > 0);
        var current = device?.Access ?? MicrophoneAccess.Missing;
        // Losing permission revokes intent. Reconnecting an absent device preserves it.
        var next = choice with
        {
            Name = device?.Name ?? choice.Name,
            Mode = current == MicrophoneAccess.Denied ? "disabled" : choice.Mode
        };
        if (choice != next || access != current)
        {
            Transition(next, current, frame);
        }
    }

    internal bool Apply(MicrophoneCommand command, long frame)
    {
        var state = State;
        if (command?.TargetMode == null || command.Expected != state.Revision)
        {
            return false;
        }
        if (command.Action != MicrophoneAction.Disable &&
            (command.Action != state.Action || !(state.CanMix || state.CanMute)))
        {
            return false;
        }
        if (choice.Mode == command.TargetMode)
        {
            return false;
        }
        Transition(choice with
        {
            Mode = command.TargetMode
        }, access, frame);
        return true;
    }

    internal bool ToggleMute(long frame) => choice.Mode is "enabled" or "muted" &&
        Apply(new(State.Revision, State.Action), frame);

    // Samples from a previous client or a pending permission or persistence
    // check must not pass through a new lease.
    internal void InvalidateSamples(long frame) => Transition(choice, access, frame);

    // Sample positions belong to a capture epoch. Preferences belong to the
    // worker and survive a pause, source change or supervised restart.
    internal void ResetTimeline(bool unsupportedPlayback = false)
    {
        this.unsupportedPlayback = unsupportedPlayback;
        allowedFrom = nextFrame = 0;
        peak = null;
        revision++;
    }

    void Transition(MicrophoneChoice next, MicrophoneAccess availability, long frame)
    {
        if (frame < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }
        choice = next;
        access = availability;
        peak = null;
        allowedFrom = Math.Max(allowedFrom, Math.Max(frame, nextFrame));
        revision++;
    }

    // One normalized mono input over a stereo playback block on the shared sample clock.
    // The caller supplies silence for a missing playback stream. Never delay that stream
    // waiting for microphone data, or replay a late packet into a newer block.
    internal void Mix(Span<float> stereo, long start, ReadOnlySpan<float> mono,
        long acquiredAt, MicrophoneRevision lease)
    {
        if (stereo.Length == 0 || stereo.Length % 2 != 0 || start < nextFrame)
        {
            throw new ArgumentException("Expected an advancing stereo block.");
        }
        nextFrame = checked(start + stereo.Length / 2);
        peak = null;
        if (unsupportedPlayback || lease.Session != session || lease.Number != revision ||
            access != MicrophoneAccess.Available ||
            choice.Mode != "enabled" || mono.IsEmpty || acquiredAt < 0 || acquiredAt >= nextFrame)
        {
            return;
        }

        long first = Math.Max(Math.Max(start, allowedFrom), acquiredAt);
        if (first >= nextFrame || first - acquiredAt >= mono.Length)
        {
            return;
        }
        int offset = (int)(first - acquiredAt);
        int count = (int)Math.Min(mono.Length - offset, nextFrame - first);
        var input = mono.Slice(offset, count);
        foreach (float sample in input)
        {
            if (!float.IsFinite(sample))
            {
                return;
            }
        }
        float level = 0;
        int channel = (int)(first - start) * 2;
        foreach (float sample in input)
        {
            level = Math.Max(level, Math.Abs(sample));
            stereo[channel] = Math.Clamp(stereo[channel] + sample, -1f, 1f);
            stereo[channel + 1] = Math.Clamp(stereo[channel + 1] + sample, -1f, 1f);
            channel += 2;
        }
        peak = Math.Min(1f, level);
    }
}
