using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace F10Recorder;

internal sealed class ReplayStagedProcessTiming
{
    [JsonInclude] public long Started, Ready, FeedAuthorized, FeedStarted, FeedCompleted, RunCompleted, Joined;
    [JsonInclude] public long FedBytes;
    [JsonInclude] public int GuardRequests, OwnerCallbacks;
    [JsonInclude] public double MaximumGuardRoundTripMilliseconds;
    [JsonInclude] public string FeedSha256, Error;
    [JsonInclude] public bool Aborted, FeedJoined;
}

// A single accepted Save owns this operation. The verified existing launcher
// owns process/diagnostic IO on its worker; native/storage callbacks are relayed
// to the original Save owner. No worker performs a Cache/native-scope callback.
// Callers retain all source/native capabilities until Stopped and actual joins.
internal sealed class ReplayStagedProcess : IDisposable
{
    internal delegate ReplayExportProcessReceipt Launcher(Action guard, Action<Stream, Action> ready,
        IDisposable retainedInput);
    sealed class GuardRequest
    {
        internal readonly long Started = Stopwatch.GetTimestamp();
        internal readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    // The normal launcher borrows inputs. On unknown child exit it retains this
    // passive strong root; an exit callback must never dispose owner-thread
    // native capabilities or a still-running feeder on a background thread.
    sealed class Retention(ReplayStagedProcess owner) : IDisposable
    {
        readonly ReplayStagedProcess _strongOwner = owner;
        public void Dispose()
        {
            GC.KeepAlive(_strongOwner);
        }
    }
    static readonly List<ReplayStagedProcess> s_uncertain = [];
    readonly int _ownerThread = Environment.CurrentManagedThreadId;
    readonly Action _check;
    readonly int _deadlineMilliseconds;
    readonly int _cleanupMilliseconds;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly ConcurrentQueue<GuardRequest> _guards = new();
    readonly TaskCompletionSource<Stream> _input = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly CancellationTokenSource _feedCancellation = new();
    readonly Task<ReplayExportProcessReceipt> _execution;
    readonly object _failureGate = new();
    readonly List<object> _borrowed = [];
    volatile Task _feeder;
    Action _stopChild;
    Exception _failure;
    volatile bool _feeding;
    bool _disposed, _pumping, _joinedSuccessfully;
    internal readonly ReplayStagedProcessTiming Timing = new();

    internal ReplayStagedProcess(string executable, IReadOnlyList<string> arguments, string directory,
        Native.ProcessJob job,
        Action requireAccepted, Action guard, Action<Process> started, Action<bool> producerStopped,
        object retainedOwner, int timeoutMilliseconds = 20000, int outputLimitBytes = 65536)
        : this((check, ready, retained) => ReplayExportProcess.Run(executable, arguments, directory, job,
            started: process =>
            {
                started?.Invoke(process);
                ready(process.StandardInput.BaseStream, () =>
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                    }
                });
            },
            producerStopped: producerStopped, timeoutMilliseconds: timeoutMilliseconds,
            outputLimitBytes: outputLimitBytes,
            checkStorage: check, inputLease: retained), requireAccepted, guard, timeoutMilliseconds, retainedOwner)
    {
    }

    // Injectable lifecycle transport permits failure/ownership controls without
    // starting a process. The normal constructor always uses the real launcher.
    internal ReplayStagedProcess(Launcher launch, Action requireAccepted, Action guard, int timeoutMilliseconds,
        object retainedOwner, int cleanupTimeoutMilliseconds = 10000)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(requireAccepted);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(retainedOwner);
        if (timeoutMilliseconds <= 0 || cleanupTimeoutMilliseconds <= 0 || cleanupTimeoutMilliseconds > 10000)
        {
            throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds));
        }
        requireAccepted(); // Must prove the actual accepted request/claim, not a timestamp or a check-mode flag.
        _borrowed.Add(retainedOwner);
        _check = guard;
        _deadlineMilliseconds = timeoutMilliseconds;
        _cleanupMilliseconds = cleanupTimeoutMilliseconds;
        Timing.Started = Stopwatch.GetTimestamp();
        _execution = Task.Run(() =>
        {
            try
            {
                return launch(RequestGuard, (stream, stop) =>
                {
                    ArgumentNullException.ThrowIfNull(stream);
                    ArgumentNullException.ThrowIfNull(stop);
                    if (Interlocked.CompareExchange(ref _stopChild, stop, null) != null)
                    {
                        throw new IOException("Staged process became ready twice.");
                    }
                    Timing.Ready = Stopwatch.GetTimestamp();
                    if (!_input.TrySetResult(stream))
                    {
                        throw new IOException("Staged input became ready twice.");
                    }
                }, new Retention(this));
            }
            finally
            {
                Timing.RunCompleted = Stopwatch.GetTimestamp();
            }
        });
    }

    void Owner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread || _disposed)
        {
            throw new IOException("Staged operation requires its live original Save owner.");
        }
    }
    void Fail(Exception error)
    {
        lock (_failureGate)
        {
            _failure ??= error;
            Timing.Error ??= ReplayOutputDemand.Bounded(error.ToString(), 8192);
        }
    }
    void ThrowFailure()
    {
        Exception error;
        lock (_failureGate)
        {
            error = _failure;
        }
        if (error != null)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
    void RequestGuard()
    {
        if (Environment.CurrentManagedThreadId == _ownerThread)
        {
            throw new IOException("Launcher guard did not use its worker transport.");
        }
        var request = new GuardRequest();
        Interlocked.Increment(ref Timing.GuardRequests);
        _guards.Enqueue(request);
        while (!request.Completion.Task.IsCompleted)
        {
            if (Stopwatch.GetElapsedTime(request.Started).TotalMilliseconds >= 500)
            {
                var error = new IOException("Staged guard owner round trip exceeded500ms; evidence cannot be refreshed by a late callback.");
                Fail(error);
                request.Completion.TrySetException(error);
                break;
            }
            Thread.Sleep(2);
        }
        request.Completion.Task.GetAwaiter().GetResult();
    }
    internal void Pump() => Pump(false);
    void Pump(bool cleanup)
    {
        Owner();
        if (_pumping)
        {
            throw new IOException("Reentrant staged owner pump.");
        }
        _pumping = true;
        try
        {
            while (_guards.TryDequeue(out var request))
            {
                // A timed-out/skipped request never invokes a healthy check and
                // never renews its evidence. The first failure remains sticky.
                if (request.Completion.Task.IsCompleted)
                {
                    continue;
                }
                try
                {
                    if (Stopwatch.GetElapsedTime(request.Started).TotalMilliseconds >= 500)
                    {
                        throw new IOException("Staged guard was already expired before observation.");
                    }
                    ThrowFailure();
                    _check();
                    Timing.OwnerCallbacks++;
                    double elapsed = Stopwatch.GetElapsedTime(request.Started).TotalMilliseconds;
                    Timing.MaximumGuardRoundTripMilliseconds = Math.Max(Timing.MaximumGuardRoundTripMilliseconds,
                        elapsed);
                    if (elapsed >= 500)
                    {
                        throw new IOException("Staged guard exceeded500ms including actual checking.");
                    }
                    request.Completion.TrySetResult();
                }
                catch (Exception error)
                {
                    Fail(error);
                    request.Completion.TrySetException(error);
                }
            }
            if (!_joinedSuccessfully && _clock.ElapsedMilliseconds >= _deadlineMilliseconds)
            {
                Fail(new IOException("Staged process whole operation deadline exceeded."));
            }
            if (_feeder?.IsFaulted == true)
            {
                try
                {
                    _feeder.GetAwaiter().GetResult();
                }
                catch (Exception error)
                {
                    Fail(error);
                }
            }
            if (_execution.IsFaulted)
            {
                try
                {
                    _execution.GetAwaiter().GetResult();
                }
                catch (Exception error)
                {
                    Fail(error);
                }
            }
            if (!cleanup)
            {
                ThrowFailure();
            }
        }
        finally
        {
            _pumping = false;
        }
    }

    internal void WaitForReady()
    {
        Owner();
        while (!_input.Task.IsCompleted)
        {
            Pump();
            if (_execution.IsCompleted)
            {
                throw new IOException("Boundary process exited before input became ready.");
            }
            _check();
            Thread.Sleep(2);
        }
        Pump();
        _input.Task.GetAwaiter().GetResult();
    }

    internal void Feed(Stream source, long length, string expectedSha256, Action verifyProtectedCandidate)
    {
        Owner();
        try
        {
            ThrowFailure();
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(verifyProtectedCandidate);
            if (_feeding || Timing.Aborted || length <= 0 || length > 8388608 || !source.CanRead || !source.CanSeek ||
                source.Length != length || source.Position != 0
                || expectedSha256 == null || expectedSha256.Length != 64 || expectedSha256.Any(c => !Uri.IsHexDigit(c)))
            {
                throw new IOException("Staged input requires one bounded immutable independently indexed source.");
            }
            verifyProtectedCandidate();
            while (!_input.Task.IsCompleted)
            {
                Pump();
                if (_execution.IsCompleted)
                {
                    throw new IOException("Boundary process exited before input became ready.");
                }
                Thread.Sleep(2);
            }
            Pump();
            verifyProtectedCandidate(); // Recheck after launch waiting, before releasing any byte.
            if (_execution.IsCompleted)
            {
                throw new IOException("Boundary process exited before feed.");
            }
            Stream sink = _input.Task.GetAwaiter().GetResult();
            _borrowed.Add(source);
            _feeding = true;
            Timing.FeedAuthorized = Stopwatch.GetTimestamp();
            _feeder = Task.Run(async () =>
            {
                byte[] buffer = new byte[65536];
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                Timing.FeedStarted = Stopwatch.GetTimestamp();
                try
                {
                    long total = 0;
                    while (total < length)
                    {
                        int count = await source.ReadAsync(buffer.AsMemory(0,
                            (int)Math.Min(buffer.Length, length - total)),
                            _feedCancellation.Token).ConfigureAwait(false);
                        if (count == 0)
                        {
                            throw new IOException("Protected staged input was truncated.");
                        }
                        hash.AppendData(buffer, 0, count);
                        await sink.WriteAsync(buffer.AsMemory(0, count), _feedCancellation.Token).ConfigureAwait(false);
                        total = checked(total + count);
                        Interlocked.Exchange(ref Timing.FedBytes, total);
                    }
                    if (source.Length != length)
                    {
                        throw new IOException("Protected staged input extent changed.");
                    }
                    Timing.FeedSha256 = Convert.ToHexString(hash.GetHashAndReset());
                    if (!Timing.FeedSha256.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException("Staged bytes differ from the protected source index.");
                    }
                    await sink.FlushAsync(_feedCancellation.Token).ConfigureAwait(false);
                }
                // Fallback abandons the speculative feed. Its private cancellation
                // must not poison later storage checks. Join still rejects this boundary.
                catch (OperationCanceledException error) when (_feedCancellation.IsCancellationRequested &&
                    error.CancellationToken == _feedCancellation.Token)
                {
                }
                finally
                {
                    sink.Dispose();
                    Timing.FeedCompleted = Stopwatch.GetTimestamp();
                }
            });
        }
        catch (Exception error)
        {
            Fail(error);
            throw;
        }
    }

    internal bool Stopped => _execution.IsCompletedSuccessfully && _execution.Result.ProducerAbsent
        && (_execution.Result.ActualExitObserved || _execution.Result is { ProcessId: null, Failure: "launch-failed" })
        && (!_feeding || _feeder is { IsCompleted: true });
    internal ReplayExportProcessReceipt ObservedReceipt => _execution.IsCompletedSuccessfully ? _execution.Result : null;

    internal ReplayExportProcessReceipt Join()
    {
        Owner();
        try
        {
            if (!_feeding || Timing.Aborted)
            {
                throw new IOException("Unfed or aborted staged process cannot certify a boundary.");
            }
            while (!_execution.IsCompleted || _feeder is { IsCompleted: false })
            {
                Pump();
                Thread.Sleep(2);
            }
            Pump();
            _feeder.GetAwaiter().GetResult();
            var receipt = _execution.GetAwaiter().GetResult();
            if (Stopped)
            {
                receipt.ThrowIfRequestCanceled();
            }
            if (!Stopped || !receipt.Success)
            {
                throw new IOException("Staged boundary failed: " + receipt.Error + " " + receipt.StandardError);
            }
            _joinedSuccessfully = true;
            Timing.FeedJoined = true;
            Timing.Joined = Stopwatch.GetTimestamp();
            return receipt;
        }
        catch (Exception error)
        {
            Fail(error);
            try
            {
                AbortAndJoin();
            }
            catch (Exception)
            {
            }
            throw;
        }
    }
    internal void AbortAndJoin()
    {
        Owner();
        Timing.Aborted = true;
        _feedCancellation.Cancel();
        var cleanup = Stopwatch.StartNew();
        while (!_execution.IsCompleted || _feeder is { IsCompleted: false })
        {
            try
            {
                Volatile.Read(ref _stopChild)?.Invoke();
            }
            catch (Exception error)
            {
                Fail(error);
            }
            Pump(true);
            if (cleanup.ElapsedMilliseconds >= _cleanupMilliseconds)
            {
                var error = new IOException("Staged launch/feeder/child closure is uncertain; all owners remain retained.");
                Fail(error);
                Retain();
                throw error;
            }
            Thread.Sleep(2);
        }
        Pump(true);
        try
        {
            _feeder?.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            Fail(error);
        }
        try
        {
            _execution.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            Fail(error);
        }
        if (!Stopped)
        {
            var error = new IOException("Staged producer absence is unconfirmed.");
            Fail(error);
            Retain();
            throw error;
        }
        Timing.FeedJoined = true;
        Timing.Joined = Stopwatch.GetTimestamp();
    }
    void Retain()
    {
        lock (s_uncertain)
        {
            if (!s_uncertain.Contains(this))
            {
                s_uncertain.Add(this);
            }
        }
    }
    internal bool RetainedForChecks
    {
        get
        {
            lock (s_uncertain)
            {
                return s_uncertain.Contains(this);
            }
        }
    }
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        Owner();
        try
        {
            if (!Stopped || !Timing.FeedJoined)
            {
                AbortAndJoin();
            }
        }
        catch
        {
            Retain();
            throw;
        }
        _feedCancellation.Dispose();
        _disposed = true;
        _borrowed.Clear();
    }
}
