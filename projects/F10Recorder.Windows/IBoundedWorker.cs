#nullable enable
namespace F10Recorder;

// Only WorkerChecks supplies this process-local capability. No command, profile
// or calibration document can construct it. The normal worker always uses the catalog.
internal interface IBoundedWorker
{
    bool CanAwaitRestoration => false;
    WindowSelection Fixture
    {
        get;
    }
    void Validate(Settings settings, string cache, WindowCanvas canvas);
    bool MatchesAudio(Settings settings);
    string? PlaybackEndpoint
    {
        get;
    }
    void ObserveClock(MediaClock clock, Func<bool>? continuousPlayback);
    ReplayCaptureHeadroom Headroom(string cache, string output);
    string OpenSegments(Settings settings, WindowTargetSnapshot target, string directory);
    void FinishSegment(long index, int producer);
    void ObserveProducer(int pid);
    void BeforeLaunch();
    void ChargeMetadata(int bytes);
    ReplayOutputDemand Demand(ReplayOutputSelection selection);
    long OutputLimit
    {
        get;
    }
    bool Accept(WorkerRequest request, int clientPid);
}
