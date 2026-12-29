using System.Diagnostics;

namespace F10Recorder;

internal sealed record CaptureStatus(CapturePhase Phase, bool Ready, string Message)
{
    internal bool NewTargetLoss
    {
        get; init;
    }
    internal SourceInterruption? EarlierLoss
    {
        get; init;
    }
    internal bool EarlierSourceLoss => EarlierLoss.HasValue;
    internal Guid? RecoveryWarningId
    {
        get; init;
    }
}
internal readonly record struct CaptureAttempt(long Value);

// Capture supervision and status consumers cross this same seam. Replay storage
// may outlive an attempt; neither its session id nor a retained PID grants readiness.
internal sealed class CaptureLifecycle
{
    CaptureStatus _retirementWait;
    readonly object gate = new();
    readonly Action<string> diagnostic;
    CaptureStatus status;
    long generation, transition;
    bool paused, closing, restart, active;
    long? _environmentChangeQpc;
    long? _observedExitQpc;
    Guid? _attemptWarningId;
    SourceInterruption? _pendingLoss;
    Func<bool> processAlive;
    internal event Action CaptureStatusChanged;
    internal CaptureLifecycle(bool paused, Action<string> diagnostic = null)
    {
        this.paused = paused;
        this.diagnostic = diagnostic ?? Log.Write;
        status = new(paused ? CapturePhase.Paused : CapturePhase.Starting, false,
            paused ? "Paused" : "Starting replay buffer…");
    }
    internal bool Paused
    {
        get
        {
            lock (gate)
            {
                return paused;
            }
        }
    }
    internal bool Closing
    {
        get
        {
            lock (gate)
            {
                return closing;
            }
        }
    }
    internal bool RestartPending
    {
        get
        {
            lock (gate)
            {
                return restart;
            }
        }
    }
    // Source loss leaves completed footage available. A reset instead blocks
    // the attached replay until the supervisor has detached the old session.
    internal bool AllowsReplaySave
    {
        get
        {
            lock (gate)
            {
                // A status read can discover process exit before supervision
                // has stopped the live timeline. Wait for the source cutoff.
                return !paused && !closing && !restart && !(active && status.Phase == CapturePhase.Recovering);
            }
        }
    }
    internal long? EnvironmentChangeQpc
    {
        get
        {
            lock (gate)
            {
                return _environmentChangeQpc;
            }
        }
    }
    // Exit can be observed before the supervisor reaches the cache. It
    // limits the current history but does not request a topology reset.
    internal long? InterruptionQpc
    {
        get
        {
            lock (gate)
            {
                return _observedExitQpc ?? _environmentChangeQpc;
            }
        }
    }

    // Multiple topology notifications can arrive during a producer drain.
    // Preserve history across those resets, never across an explicit restart.
    internal bool CanRetainHistory
    {
        get
        {
            lock (gate)
            {
                return !paused && !closing && (!restart || _environmentChangeQpc.HasValue);
            }
        }
    }
    internal long ResetRequest => ReadSupervisorRequest().Reset;

    // A Resume changes both fields. Discovery must never run with the
    // new recording intent and a reset from the preceding paused poll.
    internal (bool Paused, long Reset) ReadSupervisorRequest()
    {
        lock (gate)
        {
            return (paused, restart ? generation : 0);
        }
    }

    void ClearRestart()
    {
        restart = false;
        _environmentChangeQpc = null;
    }
    internal void CompleteReset(long request)
    {
        lock (gate)
        {
            if (request != 0 && generation == request)
            {
                ClearRestart();
            }
        }
    }
    // A mode change can accompany minimizing or closing a game. There is
    // nothing to restart while unavailable. Never consume a newer command.
    internal bool AcknowledgeUnavailableEnvironmentChange(long request)
    {
        lock (gate)
        {
            if (request == 0 || request != generation || !_environmentChangeQpc.HasValue || paused || closing)
            {
                return false;
            }
            ClearRestart();
            return true;
        }
    }
    bool Current(CaptureAttempt attempt) => active && !paused && !closing && attempt.Value == generation;
    internal bool IsCurrent(CaptureAttempt attempt)
    {
        lock (gate)
        {
            return Current(attempt);
        }
    }

    internal bool TryBeginAttempt(string message, out CaptureAttempt attempt)
    {
        string log;
        lock (gate)
        {
            attempt = default;
            if (paused || closing)
            {
                return false;
            }
            attempt = new(++generation);
            active = true;
            _observedExitQpc = null;
            ClearRestart();
            processAlive = null;
            log = Set(new(CapturePhase.Starting, false, message), "begin attempt");
        }
        Notify(log);
        return true;
    }
    internal bool AttachProcess(CaptureAttempt attempt, Func<bool> alive)
    {
        lock (gate)
        {
            if (!Current(attempt))
            {
                return false;
            }
            processAlive = alive;
            return true;
        }
    }
    // Only called by the supervisor after its existing health/progress checks.
    internal void Publish(CaptureAttempt attempt, CapturePhase phase, string message, bool ready,
        long? videoProgressQpc = null)
    {
        string log;
        lock (gate)
        {
            if (!Current(attempt) || ready && (phase != CapturePhase.Buffering || processAlive == null))
            {
                return;
            }
            if (ready && !ProcessAlive())
            {
                if (_observedExitQpc.HasValue)
                {
                    return;
                }
                log = ObserveExit();
            }
            else
            {
                if (ready && _observedExitQpc.HasValue)
                {
                    // A healthy snapshot can arrive late. Only video
                    // progress observed after the failed probe lifts it.
                    if (!(videoProgressQpc > _observedExitQpc.Value))
                    {
                        return;
                    }
                    _observedExitQpc = null;
                }
                log = Set(new(phase, ready, message));
            }
        }
        Notify(log);
    }
    internal void EndAttempt(CaptureAttempt attempt)
    {
        string log;
        lock (gate)
        {
            if (!Current(attempt))
            {
                return;
            }
            Invalidate();
            log = Set(status.Ready ? new(CapturePhase.Starting, false, "Restarting replay buffer…") : status,
                "end attempt");
        }
        Notify(log);
    }
    // Discovery can fail before the first attempt, including while a Resume
    // is waiting for its target. Report the failure without consuming that reset.
    internal void DiscoveryFailed(long observedReset, string message)
    {
        string log;
        lock (gate)
        {
            if (closing || paused || active || (restart ? generation : 0) != observedReset)
            {
                return;
            }
            log = Set(new(CapturePhase.Recovering, false, message));
        }
        Notify(log);
    }

    internal void WaitForHistoryRetirement()
    {
        string log;
        lock (gate)
        {
            // Only the supervisor between producers can enter this wait.
            // Compare the shared state by identity, never by its display text.
            if (closing || paused || restart || active || ReferenceEquals(status, _retirementWait))
            {
                return;
            }
            _retirementWait = new(CapturePhase.Recovering, false, "Waiting for earlier replay sessions to close.")
            {
                RecoveryWarningId = Guid.NewGuid()
            };
            log = Set(_retirementWait);
        }
        Notify(log);
    }

    internal void WindowChanged(WindowTargetSnapshot observed, long? previousGeneration,
        bool producerInterrupted = false)
    {
        // A screenshot read can observe the outage and advance the window
        // generation before supervision sees the restored original.
        bool returned = observed.Available && previousGeneration.HasValue && previousGeneration != observed.Generation;
        SourceUnavailable(observed.Phase, observed.Reason, producerInterrupted, observed.RecoveryWarningId,
            windowReturned: returned);
    }

    internal void SourceUnavailable(CapturePhase phase, string message, bool producerInterrupted = false,
        Guid? recoveryWarningId = null, CaptureAttempt? attempt = null, bool windowReturned = false)
    {
        string log;
        lock (gate)
        {
            if (attempt.HasValue && !Current(attempt.Value))
            {
                return;
            }
            // A display reset invalidates the attempt before the window
            // producer stops. Remember that interruption without consuming
            // the reset or overwriting a newer owner command.
            if (paused || closing || restart && !(_environmentChangeQpc.HasValue && producerInterrupted))
            {
                return;
            }
            bool invalidated = active;
            bool windowLoss = WindowTargetSnapshot.IsWindowLoss(phase);
            if (windowLoss)
            {
                // A command reply can show the status before the event poll.
                // Keep one identity through both paths and every repeat poll.
                if (producerInterrupted || invalidated || phase != status.Phase)
                {
                    recoveryWarningId ??= Guid.NewGuid();
                }
                else
                {
                    recoveryWarningId ??= status.RecoveryWarningId;
                }
            }
            if (invalidated)
            {
                Invalidate();
            }
            log = Set(new(phase, false, message)
            {
                RecoveryWarningId = recoveryWarningId
            },
                invalidated ? "source unavailable" : null, interrupted: producerInterrupted || invalidated,
                windowReturned: windowReturned);
        }
        Notify(log);
    }
    internal void Close()
    {
        string log;
        lock (gate)
        {
            if (closing)
            {
                return;
            }
            closing = true;
            Invalidate();
            log = Set(new(CapturePhase.Stopped, false, "Recorder is stopping."), "shutdown");
        }
        Notify(log);
    }
    internal void Restart(bool environmentChange = false)
    {
        string log;
        lock (gate)
        {
            if (closing)
            {
                return;
            }
            if (!environmentChange)
            {
                _pendingLoss = null;
            }
            // Coalesce topology notifications at the first observation.
            // A later notification must never convert an explicit restart.
            _environmentChangeQpc = environmentChange && (!restart || _environmentChangeQpc.HasValue)
                ? _environmentChangeQpc ?? Stopwatch.GetTimestamp() : null;
            // A topology notification is not a return. Keep the existing
            // outage until the supervisor sees a change or begins an attempt.
            bool waiting = _environmentChangeQpc.HasValue && !active && status.RecoveryWarningId.HasValue;
            restart = true;
            Invalidate();
            log = Set(waiting ? status : new(paused ? CapturePhase.Paused : CapturePhase.Starting, false,
                paused ? "Paused" : "Restarting replay buffer…"), "restart requested");
        }
        Notify(log);
    }
    internal void Pause(bool value) => ChangePause(value)?.Invoke();

    // The engine commits its replay selection and capture intent together.
    // Defer observer code until the caller has also left its admission lock.
    internal Action ChangePause(bool value)
    {
        string log;
        lock (gate)
        {
            if (closing || paused == value)
            {
                return null;
            }
            paused = value;
            _pendingLoss = null;
            _environmentChangeQpc = null;
            restart = true;
            Invalidate();
            log = Set(new(value ? CapturePhase.Paused : CapturePhase.Starting, false,
                value ? "Paused" : "Starting replay buffer…"), value ? "pause requested" : "resume requested");
        }
        return () => Notify(log);
    }
    void Invalidate()
    {
        generation++;
        active = false;
        processAlive = null;
    }
    bool ProcessAlive()
    {
        try
        {
            return processAlive != null && processAlive();
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
    // Called with the lifecycle lock held by either source of the first observation.
    string ObserveExit()
    {
        _observedExitQpc ??= Stopwatch.GetTimestamp();
        return Set(new(CapturePhase.Recovering, false, "Capture process is no longer running."),
            "process unavailable");
    }

    internal CaptureStatus ReadCaptureStatus(bool presenting = false)
    {
        CaptureStatus result;
        string log = null;
        lock (gate)
        {
            // This read may reject readiness, never establish it. A later live
            // process still needs fresh supervisor evidence before becoming ready.
            // A completed segment can already exist before the first
            // Buffering message. Startup without an attached process is normal.
            bool attached = active && processAlive != null && status.Phase == CapturePhase.Starting;
            if ((status.Ready || attached) && (!active || !ProcessAlive()))
            {
                log = ObserveExit();
            }
            result = status;
            // Only the owner delivering to the UI consumes the observation.
            // A retry can supersede an outage before its callback runs.
            if (presenting && _pendingLoss is { } loss)
            {
                if (status.Phase is CapturePhase.Starting or CapturePhase.Buffering ||
                    status.Phase == CapturePhase.Recovering && loss.WindowLoss)
                {
                    result = status with
                    {
                        EarlierLoss = loss
                    };
                }
                else
                    if (WindowTargetSnapshot.IsWindowLoss(status.Phase))
                    {
                        result = status with
                        {
                            NewTargetLoss = true
                        };
                    }
                _pendingLoss = null;
            }
        }
        if (log != null)
        {
            Notify(log);
        }
        return result;
    }
    string Set(CaptureStatus next, string reason = null, bool interrupted = false, bool windowReturned = false)
    {
        // Starting can fall between worker polls. Give the next failure
        // its own identity even when both sampled phases are Recovering.
        if (next.Phase == CapturePhase.Recovering && !next.RecoveryWarningId.HasValue)
        {
            _attemptWarningId ??= Guid.NewGuid();
            next = next with
            {
                RecoveryWarningId = _attemptWarningId
            };
        }
        else
            if (next.Phase != CapturePhase.Recovering || next.RecoveryWarningId != _attemptWarningId)
            {
                _attemptWarningId = null;
            }
        // Compare resolved IDs, including generated discovery failures. A
        // repeated observation is not a new loss. If both events arrive
        // before delivery, the window loss is still the more specific one.
        bool changed = status.Phase != next.Phase || status.RecoveryWarningId != next.RecoveryWarningId;
        bool windowLoss = windowReturned || WindowTargetSnapshot.IsWindowLoss(next.Phase);
        if ((interrupted || changed && (windowLoss || next.Phase == CapturePhase.Recovering)) &&
            (windowLoss || _pendingLoss is not { WindowLoss: true }))
        {
            _pendingLoss = new SourceInterruption(next.RecoveryWarningId ?? Guid.NewGuid(), windowLoss);
        }
        bool meaningful = reason != null || changed || status.Ready != next.Ready;
        status = next;
        return meaningful ?
            $"Capture transition {++transition}; attempt={generation}; phase={next.Phase}; ready={next.Ready}; reason={reason ?? next.Message}" : null;
    }
    void Notify(string log)
    {
        // Diagnostics and subscriber callbacks never execute under the state lock.
        if (log != null)
        {
            Report(log);
        }
        var observers = CaptureStatusChanged;
        if (observers == null)
        {
            return;
        }
        foreach (Action observer in observers.GetInvocationList())
        {
            try
            {
                observer();
            }
            catch (Exception ex)
            {
                Report("Capture status observer failed: " + ex);
            }
        }
    }
    void Report(string message)
    {
        try
        {
            diagnostic(message);
        }
        catch (Exception)
        {
        }
    }
}
