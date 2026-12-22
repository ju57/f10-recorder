#nullable enable
using System.Text.Json;

namespace F10Recorder;

// Only owned window diagnostics. The preview and controller share the same finite
// sequence. Neither the scope record nor the disk budget is a storage measurement.
internal sealed class FunctionalCapture
{
    readonly string _mode;
    readonly int _captures;
    readonly int _closedSaves;
    readonly int _controllerSeconds;
    int _started;
    int _stopped;
    int _saves;

    internal int SegmentWaitSeconds
    {
        get;
    }
    internal RecordingFootprint Footprint
    {
        get;
    }

    internal object Verification => new
    {
        level = "functional",
        mode = _mode,
        captures = _captures,
        closedSaves = _closedSaves,
        controllerSeconds = _controllerSeconds,
        captureHeartbeatSeconds = FunctionalWatchdog.HeartbeatSeconds,
        shutdownGraceSeconds = FunctionalWatchdog.ShutdownSeconds,
        segmentWaitSeconds = SegmentWaitSeconds,
        productionAdmission = false,
        issuesCalibration = false
    };

    FunctionalCapture(string root, string mode, int captures, int closedSaves, int segmentWaitSeconds)
    {
        _mode = mode;
        _captures = captures;
        _closedSaves = closedSaves;
        SegmentWaitSeconds = segmentWaitSeconds;
        bool minute = mode == "minute";
        _controllerSeconds = mode switch
        {
            "minute" => 120,
            "minimize" => 30,
            _ => 90
        };
        Footprint = RecordingFootprint.Declare(root, (minute ? 1536L : 512L) << 20,
            (minute ? 1152L : 384L) << 20, 100L << 30);
    }

    internal static bool TryOutput(string destination, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(destination) || destination.TrimStart().StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
            if (!candidate.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            path = candidate;
            return true;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    internal static FunctionalCapture Measurement(string root, string mode) => mode switch
    {
        "close" => new(root, mode, 1, 1, 12),
        "restore" => new(root, mode, 2, 2, 12),
        "minute" => new(root, mode, 1, 1, 72),
        _ => throw new IOException("Unknown private window measurement.")
    };

    static (string Mode, int Captures)? PrivacyProfile(string selector) =>
        selector switch
        {
            "--window-identity-checks" => ("identity", 0),
            "--window-screenshot-checks" => ("screenshots", 0),
            "--window-minimize-checks" => ("minimize", 1),
            "--window-privacy-checks" => ("video", 2),
            "--window-av-checks" => ("av", 2),
            _ => null
        };

    internal static bool IsPrivacyCheck(string selector) => PrivacyProfile(selector).HasValue;

    internal static FunctionalCapture Privacy(string root, string selector)
    {
        var profile = PrivacyProfile(selector) ?? throw new IOException("Unknown private window check.");
        return new(root, profile.Mode, profile.Captures, 0, profile.Captures == 0 ? 0 : 8);
    }

    internal void RecordScope()
    {
        using var file = File.Open(Path.Combine(Footprint.Output, "functional-test.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(file, new
        {
            verification = Verification,
            footprint = Footprint,
            build = typeof(FunctionalCapture).Assembly.ManifestModule.ModuleVersionId
        });
    }

    internal TimeSpan ControllerLimit => TimeSpan.FromSeconds(_controllerSeconds);
    internal bool IsMinimizeOnly => _mode == "minimize";
    internal bool UsesSystemAudio => _mode is "av" or "close" or "restore" or "minute";
    internal bool TakesScreenshots => _mode is "screenshots" or "video";
    internal bool RecordsVideo => _captures > 0;

    internal void BeginCapture()
    {
        if (_started >= _captures || _started != _stopped || (_closedSaves > 0 && _saves != _stopped))
        {
            throw new IOException("Unexpected capture or unfinished previous observation.");
        }
        _started++;
    }

    internal void ConfirmStopped(bool producerAbsent, CapturePhase expected, CapturePhase observed)
    {
        if (!producerAbsent || _stopped == _started)
        {
            throw new IOException("Capture closure is unconfirmed.");
        }
        if (observed != expected)
        {
            throw new IOException($"Expected {expected} at producer closure, observed {observed}.");
        }
        _stopped++;
    }

    internal void BeginClosedSave()
    {
        if (_saves >= _closedSaves || _saves >= _stopped)
        {
            throw new IOException("Only a declared Save after producer closure is allowed.");
        }
        _saves++;
    }

    internal void CheckCounts()
    {
        if (_stopped != _captures || _saves != _closedSaves)
        {
            throw new IOException("Incomplete functional capture sequence.");
        }
    }
}
