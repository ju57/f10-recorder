using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static int CheckMicController(string root, PanelChange change)
    {
        FreshPlaybackFolder(root);
        var rejected = new List<string>();
        var trace = new List<object>();
        void Reject(string name, Action operation)
        {
            try { operation(); }
            catch (IOException) { rejected.Add(name); return; }
            throw new IOException("Unexpected acceptance of " + name);
        }
        string[] take = ["--microphone-controller-take", "a", "b", "c", "d", "e", "f", "g"];
        Require(MicRequest.Parse(take) == null && MicRequest.Parse([.. take, "--yes"]) == null &&
            MicRequest.Parse([.. take, MicConsent])?.Live == true, "Explicit live consent flag required.");
        var device = new MicrophoneDevice("virtual-input", "Simulated microphone", MicrophoneAccess.Available, true);
        string id = ReplayReferenceModel.Hash(device.Id);
        Reject("wrong-device", () => SelectMic([device], id + "wrong"));
        Reject("denied", () => SelectMic([device with { Access = MicrophoneAccess.Denied }], id));
        var binding = new MicBinding("plan", "receipt", "revision", "host", "volume", "exporter",
            "output", id, "scope", "startup", "driver", "controller", "desktop", "windows", "core");
        string file = Path.Combine(root, "mic-preflight.json");
        Write(file, binding);
        string sha = HashFile(file);
        Reject("wrong-input", () => (binding with { Input = "other" }).Consume(file, sha));
        Reject("changed-receipt", () => (binding with { Receipt = "other" }).Consume(file, sha));
        Reject("changed-controller", () => (binding with { Controller = "other" }).Consume(file, sha));
        binding.Consume(file, sha);
        Reject("spent", () => binding.Consume(file, sha));

        CheckMicRelease(lost: false);
        CheckMicRelease(lost: true);
        RehearsePanel(root, change, trace, Reject);
        var samples = NamedCalibrationTone.StereoMarkers();
        Require(samples.Length == 96000 && samples.All(v => float.IsFinite(v) && Math.Abs(v) < .037f),
            "Invalid marker samples.");
        for (int ch = 0; ch < 2; ch++)
        {
            double Level(int hz) => Enumerable.Range(0, 48000).Sum(i =>
                samples[2 * i + ch] * Math.Sin(2 * Math.PI * hz * i / 48000)) / 24000;
            Require(Level(ch == 0 ? 440 : 660) > .036 && Math.Abs(Level(ch == 0 ? 660 : 440)) < .00001 &&
                Math.Abs(Level(997)) < .00001, "Marker channels leaked or included microphone stimulus.");
        }
        Write(Path.Combine(root, "controls.json"), new { trace, rejected, releasedBeforePublication = true,
            releasedOnLostReply = true, capture = false, virtualInputs = true });
        return 0;
    }

    static void CheckMicRelease(bool lost)
    {
        int releases = 0, drained = 0, sends = 0;
        long clock = Stopwatch.GetTimestamp();
        WorkerReply Transport(WorkerRequest request, CancellationToken token)
        {
            if (request.Command == "save")
            {
                sends++;
                if (lost)
                {
                    throw new IOException("Simulated lost reply.");
                }
                return new() { ReplayAccepted = true, ReplayQueued = false, ReplayRequestId = Guid.NewGuid(),
                    ReplaySessionId = Guid.NewGuid(), ReplayRequestedQpc = request.ReplayTriggerQpc,
                    ReplayRequestedSeconds = 60, ReplayRequestStart = 1, ReplayRequestEnd = 61 };
            }
            Require(request.Command == "status" && releases == 1, "Inputs active during settlement.");
            drained++;
            return new() { Status = new() { Instance = "test", Metrics = new() { WorkerProcessId = Environment.ProcessId } } };
        }
        var test = new PlaybackSaveController(Transport, new(), "test", clock, () => { }, default, () => clock);
        try
        {
            test.Save(0, () =>
            {
                Require(releases == 1, "Inputs active during publication.");
                throw new IOException("Simulated publication abort.");
            }, afterAdmission: () => releases++);
            throw new InvalidOperationException("Unexpected publication.");
        }
        catch (IOException error) when (error.Message == (lost ? "Simulated lost reply." : "Simulated publication abort.")) { }
        Require(releases == 1 && sends == 1 && drained == 2, "Unsettled simulated Save.");
    }

    static void RehearsePanel(string root, PanelChange change, List<object> trace, Action<string, Action> reject)
    {
        var device = new MicrophoneDevice("virtual-input", "Simulated microphone", MicrophoneAccess.Available, true);
        string data = Directory.CreateDirectory(Path.Combine(root, "profile")).FullName;
        var profile = RecordingProfile.Load(data);
        var settings = profile.Settings;
        settings.OutputDirectory = Directory.CreateDirectory(Path.Combine(root, "video")).FullName;
        settings.ScreenshotDirectory = Directory.CreateDirectory(Path.Combine(root, "pictures")).FullName;
        settings.SystemAudio = true;
        settings.PlaybackEndpointId = "virtual-output";
        settings.PlaybackEndpointName = "Generated stereo";
        new MicrophoneChoice(device.Id, device.Name, "disabled").Store(settings);
        profile.Commit(settings, false, false, false);
        var source = new WorkerMicrophone(() => [device]);
        source.Start(RecordingProfile.Load(data), choice => choice.Store(settings));
        long seq = 0, clock = Stopwatch.GetTimestamp();
        WorkerStatus Snapshot() => new()
        {
            Instance = "simulated", Phase = CapturePhase.Buffering, Revision = ++seq,
            ProfileStatus = RecordingProfile.Load(data).Status, Microphone = source.State,
            MicrophoneDevices = [device], Config = settings, Metrics = new(), Ready = true
        };
        WorkerReply Send(WorkerRequest request)
        {
            Require(request.Command == "microphone", "Unexpected worker command.");
            source.Change(request.Microphone, request.MicrophoneIssued, default);
            return new() { Status = Snapshot() };
        }
        var first = Snapshot();
        long start = Stopwatch.GetTimestamp();
        var cold = new MicCycle(device.Id, change, Send, Stopwatch.GetTimestamp, trace);
        cold.Next(first);
        trace.Add(new { warmupMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds });
        cold.Observe(Snapshot());
        CheckMicState(Send(DisableMic(source.State.Revision)).Status, device.Id, "disabled");
        if (reject == null)
        {
            source.Stop();
            return;
        }
        var cycle = new MicCycle(device.Id, change, Send, () => clock, trace);
        reject("incomplete", () => cycle.CheckCutoff(clock));
        foreach (var action in s_micActions)
        {
            cycle.Next(Snapshot());
            clock += 12 * Stopwatch.Frequency;
        }
        cycle.Observe(Snapshot());
        cycle.CheckCutoff(clock);
        reject("late-save", () => cycle.CheckCutoff(clock + 3 * Stopwatch.Frequency));
        reject("repeat", () => cycle.Next(Snapshot()));
        reject("stale", () => cycle.Observe(first));
        var stale = new MicCycle(device.Id, (s, _, _) => s, Send, () => clock, []);
        reject("no-acknowledgement", () => stale.Next(first));
        var expired = DisableMic(source.State.Revision);
        expired.MicrophoneIssued = 0;
        bool refused = false;
        try { Send(expired); }
        catch (InvalidOperationException) { refused = true; }
        Require(refused && source.State.Audible, "Missing shutdown timestamp was accepted.");
        CheckMicState(Send(DisableMic(source.State.Revision)).Status, device.Id, "disabled");
        trace.Add(new { expiredDisableRejected = true, timedDisableConfirmed = true });
        var delayed = new MicCycle(device.Id, change, request =>
        {
            clock += 2 * Stopwatch.Frequency;
            return Send(request);
        }, () => clock, []);
        reject("late-acknowledgement", () => delayed.Next(Snapshot()));
        source.Stop();
    }
}
