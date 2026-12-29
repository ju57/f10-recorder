using System.Collections.Immutable;
using System.Diagnostics;

namespace F10Recorder;

internal sealed class ReplayRequestCanceledException() : OperationCanceledException("Replay canceled.");

internal sealed record ReplaySnapshot(double BufferedSeconds, double EligibleSeconds, bool HasCapacity,
    ImmutableArray<ReplayRequestStatus> Requests)
{
    internal bool Saving => !Requests.IsEmpty;
}

internal sealed partial class ReplayCache
{
    sealed class ReplayJob(Session session, ReplayRequestInfo request, ReplayInterval interval, string snapshot,
        string final,
        Dictionary<string, long> plan, ReplayVolumeCapacity target, OutputClaim output, ReplaySaveTiming timing)
    {
        internal readonly Session Session = session;
        internal readonly ReplayRequestInfo Request = request;
        internal readonly string Owner = request.RequestId.ToString("N"), Snapshot = snapshot, Final = final;
        internal ReplayInterval Interval = interval;
        internal readonly Dictionary<string, long> Plan = plan;
        internal readonly long InputPeak = plan.Values.Sum();
        internal readonly ReplayVolumeCapacity Target = target;
        internal readonly OutputClaim Output = output;
        internal readonly ReplaySaveTiming Timing = timing;
        internal readonly TaskCompletionSource<ReplaySaveResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ReplayProducerProof WaitingProof;
        internal string ProtectionError;
        internal bool CleanupUncertain;
        Dictionary<string, ReplayOutputInput> admittedInputs;
        internal readonly Dictionary<string, FileStream> Readers = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, Segment> Inputs = new(StringComparer.OrdinalIgnoreCase);

        // The last pre-rename callback and a cancel request compete for this job only.
        // Once abort begins, cleanup must still be able to run its storage guards.
        const int Open = 0, Requested = 1, Aborting = 2, Publishing = 3;
        int decision;
        internal string State => Volatile.Read(ref decision) switch
        {
            Requested or Aborting => "Canceling",
            Publishing => "Publishing",
            _ => "Exporting"
        };
        internal bool RequestCancellation() => Interlocked.CompareExchange(ref decision, Requested, Open) != Publishing;
        internal void CheckCancellation()
        {
            if (Volatile.Read(ref decision) == Requested &&
                Interlocked.CompareExchange(ref decision, Aborting, Requested) == Requested)
            {
                throw new ReplayRequestCanceledException();
            }
        }
        internal void BeginPublication()
        {
            if (Interlocked.CompareExchange(ref decision, Publishing, Open) != Open)
            {
                throw new ReplayRequestCanceledException();
            }
        }

        internal void Protect(List<Segment> available, ReplayFiles files, bool holdFiles = false)
        {
            if (holdFiles)
            {
                admittedInputs ??= Output.Selection.Inputs.ToDictionary(s => s.Path, StringComparer.OrdinalIgnoreCase);
            }
            foreach (var segment in SelectInputs(Session, available, Interval.End, Interval.Seconds))
            {
                if (Inputs.ContainsKey(segment.Path))
                {
                    continue;
                }
                if (holdFiles)
                {
                    var reader = new FileStream(segment.Path, FileMode.Open, FileAccess.Read,
                        FileShare.Read | FileShare.Delete);
                    Readers.Add(segment.Path, reader);
                    if (admittedInputs.TryGetValue(segment.Path, out var input)
                        &&
                            (files.Observe(segment.Path) != input.Extent ||
                            Native.DirectoryIdentity(reader.SafeFileHandle) != input.Extent.Identity))
                    {
                        throw new IOException("A waiting replay input changed during admission.");
                    }
                }
                Inputs.Add(segment.Path, new Segment { Path = segment.Path, Start = segment.Start, End = segment.End });
            }
        }

        internal void BindForExport()
        {
            // Until promotion, old snapshots may still need to unlink their
            // aliases. Now hold the exact originally observed file under its
            // current name until the export owns its native inputs or copies.
            foreach (var path in Readers.Keys.ToArray())
            {
                var original = Readers[path];
                var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                try
                {
                    if (Native.DirectoryIdentity(original.SafeFileHandle) != Native.DirectoryIdentity(locked.SafeFileHandle))
                    {
                        throw new IOException("A waiting replay input was replaced before promotion.");
                    }
                    Readers[path] = locked;
                }
                catch
                {
                    locked.Dispose();
                    throw;
                }
                original.Dispose();
            }
        }

        internal void CloseReaders()
        {
            foreach (var reader in Readers.Values)
            {
                reader.Dispose();
            }
            Readers.Clear();
        }
    }

    readonly List<ReplayJob> waiting = [];
    readonly Dictionary<string, Session> abandonedWaiters = new();
    volatile ReplayJob activeJob;
    internal const int WaitingCapacity = 2;

    // Called under gate for both status and submission. A slot does not reserve storage.
    string CapacityRejection()
    {
        if (waiting.Count >= WaitingCapacity)
        {
            return "The replay queue is full.";
        }
        return saving && volumeReservations == null
            ? "A replay is already being saved. Waiting requests require storage reservations."
            : null;
    }

    internal (ReplaySnapshot Replay, ReplayCacheStatus Status) ReadWorkerStatus(
        ReplaySessionId? sessionId, bool onlyNewFootage)
    {
        // Keep the last completion next to the queue it belongs to. Timing diagnostics
        // are separate from the immutable request rows and never grant admission.
        lock (gate)
        {
            return (ReadSnapshot(sessionId, onlyNewFootage), LastKnownStatus);
        }
    }

    internal ReplaySnapshot ReadSnapshot(ReplaySessionId? sessionId, bool onlyNewFootage)
    {
        lock (gate)
        {
            var buffer = sessionId is { } id ? ReadBuffer(id, onlyNewFootage) : default;
            return new(buffer.BufferedSeconds, buffer.EligibleSeconds, CapacityRejection() == null, CopyRequests());
        }
    }

    internal ReplayRequestStatus[] GetRequests()
    {
        lock (gate)
        {
            return CopyRequests().ToArray();
        }
    }

    ImmutableArray<ReplayRequestStatus> CopyRequests()
    {
        if (activeJob == null)
        {
            return [];
        }

        static ReplayRequestStatus Row(ReplayRequestInfo request, string state) =>
            new(request.RequestId, request.SessionId, request.RequestedQpc, request.End, state)
            {
                RequestedUtc = request.RequestedUtc
            };

        var rows = ImmutableArray.CreateBuilder<ReplayRequestStatus>(waiting.Count + 1);
        rows.Add(Row(activeJob.Request, activeJob.State));
        foreach (var job in waiting)
        {
            rows.Add(Row(job.Request, "Queued"));
        }
        return rows.MoveToImmutable();
    }

    // No export, copy or scratch writer exists for a waiting job. Its entire
    // peak remains a promise, including the fallback if its predecessor fails.
    void ReserveWaiting(ReplayJob job)
    {
        var output = job.Output ?? throw new IOException("Waiting replay output demand is unmeasured.");
        ReplayVolumeClaim[] claims = [
            new(Path.Combine(job.Snapshot, ".known-input-growth"), job.Snapshot, job.Target.Volume,
                job.Target.AllocationUnit, job.InputPeak, ReplayVolumeClaimKind.UnmaterializedGrowth),
            new(output.Partial + ".waiting-growth", output.Directory, output.Target.Volume,
            output.Target.AllocationUnit,
                output.Demand.PeakAllocatedBytes, ReplayVolumeClaimKind.UnmaterializedGrowth)
        ];
        try
        {
            job.WaitingProof = waitingReservations.ReserveWaiting(job.Owner, claims, files);
        }
        catch
        {
            ReleaseWaiting(job.Owner, job.Session);
            throw;
        }
    }

    void ReleaseWaiting(string owner, Session session)
    {
        try
        {
            waitingReservations.Release(owner, acceptedWork: true);
            abandonedWaiters.Remove(owner);
        }
        catch (Exception error) when (StorageFailure(error))
        {
            abandonedWaiters[owner] = session;
            session.PreserveEvidence = true;
            Report("Waiting replay storage release is unconfirmed: " + error.Message);
        }
    }

    bool ReleaseAbandonedWaiters()
    {
        if (abandonedWaiters.Count == 0)
        {
            return true;
        }
        foreach (var entry in abandonedWaiters.ToArray())
        {
            ReleaseWaiting(entry.Key, entry.Value);
        }
        return abandonedWaiters.Count == 0;
    }

    void PrepareActive(ReplayJob job, bool wasWaiting)
    {
        volumeReservationOwner = job.Owner;
        volumeReservationHeld = wasWaiting;
        try
        {
            if (wasWaiting)
            {
                if (job.ProtectionError != null)
                {
                    throw new IOException(job.ProtectionError);
                }
                RequireBudget(job.Plan);
                job.BindForExport();
                foreach (var input in job.Output.Selection.Inputs)
                {
                    if (files.Observe(input.Path) != input.Extent)
                    {
                        throw new IOException("A protected waiting replay input changed.");
                    }
                }
                if (job.Session.Source.RecheckOutputDemand(job.Output.Selection) != job.Output.Demand)
                {
                    throw new IOException("The waiting replay storage calibration changed.");
                }
            }
            if (useRequestAuthority && volumeReservations != null)
            {
                pendingAuthoritySession = volumeReservations.BeginRequestSession();
            }
            // Update replaces this request's waiting claims under the same
            // ledger lock. No peer can spend the reservation during promotion.
            RequireStorageCapacity(job.Plan, job.Snapshot, job.Target, job.Output,
                producer: job.Session.Source.ProducerProof, waitingProof: job.WaitingProof);
            pendingAllocations = job.Plan;
            pendingTarget = job.Target;
            pendingSnapshot = job.Snapshot;
            pendingOutput = job.Output;
            pendingSource = job.Session.Source;
            if (job.Output != null)
            {
                outputDemand = job.Output.Demand;
            }
        }
        catch
        {
            // No producer for this job has launched. Update may have failed
            // after persistence, even on a first admission.
            if (volumeReservations != null)
            {
                volumeReservationHeld = true;
            }
            if (ReleasePendingStorage() && pendingAuthoritySession != null)
            {
                pendingAuthoritySession.Dispose();
                pendingAuthoritySession = null;
            }
            throw;
        }
    }

    void Start(ReplayJob job)
    {
        var session = job.Session;
        foreach (var input in job.Inputs.Values)
        {
            session.Reserved.TryAdd(input.Path, input);
            session.Pins.Add(input.Path);
        }
        session.PendingEnd = job.Interval.End;
        activeJob = job;
        saving = true;
        _ = Task.Run(() => RunJob(job));
    }

    async Task RunJob(ReplayJob job)
    {
        var session = job.Session;
        var elapsed = Stopwatch.StartNew();
        var timing = job.Timing;
        timing.WorkStarted = time.GetTimestamp();
        ReplaySaveResult result;
        try
        {
            var saved = await SaveAsync(session, job.Interval, job.Request.Destination, job.Snapshot, job.Final,
                job.Final + ".partial.mp4", timing).ConfigureAwait(false);
            result = new(true, saved.File, null, saved.Bytes, elapsed.Elapsed.TotalMilliseconds, job.Interval,
                saved.Validation, timing);
        }
        catch (ReplayRequestCanceledException error)
        {
            result = new(false, null, error.Message, 0, elapsed.Elapsed.TotalMilliseconds, job.Interval, Timing: timing)
            {
                State = "Canceled"
            };
        }
        catch (Exception error)
        {
            Report(error.ToString());
            result = new(false, null, error.Message, 0, elapsed.Elapsed.TotalMilliseconds, job.Interval, Timing: timing)
            {
                State = "Failed"
            };
        }
        lock (gate)
        {
            session.PendingEnd = null;
            bool stopped = PendingProducerStopped();
            if (timing.PreparedOwnedInputs == 0 || retainedNativeRequest == null && stopped)
            {
                session.Reserved.Clear();
                session.Pins.Clear();
            }
            if (stopped && ReleasePendingStorage() && pendingAuthoritySession != null)
            {
                try
                {
                    pendingAuthoritySession.Dispose();
                    pendingAuthoritySession = null;
                }
                catch (Exception error)
                {
                    session.PreserveEvidence = true;
                    Report("Authority request closure uncertain: " + error.Message);
                }
            }
            if (result.State == "Canceled" && (!stopped || volumeReservationHeld || retainedNativeRequest != null ||
                pendingAuthoritySession != null || pendingSource != null || activeOutputObservation != null ||
                    job.CleanupUncertain))
            {
                result = result with
                {
                    State = "Failed",
                    Error = "Replay cancellation cleanup is unconfirmed. Evidence was retained."
                };
            }
            activeJob = null;
            saving = false;
            Complete(job, result);
            StartNext();
        }
    }

    void Complete(ReplayJob job, ReplaySaveResult result)
    {
        job.CloseReaders();
        job.Timing.CompletionReady = time.GetTimestamp();
        lastSave = result with
        {
            Request = job.Request
        };
        job.Session.Saves.Remove(job.Completion.Task);
        job.Completion.SetResult(lastSave);
    }

    internal string Cancel(Guid id)
    {
        if (id == Guid.Empty)
        {
            return "Select a replay to cancel.";
        }
        // Signal the active job without waiting behind the native rename lock.
        var current = activeJob;
        if (current?.Request.RequestId == id)
        {
            return current.RequestCancellation() ? null : "Replay publication has already begun.";
        }
        // Recheck under the gate in case a waiting job has just been promoted.
        lock (gate)
        {
            if (activeJob?.Request.RequestId == id)
            {
                return activeJob.RequestCancellation() ? null : "Replay publication has already begun.";
            }
            var job = waiting.FirstOrDefault(item => item.Request.RequestId == id);
            if (job == null)
            {
                return "That replay is no longer active.";
            }
            waiting.Remove(job);
            ReleaseWaiting(job.Owner, job.Session);
            bool uncertain = abandonedWaiters.ContainsKey(job.Owner);
            Complete(job,
                new(false, null, uncertain ? "Canceled replay storage release is unconfirmed." : "Replay canceled.",
                0, 0, job.Interval, Timing: job.Timing)
                {
                    State = uncertain ? "Failed" : "Canceled"
                });
            return null;
        }
    }

    void StartNext()
    {
        while (waiting.Count != 0)
        {
            var job = waiting[0];
            waiting.RemoveAt(0);
            try
            {
                if (retainedNativeRequest != null || pendingSource != null || pendingOutput != null ||
                    volumeReservationHeld || activeOutputObservation != null || pendingAuthoritySession != null)
                {
                    throw new IOException("The previous replay has unconfirmed resource ownership.");
                }
                if (job.Request.OnlyNewFootage)
                {
                    job.Interval = job.Interval.Since(job.Session.PublishedEnd);
                    if (job.Interval.Seconds < MinimumSaveSeconds)
                    {
                        ReleaseWaiting(job.Owner, job.Session);
                        bool uncertain = abandonedWaiters.ContainsKey(job.Owner);
                        Complete(job,
                            new(false, null,
                            uncertain ? "Skipped replay storage release is unconfirmed." : "Skipped: no new footage",
                            0, 0, job.Interval, Timing: job.Timing)
                            {
                                State = uncertain ? "Failed" : "Skipped"
                            });
                        continue;
                    }
                }
                PrepareActive(job, wasWaiting: true);
                job.Timing.QueueMilliseconds = time.GetElapsedTime(job.Timing.Accepted.Value,
                    time.GetTimestamp()).TotalMilliseconds;
                Start(job);
                return;
            }
            catch (Exception error)
            {
                job.Session.PreserveEvidence = true;
                job.Session.RetainedPins.UnionWith(job.Inputs.Keys);
                ReleaseWaiting(job.Owner, job.Session);
                Complete(job, new(false, null, error.Message, 0, 0, job.Interval, Timing: job.Timing));
            }
        }
    }
}
