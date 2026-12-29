namespace F10Recorder;

internal interface IWindowsRecorder : IDisposable
{
    Settings Config
    {
        get;
    }
    string NotificationDisplayName
    {
        get;
    }
    ProfileStatus ProfileStatus
    {
        get;
    }
    string DataDirectory
    {
        get;
    }
    bool Paused
    {
        get;
    }
    bool Ready
    {
        get;
    }
    CapturePhase Phase
    {
        get;
    }
    Guid? RecoveryWarningId
    {
        get;
    }
    bool CanSave
    {
        get;
    }
    bool Saving
    {
        get;
    }
    ReplayRequestStatus[] ReplayRequests => [];
    Task CancelReplayAsync(Guid id) => Task.FromException(new InvalidOperationException("Replay cancellation is unavailable."));
    bool Applying
    {
        get;
    }
    bool CaptureModeKnown
    {
        get;
    }
    bool ScreenshotInProgress
    {
        get;
    }
    string LastScreenshot
    {
        get;
    }
    string State
    {
        get;
    }
    bool SaveRegistered
    {
        get;
    }
    bool OverlayRegistered
    {
        get;
    }
    bool ScreenshotRegistered
    {
        get;
    }
    string ApplicationName
    {
        get;
    }
    Guid WarningScope => Guid.Empty;
    Guid TargetSelection => Guid.Empty;
    int CaptureProcessId
    {
        get;
    }
    RecorderMetrics Metrics
    {
        get;
    }
    string EngineCapabilityContext
    {
        get;
    }
    event Action Changed, OpenSettingsRequested, OverlayRequested, QuitRequested, PreparingScreenshot;
    event Action<RecorderNotice> Notification;
    event Action<string, bool> Saved;
    void SampleForeground();
    void SaveReplay();
    void Pause(bool value);
    void Restart();
    Task ApplyAsync(Settings next, bool startup, WindowSelection selection = null);
    Task RepairMediaAsync();
    Task<RecordingEngineCapabilities> ProbeMediaAsync();
    void TakeScreenshot();
    Task StopAsync();
}
