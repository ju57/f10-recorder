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
    readonly string _path;
    readonly string _digest;
    CancellationTokenSource? _active;
    readonly object _gate = new();
    (nint Foreground, CancellationToken Token)? _next;
    Task<bool>? _pending;
    volatile bool _exitUnconfirmed;

    FullscreenNotice(string path, string digest)
    {
        _path = path;
        _digest = digest;
    }

    internal static FullscreenNotice? Installed()
    {
        string? digest = typeof(FullscreenNotice).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(item => item.Key == "F10NoticeHostSha256")?.Value;
        if (digest is not { Length: 64 } || !digest.All(Uri.IsHexDigit))
        {
            return null;
        }
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!Path.IsPathFullyQualified(root))
        {
            return null;
        }
        string directory = Path.Combine(root, "F10 Recorder");
        if (!string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), directory,
            StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return new FullscreenNotice(Path.Combine(directory, Image), digest);
    }

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(nint window, out Native.DesktopRectangle rectangle);

    internal static bool MatchesDisplay(string? target, string? foreground) =>
        !string.IsNullOrWhiteSpace(target) && string.Equals(target, foreground, StringComparison.OrdinalIgnoreCase);

    internal static bool CoversMonitor(nint window, string? target = null)
    {
        if (window == 0 || !GetWindowRect(window, out var rect))
        {
            return false;
        }
        return Native.TryWindowDisplay(window, out var bounds, out string? name) &&
            MatchesDisplay(target, name) &&
            rect.Left == bounds.Left && rect.Top == bounds.Top &&
            rect.Right == bounds.Right && rect.Bottom == bounds.Bottom;
    }

    // Only the UI thread replaces or cancels an attempt. A stalled shell
    // launch cannot block the UI or start an unbounded queue of helpers.
    internal void Present(string? target = null)
    {
        Dismiss();
        var foreground = Native.GetForegroundWindow();
        if (!CoversMonitor(foreground, target))
        {
            return;
        }
        _active = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        lock (_gate)
        {
            _next = (foreground, _active.Token);
            _pending ??= Task.Run(DrainAsync);
        }
    }

    async Task<bool> DrainAsync()
    {
        while (true)
        {
            (nint Foreground, CancellationToken Token) attempt;
            lock (_gate)
            {
                if (_next is not { } latest)
                {
                    _pending = null;
                    return !_exitUnconfirmed;
                }
                attempt = latest;
                _next = null;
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
        {
            return stop;
        }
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
            {
                throw new InvalidDataException("Unexpected notice host image.");
            }
            if (!NoticeHostTrust.IsTrusted(file))
            {
                throw new UnauthorizedAccessException("Untrusted notice host.");
            }
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal static async Task<bool> ConfirmExitAsync(Process child, CancellationToken deadline)
    {
        try
        {
            await child.WaitForExitAsync(deadline).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            // Dismissing a notice is independent of confirming process exit.
            return false;
        }
    }

    async Task PresentAsync(nint foreground, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested || _exitUnconfirmed)
            {
                return;
            }
            using var file = OpenVerified(_path, _digest);
            var id = RequestId(foreground, Guid.NewGuid());
            using var stop = CreateStop(id);
            using var registration = token.Register(() => stop.Set());
            if (token.IsCancellationRequested || Native.GetForegroundWindow() != foreground)
            {
                return;
            }
            using var child = Process.Start(new ProcessStartInfo(_path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(_path)!,
                Arguments = $"--loss-v1 {id}",
                ErrorDialog = false
            }) ?? throw new IOException("Notice host did not start.");
            _exitUnconfirmed = true;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(9));
            if (!await ConfirmExitAsync(child, deadline.Token).ConfigureAwait(false))
            {
                Log.Write("Fullscreen notice exit unconfirmed. Reopen F10 to restore notices and screenshots.");
                return;
            }
            _exitUnconfirmed = false;
            if (child.ExitCode != 0 && !token.IsCancellationRequested)
            {
                Log.Write($"Fullscreen notice host exited with code {child.ExitCode}.");
            }
        }
        catch (Exception error)
        {
            Log.Write($"Fullscreen notice unavailable ({error.GetType().Name}).");
        }
    }

    internal void Dismiss()
    {
        _active?.Cancel();
        _active?.Dispose();
        _active = null;
    }

    // Return the drain itself. Every timed-out caller can detach its own wait
    // even when ShellExecute has not returned from launching the helper.
    internal Task<bool> DismissAsync()
    {
        Dismiss();
        lock (_gate)
        {
            return _pending ?? Task.FromResult(!_exitUnconfirmed);
        }
    }

    public void Dispose() => Dismiss();
}
