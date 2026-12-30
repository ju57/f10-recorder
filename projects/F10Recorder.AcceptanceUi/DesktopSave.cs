#nullable enable
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace F10Recorder;

internal static partial class AcceptanceUi
{
    sealed record VisibleCard(string Heading, string Detail, long Handle);
    sealed record Surface(long At, int Producer, string Tray, VisibleCard[] Cards);

    sealed class WarningObserver(string directory, DesktopEvidence writer)
    {
        internal Task FocusSignal
        {
            get; private set;
        } = Task.CompletedTask;
        readonly List<Surface> _changes = [];
        long _last, _gap;

        internal void Observe(App app, IClassicDesktopStyleApplicationLifetime lifetime, WorkerRecorder client)
        {
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint foreground);
            if (foreground == Environment.ProcessId || lifetime.Windows.Any(window => window.IsActive))
            {
                // Signal immediately, independent of the ordinary evidence queue.
                FocusSignal = Task.Run(() => File.Create(Path.Combine(directory, "focus-violation")).Dispose());
                throw new IOException("Private Desktop took focus.");
            }
            var tray = Avalonia.Controls.TrayIcon.GetIcons(app)?.Single();
            Need(tray?.IsVisible == true, "Missing Desktop tray.");
            var cards = new List<VisibleCard>();
            foreach (var window in lifetime.Windows.OfType<NoticeWindow>().Where(w => w.IsVisible))
            {
                var handle = window.TryGetPlatformHandle()?.Handle ?? 0;
                Need(handle != 0 && Native.IsWindowVisible(handle), "Unconfirmed passive notice.");
                var labels = window.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>()
                    .Where(label => label.IsEffectivelyVisible && label.Bounds.Width > 0 && label.Bounds.Height > 0)
                    .Select(label => label.Text).ToArray();
                if (labels.Contains("!") && window.Opacity > 0)
                {
                    Need(labels.Contains(window.Heading) && labels.Contains(window.Detail)
                        && Native.GetWindowRect(handle, out var rect) && rect.Width > 0 && rect.Height > 0
                        && window.Screens.All.Any(screen => screen.Bounds.Contains(
                            new PixelPoint(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2))),
                        "Unconfirmed warning content or off-screen placement.");
                    cards.Add(new(window.Heading, window.Detail, handle.ToInt64()));
                }
            }
            long now = Stopwatch.GetTimestamp();
            if (_last != 0)
            {
                _gap = Math.Max(_gap, now - _last);
            }
            _last = now;
            var previous = _changes.LastOrDefault();
            var current = new Surface(now, client.CaptureProcessId, tray!.ToolTipText!, [.. cards]);
            if (previous != null && previous.Producer == current.Producer && previous.Tray == current.Tray
                && previous.Cards.SequenceEqual(current.Cards))
            {
                return;
            }
            Need(_changes.Count < 80, "Excessive notification changes.");
            _changes.Add(current);
            if (current.Producer == 0 && cards.Count > 0)
            {
                string signal = Path.Combine(directory, client.Phase.ToString());
                writer.Enqueue(() =>
                {
                    if (!File.Exists(signal))
                    {
                        File.Create(signal).Dispose();
                    }
                });
            }
        }

        internal object Snapshot() => new { changes = _changes.ToArray(), finished = _last, gap = _gap };
    }

    static int DesktopSave(string[] args)
    {
        if (args is not [_, var path, var run, var pid, var ticks, var instance, var producer]
            || run is not ("reject" or "attach" or "reconnect" or "warning"))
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
            var writer = new DesktopEvidence();
            void Publish(string name, object snapshot) => writer.Enqueue(() => Write(evidence, name, snapshot));
            var observer = run == "warning" ? new WarningObserver(evidence, writer) : null;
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
                        Publish("admission.json", JsonSerializer.SerializeToElement(admission, WorkerProtocol.Json));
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
                        if (observer != null)
                        {
                            return; // The controller verifies the retained save through the worker and decoded footage.
                        }
                        Need(clicked && success, "Desktop reported unsuccessful publication.");
                        Publish("saved.json", new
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
                        writer.Check();
                        observer?.Observe(app, lifetime, client);
                        Need(clock.Elapsed.TotalSeconds < 23 && !worker.HasExited && client.DataDirectory == data
                            && client.EngineCapabilityContext.StartsWith(instance + ":", StringComparison.Ordinal)
                            && client.Metrics.WorkerProcessId == worker.Id
                            && (observer != null && ready || client.CaptureProcessId == int.Parse(producer) && client.Ready)
                            && !client.Paused && !app.SettingsWindow.IsVisible && !app.SettingsWindow.OverlayVisible,
                            "Private Desktop lost capture or opened an unexpected window.");
                        if (!ready && client.CanSave && save.IsEnabled)
                        {
                            Publish("ready.json", new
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
                            if (observer != null)
                            {
                                Publish("observed.json", observer.Snapshot());
                            }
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
            int code;
            try
            {
                code = Program.BuildAvaloniaApp().StartWithClassicDesktopLifetime([]);
            }
            finally
            {
                // The dispatcher has stopped. Preserve the safety signal even
                // when an unrelated receipt failed before the focus change.
                try
                {
                    observer?.FocusSignal.GetAwaiter().GetResult();
                }
                finally
                {
                    writer.DrainAsync().GetAwaiter().GetResult();
                }
            }
            if (failure != null)
            {
                ExceptionDispatchInfo.Throw(failure);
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
