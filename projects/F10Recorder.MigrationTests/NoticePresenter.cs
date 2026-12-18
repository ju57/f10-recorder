#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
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
            int Read() => Task.Run(input.ReadByte).WaitAsync(deadline.Token).GetAwaiter().GetResult();
            var source = Native.GetForegroundWindow();
            if (!Handshake(Read, () => NoticeFixture.InitializeUi(exclude: true), () =>
            {
                output.WriteByte(Ready);
                output.Flush();
            }))
            {
                return 2;
            }
            var disconnect = Task.Run(input.ReadByte);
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
            if (disconnect.IsCompleted || source == 0 || Native.GetForegroundWindow() != source)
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
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            var expiry = Task.Delay(4500, stop.Token);
            var finished = Task.WhenAny(disconnect, expiry).ContinueWith(_ => stop.Cancel(), TaskScheduler.Default);
            Dispatcher.UIThread.MainLoop(stop.Token);
            finished.GetAwaiter().GetResult();
            Verify();
            if (early || !expiry.IsCompletedSuccessfully || disconnect.IsCompleted || card.IsVisible || !card.HasNotice)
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

    internal static async Task Exercise(Func<int, Task> watch, Action<string> note)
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
        try
        {
            note($"presenter pid={child.Id}");
            async Task Exchange(byte request, byte expected)
            {
                await watch(0);
                child.StandardInput.BaseStream.WriteByte(request);
                child.StandardInput.BaseStream.Flush();
                var reply = Task.Run(child.StandardOutput.BaseStream.ReadByte);
                while (!reply.IsCompleted && clock.ElapsedMilliseconds < 2000)
                {
                    await watch(10);
                }
                if (!reply.IsCompleted || await reply != expected || clock.ElapsedMilliseconds >= 2000)
                {
                    throw new IOException("Missing or late presenter acknowledgement.");
                }
            }
            await Exchange(Start, Ready);
            await Exchange(Loss, Opened);
            note($"presenter acknowledged after {clock.ElapsedMilliseconds} ms, visibility unknown");
            while (!child.HasExited && clock.ElapsedMilliseconds < 8000)
            {
                await watch(10);
            }
            if (!child.HasExited || child.ExitCode != 0)
            {
                throw new IOException("Presenter did not complete expiry and recovery.");
            }
            note($"presenter exit=0 cpu={child.TotalProcessorTime.TotalMilliseconds} ms");
        }
        finally
        {
            child.StandardInput.Close();
            if (!child.HasExited && !await Task.Run(() => child.WaitForExit(1000)))
            {
                child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                throw new IOException("Presenter required forced shutdown.");
            }
        }
    }
}
