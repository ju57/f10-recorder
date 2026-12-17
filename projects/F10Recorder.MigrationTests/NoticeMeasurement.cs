#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;

namespace F10Recorder;

// Only the private close diagnostic. Keep UI waits out of producer shutdown.
internal static class NoticeMeasurement
{
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint window, ref System.Drawing.Point point);

    internal static int Run(string root, bool plan)
    {
        if (plan)
        {
            Console.WriteLine(WindowMeasurement.Preview(root, "close"));
            Console.WriteLine("Close only. Two passive cards. Read both codes without clicking. Default output audio is recorded.");
            return 0;
        }
        if (Path.Exists(root))
            return 2;
        NoticeFixture.InitializeUi();
        using var done = new CancellationTokenSource();
        int result = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                result = await Observe(root);
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { done.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        return result;
    }

    static async Task<int> Observe(string root)
    {
        using var stack = new StorageNoticeStack();
        bool activated = false;
        stack.Transient.Activated += (_, _) => activated = true;
        stack.Target.Activated += (_, _) => activated = true;
        var ready = new TaskCompletionSource<nint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource<nint>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Notify(CapturePhase phase, nint hwnd)
        {
            if (phase == CapturePhase.Buffering)
                ready.TrySetResult(hwnd);
            if (phase == CapturePhase.TargetClosed)
                closed.TrySetResult(hwnd);
        }
        var finish = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new Thread(() =>
        {
            try
            {
                finish.SetResult(WindowMeasurement.Run(root, "close", Notify));
            }
            catch (Exception error) { finish.SetException(error); }
        });
        controller.SetApartmentState(ApartmentState.STA);
        controller.Start();
        try
        {
            await Task.WhenAny(ready.Task, finish.Task);
            if (!ready.Task.IsCompletedSuccessfully)
                return 1;
            var hwnd = await ready.Task;
            var origin = new System.Drawing.Point();
            if (!ClientToScreen(hwnd, ref origin))
                throw new IOException("Missing counter window.");
            int active = RandomNumberGenerator.GetInt32(100, 1000);
            int loss;
            do
            {
                loss = RandomNumberGenerator.GetInt32(100, 1000);
            } while (loss == active);
            stack.Present("Replay recording active", $"Test {active}", NotificationKind.Success, 4000, null);
            long first = Stopwatch.GetTimestamp(), last = first;
            PixelRect card = default;
            while (Stopwatch.GetElapsedTime(first).TotalSeconds < 3.5)
            {
                await Task.Delay(25);
                var notice = stack.Transient;
                var top = notice.PointToScreen(default);
                var end = notice.PointToScreen(new Point(notice.Bounds.Width, notice.Bounds.Height));
                var rect = new PixelRect(top.X - origin.X, top.Y - origin.Y, end.X - top.X, end.Y - top.Y);
                var current = new System.Drawing.Point();
                if (card == default)
                    card = rect;
                if (activated || closed.Task.IsCompleted || Native.GetForegroundWindow() != hwnd ||
                    !ClientToScreen(hwnd, ref current) || current != origin || !notice.IsVisible || notice.Opacity != 1 ||
                    rect != card || rect.Width < 80 || rect.Height < 40 || rect.X < 1152 || rect.Right > 1920 ||
                    rect.Y < 0 || rect.Bottom > 384 || Stopwatch.GetElapsedTime(last).TotalMilliseconds > 250)
                    throw new IOException("Missing stable foreground notice in the checked crop.");
                last = Stopwatch.GetTimestamp();
            }
            await Task.WhenAny(closed.Task, finish.Task);
            if (!closed.Task.IsCompletedSuccessfully || await closed.Task != hwnd)
                return 1;
            stack.ObserveTarget(CapturePhase.TargetClosed, $"Test {loss}", false, false, null);
            long presented = Stopwatch.GetTimestamp();
            bool visible = stack.Target.IsVisible && stack.Target.Opacity == 1;
            await Task.Delay(4500);
            int status = await finish.Task;
            using var file = File.Open(Path.Combine(root, "notice-observation.json"), FileMode.CreateNew);
            bool accepted = status == 0 && visible && !activated && !stack.Target.IsVisible;
            JsonSerializer.Serialize(file, new
            {
                active,
                loss,
                first,
                last,
                presented,
                accepted,
                frequency = Stopwatch.Frequency,
                card = card.ToString(),
                independentObserverRequired = true
            });
            return accepted ? 0 : 1;
        }
        finally
        {
            // Even a failed UI observation must join capture shutdown and evidence preservation.
            await finish.Task;
        }
    }
}
