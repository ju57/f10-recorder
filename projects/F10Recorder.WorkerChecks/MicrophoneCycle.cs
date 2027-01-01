using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    static void CheckMicState(WorkerStatus status, string id, string mode)
    {
        var input = status.Microphone;
        Require(input?.Choice.Id == id && input.Choice.Mode == mode &&
            input.Access == MicrophoneAccess.Available && input.Audible == (mode == "enabled") &&
            (input.Audible || input.Peak == null) && string.IsNullOrEmpty(status.MicrophoneError) &&
            status.MicrophoneDevices?.Count(d => d.Id == id && d.Access == MicrophoneAccess.Available) == 1 &&
            MicrophoneChoice.From(status.Config) == input.Choice, "Microphone identity, permission or state changed.");
    }

    sealed record MicEdge(string Action, long Sent, long Acknowledged, long Revision, string Mode);
    static readonly MicrophoneAction[] s_micActions = [MicrophoneAction.Enable, MicrophoneAction.Mute,
        MicrophoneAction.Unmute, MicrophoneAction.Disable, MicrophoneAction.Enable];

    static WorkerRequest DisableMic(MicrophoneRevision expected) => new()
    {
        Command = "microphone", Microphone = new(expected, MicrophoneAction.Disable),
        MicrophoneIssued = Stopwatch.GetTimestamp()
    };

    // Use the acknowledged worker state rather than a local toggle or intended
    // click time. The same transition policy drives the offline fault controls.
    sealed class MicCycle(string id, PanelChange change, Func<WorkerRequest, WorkerReply> send,
        Func<long> now, List<object> trace)
    {
        readonly List<MicEdge> _edges = [];
        MicrophoneRevision? _current;
        public void Observe(WorkerStatus status)
        {
            CheckMicState(status, id, _edges.Count == 0 ? "disabled" : _edges[^1].Mode);
            Require(_current == null || _current == status.Microphone.Revision, "Unscheduled microphone revision.");
            _current = status.Microphone.Revision;
        }

        public void Next(WorkerStatus status)
        {
            Require(_edges.Count < s_micActions.Length, "Repeated microphone cycle.");
            Observe(status);
            var prior = status.Microphone.Revision;
            var action = s_micActions[_edges.Count];
            long sent = 0, ack = 0;
            var reply = change(status, action, request =>
            {
                Require(sent == 0 && request.Command == "microphone" &&
                    request.Microphone == new MicrophoneCommand(prior, action), "Unbound microphone dispatch.");
                sent = now();
                var result = send(request);
                ack = now();
                return result;
            });
            CheckMicState(reply, id, new MicrophoneCommand(prior, action).TargetMode);
            var next = reply.Microphone.Revision;
            Require(reply.Instance == status.Instance && next.Session == prior.Session &&
                next.Number > prior.Number && sent > 0 && ack >= sent && ack - sent <= Stopwatch.Frequency,
                "Late or stale microphone acknowledgement.");
            _current = next;
            var edge = new MicEdge(action.ToString(), sent, ack, next.Number, reply.Microphone.Choice.Mode);
            _edges.Add(edge);
            trace.Add(edge);
        }

        public void CheckCutoff(long trigger)
        {
            Require(_edges.Count == s_micActions.Length, "Incomplete microphone cycle.");
            for (int i = 0; i < _edges.Count; i++)
            {
                long expected = trigger - (60 - 12 * i) * Stopwatch.Frequency;
                Require(_edges[i].Sent >= expected - 2 * Stopwatch.Frequency &&
                    _edges[i].Acknowledged <= expected + Stopwatch.Frequency, "Control outside the saved interval margin.");
            }
        }
    }

    static PlaybackPublication MeasureMicrophone(string root, string data, string id, string render,
        PlaybackSaveController save, PlaybackCover cover, Func<WorkerRequest, WorkerReply> call,
        PanelChange change, Action safety, List<object> trace, CancellationToken token)
    {
        // Keep WASAPI rendering independent of UI construction, pipe waits and file hashing.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using (var tone = NamedCalibrationTone.Start(root, render, stereoMarkers: true))
                {
                    started.SetResult();
                    while (!stop.Token.WaitHandle.WaitOne(10))
                    {
                        tone.Pump();
                    }
                }
                ended.SetResult();
            }
            catch (Exception ex) { started.TrySetException(ex); ended.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        void Pump()
        {
            cover.Pump();
            safety();
            if (ended.Task.IsCompleted)
            {
                throw new IOException("Stereo marker ended early.", ended.Task.Exception);
            }
        }
        var cycle = new MicCycle(id, change, call, Stopwatch.GetTimestamp, trace);
        string instance = null;
        bool released = false;
        void ReleaseInputs()
        {
            if (released)
            {
                return;
            }
            released = true;
            stop.Cancel();
            if (instance == null)
            {
                return;
            }
            // Even when admission fails, close before publication polling or
            // cancellation settlement. Never wait on an expired trial token.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            WorkerStatus Send(WorkerRequest request)
            {
                var reply = WorkerProtocol.CallAsync(data, request, timeout.Token).GetAwaiter().GetResult();
                Require(reply.Error == null && reply.Status.Instance == instance &&
                    reply.Status.Microphone?.Choice.Id == id, "Cannot confirm microphone shutdown.");
                return reply.Status;
            }
            var status = Send(new());
            if (status.Microphone.Choice.Mode != "disabled")
            {
                status = Send(DisableMic(status.Microphone.Revision));
            }
            CheckMicState(status, id, "disabled");
            Require(status.MicrophoneShortcut == MicrophoneShortcutStatus.Inactive &&
                MicrophoneChoice.From(RecordingProfile.Load(data).Settings) == status.Microphone.Choice,
                "Microphone still armed after the measured interval.");
            trace.Add(new { disabledAt = Stopwatch.GetTimestamp(), status.Microphone.Revision.Number });
        }
        WorkerStatus Read()
        {
            Pump();
            var state = call(new()).Status;
            save.CheckStatus(state);
            cycle.Observe(state);
            instance = state.Instance;
            return state;
        }

        PlaybackPublication saved;
        thread.Start();
        try
        {
            started.Task.WaitAsync(TimeSpan.FromSeconds(3), token).GetAwaiter().GetResult();
            long origin = 0;
            for (int i = 0; i < s_micActions.Length; i++)
            {
                cycle.Next(Read());
                var status = Read();
                var input = status.Microphone;
                Require(input.Choice == MicrophoneChoice.From(RecordingProfile.Load(data).Settings) &&
                    status.MicrophoneShortcut == (input.Choice.Mode == "disabled"
                        ? MicrophoneShortcutStatus.Inactive : MicrophoneShortcutStatus.Ready),
                    "Microphone preference or shortcut mismatch.");
                if (i == 0)
                {
                    origin = Stopwatch.GetTimestamp();
                }
                long until = origin + 12 * (i + 1) * Stopwatch.Frequency;
                float peak = 0;
                long poll = 0;
                while (Stopwatch.GetTimestamp() < until)
                {
                    Pump();
                    if (Stopwatch.GetTimestamp() >= poll)
                    {
                        var sample = Read().Microphone;
                        peak = Math.Max(peak, sample.Peak ?? 0);
                        poll = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
                    }
                    Thread.Sleep(8);
                }
                trace.Add(new { stage = i, peak });
                Require(!input.Audible || peak > 0, "Inconclusive microphone pickup.");
            }
            var ready = Read();
            Require(ready.CanSave && !ready.Saving && ready.ReplayRequests.Length == 0, "Worker cannot accept one Save.");
            cycle.CheckCutoff(Stopwatch.GetTimestamp());
            saved = save.Save(ready.Sequence, cover.Pump, afterAdmission: ReleaseInputs);
            cycle.CheckCutoff(saved.Requested);
        }
        finally
        {
            try { ReleaseInputs(); }
            finally
            {
                Require(thread.Join(4000), "Stereo marker did not stop.");
                ended.Task.GetAwaiter().GetResult();
            }
        }
        NamedCalibrationTone.VerifyClosure(root, render, stereoMarkers: true);
        return saved;
    }
}
