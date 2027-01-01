using System.Runtime.InteropServices;

namespace F10Recorder;

// RecorderHost replaces the engine on explicit selection. Within one engine,
// restoration can change generation but never the original window lifetime.
// WindowCaptureTarget still verifies the per-window marker on every read.
internal sealed class WindowReplayBinding
{
    (long Handle, int Process, long Birth)? _original;

    long? _interruptedGeneration;
    internal long? InterruptedGeneration => _interruptedGeneration;
    internal void ResetDelivery() => _interruptedGeneration = null;

    internal WindowTargetSnapshot CheckDelivery(WindowTargetSnapshot target, bool interrupted,
        WindowMotion motion = null) =>
        WindowReplayProfile.CheckDelivery(target, ref _interruptedGeneration, interrupted, motion);

    internal WindowTargetSnapshot BeforeLaunch(WindowTargetSnapshot observed, long nowMilliseconds,
        bool reset, out int waitMilliseconds)
    {
        // Waiting for another sample on a live window is not a new loss.
        // Check the real target before asking for fresh motion proof.
        waitMilliseconds = RetryWaitMilliseconds(nowMilliseconds, observed?.Available == true, reset);
        return observed == null || waitMilliseconds > 0 ? observed : CheckDelivery(observed, false);
    }

    long _retryAtMilliseconds;

    internal void DelayEncoderRetry(long nowMilliseconds, int failures)
    {
        int seconds = ReplayEngine.RetryDelaySeconds(failures);
        _retryAtMilliseconds = nowMilliseconds + seconds * 1000;
    }

    // Back off encoder launches, never observation of the original window.
    internal int RetryWaitMilliseconds(long nowMilliseconds, bool available, bool reset)
    {
        if (!available || reset || nowMilliseconds >= _retryAtMilliseconds)
        {
            _retryAtMilliseconds = 0;
            return 0;
        }
        return (int)Math.Min(100, _retryAtMilliseconds - nowMilliseconds);
    }

    internal bool CheckLaunch(WindowTargetSnapshot expected, WindowTargetSnapshot actual,
        CaptureLifecycle capture, CaptureAttempt attempt, bool inputLost = false)
    {
        var observed = Verify(actual);
        if (!ScreenshotCapture.SameTarget(expected, observed))
        {
            throw new WindowLaunchInterruptedException(capture, attempt, observed);
        }
        if (inputLost)
        {
            // The producer can block on video before connecting the audio pipe.
            // Keep the loss latched beyond startup cleanup on this generation.
            throw new WindowLaunchInterruptedException(capture, attempt, CheckDelivery(observed, true));
        }
        return true;
    }

    internal WindowTargetSnapshot Verify(WindowTargetSnapshot target)
    {
        if (target != null && !target.Available)
        {
            return target;
        }
        if (target is { Available: true, ProcessId: > 0, ProcessStartedUtcTicks: > 0, Generation: > 0 })
        {
            var identity = (target.Handle, target.ProcessId, target.ProcessStartedUtcTicks);
            _original ??= identity;
            if (_original.Value == identity)
            {
                return target;
            }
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

    internal WindowLaunchInterruptedException(CaptureLifecycle capture, CaptureAttempt attempt,
        WindowTargetSnapshot observed)
        : base(observed.Available ? "The selected window changed during startup. Checking it again." : observed.Reason)
    {
        _capture = capture;
        _attempt = attempt;
        _phase = observed.Available ? CapturePhase.WaitingForTarget : observed.Phase;
    }

    internal void ReportLoss() => _capture.SourceUnavailable(_phase, Message, attempt: _attempt);
}

internal enum WindowCanvas
{
    FullHd,
    Native900
}

internal static class WindowGeometry
{
    internal static (int Width, int Height) Size(this WindowCanvas canvas) => canvas switch
    {
        WindowCanvas.FullHd => (1920, 1080),
        WindowCanvas.Native900 => (1600, 900),
        _ => throw new IOException("Unmeasured window dimensions.")
    };

    internal static WindowCanvas? Supported(int width, int height)
    {
        var size = (width, height);
        if (size == WindowCanvas.FullHd.Size())
        {
            return WindowCanvas.FullHd;
        }
        return size == WindowCanvas.Native900.Size() ? WindowCanvas.Native900 : null;
    }
}

// Only the per-session values are variable. The selected HWND remains mandatory
// in the live graph, but neither a handle nor a user's endpoint goes in this binding.
internal sealed record WindowReplayProfile(string ArgumentsHash, string EndpointHash)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public WindowCanvas Canvas
    {
        get; init;
    }

    internal static bool Matches(Settings settings) => settings.CaptureMode == "window"
        && !string.IsNullOrWhiteSpace(settings.WindowExecutable) && !string.IsNullOrWhiteSpace(settings.WindowClass)
        && settings.SystemAudio && settings.AppliedAudioLayout == AudioTrackLayout.Mixed
        && settings.VideoCodec == "h264_nvenc" && settings.FramesPerSecond == 60
        && settings.BitrateMbps == 20 && ReplayReferenceModel.SupportedMinutes(settings.ReplayMinutes);

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        internal int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")]
    static extern bool GetClientRect(nint handle, out Rect bounds);
    internal static WindowCanvas? ClientCanvas(WindowTargetSnapshot target)
    {
        if (target?.Available != true || !GetClientRect((nint)target.Handle, out var r))
        {
            return null;
        }
        return WindowGeometry.Supported(r.Right - r.Left, r.Bottom - r.Top);
    }

    internal static bool ReferenceSize(WindowTargetSnapshot target) => ClientCanvas(target) == WindowCanvas.FullHd;

    internal const string SizeMessage = "Waiting for a 1920 × 1080 or 1600 × 900 client area in the selected window.";
    // A live HWND alone cannot restart a stalled session. WindowCaptureTarget
    // changes generation after observing loss and validating the original again.
    // Motion is one provisional launch decision. Keep the interruption latched
    // until the supervisor actually attaches a fresh, admitted producer.
    internal static WindowTargetSnapshot CheckDelivery(WindowTargetSnapshot target,
        ref long? interruptedGeneration, bool interrupted, WindowMotion motion = null)
    {
        if (target.Generation != interruptedGeneration)
        {
            interruptedGeneration = null;
        }
        if (!target.Available)
        {
            return target;
        }
        if (interrupted)
        {
            interruptedGeneration = target.Generation;
        }
        if (interruptedGeneration == null ||
            !interrupted && motion?.Confirmed(target, System.Diagnostics.Stopwatch.GetTimestamp()) == true)
        {
            return target;
        }
        return new WindowTargetSnapshot
        {
            Generation = target.Generation,
            Phase = CapturePhase.WaitingForTarget,
            Reason = "Video stopped. Waiting for movement. You can also minimize and restore the window."
        };
    }

    internal static WindowTargetSnapshot ForSession(WindowTargetSnapshot target, long? activeGeneration)
    {
        // A running session fits resizes into its fixed canvas. A new
        // session waits with the same retained-save rules as a minimized one.
        if (!target.Available || target.Generation == activeGeneration || ClientCanvas(target).HasValue)
        {
            return target;
        }
        return WaitingForSize(target.Generation);
    }

    internal static WindowTargetSnapshot WaitingForSize(long generation) => new()
    {
        Generation = generation,
        Phase = CapturePhase.WaitingForTarget,
        Reason = SizeMessage
    };

    internal static void RequireSize(WindowTargetSnapshot target)
    {
        if (target?.Available == true && !ClientCanvas(target).HasValue)
        {
            throw new IOException(SizeMessage);
        }
    }

    internal static ReplayQualificationContext BindContext(string[] args, WindowTargetSnapshot target, string directory,
        string clockFilter, string endpoint, int sampleRate, int channels, string format,
        WindowCanvas canvas = WindowCanvas.FullHd)
    {
        if (target?.Available != true || string.IsNullOrEmpty(clockFilter) || string.IsNullOrEmpty(directory))
        {
            return null;
        }
        string graph = CaptureSession.WindowVideoSource(target, 120, true, canvas) + "," + clockFilter +
            ",fps=fps=60:round=near";
        string chunk = Path.Combine(directory, "chunk-%09d.ts");
        const string pipe = @"\\.\pipe\F10Recorder-";
        bool AudioPipe(string a) => a.StartsWith(pipe, StringComparison.Ordinal) &&
            Guid.TryParseExact(a[pipe.Length..], "N", out _);
        if (args.Count(a => a == graph) != 1 || args.Count(a => a == chunk) != 1 || args.Count(AudioPipe) != 1)
        {
            return null;
        }
        string normalizedGraph = "gfxcapture=hwnd=<window>" +
            graph[graph.IndexOf(':')..].Replace(clockFilter, "<common-clock-filter>");
        var normalized = args.Select(a => a == graph ? normalizedGraph : a == chunk ? "<session>/chunk-%09d.ts"
            : AudioPipe(a) ? "<audio-pipe>" : a).ToArray();
        var (width, height) = canvas.Size();
        var context = new ReplayQualificationContext(normalized, width, height, endpoint, sampleRate, channels, format);
        return context.ValidWindow ? context : null;
    }

    internal static WindowReplayProfile FromContext(ReplayQualificationContext context)
    {
        if (context?.ValidWindow != true || WindowGeometry.Supported(context.Width, context.Height) is not { } canvas)
        {
            return null;
        }
        return new(ReplayReferenceModel.Hash(context.Arguments), ReplayReferenceModel.Hash(context.Endpoint))
        {
            Canvas = canvas
        };
    }

    internal static WindowReplayProfile Bind(string[] args, WindowTargetSnapshot target, string directory,
        string clockFilter, string endpoint, int sampleRate, int channels, string format,
        WindowCanvas canvas = WindowCanvas.FullHd) =>
        FromContext(BindContext(args, target, directory, clockFilter, endpoint, sampleRate, channels, format, canvas));

    // Bind the observed launch geometry separately from the fixed output canvas.
    // Only the original client has a v1 receipt. A different request cannot
    // borrow it, even when the normalized encoder arguments are identical.
    internal string ScopeForClient(int minutes, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }
        string recipe = Scope(minutes);
        return (width, height) == Canvas.Size() ? recipe : ReplayReferenceModel.Hash(new
        {
            source = "selected-window-client",
            recipe,
            width,
            height
        });
    }

    internal bool MatchesLaunch(WindowTargetSnapshot target, int minutes, string expectedScope) =>
        expectedScope != null && target?.Available == true && GetClientRect((nint)target.Handle, out var r)
        && ScopeForClient(minutes, r.Right - r.Left, r.Bottom - r.Top) == expectedScope;

    internal string Scope(int minutes, string measuredExporter = null)
    {
        var (width, height) = Canvas.Size();
        return ReplayReferenceModel.Hash(new
        {
            source = Canvas == WindowCanvas.FullHd ? "selected-window-v1" : "selected-window-native-v2",
            ArgumentsHash,
            EndpointHash,
            width,
            height,
            sampleRate = 48000,
            channels = 2,
            format = "f32le",
            exporter = measuredExporter ?? ReplayReferenceModel.ExporterIdentity,
            minutes
        });
    }
}

internal sealed record WindowLaunchEvidence(string Acquisition, string Command, int Width, int Height);
internal sealed record WindowReplayReceipt(WindowReplayProfile Profile, ReplayCalibrationReceipt Measurement);
internal sealed record WindowReceiptBinding(string Directory, int Minutes, string FileHash)
    : ReplayQualificationBinding(Directory, FileHash)
{
    internal WindowCanvas Canvas
    {
        get; init;
    }
}
