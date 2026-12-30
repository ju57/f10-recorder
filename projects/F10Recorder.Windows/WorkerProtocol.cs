using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace F10Recorder;

internal static class WorkerIdentity
{
    internal static string DataPath(string data)
    {
        string full = Path.GetFullPath(data);
        return Path.TrimEndingDirectorySeparator(Directory.Exists(full) ? Native.FinalDirectoryPath(full) : full);
    }
    internal static string Scope(string data)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        string user = identity.User?.Value ?? throw new InvalidOperationException("Current Windows user unavailable.");
        string key = user + ":" + process.SessionId + ":" + DataPath(data).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
    }
    internal static string PipeName(string data) => "F10Recorder.v1." + Scope(data);
    internal static string ControlTitle(string data)
    {
        string standard = DataPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F10Recorder"));
        string suffix = string.Equals(DataPath(data), standard, StringComparison.OrdinalIgnoreCase) ? "" :
            "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DataPath(data).ToUpperInvariant())))[..16];
        return HotkeyWindow.ControlTitle + suffix;
    }
}

internal sealed record DevelopmentExit(string Instance, int UiProcessId, long IssuedTick)
{
    internal bool IsCurrent(string instance, int uiId) =>
        Instance == instance && UiProcessId == uiId && Environment.TickCount64 - IssuedTick is >= 0 and < 5000;
}

internal sealed class WorkerRequest
{
    public int Version = WorkerProtocol.Version;
    public string Command = "status";
    public string OperationId;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string DevelopmentLaunchId;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public DevelopmentExit Exit;
    public long ReplayTriggerQpc;
    public Guid? ReplayRequestId;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MicrophoneCommand Microphone
    {
        get; set;
    }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long MicrophoneIssued
    {
        get; set;
    }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MicrophoneRevision? SelectMicrophone
    {
        get; set;
    }
    public Settings Settings;
    public WindowSelection WindowSelection;
    public bool Value;
    public bool AttachUi;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CorrelateScreenshots;
    public long AfterEvent = -1;

    internal WorkerRequest ForDispatch()
    {
        if (Command != "save" && !AttachUi)
        {
            return this;
        }
        var outgoing = (WorkerRequest)MemberwiseClone();
        if (AttachUi)
        {
            outgoing.CorrelateScreenshots = true;
        }
        if (Command == "save")
        {
            outgoing.ReplayTriggerQpc = Stopwatch.GetTimestamp();
        }
        return outgoing;
    }

    internal long ReadReplayTrigger()
    {
        long now = Stopwatch.GetTimestamp();
        if (ReplayTriggerQpc <= 0 || ReplayTriggerQpc > now ||
            Stopwatch.GetElapsedTime(ReplayTriggerQpc, now) > WorkerProtocol.CommandTimeout)
        {
            throw new InvalidDataException("The replay request timestamp is missing, expired or invalid.");
        }
        return ReplayTriggerQpc;
    }
}
internal sealed class WorkerEvent
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DevelopmentExit Exit;
    public long Sequence;
    public long CreatedQpc;
    // Server-only queue tag. Never expose the window handle or its lifetime marker.
    internal Guid? WarningScope
    {
        get; set;
    }
    internal bool AppliesTo(Guid scope) => !WarningScope.HasValue || WarningScope == scope;
    public string Kind, Title, Message;
    public Guid? ReplayRequestId;
    public long? ReplayRequestedQpc;
    public DateTimeOffset? ReplayRequestedUtc;
    public string ReplayOutcome;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool WindowLoss;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? WarningId;
    public int NotificationKind, Duration;
    public bool Success;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SavedReplay PublishedReplay;

    internal static WorkerEvent Notice(RecorderNotice notice) => new()
    {
        Kind = "notification",
        Title = notice.Title,
        Message = notice.Message,
        NotificationKind = (int)notice.Kind,
        WarningId = notice.WarningId,
        WindowLoss = notice.WindowLoss,
        Duration = notice.DurationMilliseconds,
        PublishedReplay = notice.Kind == F10Recorder.NotificationKind.ReplaySaved ? notice.Saved : null
    };

    internal RecorderNotice ToNotice()
    {
        var kind = (F10Recorder.NotificationKind)NotificationKind;
        return new(Title, Message, kind, Duration,
            kind == F10Recorder.NotificationKind.ReplaySaved ? PublishedReplay : null,
            kind == F10Recorder.NotificationKind.TargetWarning && WindowLoss,
            kind == F10Recorder.NotificationKind.TargetWarning ? WarningId : null);
    }

    internal static WorkerEvent Saved(string message, bool success, ReplayRequestInfo request, string state = null) =>
        new()
        {
            Kind = "saved",
            Message = message,
            Success = success,
            ReplayRequestId = request?.RequestId,
            ReplayRequestedQpc = request?.RequestedQpc,
            ReplayRequestedUtc = request?.RequestedUtc,
            ReplayOutcome = state ?? (success ? "Saved" : "Failed")
        };
}
internal sealed record ReplayRequestStatus(Guid RequestId, Guid SessionId, long RequestedQpc, double End, string State)
{
    public DateTimeOffset? RequestedUtc
    {
        get; init;
    }
}
internal sealed class WorkerStatus
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Development;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string DevelopmentLaunchId;
    public BuildIdentity Build;
    public string Instance;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CorrelatedScreenshots;
    // Retire deferred notices independently of the selection. No native window identity.
    public Guid WarningScope;
    public Guid TargetSelection;
    public string CompletedApply;
    public string EngineCapabilityContext;
    public long Revision;
    public Settings Config;
    // A layout hint only. Never send the selected window handle or its proof in status.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string NotificationDisplayName;
    public int RetainedPreferenceCount;
    public ProfileStatus ProfileStatus = new();
    public bool Paused, Ready, Applying, Saving, ScreenshotInProgress, SaveRegistered, OverlayRegistered, ScreenshotRegistered, Stopping;
    public CapturePhase Phase;
    // Opaque notice identity only. No window handle or target generation.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RecoveryWarningId;
    public bool CanSave;
    public string State, LastScreenshot, ApplicationName;
    public int WorkerProcessId;
    public long Sequence;
    public RecorderMetrics Metrics;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MicrophoneState Microphone
    {
        get; set;
    }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MicrophoneDevice[] MicrophoneDevices
    {
        get; set;
    }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string MicrophoneError
    {
        get; set;
    }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public MicrophoneShortcutStatus MicrophoneShortcut
    {
        get; set;
    }
    public WorkerEvent[] Events = [];
    public ReplayRequestStatus[] ReplayRequests = [];

    // The desktop edits represented settings. Opaque future preferences remain
    // worker-owned: their JSON escaping and size must not consume reply space.
    internal WorkerStatus ForClient()
    {
        var result = (WorkerStatus)MemberwiseClone();
        // A paused reply must confirm both stopped acquisition and completed
        // history. Incomplete or inconsistent diagnostics cannot grant Save.
        if (Metrics?.ReplayStorageSafetyHeld == true)
        {
            result.CanSave = false;
            result.Ready = false;
            // A stale buffering message must not advertise Save. As in
            // RecorderHost, keep Resume intent separate from this phase.
            if (Phase == CapturePhase.Buffering)
            {
                result.Phase = CapturePhase.Paused;
            }
            result.State = ReplayRejections.StorageHold;
        }
        else if (Paused)
        {
            result.Ready = false;
            result.CanSave = CanSave && Phase == CapturePhase.Paused && !Ready && !Applying && !Stopping &&
                Metrics is
                {
                    CaptureProcessId: 0, ReplayStorageSafetyHeld: false,
                    BufferedSeconds: >= ReplayCache.MinimumSaveSeconds
                };
            if (Phase == CapturePhase.Buffering || Phase == CapturePhase.Paused && Ready)
            {
                result.State = "Replay paused.";
                result.Phase = CapturePhase.Paused;
            }
        }
        if (Config != null)
        {
            result.Config = new Settings();
            foreach (var field in Settings.StoredFields)
            {
                field.SetValue(result.Config, field.GetValue(Config));
            }
            result.RetainedPreferenceCount = Math.Max(RetainedPreferenceCount,
                Config.AdditionalPreferences?.Count ?? 0);
        }
        return result;
    }
}
internal sealed class WorkerReply
{
    public int Version = WorkerProtocol.Version;
    public string Error;
    public WorkerStatus Status;
    public RecordingEngineCapabilities Capabilities;
    // Admission only. Saved is reported later, after validation and rename.
    public bool? ReplayAccepted, ReplayQueued;
    public Guid? ReplayRequestId, ReplaySessionId;
    public long? ReplayRequestedQpc;
    public string ReplayRejection;
    public bool? ReplayAdmissionCoversOpenTail;
    public long? ReplayAdmissionSnapshotPeakBytes;
    public double? ReplayRequestStart, ReplayRequestEnd, ReplayRequestedSeconds;
    internal WorkerReply WithEventPage(int count)
    {
        var result = (WorkerReply)MemberwiseClone();
        result.Status = Status.ForClient();
        result.Status.Events = Status.Events[..count];
        return result;
    }
    internal static WorkerReply FromAdmission(SaveSubmission replay, WorkerStatus status, string error = null,
        RecordingEngineCapabilities capabilities = null) =>
        new()
        {
            Error = error,
            Status = status,
            Capabilities = capabilities,
            ReplayAccepted = replay?.Accepted,
            ReplayQueued = replay?.Queued,
            ReplayRejection = replay?.Rejection,
            ReplayRequestId = replay?.Request?.RequestId,
            ReplaySessionId = replay?.Request?.SessionId,
            ReplayRequestedQpc = replay?.Request?.RequestedQpc,
            ReplayAdmissionCoversOpenTail = replay?.AdmissionDemand?.CoversOpenTail,
            ReplayAdmissionSnapshotPeakBytes = replay?.AdmissionDemand?.SnapshotPeakAllocatedBytes,
            ReplayRequestStart = replay?.Interval?.Start,
            ReplayRequestEnd = replay?.Interval?.End,
            ReplayRequestedSeconds = replay?.Interval?.RequestedSeconds
        };
}
internal sealed class WorkerProtocolMismatchException(string message) : IOException(message);

internal static partial class WorkerProtocol
{
    // Older clients omit AudioTracks and would reset a separate profile on Apply.
    internal const int Version = 10;
    // Keep ordinary v10 controls compatible. Even older workers must reject
    // development requests before attaching a UI or applying any commands.
    internal const int DevelopmentVersion = -Version - 1;
    internal static void AddProfileArguments(ProcessStartInfo info, string data)
    {
        if (RecorderHost.Development)
        {
            info.ArgumentList.Add("--development");
        }
        info.ArgumentList.Add("--data-dir");
        info.ArgumentList.Add(data);
    }
    internal const int EventHistory = 64;
    internal static bool WasStopped(string data)
    {
        try
        {
            var profile = RecordingProfile.Load(data);
            return profile.State.UserStopped || !profile.Status.CanWrite;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return false;
        }
    }
    internal const int MaxBytes = 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    internal static async Task<T> ReadAsync<T>(Stream stream, CancellationToken cancellation)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellation).ConfigureAwait(false);
        int bytes = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (bytes <= 0 || bytes > MaxBytes)
        {
            throw new InvalidDataException("Recorder message length is invalid.");
        }
        byte[] body = new byte[bytes];
        await stream.ReadExactlyAsync(body, cancellation).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(body, Json) ?? throw new InvalidDataException("Empty recorder message.");
    }
    internal static async Task WriteAsync<T>(Stream stream, T message, CancellationToken cancellation)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (body.Length > MaxBytes && message is WorkerReply { Status.Events.Length: > 1 } reply)
        {
            // A client resumes from the last delivered event. Preserve complete
            // paths and request identities even for heavily escaped Unicode.
            int low = 1, high = reply.Status.Events.Length - 1;
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                byte[] page = JsonSerializer.SerializeToUtf8Bytes(reply.WithEventPage(middle), Json);
                if (page.Length > MaxBytes)
                {
                    high = middle - 1;
                }
                else
                {
                    body = page;
                    low = middle + 1;
                }
            }
        }
        if (body.Length > MaxBytes)
        {
            throw new InvalidDataException("Recorder message is too large.");
        }
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, cancellation).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellation).ConfigureAwait(false);
        await stream.FlushAsync(cancellation).ConfigureAwait(false);
    }
    internal static Task<WorkerReply> CallAsync(string data, WorkerRequest request,
        CancellationToken cancellation = default)
        => SendAsync(data, request.ForDispatch(), cancellation);

    internal static async Task<WorkerReply> SendAsync(string data, WorkerRequest request,
        CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(request.Command == "repairMedia" ? TimeSpan.FromSeconds(180) :
            request.Command is "apply" or "quit" or "probeMedia" ? TimeSpan.FromSeconds(40) : CommandTimeout);
        using var pipe = new NamedPipeClientStream(".", WorkerIdentity.PipeName(data), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
        if (RecorderHost.Development)
        {
            request.Version = DevelopmentVersion;
            request.DevelopmentLaunchId = RecorderHost.DevelopmentLaunchId;
        }
        await WriteAsync(pipe, request, deadline.Token).ConfigureAwait(false);
        var reply = await ReadAsync<WorkerReply>(pipe, deadline.Token).ConfigureAwait(false);
        if (RecorderHost.Development && (reply.Status?.Development != true ||
            reply.Status.DevelopmentLaunchId != RecorderHost.DevelopmentLaunchId ||
            (reply.Error != null && request.AttachUi)))
        {
            throw new WorkerProtocolMismatchException("Quit the existing worker before opening this profile.");
        }
        if (reply.Version != Version)
        {
            throw new WorkerProtocolMismatchException("Recorder protocol version mismatch. Quit the older recorder before opening this build.");
        }
        return reply;
    }
    internal static WorkerReply EnsureWorker(string data, bool paused, string executable = null, bool attachUi = true)
    {
        Directory.CreateDirectory(data);
        data = WorkerIdentity.DataPath(data);
        using var launch = ProfileOwnership.AcquireLaunch(data, out data);
        try
        {
            using var check = new CancellationTokenSource(500);
            return CallAsync(data, new WorkerRequest { AttachUi = attachUi }, check.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not WorkerProtocolMismatchException &&
            (ex is IOException or OperationCanceledException or TimeoutException))
        {
        }
        var info = new ProcessStartInfo(executable ?? Environment.ProcessPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("--recorder-worker");
        AddProfileArguments(info, data);
        if (paused)
        {
            info.ArgumentList.Add("--paused");
        }
        using var child = Process.Start(info) ?? throw new IOException("Recorder worker did not start.");
        using var startup = new CancellationTokenSource(10000);
        return CallAsync(data, new WorkerRequest { AttachUi = attachUi }, startup.Token).GetAwaiter().GetResult();
    }
}
