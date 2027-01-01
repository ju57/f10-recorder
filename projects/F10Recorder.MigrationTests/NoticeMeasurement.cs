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
        {
            return 2;
        }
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
            {
                ready.TrySetResult(hwnd);
            }
            if (phase == CapturePhase.TargetClosed)
            {
                closed.TrySetResult(hwnd);
            }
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
            {
                return 1;
            }
            var hwnd = await ready.Task;
            using var file = File.Open(Path.Combine(root, "notice-observation.json"), FileMode.CreateNew);
            return await Record(file, Sample);

            async Task Sample(Observation report)
            {
                var origin = new System.Drawing.Point();
                if (!ClientToScreen(hwnd, ref origin))
                {
                    throw new IOException("Missing counter window.");
                }
                stack.Present("Replay recording active", $"Test {report.active}", NotificationKind.Success, 4000, null);
                report.first = report.last = Stopwatch.GetTimestamp();
                PixelRect card = default;
                while (Stopwatch.GetElapsedTime(report.first).TotalSeconds < 3.5)
                {
                    await Task.Delay(25);
                    var notice = stack.Transient;
                    var top = notice.PointToScreen(default);
                    var end = notice.PointToScreen(new Point(notice.Bounds.Width, notice.Bounds.Height));
                    var rect = new PixelRect(top.X - origin.X, top.Y - origin.Y, end.X - top.X, end.Y - top.Y);
                    var current = new System.Drawing.Point();
                    if (card == default)
                    {
                        card = rect;
                        report.card = rect.ToString();
                    }
                    if (activated || closed.Task.IsCompleted || Native.GetForegroundWindow() != hwnd ||
                        !ClientToScreen(hwnd, ref current) || current != origin || !notice.IsVisible || notice.Opacity != 1 ||
                        rect != card || rect.Width < 80 || rect.Height < 40 || rect.X < 1152 || rect.Right > 1920 ||
                        rect.Y < 0 || rect.Bottom > 384 || Stopwatch.GetElapsedTime(report.last).TotalMilliseconds > 250)
                    {
                        throw new IOException("Missing stable foreground notice in the checked crop.");
                    }
                    report.last = Stopwatch.GetTimestamp();
                }
                await Task.WhenAny(closed.Task, finish.Task);
                if (!closed.Task.IsCompletedSuccessfully || await closed.Task != hwnd)
                {
                    throw new IOException("Missing matching target closure.");
                }
                stack.ObserveTarget(CapturePhase.TargetClosed, $"Test {report.loss}", false, false, null);
                report.presented = Stopwatch.GetTimestamp();
                bool visible = stack.Target.IsVisible && stack.Target.Opacity == 1;
                await Task.Delay(4500);
                int status = await finish.Task;
                if (status != 0 || !visible || activated || stack.Target.IsVisible)
                {
                    throw new IOException($"Controller exit {status}, visible {visible}, activated {activated}, still open {stack.Target.IsVisible}.");
                }
            }
        }
        finally
        {
            // Even a failed UI observation must join capture shutdown and evidence preservation.
            await finish.Task;
        }
    }

    sealed class Observation
    {
        public int active { get; } = RandomNumberGenerator.GetInt32(100, 1000);
        public int loss
        {
            get;
        }
        public long first
        {
            get; set;
        }
        public long last
        {
            get; set;
        }
        public long presented
        {
            get; set;
        }
        public string? card
        {
            get; set;
        }
        public long frequency => Stopwatch.Frequency;
        public bool independentObserverRequired => true;
        public string? failure
        {
            get; set;
        }
        public bool accepted => failure == null && presented > 0;
        internal Observation()
        {
            do
            {
                loss = RandomNumberGenerator.GetInt32(100, 1000);
            } while (active == loss);
        }
    }

    static async Task<int> Record(Stream file, Func<Observation, Task> sample)
    {
        var report = new Observation();
        try
        {
            await sample(report);
            return report.accepted ? 0 : 1;
        }
        catch (Exception error)
        {
            report.failure = error.ToString();
            throw;
        }
        finally
        {
            JsonSerializer.Serialize(file, report);
        }
    }

    internal static async Task CheckFailure()
    {
        using var buffer = new MemoryStream();
        try
        {
            await Record(buffer, report =>
            {
                report.first = 10;
                report.last = 20;
                return Task.FromException(new IOException("Lost foreground"));
            });
            throw new InvalidOperationException("Failed sample accepted.");
        }
        catch (IOException error) when (error.Message == "Lost foreground")
        {
            using var document = JsonDocument.Parse(buffer.ToArray());
            var data = document.RootElement;
            if (data.GetProperty("accepted").GetBoolean() ||
                data.GetProperty("active").GetInt32() == data.GetProperty("loss").GetInt32() ||
                data.GetProperty("first").GetInt64() != 10 || data.GetProperty("last").GetInt64() != 20 ||
                data.GetProperty("presented").GetInt64() != 0 ||
                data.GetProperty("failure").GetString()?.Contains(error.Message) != true)
            {
                throw new InvalidOperationException("Missing partial observation.");
            }
            Console.WriteLine("Failed measurement retained both codes, partial interval and failure.");
        }
    }
}
