using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    const string StereoConsent = "--record-six-primary-and-play-selected-audio";
    sealed record StereoPlan(string NamedFile, string NamedHash, string PriorHelper, NamedEndpoint Endpoint, PlaybackPlan Schedule);

    internal static int StereoCommand(string[] args)
    {
        if (args is ["--playback-stereo-plan"])
        {
            Console.WriteLine("--playback-stereo-prepare <named.json> <SHA256> <ID-hash> <engine-root> <fresh-folder> " +
                "and --playback-stereo-check <stereo.json> <SHA256> <fresh-scratch> read metadata and rehearse privately. " +
                "No streams, playback, capture or activation. Separate --playback-stereo-run <stereo.json> <SHA256> " +
                StereoConsent + " needs verified recording scope and playback permission. Six focused clicks, primary display and all selected playback " +
                "audio, quiet repeating chirp, no microphone, Escape or stop.request aborts, no retry. " +
                "Six fresh one-minute packet/exact pairs, private readback only.");
            Console.WriteLine(JsonSerializer.Serialize(PlaybackBounds()));
            return 0;
        }
        if (args is ["--playback-stereo-prepare", var source, var hash, var key, var engine, var target])
        {
            string root = Path.GetFullPath(target);
            FreshPlaybackFolder(root);
            var plan = BindStereo(Path.GetFullPath(source), hash, key, Path.GetFullPath(engine), root);
            string file = Path.Combine(root, "stereo.json");
            Write(file, plan);
            Console.WriteLine($"Prepared disarmed plan for {plan.Endpoint.Name}. SHA256 " + HashFile(file));
            return 0;
        }
        if (args is ["--playback-stereo-check", var path, var digest, var scratch])
        {
            return StereoBatch(Path.GetFullPath(path), digest, Path.GetFullPath(scratch));
        }
        if (args is ["--playback-stereo-run", var live, var sha, StereoConsent])
        {
            return StereoBatch(Path.GetFullPath(live), sha, null);
        }
        if (args is ["--playback-stereo-fixture", var cell, var challenge, var binding])
        {
            return StereoFixture(Path.GetFullPath(cell), challenge, binding);
        }
        return 2;
    }

    static void RequireNamedMix(string id)
    {
        Require(!string.IsNullOrWhiteSpace(id), "Missing selected playback ID.");
        using var audio = new LoopbackAudio(id, requireDevice: true);
        Require(audio.EndpointId == id && !audio.Unavailable && !audio.Incompatible && audio.MatchesStream(48000, 2, 8, "f32le"),
            "Selected playback device or format changed.");
    }

    static StereoPlan BindStereo(string source, string hash, string key, string engine, string folder)
    {
        Require(source.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(source) == "named.json", "Expected a private named endpoint plan.");
        using var owner = TrustedStorage.Acquire(Path.GetDirectoryName(source));
        TrustedStorage.ValidateFile(source);
        var named = ReplayCalibrationCatalog.ReadEvidence<NamedPlan>(AdmissionInput(source, hash, 131072));
        // The metadata helper is pinned by the named digest. The new controller has its own identity.
        Require(named.Devices is { Length: > 0 and <= NamedDeviceLimit }
            && named == (NamedEnvironment(folder, named.Devices) with { Helper = named.Helper }),
            "Named profile, exporter, volume, host or display changed.");
        var selected = named.Devices.Single(d => d.IdHash == key);
        CheckEndpoint(selected, named);
        var schedule = CurrentPlaybackPlan(folder, engine, new ReplayPlaybackKey(1, true, selected.Id))
            with { Root = Path.Combine(folder, "named-acquisition") };
        Require(schedule.Context.Scope(schedule.Exporter, 1) == selected.Scope && schedule.Key.FileName == selected.FileName,
            "Named recipe changed.");
        CheckPlaybackPlan(schedule, schedule, ReplayStorage.ObserveCapacity(folder).AvailableBytes,
            ReplayStorage.ObserveCapacity(Environment.SystemDirectory).AvailableBytes);
        return new(source, hash, named.Helper, selected, schedule);
    }

    static StereoPlan ReadStereo(string file, string sha)
    {
        Require(file.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(file) == "stereo.json", "Expected a private stereo plan.");
        TrustedStorage.ValidateFile(file);
        return ReplayCalibrationCatalog.ReadEvidence<StereoPlan>(AdmissionInput(file, sha, 131072));
    }

    static void CheckStereoBinding(StereoPlan plan, StereoPlan expected) =>
        Require(ReplayReferenceModel.Hash(plan) == ReplayReferenceModel.Hash(expected), "Changed stereo plan or helper.");

    static int StereoBatch(string file, string sha, string scratch)
    {
        var wall = Stopwatch.StartNew();
        string folder = Path.GetDirectoryName(file);
        using var owner = TrustedStorage.Acquire(folder);
        var c = ReadStereo(file, sha);
        var expected = BindStereo(c.NamedFile, c.NamedHash, c.Endpoint.IdHash, c.Schedule.EngineRoot, folder);
        CheckStereoBinding(c, expected);
        RequireNamedMix(c.Endpoint.Id);
        if (scratch != null)
        {
            CheckRehearsalPath(c.Schedule with { Root = folder }, scratch);
            CheckRehearsalPath(c.Schedule with { Root = Path.GetDirectoryName(c.NamedFile) }, scratch);
            FreshPlaybackFolder(scratch);
            return CheckStereo(expected, sha, scratch, wall);
        }
        CalibrationDesktop.RequireLocalDesktop();
        return RunPlaybackBatch(expected.Schedule, expected, sha, null, wall, null, expected.Endpoint);
    }

    static int StereoFixture(string cell, string challenge, string sha)
    {
        string root = Path.GetDirectoryName(cell), label = Path.GetFileName(cell);
        if (Environment.GetEnvironmentVariable(T01Challenge) != challenge || !Guid.TryParseExact(challenge, "N", out _)
            || !cell.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !s_order.Contains(label) || Path.GetFileName(root) != "named-acquisition")
        {
            return 2;
        }
        using var owner = TrustedStorage.Acquire(root);
        var plan = ReadStereo(Path.Combine(Path.GetDirectoryName(root), "stereo.json"), sha);
        using var input = File.OpenRead(Path.Combine(root, "admitted-plan.json"));
        Require(input.Length is > 0 and <= 131072, "Invalid admission record.");
        using var admission = JsonDocument.Parse(input);
        CheckFixtureBinding(plan, root, sha, admission.RootElement);
        CheckT01Stop(root);
        return CalibrationPattern.Run(cell, label, manualHandoff: true,
            lifetimeSeconds: PlaybackBounds().FixtureSeconds, namedEndpoint: plan.Endpoint.Id);
    }

    static void CheckFixtureBinding(StereoPlan plan, string root, string sha, JsonElement admission)
    {
        var p = plan.Schedule;
        Require(p.Root == root && !p.CaptureAuthorized && p.Key.Audio && p.Key.Endpoint == plan.Endpoint.Id
            && p.Helper == HashFile(typeof(ReplayCalibrationRun).Assembly.Location) && p.Fixture == NamedCalibrationTone.Recipe
            && !admission.GetProperty("synthetic").GetBoolean() && admission.GetProperty("planHash").GetString() == sha,
            "Unbound stereo fixture.");
        CheckStereoBinding(plan, admission.GetProperty("c").Deserialize<StereoPlan>());
    }

    static int CheckStereo(StereoPlan c, string sha, string scratch, Stopwatch wall)
    {
        var p = c.Schedule;
        void Reject(Action operation)
        {
            try { operation(); }
            catch (IOException) { return; }
            throw new IOException("Stereo control accepted a changed input.");
        }
        Reject(() => CheckStereoBinding(c with { Endpoint = c.Endpoint with { Id = "" } }, c));
        Reject(() => CheckStereoBinding(c with { Schedule = p with { Helper = "" } }, c));
        Reject(() => CheckStereoBinding(c with { Schedule = p with { Key = s_videoCell } }, c));
        Reject(() => CheckRehearsalPath(p, p.Root));
        Reject(() => RequireNamedMix(""));
        JsonElement Admission(bool synthetic) => JsonSerializer.SerializeToElement(new { planHash = sha, synthetic, c }, s_json);
        CheckFixtureBinding(c, p.Root, sha, Admission(false));
        Reject(() => CheckFixtureBinding(c, p.Root, sha, Admission(true)));
        Reject(() => CheckFixtureBinding(c, scratch, sha, Admission(false)));
        Reject(() => CheckFixtureBinding(c, p.Root, "wrong", Admission(false)));
        Require(StereoCommand(["--playback-stereo-run", "invalid", sha]) == 2
            && StereoFixture(Path.Combine(p.Root, "T01"), "invalid", sha) == 2, "Unarmed entry point accepted.");
        Require(!p.Context.Arguments.Contains("-an") && !p.ExactExport.Contains("-an")
            && !p.ExactValidation.Contains("-an") && p.Inspection.Contains("-af"), "Missing audio path.");
        string[] command = p.Context.Arguments.Select(s => s.Replace("<common-clock-filter>", "setpts='PTS'")
            .Replace("<audio-pipe>", @"\\.\pipe\F10Recorder-rehearsal")
            .Replace("<session>", Path.Combine(scratch, "buffer", "controlled"))).ToArray();
        CheckT01Arguments(p, ReplayCalibrationStartup.NormalizeCaptureArguments(command, scratch));
        var samples = NamedCalibrationTone.Chirp();
        Require(samples.Length == 96000 && samples.Max() is > 0.036f and <= 0.037f && samples.Min() >= -0.037f
            && Enumerable.Range(0, 48000).All(i => samples[2 * i] == samples[2 * i + 1]), "Unexpected stereo signal.");
        CheckT01Handoff(scratch, true);
        void ToneRecord(string name, int queued)
        {
            string directory = Path.Combine(scratch, name);
            Directory.CreateDirectory(directory);
            Write(Path.Combine(directory, "named-tone.json"), new { Recipe = p.Fixture, EndpointHash = c.Endpoint.IdHash,
                Frames = 60 * 48000 + 100, Queued = queued, Underruns = 0, Stopped = true });
        }
        ToneRecord("controlled-complete", 100);
        ToneRecord("controlled-short", 101);
        string complete = Path.Combine(scratch, "controlled-complete");
        NamedCalibrationTone.VerifyClosure(complete, c.Endpoint.Id);
        Reject(() => NamedCalibrationTone.VerifyClosure(complete, "other"));
        Reject(() => NamedCalibrationTone.VerifyClosure(Path.Combine(scratch, "controlled-short"), c.Endpoint.Id));
        var simulated = p with { Root = Path.Combine(scratch, "controlled"), Host = ReplayCalibrationCatalogChecks.ControlledHost };
        var fixture = ReplayCalibrationCatalogChecks.PlaybackFixture(scratch, p.Key, p.DisplayOutput);
        Reject(() => new PlaybackSequence(simulated, ReplayCalibrationCatalogChecks.ControlledHostFacts)
            .ImportFirst(SimulatedOutput(fixture, 0, false), SimulatedOutput(fixture, 0, true)));
        Console.WriteLine("Passed binding, entry, audio recipe, in-memory signal, handoff and T01 isolation controls.");
        return RunPlaybackBatch(simulated, c, sha, null, wall, fixture, c.Endpoint);
    }
}
