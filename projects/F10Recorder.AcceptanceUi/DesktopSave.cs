#nullable enable
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace F10Recorder;

internal static partial class AcceptanceUi
{
    static int DesktopSave(string[] args)
    {
        if (args is not [_, var path, var run, var pid, var ticks, var instance, var producer]
            || run is not ("reject" or "attach" or "reconnect"))
        {
            return 2;
        }
        using var job = new SingleProcessJob();
        string root = Path.GetFullPath(path);
        string data = Path.Combine(root, "profile");
        string evidence = Path.Combine(root, run);
        string authority = Path.Combine(root, "authority");
        Need(root.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && new[] { data, authority, evidence }.All(p => Directory.Exists(p) && WorkerIdentity.DataPath(p) == p),
            "Private Desktop roots required.");
        using var worker = Process.GetProcessById(int.Parse(pid));
        _ = worker.SafeHandle;
        var clock = Stopwatch.StartNew();
        try
        {
            Need(worker.StartTime.ToUniversalTime().Ticks == long.Parse(ticks) && !worker.HasExited
                && SpinWait.SpinUntil(() => File.Exists(Path.Combine(evidence, "start")), 2000), "Worker unavailable.");
            ProfileOwnership.RootDirectory = authority;
            MediaDependency.RootDirectory = Path.Combine(data, "unavailable-media");
            RecorderHost.Initialize(data);
            int logBytes = 256 * 1024;
            Log.CanAppend = bytes => bytes > 0 && Interlocked.Add(ref logBytes, -bytes) >= 0;
            using var timeout = new CancellationTokenSource(2000);
            var reply = WorkerProtocol.CallAsync(data, new WorkerRequest(), timeout.Token).GetAwaiter().GetResult();
            Need(reply.Error == null && reply.Status.WorkerProcessId == worker.Id
                && reply.Status.Metrics.CaptureProcessId == int.Parse(producer) && reply.Status.Ready
                && !reply.Status.SaveRegistered && !reply.Status.OverlayRegistered && !reply.Status.ScreenshotRegistered
                && !reply.Status.Paused && reply.Status.Config.OutputDirectory == Path.Combine(root, "clips"),
                "Unexpected private capture.");
            if (reply.Status.Instance != instance)
            {
                Write(evidence, "rejected.json", new
                {
                    expected = instance,
                    actual = reply.Status.Instance,
                    job = job.Check()
                });
                return 3;
            }
            Need(run != "reject", "Incorrect worker was not rejected.");
            using var ownership = ProfileOwnership.TryAcquireUi(data, out string bound);
            Need(ownership != null && WorkerIdentity.DataPath(bound) == data, "Private UI ownership required.");
            App.DataDirectory = data;
            App.ControlTitle = WorkerIdentity.ControlTitle(data);
            int statusBytes = 4 << 20;
            App.BeforeBackgroundStatusWrite = json =>
            {
                int bytes = System.Text.Encoding.UTF8.GetByteCount(json);
                Need(Interlocked.Add(ref statusBytes, -bytes) >= 0, "Desktop status budget exhausted.");
            };
            App.RecorderFactory = (directory, dispatch, paused, title) => new WorkerRecorder(directory, dispatch, paused, title);
            bool ready = false, clicked = false, closed = false;
            Exception? failure = null;
            Task? drained = null;
            App.Started = app =>
            {
                var client = (WorkerRecorder)app.Recorder;
                var save = app.SettingsWindow.Overlay.SaveAction;
                var lifetime = (IClassicDesktopStyleApplicationLifetime)app.ApplicationLifetime!;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                void Fail(Exception error)
                {
                    failure = error;
                    timer.Stop();
                    lifetime.Shutdown(1);
                }
                client.ReplayAdmission += admission =>
                {
                    try
                    {
                        Need(clicked && admission.Status.Instance == instance, "Unexpected Desktop admission.");
                        Write(evidence, "admission.json", admission);
                    }
                    catch (Exception error)
                    {
                        Fail(error);
                    }
                };
                client.Saved += (file, success) =>
                {
                    try
                    {
                        Need(clicked && success, "Desktop reported unsuccessful publication.");
                        Write(evidence, "saved.json", new
                        {
                            file
                        });
                    }
                    catch (Exception error)
                    {
                        Fail(error);
                    }
                };
                timer.Tick += (_, _) =>
                {
                    try
                    {
                        Need(clock.Elapsed.TotalSeconds < 23 && !worker.HasExited && client.DataDirectory == data
                            && client.EngineCapabilityContext.StartsWith(instance + ":", StringComparison.Ordinal)
                            && client.Metrics.WorkerProcessId == worker.Id && client.CaptureProcessId == int.Parse(producer)
                            && !client.Paused && client.Ready && !app.SettingsWindow.IsVisible && !app.SettingsWindow.OverlayVisible,
                            "Private Desktop lost capture or opened an unexpected window.");
                        if (!ready && client.CanSave && save.IsEnabled)
                        {
                            Write(evidence, "ready.json", new
                            {
                                pid = Environment.ProcessId,
                                data,
                                instance,
                                client.Metrics.WorkerProcessId,
                                client.CaptureProcessId,
                                client.State,
                                heading = Ui.DescribeReplay(client).Heading,
                                client.Ready,
                                client.CanSave,
                                save.IsEnabled,
                                job = job.Check()
                            });
                            ready = true;
                        }
                        if (run == "reconnect" && !clicked && File.Exists(Path.Combine(evidence, "save")))
                        {
                            Need(ready && client.CanSave && save.IsEnabled && !client.Saving, "Desktop save unavailable.");
                            clicked = true;
                            save.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                        }
                        if (File.Exists(Path.Combine(evidence, "close")))
                        {
                            timer.Stop();
                            drained = app.CompleteStatusAsync();
                            closed = true;
                            lifetime.Shutdown();
                        }
                    }
                    catch (Exception error)
                    {
                        Fail(error);
                    }
                };
                timer.Start();
            };
            int code = Program.BuildAvaloniaApp().StartWithClassicDesktopLifetime([]);
            if (failure != null)
            {
                throw failure;
            }
            Need(code == 0 && ready && closed && drained?.Wait(1000) == true && !worker.HasExited
                && logBytes >= 0 && statusBytes >= 0, "Incomplete Desktop closure.");
            Write(evidence, "closed.json", new
            {
                instance,
                clicked,
                job = job.Check()
            });
            return 0;
        }
        catch (Exception error)
        {
            Write(evidence, "failure.json", new
            {
                error = error.ToString()
            });
            return 1;
        }
    }
}
