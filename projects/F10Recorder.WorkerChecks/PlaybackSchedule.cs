using System.Diagnostics;

namespace F10Recorder;

// Raw stopwatch ticks, shared by the initial cover and the timed transitions.
// A missing value means the corresponding stage did not complete.
internal class PlaybackPresentation
{
    internal DisplayPollTrace Polls { get; } = new();
    public long Frequency => Stopwatch.Frequency;
    public long? Submit { get; set; }
    public long? PresentReturn { get; set; }
    public int? PresentResult { get; set; }
    public uint? Expected { get; set; }
    public long? FirstQuery { get; set; }
    public uint? Refresh { get; set; }
    public long? Displayed { get; set; }
    public long? Matched { get; set; }
}

// Owned by the signal thread. Only serialize after worker shutdown, including
// exceptional exits. All controller timestamps use the common 100 ns clock.
internal sealed class PlaybackSchedule(Func<long> now)
{
    internal bool ProbeBeforeGroups { get; init; }

    internal sealed class HealthCheck(long start)
    {
        public long Start { get; } = start;
        public long? Pumped { get; set; }
        public long? Safe { get; set; }
        public long? Validated { get; set; }
        public long? Failed { get; set; }
    }

    internal readonly record struct Advance(long Start, long Deadline, long? Pumped, long? Awake);

    internal sealed class Transition(byte id, long loop, Advance? previous, long entry) : PlaybackPresentation
    {
        public byte Id { get; } = id;
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Probe { get; init; }
        public long Loop100ns { get; } = loop;
        public Advance? PreviousAdvance { get; } = previous;
        public long Entry100ns { get; } = entry;
        public long? Observed100ns { get; set; }
    }

    public long? Origin100ns { get; set; }
    public long? LastLoop100ns { get; set; }
    public long? Cutoff100ns { get; set; }
    public Advance? LastAdvance { get; private set; }
    public List<HealthCheck> Checks { get; } = new(242);
    public List<Transition> Transitions { get; } = new(27);

    internal void Health(Action pump, Action safety, Action validate)
    {
        var row = new HealthCheck(now());
        Checks.Add(row);
        try
        {
            pump();
            row.Pumped = now();
            safety();
            row.Safe = now();
            validate();
            row.Validated = now();
        }
        catch
        {
            row.Failed = now();
            throw;
        }
    }

    internal void Wait(Action pump, long deadline, Action<long> pause)
    {
        var step = new Advance(now(), deadline, null, null);
        LastAdvance = step;
        pump();
        long pumped = now();
        step = step with { Pumped = pumped };
        LastAdvance = step;
        pause(deadline - pumped);
        LastAdvance = step with { Awake = now() };
    }

    internal Transition Enter(byte id, long loop, bool probe)
    {
        var row = new Transition(id, loop, LastAdvance, now()) { Probe = probe };
        Transitions.Add(row);
        return row;
    }
}
