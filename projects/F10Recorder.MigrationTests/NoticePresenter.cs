#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Microsoft.Win32.SafeHandles;
using Avalonia.Threading;

namespace F10Recorder;

// One simulated loss per child. Inherited anonymous pipes only, no profile,
// target handles, command strings or recorder connection.
internal static class NoticePresenter
{
    const byte Start = 1, Ready = 2, Loss = 3, Opened = 4;

    // Do not initialize the UI for an invalid start or show anything before
    // the controller has checked foreground ownership again after cold start.
    static bool Handshake(Func<int> read, Action prepare, Action ready)
    {
        if (read() != Start)
        {
            return false;
        }
        prepare();
        ready();
        return read() == Loss;
    }

    internal static void CheckProtocol()
    {
        using var sender = new AnonymousPipeServerStream(PipeDirection.Out);
        using var receiver = new AnonymousPipeClientStream(PipeDirection.In, sender.ClientSafePipeHandle);
        if (Signaled(receiver.SafePipeHandle))
        {
            throw new IOException("An idle controller was treated as disconnected.");
        }
        sender.WriteByte(Start);
        if (!Signaled(receiver.SafePipeHandle) || receiver.ReadByte() != Start || Signaled(receiver.SafePipeHandle))
        {
            throw new IOException("The presenter did not read exactly one request.");
        }
        sender.Dispose();
        if (!Signaled(receiver.SafePipeHandle))
        {
            throw new IOException("The presenter missed controller exit.");
        }
        foreach (var first in new[] { -1, 0, 1, 2, 3, 4, 255 })
        {
            for (int second = -1; second <= byte.MaxValue; second++)
            {
                int reads = 0;
                string events = "";
                bool accepted = Handshake(() => ++reads == 1 ? first : second,
                    () => events += "prepare", () => events += "ready");
                if (accepted != (first == 1 && second == 3) ||
                    reads != (first == 1 ? 2 : 1) || events != (first == 1 ? "prepareready" : ""))
                {
                    throw new IOException("Unexpected presenter handshake.");
                }
            }
        }
    }

    [DllImport("kernel32.dll")]
    static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll")]
    static extern bool PeekNamedPipe(SafeHandle pipe, nint buffer, uint size,
        nint read, out uint available, nint remaining);

    // One reader per inherited pipe. Read only a byte already in the pipe.
    // A disconnected controller is also a signal to retire the presenter.
    static bool Signaled(SafeHandle pipe) =>
        !PeekNamedPipe(pipe, 0, 0, 0, out uint count, 0) || count != 0;

    static bool WaitOnDispatcher(SafeHandle pipe, CancellationToken deadline)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            if (Signaled(pipe))
            {
                stop.Cancel();
            }
        };
        timer.Start();
        try
        {
            Dispatcher.UIThread.MainLoop(stop.Token);
            return Signaled(pipe);
        }
        finally
        {
            timer.Stop();
        }
    }

    [DllImport("user32.dll")]
    static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);

    internal static int Run()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected)
        {
            return 2;
        }
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            using var pipe = new SafeFileHandle(GetStdHandle(-10), ownsHandle: false);
            bool prepared = false;
            int Read()
            {
                if (prepared)
                {
                    WaitOnDispatcher(pipe, deadline.Token);
                }
                else
                {
                    while (!Signaled(pipe) && !deadline.IsCancellationRequested)
                    {
                        Thread.Sleep(10);
                    }
                }
                deadline.Token.ThrowIfCancellationRequested();
                return PeekNamedPipe(pipe, 0, 0, 0, out uint count, 0) && count > 0 ? input.ReadByte() : -1;
            }
            var source = Native.GetForegroundWindow();
            if (!Handshake(Read, () => NoticeFixture.InitializeUi(exclude: true), () =>
            {
                prepared = true;
                output.WriteByte(Ready);
                output.Flush();
            }))
            {
                return 2;
            }
            using var stack = new StorageNoticeStack();
            var card = stack.Target;
            bool activated = false;
            card.Activated += (_, _) => activated = true;
            var handle = card.TryGetPlatformHandle()?.Handle ?? 0;
            void Verify()
            {
                StorageNoticeChecks.CheckPassive(card);
                if (handle == 0 || activated || !GetWindowDisplayAffinity(handle, out var affinity) || affinity != 0x11)
                {
                    throw new IOException("Passive style or capture exclusion missing.");
                }
            }
            Verify();
            if (Signaled(pipe) || source == 0 || Native.GetForegroundWindow() != source)
            {
                return 2;
            }
            var duration = Stopwatch.StartNew();
            bool early = false;
            card.PropertyChanged += (_, change) =>
            {
                if (change.Property == Avalonia.Visual.IsVisibleProperty && !card.IsVisible && duration.ElapsedMilliseconds < 4000)
                {
                    early = true;
                }
            };
            deadline.Token.ThrowIfCancellationRequested();
            stack.ObserveTarget(CapturePhase.TargetMinimized, "Test only · Restore the selected window to resume.", false, false, null);
            Verify();
            if (!card.IsVisible)
            {
                return 1;
            }
            output.WriteByte(Opened);
            output.Flush();
            // EOF on controller death must also retire the card.
            using var expiry = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            expiry.CancelAfter(TimeSpan.FromMilliseconds(4500));
            bool disconnected = WaitOnDispatcher(pipe, expiry.Token);
            Verify();
            if (early || deadline.IsCancellationRequested || !expiry.IsCancellationRequested ||
                disconnected || card.IsVisible || !card.HasNotice)
            {
                return 1;
            }
            stack.ObserveTarget(CapturePhase.Buffering, "Buffering", false, false, null);
            return card.HasNotice ? 1 : 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    internal static async Task ExerciseAsync(Func<int, Task> watchMilliseconds, Action<string> note)
    {
        var launch = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "F10Recorder.MigrationTests.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            ArgumentList = { "--notice-presenter" }
        };
        var clock = Stopwatch.StartNew();
        using var child = Process.Start(launch) ?? throw new IOException("Presenter did not start.");
        using var output = child.StandardOutput;
        try
        {
            note($"presenter pid={child.Id}");
            var replies = output.BaseStream;
            SafeHandle pipe = replies switch
            {
                FileStream file => file.SafeFileHandle,
                PipeStream stream => stream.SafePipeHandle,
                _ => throw new IOException("Unsupported presenter pipe.")
            };
            async Task ExchangeAsync(byte request, byte expected)
            {
                await watchMilliseconds(0);
                child.StandardInput.BaseStream.WriteByte(request);
                child.StandardInput.BaseStream.Flush();
                while (!Signaled(pipe) && clock.ElapsedMilliseconds < 2000)
                {
                    await watchMilliseconds(10);
                }
                if (clock.ElapsedMilliseconds >= 2000 || !PeekNamedPipe(pipe, 0, 0, 0, out uint available, 0) ||
                    available == 0 || replies.ReadByte() != expected)
                {
                    throw new IOException("Missing or late presenter acknowledgement.");
                }
            }
            await ExchangeAsync(Start, Ready);
            await ExchangeAsync(Loss, Opened);
            note($"presenter acknowledged after {clock.ElapsedMilliseconds} ms, visibility unknown");
            while (!child.HasExited && clock.ElapsedMilliseconds < 8000)
            {
                await watchMilliseconds(10);
            }
            if (!child.HasExited || child.ExitCode != 0)
            {
                throw new IOException("Presenter did not complete expiry and recovery.");
            }
            note($"presenter exit=0 cpu={child.TotalProcessorTime.TotalMilliseconds} ms");
        }
        finally
        {
            try
            {
                child.StandardInput.Close();
            }
            finally
            {
                if (!child.HasExited && !await Task.Run(() => child.WaitForExit(1000)))
                {
                    child.Kill();
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                    throw new IOException("Presenter required forced shutdown.");
                }
            }
        }
    }
}
