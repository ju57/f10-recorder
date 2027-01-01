using System.IO.Compression;
using System.Runtime.InteropServices;
using Cue = F10Recorder.PlaybackSignal.Presentation;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Deliberately no live dispatch. All packets, timestamps and presentations
    // are generated here. Use the reviewed device inventory without probing it.
    internal static int SignalCommand(string[] args)
    {
        if (args is ["--playback-signals-plan"])
        {
            Console.WriteLine("--playback-signals-check <stereo.json> <plan-SHA256> <competitor-ID-hash> <fresh-folder>. " +
                "Offline simulation, two compressed 60 s stereo tracks and a five-cell marker strip. " +
                "Allow 80 MB. No endpoint access, playback, worker session, capture or media tools.");
            return 0;
        }
        if (args is not ["--playback-signals-check", var source, var sha, var competitor, var folder])
        {
            return 2;
        }
        var (plan, a, b) = ReadSignalPair(source, sha, competitor);
        string root = Path.GetFullPath(folder);
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        Require(new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace >= PlaybackFloor + 80000000, "Signal scratch reserve.");
        SimulateSignals(root, sha, plan.NamedHash, a, b);
        Console.WriteLine("Passed offline signal pair, timestamped witness and rejection checks. No endpoints opened.");
        return 0;
    }

    static (StereoPlan, NamedEndpoint, NamedEndpoint) ReadSignalPair(string source, string sha, string competitor)
    {
        var plan = ReadStereo(Path.GetFullPath(source), sha);
        Require(Path.GetFullPath(plan.NamedFile).StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase) && Path.GetFileName(plan.NamedFile) == "named.json", "Expected named inventory.");
        TrustedStorage.ValidateFile(plan.NamedFile);
        var inventory = ReplayCalibrationCatalog.ReadEvidence<NamedPlan>(AdmissionInput(plan.NamedFile, plan.NamedHash, 131072));
        var a = inventory.Devices.Single(d => d.IdHash == plan.Endpoint.IdHash);
        var b = inventory.Devices.Single(d => d.IdHash == competitor);
        Require(!plan.Schedule.CaptureAuthorized && plan.Schedule.Key == new ReplayPlaybackKey(1, true, a.Id)
            && a == plan.Endpoint && inventory.Helper == plan.PriorHelper, "Changed signal plan.");
        CheckPair(a, b);
        return (plan, a, b);
    }

    static void CheckPair(NamedEndpoint a, NamedEndpoint b)
    {
        Require(a.Id != b.Id && a.IdHash != b.IdHash, "Duplicate endpoints.");
        foreach (var device in new[] { a, b })
        {
            Require(device is { Eligible: true, Rate: 48000, Channels: 2, Format: "f32le" }
                && !string.IsNullOrWhiteSpace(device.Id) && device.IdHash == ReplayReferenceModel.Hash(device.Id),
                "Invalid endpoint binding.");
        }
    }

    sealed class SimulatedPort(string id, float[] samples, long start, List<string> trace, string role,
        string fault) : IPlaybackSignalPort
    {
        int _frame, _tick;
        public void Observe()
        {
            trace.Add(role + "-observe");
            if (fault == "observe")
            {
                throw new IOException("Observer unavailable.");
            }
        }
        public void Play() => trace.Add(role + "-play");
        public void Dispose() => trace.Add(role + "-dispose");
        public void Pump(IPlaybackPacketSink witness)
        {
            int size = role == "B" ? 479 : 512;
            int due = ++_tick * 480;
            while (_frame < PlaybackSignal.Frames)
            {
                int count = Math.Min(size, PlaybackSignal.Frames - _frame);
                if (_frame + count > due)
                {
                    break;
                }
                bool inject = _frame == size * 200;
                long stamp = start + _frame * 10000000L / 48000;
                uint flags = fault == "silent" ? 2u : 0;
                if (inject && fault == "timestamp")
                {
                    flags |= 4;
                }
                if (inject && fault == "discontinuity")
                {
                    flags |= 1;
                }
                if (inject && fault == "clock")
                {
                    stamp += 100000;
                }
                ulong position = (ulong)_frame + 12345;
                if (inject && fault == "position")
                {
                    position++;
                }
                witness.Packet(id, position, stamp, flags, samples.AsSpan(_frame * 2, count * 2));
                _frame += count;
            }
        }
    }

    static void SimulateSignals(string root, string sha, string named, NamedEndpoint a, NamedEndpoint b)
    {
        const long origin = 235701234000, cutoff = origin + 600000000;
        var presented = new List<Cue>();
        string strip = Path.Combine(root, "markers.gray");
        using (var output = new FileStream(strip, FileMode.CreateNew, FileAccess.Write))
        {
            byte prior = 0;
            for (int i = 0; i < 3600; i++)
            {
                long t = i * 10000000L / 60;
                byte marker = PlaybackSignal.Marker(t);
                if (marker != 0 && marker != prior)
                {
                    presented.Add(new(marker, origin + t));
                }
                for (int bit = 4; bit >= 0; bit--)
                {
                    output.WriteByte((byte)(((marker >> bit) & 1) * 255));
                }
                prior = marker;
            }
        }
        var timeline = presented.ToArray();
        PlaybackSignal.CheckTimeline(origin, timeline, cutoff);
        float[] Generate(string name, bool other)
        {
            var pcm = new float[PlaybackSignal.Frames * 2];
            int chunk = other ? 1423 : 947; // Straddle cue, note and group boundaries.
            for (int i = 0; i < PlaybackSignal.Frames; i += chunk)
            {
                PlaybackSignal.Fill(other, i, pcm.AsSpan(i * 2, Math.Min(chunk, PlaybackSignal.Frames - i) * 2));
            }
            using var file = new FileStream(Path.Combine(root, name), FileMode.CreateNew, FileAccess.Write);
            using var zipped = new GZipStream(file, CompressionLevel.Fastest);
            zipped.Write(MemoryMarshal.AsBytes(pcm.AsSpan()));
            return pcm;
        }
        var selected = Generate("A.f32.gz", false);
        var other = Generate("B.f32.gz", true);
        const int delayA = 10, delayB = 17;
        var trace = new List<string>();
        void RunPair(PlaybackSignalWitness left, PlaybackSignalWitness right, List<string> events, string fault)
        {
            int tick = 0;
            PlaybackSignalPair.Run(a.Id, b.Id, (id, isB) => isB
                ? new SimulatedPort(id, other, origin + delayB * 10000L, events, "B", fault)
                : new SimulatedPort(id, selected, origin + delayA * 10000L, events, "A", ""),
                left, right, () => ++tick <= 6000, CancellationToken.None);
        }
        using var first = new PlaybackSignalWitness(a.Id, false, origin);
        using var second = new PlaybackSignalWitness(b.Id, true, origin);
        RunPair(first, second, trace, "");
        Require(trace.SequenceEqual(["A-observe", "B-observe", "A-play", "B-play", "B-dispose", "A-dispose"]),
            "Incorrect pair lifetime.");
        var observedA = first.Verify(timeline, cutoff);
        var observedB = second.Verify(timeline, cutoff);
        PlaybackSignalWitness.Observation[] Observe(bool isB, float[] pcm, int delayMs, string fault = "")
        {
            string id = isB ? b.Id : a.Id;
            using var observer = new PlaybackSignalWitness(id, isB, origin);
            using var port = new SimulatedPort(fault == "identity" ? a.Id : id, pcm, origin + delayMs * 10000L,
                [], isB ? "B" : "A", fault);
            for (int tick = 0; tick < 6000; ++tick)
            {
                port.Pump(observer);
            }
            return observer.Verify(timeline, cutoff);
        }
        var spreadMs = PlaybackSignalWitness.VerifyOverlap(observedA, observedB);
        foreach (var (rows, delay) in new[] { (observedA, delayA), (observedB, delayB) })
        {
            Require(rows.Length == 24 && rows.Count(r => r.Active) == 12 && rows.Where(r => r.Active).All(r =>
                Math.Abs(r.Onset100ns.Value - timeline[r.Marker - 17].Qpc100ns - delay * 10000) <= 50000),
                "Incorrect measured witness timing.");
        }
        var rejected = new Dictionary<string, string>();
        void Reject(string name, string expected, Action check)
        {
            try { check(); }
            catch (IOException e) when (e.Message == expected) { rejected.Add(name, e.Message); return; }
            throw new IOException("False acceptance of " + name);
        }
        var failedTrace = new List<string>();
        Reject("observer-unavailable", "Observer unavailable.", () => RunPair(first, second, failedTrace, "observe"));
        Require(failedTrace.SequenceEqual(["A-observe", "B-observe", "B-dispose", "A-dispose"]),
            "Pair played or leaked after observer failure.");
        var interrupted = new List<string>();
        using var interruptedA = new PlaybackSignalWitness(a.Id, false, origin);
        using var interruptedB = new PlaybackSignalWitness(b.Id, true, origin);
        Reject("interrupted-pair", "Invalid witness packet.",
            () => RunPair(interruptedA, interruptedB, interrupted, "discontinuity"));
        Require(interrupted.SequenceEqual(trace), "Pair leaked after packet failure.");
        Reject("duplicate", "Duplicate endpoints.", () => CheckPair(a, a));
        Reject("stale-id-hash", "Invalid endpoint binding.", () => CheckPair(a, b with { Id = b.Id + "x" }));
        Reject("wrong-id", "Wrong witness endpoint.", () => Observe(true, other, 0, "identity"));
        Reject("swapped", "Missing or mistimed witness onset.", () => Observe(false, other, 0));
        Reject("silent-B", "Missing or mistimed witness onset.", () => Observe(true, other, 0, "silent"));
        Reject("late-B", "Missing or mistimed witness onset.", () => Observe(true, other, 65));
        var separated = Observe(true, other, 35);
        Reject("separated", "Insufficient simultaneous signal overlap.",
            () => PlaybackSignalWitness.VerifyOverlap(observedA, separated));
        foreach (string fault in new[] { "timestamp", "discontinuity" })
        {
            Reject(fault, "Invalid witness packet.", () => Observe(true, other, 0, fault));
        }
        // The 479-frame packet boundaries alternate fractional clock ticks.
        // At packet 201 the unmodified timestamp is a third of a tick above prediction.
        Reject("clock", "Witness discontinuity on competitor packet 201. Frame delta=0, clock delta (100 ns)=100000.333, frames=479, flags=0x0.",
            () => Observe(true, other, 0, "clock"));
        Reject("position", "Witness discontinuity on competitor packet 201. Frame delta=1, clock delta (100 ns)=0.333, frames=479, flags=0x0.",
            () => Observe(true, other, 0, "position"));
        using var early = new PlaybackSignalWitness(a.Id, false, origin);
        early.Packet(a.Id, 0, origin, 0, selected.AsSpan(0, 960));
        early.Packet(a.Id, 480, origin + 120000, 0, selected.AsSpan(0, 960)); // Exactly +2 ms is permitted.
        Reject("both", "Witness discontinuity on selected packet 3. Frame delta=-1, clock delta (100 ns)=-20001, frames=480, flags=0x2.",
            () => early.Packet(a.Id, 959, origin + 199999, 2, selected.AsSpan(0, 960)));
        Reject("late-cutoff", "Missing presentations or wrong Save cutoff.",
            () => PlaybackSignal.CheckTimeline(origin, timeline, cutoff + 600000));
        Reject("missing-marker", "Missing presentations or wrong Save cutoff.",
            () => PlaybackSignal.CheckTimeline(origin, timeline[..^1], cutoff));
        var late = timeline.ToArray();
        late[4] = late[4] with { Qpc100ns = late[4].Qpc100ns + 250000 };
        Reject("late-marker", "Missing, late or reordered visual cue.", () => PlaybackSignal.CheckTimeline(origin, late, cutoff));
        var modified = new float[other.Length];
        void Inject(int startMs, double gain)
        {
            other.CopyTo(modified, 0);
            for (int i = startMs * 96 + 1; i < (startMs + 200) * 96; i += 2)
            {
                modified[i] = gain == 0 ? 0 : modified[i] + (float)(gain * selected[i]);
            }
        }
        Inject(2000, .1);
        Reject("right-mix", "Mixed witness code.", () => Observe(true, modified, 0));
        Inject(1000, .1);
        Reject("right-quiet", "Unexpected witness sound.", () => Observe(true, modified, 0));
        Inject(58000, 0);
        Reject("right-loss", "Missing or mistimed witness onset.", () => Observe(true, modified, 0));
        other.CopyTo(modified, 0);
        Array.Copy(other, 1500 * 96, modified, 29500 * 96, 200 * 96);
        Reject("wrong-order", "Wrong witness code.", () => Observe(true, modified, 0));

        // Feed the same clean, uneven packet sizes through the take gate.
        // RehearseTake checks every cue and observation against the raw pair.
        int cutoffs = 0;
        var rehearsal = RehearseTake(new("offline-playback-pair-v2", sha, named, true, false, false,
            a.IdHash, b.IdHash, origin, cutoff, timeline, observedA, observedB), a.Id, b.Id,
            CancellationToken.None, () => cutoffs++);
        Require(cutoffs == 1 && rehearsal.StartupA.DiscardedQpc == null && rehearsal.StartupB.DiscardedQpc == null,
            "Clean controller startup changed.");
        Write(Path.Combine(root, "simulation.json"), new {
            schema = "offline-playback-pair-v2", simulated = true, capture = false, playback = false, delayA, delayB,
            sha, named, helper = HashFile(typeof(ReplayCalibrationRun).Assembly.Location),
            a = a.IdHash, b = b.IdHash, origin, cutoff, timeline, observedA, observedB, spreadMs, rejected,
            trace, failedTrace, interrupted, rehearsal.StartupA, rehearsal.StartupB,
            files = new[] { "A.f32.gz", "B.f32.gz", "markers.gray" }.ToDictionary(n => n, n => HashFile(Path.Combine(root, n)))
        });
    }
}
