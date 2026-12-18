#nullable enable
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace F10Recorder;

// Only the installed Desktop package can opt in. Never look up an executable
// through the profile, current directory, registry, command line or PATH.
internal sealed class FullscreenNotice : IDisposable
{
    const string Image = "F10Recorder.NoticeHost.exe";
    readonly string path;
    readonly string digest;
    CancellationTokenSource? active;
    readonly object gate = new();
    (nint Foreground, CancellationToken Token)? next;
    Task? pending;
    volatile bool exitUnconfirmed;

    FullscreenNotice(string path, string digest)
    {
        this.path = path;
        this.digest = digest;
    }

    internal static FullscreenNotice? Installed()
    {
        string? digest = typeof(FullscreenNotice).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(item => item.Key == "F10NoticeHostSha256")?.Value;
        if (digest is not { Length: 64 } || !digest.All(Uri.IsHexDigit))
            return null;
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!Path.IsPathFullyQualified(root))
            return null;
        string directory = Path.Combine(root, "F10 Recorder");
        if (!string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), directory,
            StringComparison.OrdinalIgnoreCase))
            return null;
        return new FullscreenNotice(Path.Combine(directory, Image), digest);
    }

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(nint window, out Native.DesktopRectangle rectangle);

    internal static bool CoversMonitor(nint window)
    {
        if (window == 0 || !GetWindowRect(window, out var rect))
            return false;
        var bounds = Native.DisplayBounds(window);
        return rect.Left == bounds.Left && rect.Top == bounds.Top &&
            rect.Right == bounds.Right && rect.Bottom == bounds.Bottom;
    }

    // Only the UI thread replaces or cancels an attempt. A stalled shell
    // launch cannot block the UI or start an unbounded queue of helpers.
    internal void Present(string? target = null)
    {
        Dismiss();
        var foreground = Native.GetForegroundWindow();
        if (!CoversMonitor(foreground))
        {
            return;
        }
        if (target != null && Native.DisplayDevice(Native.WindowMonitor(foreground)) != target)
        {
            return;
        }
        active = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        lock (gate)
        {
            next = (foreground, active.Token);
            pending ??= Task.Run(DrainAsync);
        }
    }

    async Task DrainAsync()
    {
        while (true)
        {
            (nint Foreground, CancellationToken Token) attempt;
            lock (gate)
            {
                if (next is not { } latest)
                {
                    pending = null;
                    return;
                }
                attempt = latest;
                next = null;
            }
            await PresentAsync(attempt.Foreground, attempt.Token).ConfigureAwait(false);
        }
    }

    internal static string RequestId(nint foreground, Guid id) => $"{unchecked((uint)foreground):x8}{id:N}";

    internal static EventWaitHandle CreateStop(string id)
    {
        var options = new NamedWaitHandleOptions { CurrentSessionOnly = true, CurrentUserOnly = true };
        var stop = new EventWaitHandle(false, EventResetMode.ManualReset, $"F10.Loss.{id}", options, out bool created);
        if (created)
            return stop;
        stop.Dispose();
        throw new IOException("Notice cancellation event already exists.");
    }

    internal static bool Matches(Stream file, string sha256) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(file)), sha256, StringComparison.OrdinalIgnoreCase);

    internal static FileStream OpenVerified(string path, string digest)
    {
        var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!Matches(file, digest))
                throw new InvalidDataException("Unexpected notice host image.");
            if (!NoticeHostTrust.IsTrusted(file))
                throw new UnauthorizedAccessException("Untrusted notice host.");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    async Task PresentAsync(nint foreground, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (exitUnconfirmed)
                return;
            using var file = OpenVerified(path, digest);
            var id = RequestId(foreground, Guid.NewGuid());
            using var stop = CreateStop(id);
            using var registration = token.Register(() => stop.Set());
            if (token.IsCancellationRequested || Native.GetForegroundWindow() != foreground)
                return;
            using var child = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path)!,
                Arguments = $"--loss-v1 {id}",
                ErrorDialog = false
            }) ?? throw new IOException("Notice host did not start.");
            exitUnconfirmed = true;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(9));
            await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            exitUnconfirmed = false;
            if (child.ExitCode != 0 && !token.IsCancellationRequested)
                Log.Write($"Fullscreen notice host exited with code {child.ExitCode}.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Log.Write($"Fullscreen notice unavailable ({error.GetType().Name}).");
        }
    }

    internal void Dismiss()
    {
        active?.Cancel();
        active?.Dispose();
        active = null;
    }

    internal async Task DismissAsync()
    {
        Dismiss();
        Task completion;
        lock (gate)
            completion = pending ?? Task.CompletedTask;
        await completion.ConfigureAwait(false);
        if (exitUnconfirmed)
            throw new IOException("Fullscreen notice host exit was not confirmed.");
    }

    public void Dispose() => Dismiss();
}
