using System.Runtime.InteropServices;

namespace F10Recorder;

// RecorderHost replaces the engine on explicit selection. Within one engine,
// restoration can change generation but never the original window lifetime.
// WindowCaptureTarget still verifies the per-window marker on every read.
internal sealed class WindowReplayBinding
{
    (long Handle, int Process, long Birth)? original;

    long _retryAt;

    internal void DelayEncoderRetry(long now, int failures)
    {
        int seconds = Math.Min(30, 1 << Math.Min(5, failures));
        _retryAt = now + seconds * 1000;
    }

    // Back off encoder launches, never observation of the original window.
    internal int RetryWaitMilliseconds(long now, bool available, bool reset)
    {
        if (!available || reset || now >= _retryAt)
        {
            _retryAt = 0;
            return 0;
        }
        return (int)Math.Min(100, _retryAt - now);
    }

    internal bool CheckLaunch(WindowTargetSnapshot expected, WindowTargetSnapshot actual,
        CaptureLifecycle capture, CaptureAttempt attempt)
    {
        var observed = Verify(actual);
        if (!ScreenshotCapture.SameTarget(expected, observed))
        {
            throw new WindowLaunchInterruptedException(capture, attempt, observed);
        }
        return true;
    }

    internal WindowTargetSnapshot Verify(WindowTargetSnapshot target)
    {
        if (target != null && !target.Available) return target;
        if (target is { Available: true, ProcessId: > 0, ProcessStartedUtcTicks: > 0, Generation: > 0 })
        {
            var identity = (target.Handle, target.ProcessId, target.ProcessStartedUtcTicks);
            original ??= identity;
            if (original.Value == identity) return target;
        }
        return new WindowTargetSnapshot
        {
            Phase = CapturePhase.TargetClosed,
            Reason = "Application unavailable. Select the window again to resume."
        };
    }
}

// The launch predicate can run under the producer lock. Carry the observation
// out of that lock before notifying observers, but publish before disposal waits.
internal sealed class WindowLaunchInterruptedException : OperationCanceledException
{
    readonly CaptureLifecycle _capture;
    readonly CaptureAttempt _attempt;
    readonly CapturePhase _phase;

    internal WindowLaunchInterruptedException(CaptureLifecycle capture, CaptureAttempt attempt, WindowTargetSnapshot observed)
        : base(observed.Available ? "The selected window changed during startup. Checking it again." : observed.Reason)
    {
        _capture = capture;
        _attempt = attempt;
        _phase = observed.Available ? CapturePhase.WaitingForTarget : observed.Phase;
    }

    internal void ReportLoss() => _capture.SourceUnavailable(_phase, Message, _attempt);
}

// Only the per-session values are variable. The selected HWND remains mandatory
// in the live graph, but neither a handle nor a user's endpoint goes in this binding.
internal sealed record WindowReplayProfile(string ArgumentsHash, string EndpointHash)
{
    internal static bool Matches(Settings settings) => settings.CaptureMode == "window"
        && !string.IsNullOrWhiteSpace(settings.WindowExecutable) && !string.IsNullOrWhiteSpace(settings.WindowClass)
        && settings.SystemAudio && settings.AppliedAudioLayout == AudioTrackLayout.Mixed
        && settings.VideoCodec == "h264_nvenc" && settings.FramesPerSecond == 60
        && settings.BitrateMbps == 20 && ReplayReferenceModel.SupportedMinutes(settings.ReplayMinutes);

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    static extern bool GetClientRect(nint handle, out Rect bounds);
    internal static bool ReferenceSize(WindowTargetSnapshot target) => target?.Available == true
        && GetClientRect((nint)target.Handle, out var r) && r.Right - r.Left == 1920 && r.Bottom - r.Top == 1080;
    internal const string SizeMessage = "Waiting for a 1920 × 1080 client area in the selected window.";
    // A live HWND alone cannot restart a stalled session. WindowCaptureTarget
    // changes generation after observing loss and validating the original again.
    internal static WindowTargetSnapshot CheckDelivery(WindowTargetSnapshot target,
        ref long? interruptedGeneration, bool interrupted)
    {
        if (target.Generation != interruptedGeneration) interruptedGeneration = null;
        if (!target.Available) return target;
        if (interrupted) interruptedGeneration = target.Generation;
        return interruptedGeneration == null ? target : new WindowTargetSnapshot
        {
            Generation = target.Generation, Phase = CapturePhase.WaitingForTarget,
            Reason = "Application unavailable. Video stopped. Minimize and restore the window or select it again."
        };
    }

    internal static WindowTargetSnapshot ForSession(WindowTargetSnapshot target, long? activeGeneration)
    {
        // A running session fits resizes into its fixed canvas. A new
        // session waits with the same retained-save rules as a minimized one.
        if (!target.Available || target.Generation == activeGeneration || ReferenceSize(target)) return target;
        return new WindowTargetSnapshot { Phase = CapturePhase.WaitingForTarget, Reason = SizeMessage };
    }

    internal static void RequireSize(WindowTargetSnapshot target)
    {
        if (target?.Available == true && !ReferenceSize(target)) throw new IOException(SizeMessage);
    }

    internal static ReplayQualificationContext BindContext(string[] args, WindowTargetSnapshot target, string directory,
        string clockFilter, string endpoint, int sampleRate, int channels, string format)
    {
        if (target?.Available != true || string.IsNullOrEmpty(clockFilter) || string.IsNullOrEmpty(directory)) return null;
        string graph = CaptureSession.WindowVideoSource(target, 120, true) + "," + clockFilter + ",fps=fps=60:round=near";
        string chunk = Path.Combine(directory, "chunk-%09d.ts");
        const string pipe = @"\\.\pipe\F10Recorder-";
        bool AudioPipe(string a) => a.StartsWith(pipe, StringComparison.Ordinal) && Guid.TryParseExact(a[pipe.Length..], "N", out _);
        if (args.Count(a => a == graph) != 1 || args.Count(a => a == chunk) != 1 || args.Count(AudioPipe) != 1) return null;
        string normalizedGraph = "gfxcapture=hwnd=<window>" + graph[graph.IndexOf(':')..].Replace(clockFilter, "<common-clock-filter>");
        var normalized = args.Select(a => a == graph ? normalizedGraph : a == chunk ? "<session>/chunk-%09d.ts"
            : AudioPipe(a) ? "<audio-pipe>" : a).ToArray();
        var context = new ReplayQualificationContext(normalized, 1920, 1080, endpoint, sampleRate, channels, format);
        return context.Valid ? context : null;
    }

    internal static WindowReplayProfile FromContext(ReplayQualificationContext context) => context?.Valid == true
        ? new(ReplayReferenceModel.Hash(context.Arguments), ReplayReferenceModel.Hash(context.Endpoint)) : null;

    internal static WindowReplayProfile Bind(string[] args, WindowTargetSnapshot target, string directory,
        string clockFilter, string endpoint, int sampleRate, int channels, string format) =>
        FromContext(BindContext(args, target, directory, clockFilter, endpoint, sampleRate, channels, format));

    internal string Scope(int minutes) => ReplayReferenceModel.Hash(new {
        source = "selected-window-v1", ArgumentsHash, EndpointHash, width = 1920, height = 1080,
        sampleRate = 48000, channels = 2, format = "f32le", exporter = ReplayReferenceModel.ExporterIdentity, minutes });
}

internal sealed record WindowReplayReceipt(WindowReplayProfile Profile, ReplayCalibrationReceipt Measurement);
