#nullable enable
using System.Threading.Channels;

namespace F10Recorder;

internal sealed class DesktopStatusWriter
{
    // One in-flight write and one replaceable snapshot. Never run disk work inline on a producer.
    private readonly Channel<string> _pending = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly Task _completion;

    internal DesktopStatusWriter(Action<string> write)
    {
        _completion = Task.Run(() => DrainAsync(write));
    }

    internal bool Publish(string json) => _pending.Writer.TryWrite(json);

    internal Task CompleteAsync()
    {
        _pending.Writer.TryComplete();
        return _completion;
    }

    private async Task DrainAsync(Action<string> write)
    {
        bool reported = false;
        await foreach (string json in _pending.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                write(json);
                reported = false;
            }
            catch (Exception error)
            {
                // Status is advisory. Preserve the last complete file and retry on the next update.
                if (!reported)
                {
                    System.Diagnostics.Trace.TraceWarning("Desktop status write failed: {0}", error.Message);
                    reported = true;
                }
            }
        }
    }

    internal static void Replace(string directory, string json)
    {
        string target = Path.Combine(directory, "status.json");
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                }
            }

            // Existing Windows readers briefly deny replacement. Retry the rename only, off the UI thread.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporary, target, overwrite: true);
                    return;
                }
                catch (Exception error) when (attempt < 3 && error is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(10);
                }
            }
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
