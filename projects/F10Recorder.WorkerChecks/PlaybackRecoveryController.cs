namespace F10Recorder;

// Observe one interruption after admission. Nothing here starts a producer,
// authorizes storage, changes device selection or retries a failed attempt.
internal sealed class PlaybackRecoveryController
{
    internal sealed record Binding(string Endpoint, string Worker, int WorkerPid, int CapturePid,
        Guid Session, long Epoch, string StorageRevision);
    internal readonly record struct Observation(Guid Session, long Epoch, string CaptureRevision,
        bool Present, bool WarningVisible, bool MediaHealthy);
    internal enum Phase { Baseline, Disconnect, Hold, Reconnect, Restored, Complete, Failed }
    internal Phase Current { get; private set; }
    internal bool CanFinish => Current == Phase.Restored && _lastStart - _entered >= 2000;
    readonly Binding _expected;
    int _last = -1, _lastStart = -1, _entered, _lastPicture, _lastProgress;
    long _revision = -1, _frames;
    double _progress;
    int? _lossStart, _returnStart;
    bool _disappeared, _returned, _lost, _recovered, _warned;

    internal PlaybackRecoveryController(Binding binding)
    {
        if (binding == null || string.IsNullOrWhiteSpace(binding.Endpoint) || string.IsNullOrWhiteSpace(binding.Worker)
            || binding.WorkerPid <= 0 || binding.CapturePid <= 0 || binding.Session == Guid.Empty
            || binding.Epoch <= 0 || string.IsNullOrWhiteSpace(binding.StorageRevision))
        {
            throw new ArgumentException("Missing session identity.");
        }
        _expected = binding;
    }

    void Require(bool good, string reason)
    {
        if (good)
        {
            return;
        }
        Current = Phase.Failed;
        throw new InvalidDataException(reason);
    }

    // at is monotonic elapsed milliseconds since readiness. The owner supplies
    // session, epoch and active capture model independently of Save estimates.
    internal Phase Observe(int at, WorkerStatus status, Observation observation)
        => Observe(at, at, status, observation);

    // A real sample spans several reads. Its earliest possible observation
    // bounds the next event, and its completion bounds the response.
    internal Phase Observe(int start, int at, WorkerStatus status, Observation observation)
    {
        Require(Current is not (Phase.Complete or Phase.Failed), "Closed attempt");
        Require(start >= Math.Max(0, _last) && at >= start && at > _last && at <= 40000
            && at - (long)Math.Max(0, _lastStart) <= 400, "Poll deadline");
        Require(status?.Instance == _expected.Worker && status.Revision > _revision && observation.Session == _expected.Session
            && observation.Epoch == _expected.Epoch && status.Metrics?.WorkerProcessId == _expected.WorkerPid
            && status.Metrics.CaptureProcessId == _expected.CapturePid, "Session changed");
        var m = status.Metrics;
        Require(status.Ready && status.Phase == CapturePhase.Buffering && !status.Paused && !status.Stopping
            && !status.Applying && !status.Saving && status.ReplayRequests is { Length: 0 }
            && m.ReplaySaveState == "None" && m.Recoveries == 0, "Worker interrupted");
        Require(status.Config is { SystemAudio: true, ReplayMinutes: 1, FramesPerSecond: 60 }
            && status.Config.PlaybackEndpointId == _expected.Endpoint && !m.PlaybackFormatMismatch, "Endpoint changed");
        // A fresh worker has no closed Save selection in this diagnostic.
        // Unmeasured output demand never authorizes capture or an export.
        Require(observation.CaptureRevision == _expected.StorageRevision && !m.ReplayStorageSafetyHeld
            && !m.ReplayStorageSafetyWarning && m.ReplayStorageSafetyKind == "Safe"
            && string.IsNullOrEmpty(m.ReplayStorageError) && m.ReplayOutputDemandKind == "Unmeasured"
            && m.ReplayOutputDemandRevision == null, "Storage changed");
        Require(m.EncodedFrames >= _frames && double.IsFinite(m.CaptureProgressSeconds)
            && m.CaptureProgressSeconds >= _progress && m.EncoderReportedDrops == 0
            && m.EncoderReportedDuplicates == 0, "Video regressed");
        Require(at - _lastPicture <= 1500 && at - _lastProgress <= 1500, "Video stalled");
        if (m.EncodedFrames > _frames)
        {
            _lastPicture = start;
        }
        if (m.CaptureProgressSeconds > _progress)
        {
            _lastProgress = start;
        }
        _frames = m.EncodedFrames;
        _progress = m.CaptureProgressSeconds;
        int previous = _lastStart;
        _lastStart = start;
        _last = at;
        _revision = status.Revision;

        // Windows discovery and the recorder's retry loop may lead each other.
        // Both must observe the same single loss and return, in that order.
        bool present = observation.Present, missing = m.PlaybackUnavailable;
        // Use the last poll before each change as the conservative event bound.
        // The operator's prompt deadlines and the recorder's response limits differ.
        if (Current == Phase.Disconnect && !_disappeared)
        {
            Require(at - _entered <= 12000, "Unconfirmed loss");
        }
        if (Current == Phase.Reconnect && !_returned)
        {
            Require(at - _entered <= 16000, "Return deadline");
        }
        if (!present)
        {
            _disappeared = true;
        }
        if (_disappeared && present)
        {
            _returned = true;
        }
        if (missing)
        {
            _lost = true;
        }
        if (_lost && !missing)
        {
            _recovered = true;
        }
        if (_disappeared || _lost)
        {
            _lossStart ??= previous;
        }
        if (_returned || _recovered)
        {
            _returnStart ??= previous;
        }
        Require(!(_returned && !present) && !(_recovered && missing), "Repeated loss");
        bool healthy = present && !missing && !observation.WarningVisible && observation.MediaHealthy;
        int elapsed = start - _entered;
        void Enter(Phase phase) { Current = phase; _entered = at; }
        switch (Current)
        {
            case Phase.Baseline:
                Require(healthy, "Missing baseline");
                if (elapsed >= 2000)
                {
                    Enter(Phase.Disconnect);
                }
                break;
            case Phase.Disconnect:
                Require(_lossStart.HasValue || healthy, "Unexpected loss indication");
                Require(!_returnStart.HasValue, "Unconfirmed loss");
                if (_lossStart is int loss && !_warned)
                {
                    Require(at - loss <= 2000, "Warning deadline");
                    _warned = observation.WarningVisible;
                }
                Require(!_warned || observation.WarningVisible, "Warning cleared early");
                if (!present && missing && _warned)
                {
                    Enter(Phase.Hold);
                }
                break;
            case Phase.Hold:
                Require(!present && missing && observation.WarningVisible, "Early return");
                if (elapsed >= 2000)
                {
                    Enter(Phase.Reconnect);
                }
                break;
            case Phase.Reconnect:
                Require(!missing || observation.WarningVisible, "Warning cleared early");
                if (_returnStart is int back)
                {
                    Require(at - back <= 10000, "Recovery deadline");
                }
                if (healthy)
                {
                    Enter(Phase.Restored);
                }
                break;
            case Phase.Restored:
                Require(healthy, "Unstable recovery");
                break;
        }
        return Current;
    }

    internal void Finish()
    {
        Require(CanFinish, "Incomplete recovery");
        Current = Phase.Complete;
    }
}
