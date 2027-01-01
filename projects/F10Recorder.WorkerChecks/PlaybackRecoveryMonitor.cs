using System.Diagnostics;
using Phase = F10Recorder.PlaybackRecoveryController.Phase;

namespace F10Recorder;

// One already admitted worker, no retry or Save. The caller owns the worker,
// safety checks, observation sources and retention through joined shutdown.
internal static class PlaybackRecoveryMonitor
{
    internal enum Panel { Unknown, Clear, Unavailable }
    internal readonly record struct Witness(long Timestamp, string Endpoint, bool Present,
        bool Compatible, Panel Visible, bool MediaHealthy);
    internal readonly record struct Capture(Guid Session, long Epoch, string Revision);
    internal sealed record Sample(WorkerStatus Worker, Capture Source, Witness Evidence);

    // Poll the same source observed at prelaunch. The active storage revision
    // must also come from the owner, so a withdrawn receipt fails the attempt.
    static Capture Inspect(CaptureSession source, PlaybackRecoveryController.Binding binding, string activeRevision)
    {
        string name = Path.GetFileName(source.DirectoryPath);
        if (!name.StartsWith("session-", StringComparison.Ordinal)
            || !Guid.TryParseExact(name.AsSpan(8), "N", out var id)
            || !source.RetainEvidence || source.ProcessId != binding.CapturePid || !source.Healthy
            || source.PlaybackKey != new ReplayPlaybackKey(1, true, binding.Endpoint)
            || source.ReferenceContext is not { Valid: true } context || context.Endpoint != binding.Endpoint
            || source.AcquisitionClock == null || string.IsNullOrEmpty(activeRevision)
            || source.OutputCalibration?.Revision != activeRevision
            || source.OutputCalibration.Scope != source.ReferenceScope)
        {
            throw new InvalidDataException("Unverified capture source");
        }
        return new(id, source.AcquisitionClock.QpcEpoch, activeRevision);
    }

    // The owner supplies a bounded worker call, active reservation check and
    // independent UI/media observations. No defaults may infer them from status.
    internal static void ObserveAdmitted(PlaybackRecoveryController.Binding binding, long ready,
        CaptureSession source, Func<CancellationToken, WorkerStatus> status,
        Func<CancellationToken, string> checkSafety, Func<WorkerStatus, CancellationToken, Witness> witness,
        Action<Phase, CancellationToken> play, Action<Phase, CancellationToken> showPhase,
        Action<object> record, CancellationToken stop)
    {
        Sample Read(CancellationToken token)
        {
            var capture = Inspect(source, binding, checkSafety(token));
            var worker = status(token);
            return new(worker, capture, witness(worker, token));
        }
        Run(binding, ready, Read, play, showPhase, record, stop);
    }

    internal static PlaybackRecoveryController.Observation Validate(string endpoint, Sample sample, long from, long to)
    {
        var w = sample.Evidence;
        if (w.Timestamp < from || w.Timestamp > to || w.Endpoint != endpoint
            || w.Visible is not (Panel.Clear or Panel.Unavailable) || w.Present && !w.Compatible)
        {
            throw new InvalidDataException("Missing, stale or incompatible observation");
        }
        return new(sample.Source.Session, sample.Source.Epoch, sample.Source.Revision,
            w.Present, w.Visible == Panel.Unavailable, w.MediaHealthy);
    }

    // One STA owns each cue from open through release. A cue must complete
    // before inviting the operator to disconnect, and before ending the run.
    sealed class Cue
    {
        readonly Thread _thread;
        readonly long _started = Stopwatch.GetTimestamp();
        Exception _error;
        internal long Entered { get; private set; }
        internal long Ended { get; private set; }
        internal Cue(Action<CancellationToken> play, CancellationToken token)
        {
            _thread = new Thread(() =>
            {
                try { token.ThrowIfCancellationRequested(); Entered = Stopwatch.GetTimestamp(); play(token); }
                catch (Exception ex) { _error = ex; }
                finally { Ended = Stopwatch.GetTimestamp(); }
            }) { IsBackground = true, Name = "Playback recovery cue" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
        internal bool Complete
        {
            get
            {
                bool joined = _thread.Join(0);
                if (joined && _error != null)
                {
                    throw new IOException("Cue failed", _error);
                }
                if (Stopwatch.GetElapsedTime(_started, joined ? Ended : Stopwatch.GetTimestamp()).TotalMilliseconds > 1800)
                {
                    throw new TimeoutException("Cue deadline");
                }
                return joined;
            }
        }
        internal void Join()
        {
            if (!_thread.Join(2000))
            {
                throw new TimeoutException("Cue shutdown unconfirmed");
            }
        }
    }

    internal static void Run(PlaybackRecoveryController.Binding binding, long ready,
        Func<CancellationToken, Sample> read, Action<Phase, CancellationToken> play,
        Action<Phase, CancellationToken> showPhase, Action<object> record, CancellationToken stop)
    {
        var controller = new PlaybackRecoveryController(binding);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        lifetime.CancelAfter(40000);
        var token = lifetime.Token;
        Cue cue = null;
        int completed = 0;
        long begin = ready;
        void CheckFresh()
        {
            token.ThrowIfCancellationRequested();
            long now = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(begin, now).TotalMilliseconds > 400
                || Stopwatch.GetElapsedTime(ready, now).TotalMilliseconds > 40000)
            {
                throw new TimeoutException("Expired observation");
            }
        }
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                begin = Stopwatch.GetTimestamp();
                if (ready <= 0 || ready > begin)
                {
                    throw new InvalidDataException("Invalid readiness clock");
                }
                int start = checked((int)Stopwatch.GetElapsedTime(ready, begin).TotalMilliseconds);
                using var poll = CancellationTokenSource.CreateLinkedTokenSource(token);
                poll.CancelAfter(400);
                var sample = read(poll.Token);
                long end = Stopwatch.GetTimestamp();
                int at = checked((int)Math.Ceiling(Stopwatch.GetElapsedTime(ready, end).TotalMilliseconds));
                var before = controller.Current;
                var w = sample.Evidence;
                var m = sample.Worker?.Metrics;
                record(new { kind = "poll", start, at, begin, end, phase = before.ToString(),
                    w.Timestamp, w.Present, w.Compatible, visible = w.Visible.ToString(), w.MediaHealthy,
                    sample.Source, revision = sample.Worker?.Revision, missing = m?.PlaybackUnavailable,
                    mismatch = m?.PlaybackFormatMismatch, frames = m?.EncodedFrames, worker = m?.WorkerProcessId,
                    producer = m?.CaptureProcessId, safety = m?.ReplayStorageSafetyKind,
                    progress = m?.CaptureProgressSeconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture) });
                poll.Token.ThrowIfCancellationRequested();
                var phase = controller.Observe(start, at, sample.Worker, Validate(binding.Endpoint, sample, begin, end));
                if (cue?.Complete == true)
                {
                    completed++;
                    record(new { kind = "cue-joined", cue.Entered, cue.Ended, joined = Stopwatch.GetTimestamp(), completed });
                    cue = null;
                }
                if (phase != before)
                {
                    if (phase == Phase.Disconnect && completed != 1)
                    {
                        throw new InvalidDataException("Baseline cue incomplete");
                    }
                    record(new { kind = "transition", at, phase = phase.ToString() });
                    // Retire each instruction as soon as the action is confirmed.
                    // Wait for the new picture before scheduling the return cue.
                    CheckFresh();
                    long requested = Stopwatch.GetTimestamp();
                    showPhase(phase, poll.Token);
                    CheckFresh();
                    record(new { kind = phase is Phase.Disconnect or Phase.Reconnect ? "prompt" : "feedback",
                        requested, delivered = Stopwatch.GetTimestamp(), phase = phase.ToString() });
                }
                if ((completed == 0 && cue == null && phase == Phase.Baseline)
                    || (phase == Phase.Restored && before != phase))
                {
                    CheckFresh();
                    cue = new Cue(t => play(phase, t), token);
                    record(new { kind = "cue-scheduled", at, phase = phase.ToString() });
                }
                if (controller.CanFinish)
                {
                    CheckFresh();
                    if (completed != 2 || cue != null)
                    {
                        throw new InvalidDataException("Recovery cue incomplete");
                    }
                    controller.Finish();
                    record(new { kind = "observations-complete", at, completed });
                    return;
                }
                // Never backfill missed polls. The next interval includes the
                // previous read, evidence writes and any prompt handling.
                token.WaitHandle.WaitOne(80);
            }
        }
        catch (Exception ex)
        {
            record(new { kind = "failed", begin, end = Stopwatch.GetTimestamp(),
                phase = controller.Current.ToString(), error = ex.GetType().Name, ex.Message,
                cause = ex.InnerException?.Message });
            throw;
        }
        finally
        {
            lifetime.Cancel();
            if (cue != null)
            {
                try { cue.Join(); }
                catch { record(new { kind = "cue-shutdown-unconfirmed" }); throw; }
                record(new { kind = "cue-joined-after-stop", cue.Entered, cue.Ended, joined = Stopwatch.GetTimestamp() });
            }
        }
    }
}
