#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal sealed class DesktopSession(string root, ActiveSaveScope scope, Action poll)
{
    static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "desktop");
    static string Host => Path.Combine(DirectoryPath, "F10Recorder.MigrationTests.exe");
    readonly object _gate = new();
    Process? _client;
    bool _stopped;
    bool _attach;
    bool _save;

    readonly string _installed = InstalledState();

    static string InstalledState()
    {
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F10Recorder");
        string Fingerprint(string name)
        {
            string file = Path.Combine(data, name);
            return File.Exists(file) ? ReplayWorkerLatencyPilot.Hash(file, shared: true) : "absent";
        }
        return ReplayReferenceModel.Hash(ReplayWorkerLatencyPilot.Startup() + Fingerprint("settings.json")
            + Fingerprint("worker-state.json"));
    }

    internal static object Preview(bool interruption)
    {
        string? refusal = null;
        try
        {
            RequireBuild();
        }
        catch (IOException error)
        {
            refusal = error.Message;
        }
        return new
        {
            Host,
            Ready = refusal == null,
            Refusal = refusal,
            Files = Directory.Exists(DirectoryPath)
                ? Directory.GetFiles(DirectoryPath).Order().ToDictionary(p => Path.GetFileName(p), p => ReplayWorkerLatencyPilot.Hash(p))
                : null,
            Steps = interruption
                ? "Observe native Desktop warnings and tray status from minimize through recovery. No installed fullscreen host."
                : "Reject wrong instance, attach and close, observe new segments, reconnect, invoke overlay Save, detach."
        };
    }

    internal static void RequireBuild()
    {
        if (!MediaDependency.SupportsWindowEpoch)
        {
            throw new IOException("Build WorkerChecks and Desktop with the pinned window epoch engine.");
        }
        foreach (string name in new[] { "F10Recorder.Windows.dll", "F10Recorder.Core.dll" })
        {
            if (ReplayWorkerLatencyPilot.Hash(Path.Combine(DirectoryPath, name))
                != ReplayWorkerLatencyPilot.Hash(Path.Combine(AppContext.BaseDirectory, name)))
            {
                throw new IOException("Desktop and private worker builds differ.");
            }
        }
        foreach (string path in new[] { Host, Path.Combine(DirectoryPath, "F10Recorder.Desktop.dll"),
            Path.Combine(DirectoryPath, "F10Recorder.MigrationTests.dll") })
        {
            if (!File.Exists(path) || FileVersionInfo.GetVersionInfo(path).ProductVersion?.Split('+').Last()
                != ScenarioTurn.CurrentRevision)
            {
                throw new IOException("Build the matching private Desktop acceptance host first.");
            }
        }
    }

    internal bool Accept(WorkerRequest request, int pid)
    {
        if (pid == Environment.ProcessId)
        {
            return !request.AttachUi && request.Command is "status" or "quit";
        }
        lock (_gate)
        {
            if (_stopped || _client == null || _client.Id != pid || _client.HasExited)
            {
                return false;
            }
            if (request.Command == "status")
            {
                return !request.AttachUi || _attach;
            }
            if (!_save || request.AttachUi || request.Command != "save")
            {
                return false;
            }
            _save = false;
            return true;
        }
    }

    string PathFor(string run, string file) => Path.Combine(root, run, file);

    void Start(string run, string instance)
    {
        using var owner = Process.GetCurrentProcess();
        TrustedStorage.CreatePrivateDirectory(Path.Combine(root, run));
        var start = new ProcessStartInfo(Host)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList =
            {
                "--desktop-save", root, run, owner.Id.ToString(), owner.StartTime.ToUniversalTime().Ticks.ToString(),
                instance, scope.ProducerId!.Value.ToString()
            }
        };
        lock (_gate)
        {
            scope.Writer.RequireOpen();
            if (_stopped || _client != null)
            {
                throw new IOException("Desktop launch outside its permitted lifetime.");
            }
            _attach = run != "reject";
            _client = Process.Start(start) ?? throw new IOException("Desktop did not start.");
            _ = _client.SafeHandle;
            File.Create(PathFor(run, "start")).Dispose();
        }
    }

    string Wait(string run, string name, int? exit = null)
    {
        string path = PathFor(run, name + ".json");
        while (true)
        {
            poll();
            lock (_gate)
            {
                if (_client == null || _stopped)
                {
                    throw new IOException("Desktop was stopped.");
                }
                if (_client.HasExited)
                {
                    if (_client.ExitCode != exit || !File.Exists(path))
                    {
                        throw new IOException($"Unexpected Desktop {run} exit {_client.ExitCode} awaiting {name}.");
                    }
                    _client.Dispose();
                    _client = null;
                    return path;
                }
                if (exit == null && File.Exists(path))
                {
                    return path;
                }
            }
            Thread.Sleep(40);
        }
    }

    void Close(string run)
    {
        File.Create(PathFor(run, "close")).Dispose();
        Wait(run, "closed", 0);
        string data = Path.Combine(root, "profile");
        using var lease = ProfileOwnership.TryAcquireUi(data, out string bound);
        using var state = JsonDocument.Parse(File.ReadAllText(Path.Combine(data, "status.json")));
        using var ready = JsonDocument.Parse(File.ReadAllText(PathFor(run, "ready.json")));
        var snapshot = state.RootElement;
        if (lease == null || WorkerIdentity.DataPath(bound) != data
            || snapshot.GetProperty("UiProcessId").GetInt32() != ready.RootElement.GetProperty("pid").GetInt32()
            || snapshot.GetProperty("WorkerProcessId").GetInt32() != Environment.ProcessId
            || snapshot.GetProperty("CaptureProcessId").GetInt32() != scope.ProducerId
            || !snapshot.GetProperty("RecordingEnabled").GetBoolean() || !snapshot.GetProperty("CaptureReady").GetBoolean()
            || !snapshot.GetProperty("CanSaveReplay").GetBoolean())
        {
            throw new IOException("Desktop status or release of private UI ownership unconfirmed.");
        }
        File.WriteAllText(PathFor(run, "status.json"), snapshot.GetRawText());
    }

    internal bool FocusViolation => File.Exists(PathFor("warning", "focus-violation"));

    internal void RequireWarningObserver()
    {
        lock (_gate)
        {
            if (FocusViolation)
            {
                throw new IOException("Private Desktop took focus. Stop the batch.");
            }
            if (_stopped || _client == null || _client.HasExited || File.Exists(PathFor("warning", "failure.json")))
            {
                throw new IOException("Lost Desktop observer during window interruption.");
            }
        }
    }

    internal void BeginWarning(string instance)
    {
        Start("warning", instance);
        Wait("warning", "ready");
    }

    internal bool ObservedOrExpired(CapturePhase phase, long since) =>
        File.Exists(PathFor("warning", phase.ToString())) || Stopwatch.GetElapsedTime(since).TotalSeconds > 2;

    internal string? EndWarning(long minimized, long decoy, long restored, int original, int fresh)
    {
        RequireWarningObserver();
        Close("warning");
        using var evidence = JsonDocument.Parse(File.ReadAllText(PathFor("warning", "observed.json")));
        var trace = evidence.RootElement;
        if (trace.GetProperty("gap").GetInt64() > Stopwatch.Frequency / 2)
        {
            return "Desktop observation gap exceeded 500 ms.";
        }
        var changes = trace.GetProperty("changes").Deserialize<WarningSample[]>(WorkerProtocol.Json);
        return WarningSample.Evaluate(changes ?? [], minimized, decoy, restored,
            trace.GetProperty("finished").GetInt64(), Stopwatch.Frequency, original, fresh);
    }

    internal void Reconnect(WorkerStatus before, Func<WorkerStatus> status)
    {
        Start("reject", Guid.NewGuid().ToString());
        string rejection = Wait("reject", "rejected", 3);
        using var mismatch = JsonDocument.Parse(File.ReadAllText(rejection));
        if (mismatch.RootElement.GetProperty("actual").GetString() != before.Instance)
        {
            throw new IOException("Unexpected recorder during attachment refusal.");
        }
        Start("attach", before.Instance);
        Wait("attach", "ready");
        Close("attach");
        int detached = scope.Witness.Completed;
        while (scope.Witness.Completed < detached + 2)
        {
            poll();
            Thread.Sleep(50);
        }
        var after = status();
        if (after.Instance != before.Instance || after.Metrics.CaptureProcessId != scope.ProducerId || !after.Ready)
        {
            throw new IOException("Capture did not survive Desktop closure.");
        }
        File.WriteAllText(PathFor("attach", "progress.json"), JsonSerializer.Serialize(new
        {
            detached,
            scope.Witness.Completed,
            after.Instance,
            after.Metrics.CaptureProcessId
        }));
        Start("reconnect", before.Instance);
        Wait("reconnect", "ready");
    }

    internal WorkerReply Save()
    {
        lock (_gate)
        {
            _save = true;
            File.Create(PathFor("reconnect", "save")).Dispose();
        }
        string path = Wait("reconnect", "admission");
        return JsonSerializer.Deserialize<WorkerReply>(File.ReadAllText(path), WorkerProtocol.Json)
            ?? throw new IOException("Missing Desktop save acknowledgement.");
    }

    internal void Published(string video)
    {
        string path = Wait("reconnect", "saved");
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        if (saved.RootElement.GetProperty("file").GetString() != video)
        {
            throw new IOException("Desktop publication differs from the private worker.");
        }
        Close("reconnect");
    }

    internal void Stop()
    {
        lock (_gate)
        {
            _stopped = true;
            if (_client != null)
            {
                if (!_client.HasExited)
                {
                    _client.Kill();
                }
                if (!_client.WaitForExit(1000))
                {
                    throw new IOException("Private Desktop did not exit.");
                }
                _client.Dispose();
                _client = null;
            }
        }
        string after = InstalledState();
        File.WriteAllText(Path.Combine(root, "desktop-isolation.json"), JsonSerializer.Serialize(new
        {
            before = _installed,
            after
        }));
        if (after != _installed)
        {
            throw new IOException("Installed settings, worker state or startup changed during verification.");
        }
    }
}
