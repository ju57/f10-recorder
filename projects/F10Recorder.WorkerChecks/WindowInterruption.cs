#nullable enable
using System.Diagnostics;

namespace F10Recorder;

internal sealed partial class ActiveSave
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsIconic(nint window);

    WindowFootage? _retained;
    Guid? _retainedSession;
    Guid _selection;
    long _restoredAt;
    string? _inconclusive;

    WorkerStatus ObserveWindow(ScenarioWorker worker, long after = -1)
    {
        Poll();
        _desktop?.RequireWarningObserver();
        var reply = worker.Send(new()
        {
            AfterEvent = after
        });
        var status = reply.Status;
        CheckHold(status);
        if (reply.Error != null || status.Paused
            || status.Phase is CapturePhase.Recovering or CapturePhase.TargetClosed
            || status.TargetSelection == Guid.Empty || _selection != Guid.Empty && status.TargetSelection != _selection)
        {
            Write("unexpected-window", status);
            throw new IOException(reply.Error ?? status.State);
        }
        _selection = status.TargetSelection;
        return status;
    }

    void InterruptAndRestore(ScenarioWorker worker, ActiveSaveScope scope, BackgroundCounter counter)
    {
        _stage = "healthy";
        WorkerStatus status;
        bool attached = false;
        do
        {
            Thread.Sleep(80);
            if (attached)
            {
                _desktop!.RequireWarningObserver();
            }
            status = Status(-1);
            if (_desktop != null && !attached && status.Ready && status.CanSave
                && status.Metrics.CaptureProcessId == scope.ProducerId)
            {
                _stage = "warning";
                _desktop.BeginWarning(status.Instance);
                attached = true;
                _stage = "healthy";
            }
        }
        while (!status.Ready || !status.CanSave || status.Metrics.BufferedSeconds < 4);
        if (_desktop != null && !attached || scope.Launches != 1
            || status.Metrics.CaptureProcessId != scope.ProducerId || status.Saving)
        {
            throw new IOException("Missing healthy original window producer.");
        }
        _selection = status.TargetSelection;
        Write("healthy", status);
        int original = status.Metrics.CaptureProcessId;
        _stage = "minimize";
        scope.ExpectMinimize();
        _desktop?.RequireWarningObserver();
        long minimized = Stopwatch.GetTimestamp();
        counter.Command("minimize");
        do
        {
            Thread.Sleep(50);
            status = ObserveWindow(worker);
        }
        while (status.Phase != CapturePhase.TargetMinimized || status.Ready || !status.CanSave
            || status.Metrics.CaptureProcessId != 0 || !scope.Exited
            || _desktop?.ObservedOrExpired(CapturePhase.TargetMinimized, minimized) == false);
        if (!IsIconic(new IntPtr(scope.Fixture.Handle)))
        {
            throw new IOException("The controlled window did not minimize.");
        }
        Write("minimized", status);

        _stage = "ambiguity";
        _desktop?.RequireWarningObserver();
        long decoyAt = Stopwatch.GetTimestamp();
        counter.Command("decoy");
        do
        {
            Thread.Sleep(50);
            status = ObserveWindow(worker);
            RequireStopped(status, scope);
        }
        while (status.Phase != CapturePhase.WaitingForTarget || !status.CanSave
            || _desktop?.ObservedOrExpired(CapturePhase.WaitingForTarget, decoyAt) == false);
        var matches = WindowCaptureTarget.List(status.Config.WindowExecutable, status.Config.WindowClass);
        if (matches.Count != 2 || matches.Any(row => row.ProcessId != counter.ProcessId)
            || matches[0].Title != matches[1].Title || !matches.Any(row => row.Handle == scope.Fixture.Handle)
            || !IsIconic(new IntPtr(scope.Fixture.Handle)))
        {
            throw new IOException("Missing owned same-title decoy or original source.");
        }
        Write("ambiguous", status);
        Write("interruption", new
        {
            minimized,
            decoyAt,
            observedStopped = Stopwatch.GetTimestamp(),
            Stopwatch.Frequency,
            producer = scope.ProducerId,
            original = scope.Fixture.Handle,
            decoy = matches.Single(row => row.Handle != scope.Fixture.Handle).Handle,
            code = WindowFootage.Decoy
        });
        _stage = "retained-save";
        SaveRetained(worker, scope, status.Sequence, minimized);

        _stage = "restore";
        Poll();
        lock (_launch)
        {
            _desktop?.RequireWarningObserver();
            scope.PrepareRestoration();
            _desktop?.RequireWarningObserver();
            _restoredAt = Stopwatch.GetTimestamp();
            counter.Command("restore");
        }
        do
        {
            Thread.Sleep(50);
            status = ObserveWindow(worker);
        }
        while (!status.Ready || !status.CanSave);
        Write("restored", status);
        if (scope.Launches != 2 || status.Metrics.CaptureProcessId != scope.ProducerId
            || !WindowCaptureTarget.Present(scope.Fixture) || IsIconic(new IntPtr(scope.Fixture.Handle)))
        {
            throw new IOException("Missing fresh producer on the same window lifetime.");
        }
        if (_desktop != null)
        {
            _stage = "warning";
            long resumed = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(resumed).TotalSeconds < 6)
            {
                Thread.Sleep(100);
                status = ObserveWindow(worker);
                if (!status.Ready || status.Metrics.CaptureProcessId != scope.ProducerId)
                {
                    throw new IOException("Unstable producer during Desktop dismissal observation.");
                }
            }
            _inconclusive = _desktop.EndWarning(minimized, decoyAt, _restoredAt, original, status.Metrics.CaptureProcessId);
            Write("warning-result", new
            {
                minimized,
                decoyAt,
                restoredAt = _restoredAt,
                resumed,
                Stopwatch.Frequency,
                original,
                fresh = status.Metrics.CaptureProcessId,
                observation = _inconclusive ?? "passed"
            });
        }
    }

    static void RequireStopped(WorkerStatus status, ActiveSaveScope scope)
    {
        if (status.Ready || status.Metrics.CaptureProcessId != 0 || scope.Launches != 1 || !scope.Exited
            || status.Phase is not (CapturePhase.TargetMinimized or CapturePhase.WaitingForTarget))
        {
            throw new IOException("Unexpected capture activity while the original window was unavailable.");
        }
    }

    void SaveRetained(ScenarioWorker worker, ActiveSaveScope scope, long sequence, long minimized)
    {
        _desktop?.RequireWarningObserver();
        scope.Witness.Retained();
        _saveSubmitted = true;
        var admission = worker.Send(new()
        {
            Command = "save"
        });
        Write("retained-admission", admission);
        CheckHold(admission.Status);
        if (admission.ReplayAccepted != true || admission.ReplayQueued != false
            || admission.ReplayRequestId == null || admission.ReplaySessionId == null)
        {
            throw new IOException(admission.Error ?? admission.ReplayRejection ?? "Retained Save refused.");
        }
        _retainedSession = admission.ReplaySessionId;
        while (true)
        {
            Thread.Sleep(40);
            var done = ObserveWindow(worker, sequence);
            RequireStopped(done, scope);
            var saved = done.Events.FirstOrDefault(e => e.Kind == "saved"
                && e.ReplayRequestId == admission.ReplayRequestId);
            if (saved == null)
            {
                continue;
            }
            Write("retained-publication", done);
            if (!saved.Success || !done.Metrics.LastSaveSucceeded
                || done.Metrics.LastSaveRequestId != admission.ReplayRequestId
                || done.Metrics.LastSaveAvailableSeconds is < 1 or >= 30
                || !File.Exists(saved.Message) || !Path.GetFullPath(saved.Message).StartsWith(
                    Path.Combine(root, "clips") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Retained publication failed: " + saved.Message);
            }
            _retained = new("retained", saved.Message, done.Metrics.LastSaveAvailableSeconds,
                0, minimized, scope.Witness, true);
            return;
        }
    }

    bool VerifyRestoration(WorkerReply admission, WorkerStatus done, string video, ActiveSaveScope scope)
    {
        if (_retained == null || _retainedSession == admission.ReplaySessionId || _selection != done.TargetSelection
            || string.Equals(video, _retained.Video, StringComparison.OrdinalIgnoreCase)
            || admission.ReplayRequestedQpc is not long request || request <= _restoredAt)
        {
            throw new IOException("Expected separate sessions and publications on the original selection.");
        }
        var fresh = new WindowFootage("fresh", video, done.Metrics.LastSaveAvailableSeconds, _restoredAt, request,
            scope.Witness, false);
        foreach (var clip in new[] { _retained, fresh })
        {
            _stage = "decode-" + clip.Name;
            string? failure = clip.Verify(root, CheckStorage, value => _decoderRunning = value,
                () => _stopReason = StopReason.Privacy);
            if (failure == "unobserved")
            {
                _inconclusive = "Missing controlled source observation in " + clip.Name;
            }
            else if (failure != null)
            {
                throw new IOException($"Window {failure} failure in {clip.Name} replay.");
            }
        }
        return _inconclusive == null;
    }
}
