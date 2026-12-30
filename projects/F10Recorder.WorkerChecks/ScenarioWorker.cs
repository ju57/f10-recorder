#nullable enable
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace F10Recorder;

// Use the ordinary server, profile ownership, STA and command protocol. The
// private capability stays in memory in this dedicated WorkerChecks process.
internal sealed class ScenarioWorker : IDisposable
{
    readonly string _profile;
    readonly Thread _worker;
    readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Lazy<bool> _shutdown;
    string? _instance;

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    internal ScenarioWorker(string root, ActiveSaveScope scope, Settings settings, bool paused)
    {
        _profile = Path.Combine(root, "profile");
        Log.CanAppend = scope.TryCharge;
        ProfileOwnership.RootDirectory = Path.Combine(root, "authority");
        foreach (var path in new[] { _profile, ProfileOwnership.RootDirectory, settings.OutputDirectory,
            settings.ScreenshotDirectory })
        {
            TrustedStorage.CreatePrivateDirectory(path);
        }
        RecordingProfile.Load(_profile).Commit(settings, paused, false, false);
        _worker = new Thread(() =>
        {
            try
            {
                _exit.SetResult(RecorderWorker.Run(_profile, paused, bounded: scope));
            }
            catch (Exception error)
            {
                _exit.SetException(error);
            }
        })
        {
            IsBackground = true
        };
        _worker.SetApartmentState(ApartmentState.STA);
        _shutdown = new(Shutdown);
        _worker.Start();
    }

    internal WorkerReply Send(WorkerRequest request) => SendAsync(request).GetAwaiter().GetResult();

    async Task<WorkerReply> SendAsync(WorkerRequest request)
    {
        if (_exit.Task.IsCompleted)
        {
            throw new IOException($"Worker exited before {request.Command} with code {await _exit.Task}.");
        }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(request.Command == "quit" ? 4 : 3));
        using var pipe = new NamedPipeClientStream(".", WorkerIdentity.PipeName(_profile), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(limit.Token);
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) || pid != Environment.ProcessId)
        {
            throw new IOException("Unexpected private worker owner.");
        }
        await WorkerProtocol.WriteAsync(pipe, request.ForDispatch(), limit.Token);
        var reply = await WorkerProtocol.ReadAsync<WorkerReply>(pipe, limit.Token);
        if (reply.Version != WorkerProtocol.Version || reply.Status?.WorkerProcessId != pid
            || string.IsNullOrEmpty(reply.Status.Instance) || reply.Status.Instance != (_instance ??= reply.Status.Instance))
        {
            throw new IOException("Private recorder worker identity changed.");
        }
        return reply;
    }

    bool Shutdown()
    {
        var reply = Send(new()
        {
            Command = "quit"
        });
        if (reply.Error != null || !reply.Status.Stopping)
        {
            throw new IOException(reply.Error ?? "Unconfirmed worker quit.");
        }
        if (!_worker.Join(4000) || _exit.Task.GetAwaiter().GetResult() != 0)
        {
            throw new IOException("Private worker exit unconfirmed.");
        }
        return true;
    }

    public void Dispose() => _ = _shutdown.Value;
}
