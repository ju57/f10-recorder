#nullable enable
namespace F10Recorder;

internal sealed class ActiveSaveScope(string root, WindowSelection fixture, BoundedVolume volume,
    BoundedWriter? writer = null, string? endpoint = null)
    : IBoundedWorker, IDisposable
{
    readonly string _scope = ReplayReferenceModel.Hash(root);
    int _saves;
    volatile bool _restored;
    volatile bool _expectMinimize;
    public bool CanAwaitRestoration => volume.Interruption && _expectMinimize && !_restored && Exited;
    internal void ExpectMinimize() => _expectMinimize = true;

    internal void PrepareRestoration()
    {
        Writer.RequireOpen();
        if (!CanAwaitRestoration || _producer == null || _producer.ExitCode != 0 || _segments == null
            || Volatile.Read(ref _saves) != 1)
        {
            throw new IOException("Missing verified stop and retained save before restoration.");
        }
        _segments.Dispose();
        if (Failures.Length != 0)
        {
            throw new IOException(string.Join(" ", Failures));
        }
        _producer.Dispose();
        _producer = null;
        _segments = null;
        Witness = new();
        _remaining = 128L << 20;
        _saves = 0;
        _restored = true;
    }

    internal int Launches
    {
        get; private set;
    }
    internal bool? RestorationAttempted { get; private set; } = false;
    long _remaining = 128L << 20;
    long _metadata = 16L << 20;
    internal bool MetadataExceeded => Interlocked.Read(ref _metadata) < 0;
    internal bool TryCharge(int bytes) => bytes > 0 && Interlocked.Add(ref _metadata, -bytes) >= 0;

    public void ChargeMetadata(int bytes)
    {
        if (!TryCharge(bytes))
        {
            throw new IOException("Private metadata limit reached.");
        }
    }
    SegmentPipes? _segments;
    System.Diagnostics.Process? _producer;
    internal bool? Attempted { get; private set; } = false;

    void Record(string stage, object value)
    {
        using var file = File.Open(Path.Combine(root, stage + ".json"), FileMode.CreateNew, FileAccess.Write);
        System.Text.Json.JsonSerializer.Serialize(file, value);
        file.Flush(true);
    }

    public void BeforeLaunch()
    {
        if (_restored)
        {
            RestorationAttempted = null;
        }
        else
        {
            Attempted = null;
        }
        Record(_restored ? "restored-launch-pending" : "launch-pending", new
        {
            state = "uncertain",
            rehearsal = fixture.Marker == Guid.Empty,
            worker = Environment.ProcessId,
            source = fixture.Handle,
            utc = DateTimeOffset.UtcNow
        });
    }

    public void ObserveProducer(int pid)
    {
        _producer = System.Diagnostics.Process.GetProcessById(pid);
        _ = _producer.Handle;
        Launches++;
        if (_restored)
        {
            RestorationAttempted = true;
        }
        Attempted = true;
        Record(_restored ? "restored-producer" : "producer", new
        {
            pid,
            started = _producer.StartTime.ToUniversalTime(),
            utc = DateTimeOffset.UtcNow
        });
    }

    internal int? ProducerId => _producer?.Id;
    internal BoundedWriter Writer { get; } = writer ?? new(volume);
    internal string[] Failures => _segments?.Failures ?? [];
    internal bool Exited => _producer?.HasExited == true;
    internal AcquisitionWitness Witness { get; private set; } = new();
    internal MediaClock? Clock
    {
        get; private set;
    }
    Func<bool>? _continuousPlayback;
    public void ObserveClock(MediaClock clock, Func<bool>? continuousPlayback)
    {
        Clock = clock;
        _continuousPlayback = continuousPlayback;
        CheckPlayback();
    }

    internal void CheckPlayback()
    {
        if (endpoint != null && _continuousPlayback?.Invoke() != true)
        {
            throw new AudioSave.InconclusiveException("Unverified or interrupted 48 kHz stereo endpoint.");
        }
    }
    public WindowSelection Fixture => fixture;
    public string? PlaybackEndpoint => endpoint;
    public long OutputLimit => 128L << 20;

    internal Settings Configuration(string executable, string windowClass) => new()
    {
        CaptureMode = "window",
        WindowExecutable = executable,
        WindowClass = windowClass,
        OutputDirectory = Path.Combine(root, "clips"),
        ScreenshotDirectory = Path.Combine(root, "pictures"),
        SystemAudio = endpoint != null,
        PlaybackEndpointId = endpoint ?? "",
        VideoCodec = "h264_nvenc",
        BitrateMbps = 20,
        FramesPerSecond = 60,
        ReplayMinutes = 1,
        OnlyNewFootage = false
    };

    internal DesktopSession? Desktop
    {
        get; set;
    }

    public bool Accept(WorkerRequest request, int clientPid) =>
        Desktop != null && (!volume.Interruption || clientPid != Environment.ProcessId)
            ? Desktop.Accept(request, clientPid) :
        clientPid == Environment.ProcessId && !request.AttachUi &&
        (request.Command is "status" or "quit" ||
            request.Command == "save" && Interlocked.Increment(ref _saves) == 1);

    public ReplayCaptureHeadroom Headroom(string cache, string output)
    {
        Writer.RequireOpen();
        string buffer = Path.Combine(root, "profile", "buffer");
        if (cache != buffer && Path.GetDirectoryName(cache) != buffer || output != Path.Combine(root, "clips"))
        {
            throw new IOException("Unexpected private capture destination.");
        }
        var capacity = volume.Capacity;
        return new(_scope, capacity.Volume, capacity.AllocationUnit, volume.StopBytes,
            volume.CommitmentBytes - volume.StopBytes, ReplayCapacityPolicy.CoverageMilliseconds);
    }

    public ReplayOutputDemand Demand(ReplayOutputSelection selection)
    {
        Writer.RequireOpen();
        string clips = Path.Combine(root, "clips");
        if (_segments == null || selection.Destination != clips && Path.GetDirectoryName(selection.Destination) != clips
            || selection.Inputs.Count > 32 || selection.Inputs.Sum(i => i.Extent.Length) > 128L << 20)
        {
            throw new IOException("Save is outside the private capture commitment.");
        }
        var capacity = volume.Capacity;
        return new(ReplayOutputEvidenceKind.SourceBound, _scope, selection.Identity, selection.ExporterIdentity,
            capacity.Volume, capacity.AllocationUnit, OutputLimit + (64L << 20), true, "",
            128L * 1024 * 1024 + 128 * capacity.AllocationUnit, new(32L << 20, 16L << 20));
    }

    public string OpenSegments(Settings settings, WindowTargetSnapshot target, string directory)
    {
        string cache = Path.GetDirectoryName(directory) ?? throw new IOException("Missing private cache.");
        Validate(settings, cache, WindowCanvas.FullHd);
        Headroom(directory, settings.OutputDirectory);
        if (_segments != null || Launches != (_restored ? 1 : 0)
            || target.ProcessStartedUtcTicks != fixture.ProcessStartedUtcTicks || target.ProcessId != fixture.ProcessId || target.Handle != fixture.Handle
            || !WindowCaptureTarget.Present(fixture) || !WindowReplayProfile.ReferenceSize(target))
        {
            throw new IOException("Expected an admitted launch for the original owned 1080p window.");
        }
        _segments = new(directory, bytes =>
        {
            // These bytes were already committed before launch. The pipe must
            // also drain during a supported stop, after new writes are fenced.
            if (Interlocked.Add(ref _remaining, -bytes) < 0)
            {
                throw new IOException("Private capture byte limit reached.");
            }
        }, Witness);
        return _segments.Pattern;
    }

    public void FinishSegment(long index, int producer)
    {
        (_segments ?? throw new IOException("Missing private segment receiver.")).Finish(index, producer);
        Witness.Complete(index);
    }

    public void Dispose()
    {
        try
        {
            if (_producer != null && !_producer.WaitForExit(1000))
            {
                throw new IOException("Capture process still alive.");
            }
        }
        finally
        {
            _producer?.Dispose();
            _segments?.Dispose();
        }
    }

    public bool MatchesAudio(Settings settings) =>
        settings is { MicrophoneMode: "disabled", MicrophoneEndpointId: "", AudioTracks: "mixed" }
        && (endpoint == null ? !settings.SystemAudio && settings.PlaybackEndpointId == ""
            : settings.SystemAudio && !string.IsNullOrWhiteSpace(endpoint) && settings.PlaybackEndpointId == endpoint);

    public void Validate(Settings settings, string cache, WindowCanvas canvas)
    {
        if (settings is not
            {
                CaptureMode: "window", ReplayMinutes: 1,
                FramesPerSecond: 60, VideoCodec: "h264_nvenc", BitrateMbps: 20, ReplayCacheDirectory: ""
            }
            || !MatchesAudio(settings) || canvas != WindowCanvas.FullHd || settings.OutputDirectory != Path.Combine(root, "clips")
            || cache != Path.Combine(root, "profile", "buffer"))
        {
            throw new IOException("Expected private 1080p60 window, approved audio profile and private storage.");
        }
    }
}
