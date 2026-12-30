#nullable enable
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace F10Recorder;

// FFmpeg owns no recording file handle. Its CSV notification can race the last
// pipe read, so require a closed, charged file before accepting each record.
internal sealed class SegmentPipes : IDisposable
{
    readonly string _name = Guid.NewGuid().ToString("N");
    readonly CancellationTokenSource _stop = new();
    readonly List<Task<uint>> _readers = [];
    internal string[] Failures { get; private set; } = [];

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    internal string Pattern => $@"\\.\pipe\{_name}\chunk-%09d.ts";
    internal string Name(int index) => $@"{_name}\chunk-{index:D9}.ts";

    internal SegmentPipes(string directory, Action<int> debit, AcquisitionWitness? witness = null)
    {
        try
        {
            for (int i = 0; i < 32; i++)
            {
                var pipe = new NamedPipeServerStream(Name(i), PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 0);
                _readers.Add(ReceiveAsync(pipe, Path.Combine(directory, $"chunk-{i:D9}.ts"), debit,
                    i, witness, _stop.Token));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static async Task<uint> ReceiveAsync(NamedPipeServerStream pipe, string path, Action<int> debit,
        int index, AcquisitionWitness? witness, CancellationToken cancellation)
    {
        using (pipe)
        {
            await pipe.WaitForConnectionAsync(cancellation);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint client))
            {
                throw new IOException("Unknown segment producer.");
            }
            byte[] buffer = new byte[65536];
            FileStream? output = null;
            try
            {
                int count;
                while ((count = await pipe.ReadAsync(buffer, cancellation)) != 0)
                {
                    debit(count);
                    witness?.Record(index, buffer.AsSpan(0, count), System.Diagnostics.Stopwatch.GetTimestamp());
                    output ??= new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                }
                if (output == null || output.Length % 188 != 0)
                {
                    throw new IOException("Missing or incomplete transport segment.");
                }
            }
            catch (OperationCanceledException error)
            {
                throw new IOException("Connected segment interrupted before closure.", error);
            }
            finally
            {
                output?.Dispose();
            }
            return client;
        }
    }

    internal void Finish(long index, int producer)
    {
        if (index < 0 || index >= _readers.Count)
        {
            throw new IOException("Undeclared recording segment.");
        }
        try
        {
            if (_readers[(int)index].WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult() != producer)
            {
                throw new IOException("Unexpected segment producer.");
            }
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            throw new IOException("Segment failed to drain before publication.", error);
        }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }
        _stop.Cancel();
        try
        {
            Task.WhenAll(_readers).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        }
        catch (Exception) when (_readers.All(task => task.IsCompleted))
        {
            Failures = _readers.Where(task => task.IsFaulted)
                .Select(task => task.Exception?.GetBaseException().Message ?? "Unknown pipe failure.").ToArray();
        }
        finally
        {
            _stop.Dispose();
        }
    }
}
