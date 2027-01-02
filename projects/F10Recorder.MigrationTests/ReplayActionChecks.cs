using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace F10Recorder;

// Actual Settings action and worker-client event policy, controlled transport.
// No native Window, worker, capture, engine, shortcut or preference writes.
internal static class ReplayActionChecks
{
    internal static int Run(string root)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Fresh replay action root required.");
        }
        Directory.CreateDirectory(root);
        AppBuilder.Configure<Application>().UsePlatformDetect().SetupWithoutStarting();
        Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Application.Current.Styles.Add(new FluentTheme()); Ui.AddStyles(Application.Current.Styles);
        using var done = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        bool passed = false; string error = null; var checks = new List<string>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                long sequence = 0; int commands = 0, successful = 0, failed = 0;
                var notices = new List<(string Title, string Message, NotificationKind Kind)>();
                WorkerReply response = null;
                using var client = new WorkerRecorder(Status(false), request =>
                {
                    Require(request.Command == "save", "Unexpected command from actual desktop action."); commands++;
                    return Task.FromResult(response ?? throw new IOException("Unplanned desktop command."));
                }, root);
                client.Notification += item => notices.Add((item.Title, item.Message, item.Kind));
                client.Saved += (_, success) =>
                {
                    if (success)
                    {
                        successful++;
                    }
                    else
                    {
                        failed++;
                    }
                };
                var panel = new SettingsPanel(client); client.Changed += panel.UpdateState; panel.UpdateState();
                var overlay = new OverlayPanel(client, () => { }, () => { });
                client.Changed += overlay.UpdateState;
                var overlaySave = overlay.SaveAction;
                var surfaces = new[] { panel.Notices, overlay.Notices };
                Require(surfaces.All(a => !a.IsVisible), "Replay actions appeared before publication.");
                var save = panel.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "QuickSaveReplay");
                Require(save.IsEnabled, "Ready desktop action was unavailable.");
                static CheckBox Policy(SettingsPanel settings) =>
                    settings.GetLogicalDescendants().OfType<CheckBox>().Single(b => b.Name == "OnlyNewFootage");
                Require(Policy(panel).IsChecked == false, "Full replay was not the default.");

                var accepted = Status(true); accepted.Metrics.ReplaySaveState = "Accepted";
                accepted.Events = [Event("notification", "Saving the available completed footage.", "Saving replay…")];
                response = new WorkerReply { ReplayAccepted = true, Status = accepted };
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!client.CanSave && !overlaySave.IsEnabled, "Busy worker without details advertised another save.");
                Require(commands == 1 && client.Saving && !save.IsEnabled && successful == 0 && failed == 0
                    && notices.Count == 1 && notices[0].Title == "Saving replay…" && notices.All(n => n.Kind != NotificationKind.Success),
                    "Admission was displayed as publication or left Save active.");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(commands == 1, "Busy action submitted a second save.");
                Require(surfaces.All(a => !a.IsVisible), "Accepted replay offered file actions.");
                var missing = Status(true);
                missing.ReplayRequests = null;
                client.Update(missing);
                Require(client.Saving && !client.CanSave && !save.IsEnabled && !overlaySave.IsEnabled,
                    "Null request details bypassed the busy worker fallback.");
                checks.Add("actual-settings-action-admission-is-not-publication-and-blocks-busy-click");

                string path = Path.Combine(root, "controlled-final.mp4");
                var published = Status(false); published.Metrics.ReplaySaveState = "Saved";
                published.Metrics.LastSaveSucceeded = true; published.Metrics.LastSaveValidation = "FullDecode";
                published.Events = [Event("notification", "Saved 2.5 s of 300 s. Earlier history unavailable.", "Replay saved", true),
                    Event("saved", path, success: true)];
                client.Update(published);
                Require(successful == 1 && failed == 0 && !client.Saving && save.IsEnabled
                    && notices.Last().Kind == NotificationKind.Success && notices.Last().Message.Contains("Earlier history unavailable"),
                    "Validated publication did not reach the actual desktop client/action.");
                foreach (var surface in surfaces)
                {
                    Require(surface.IsVisible && surface.GetLogicalDescendants().OfType<TextBlock>()
                        .Any(t => t.Text?.Contains("controlled-final.mp4") == true), "Published file missing on an interactive surface.");
                    var open = surface.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, "Open file"));
                    Require(surface.GetLogicalDescendants().OfType<Button>().Any(b => Equals(b.Content, "Open folder")),
                        "Published replay folder action missing.");
                    open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int i = 0; i < 100 && !surface.GetLogicalDescendants().OfType<TextBlock>()
                        .Any(t => t.Text?.Contains("unavailable") == true); i++)
                    {
                        await Task.Delay(10);
                    }
                    Require(surface.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("unavailable") == true),
                        "Missing replay did not report an error.");
                }
                checks.Add("desktop-and-overlay-actions-only-after-publication");
                checks.Add("validated-publication-restores-action-and-discloses-warmup");

                response = new WorkerReply { ReplayAccepted = false, ReplayRejection = "Controlled storage rejection.", Status = Status(false) };
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(commands == 2 && successful == 1 && failed == 0 && save.IsEnabled
                    && notices.Last().Kind == NotificationKind.Warning && notices.Last().Message.Contains("Controlled storage rejection"),
                    "Rejected request became a desktop success.");
                checks.Add("explicit-worker-rejection-is-visible-without-success");

                response = new WorkerReply { ReplayAccepted = true, Status = Status(true) };
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var rejectedFile = Status(false); rejectedFile.Metrics.ReplaySaveState = "Failed";
                rejectedFile.Events = [Event("notification", "Controlled full decode failure.", "Replay not saved"),
                    Event("saved", "Controlled full decode failure.")];
                client.Update(rejectedFile);
                Require(commands == 3 && successful == 1 && failed == 1 && save.IsEnabled
                    && notices.Last().Kind == NotificationKind.Warning && notices.Last().Title == "Replay not saved",
                    "Validation failure became a success event or left the action stuck.");
                Require(surfaces.All(a => a.GetLogicalDescendants().OfType<TextBlock>()
                    .Any(t => t.Text?.Contains("controlled-final.mp4") == true)), "Failed save displaced the last published file.");
                checks.Add("accepted-then-validation-failure-is-not-published-success");
                var queue = Status(true);
                var active = new ReplayRequestStatus(Guid.NewGuid(), Guid.NewGuid(), 100, 1, "Exporting")
                    { RequestedUtc = DateTimeOffset.UtcNow.AddSeconds(-1) };
                var queued = new ReplayRequestStatus(Guid.NewGuid(), active.SessionId, 200, 2, "Queued")
                    { RequestedUtc = DateTimeOffset.UtcNow };
                queue.ReplayRequests = [active, queued];
                client.Update(queue);
                Require(client.CanSave && save.IsEnabled && overlaySave.IsEnabled,
                    "Queue-capable worker could not accept the third save from Settings and overlay.");
                var full = Status(true);
                full.Config.OnlyNewFootage = true;
                full.CanSave = false;
                full.ReplayRequests = [active, queued, queued with { RequestId = Guid.NewGuid(), RequestedUtc = queued.RequestedUtc.Value.AddMilliseconds(120) }];
                response = new WorkerReply { Status = full, ReplayAccepted = true, ReplayQueued = true };
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!save.IsEnabled && !overlaySave.IsEnabled && commands == 4, "Full queue left Save enabled.");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(commands == 4, "A fourth Settings click bypassed the full queue.");
                string original = $"Queued · {queued.RequestedUtc.Value.ToLocalTime():HH:mm:ss.fff}";
                bool Shows(string text) => panel.GetLogicalDescendants().OfType<TextBlock>().Any(label => label.Text == text);
                Require(Shows("2 of 2 waiting") && Shows(original), "Queue depth or original press time missing.");
                var cancelCalls = new List<Guid?>();
                var lostReply = new TaskCompletionSource<WorkerReply>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var reconnected = new WorkerRecorder(full, request =>
                {
                    Require(request.Command == "cancelReplay", "Unexpected replay on attach.");
                    cancelCalls.Add(request.ReplayRequestId);
                    return lostReply.Task;
                }, root);
                var restored = new SettingsPanel(reconnected);
                reconnected.Changed += restored.UpdateState;
                restored.UpdateState();
                Require(!reconnected.CanSave && reconnected.Saving &&
                    !restored.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "QuickSaveReplay").IsEnabled,
                    "Reconnecting to a full queue enabled Save.");
                var policy = Policy(restored);
                Require(policy.IsChecked == true, "Reattachment lost the applied replay mode.");
                policy.IsChecked = false;
                restored.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "ResetStorageEdits")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(policy.IsChecked == true, "Reset edits lost the applied replay mode.");
                checks.Add("only-new-footage-default-reconnect-and-reset");
                var labels = restored.GetLogicalDescendants().OfType<TextBlock>().Select(label => label.Text).ToArray();
                Require(labels.Contains("2 of 2 waiting") && labels.Contains(original), "Reattachment changed the displayed queue.");
                var rows = (Control)restored.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "2 of 2 waiting").Parent;
                ((StackPanel)rows).Background = Ui.Background;
                static void Prepare(Control control)
                {
                    control.ApplyStyling();
                    control.ApplyTemplate();
                    if (control is Avalonia.Controls.Presenters.ContentPresenter presenter)
                    {
                        presenter.UpdateChild();
                    }
                    foreach (var child in control.GetVisualChildren().OfType<Control>())
                    {
                        Prepare(child);
                    }
                }
                Prepare(rows);
                rows.Measure(new Size(300, 150));
                rows.Arrange(new Rect(0, 0, 300, 150));
                Require(rows.GetVisualDescendants().OfType<TextBlock>().Count(b => b.Bounds.Height > 0 && b.Text != "Cancel") == 4,
                    "The queue did not lay out the count and all three request times.");
                using (var bitmap = new RenderTargetBitmap(new PixelSize(300, 150)))
                {
                    bitmap.Render(rows);
                    bitmap.Save(Path.Combine(root, "queue.png"), PngBitmapEncoderOptions.Default);
                }
                var buttons = rows.GetLogicalDescendants().OfType<Button>().ToArray();
                Require(buttons.Length == 3 && buttons.All(b => b.Bounds.Height >= 28 && b.Bounds.Width > 40 &&
                    b.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Cancel" && label.Bounds.Width > 0) &&
                    Avalonia.Automation.AutomationProperties.GetName(b).Contains("requested at")), "Missing targeted cancel controls.");
                var cancel = buttons.Single(b => Equals(b.Tag, queued.RequestId));
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!cancel.IsEnabled && cancelCalls.SequenceEqual([queued.RequestId]) && reconnected.Saving,
                    "Repeated clicks retargeted or retried cancellation.");
                var promoting = Status(true);
                promoting.ReplayRequests = [queued with { State = "Exporting" }, full.ReplayRequests[2]];
                reconnected.Update(promoting);
                Button Promoted() => rows.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Tag, queued.RequestId));
                Require(!Promoted().IsEnabled, "Promotion lost the pending cancellation.");
                lostReply.SetException(new IOException("Controlled lost worker reply."));
                for (int i = 0; i < 50 && !Promoted().IsEnabled; i++)
                {
                    await Task.Delay(10);
                }
                Require(Promoted().IsEnabled && restored.Error.Contains("Controlled lost worker reply")
                    && cancelCalls.Count == 1 && reconnected.ReplayRequests.Length == 2, "Lost reply fabricated success or retried.");
                var canceling = Status(true);
                canceling.ReplayRequests = [queued with { State = "Canceling" }, full.ReplayRequests[2]];
                reconnected.Update(canceling);
                Require(rows.GetLogicalDescendants().OfType<Button>().Single().Tag.Equals(full.ReplayRequests[2].RequestId),
                    "Canceling still offered duplicate cancellation or removed another request.");
                checks.Add("targeted-cancel-survives-promotion-and-lost-worker-reply");
                client.Update(Status(false));
                Require(!Shows("2 of 2 waiting") && !Shows(original) && save.IsEnabled, "Drained queue stayed visible.");
                checks.Add("queue-capable-settings-save-reconnect-and-drain");
                WorkerStatus Paused(bool retained)
                {
                    var status = Status(false);
                    status.Paused = true;
                    status.Phase = CapturePhase.Paused;
                    status.Ready = false;
                    status.CanSave = retained;
                    return status;
                }
                client.Update(Paused(false));
                overlay.UpdateState();
                Require(!save.IsEnabled && !overlay.SaveAction.IsEnabled, "Paused buttons ignored unavailable history.");
                client.Update(Paused(true));
                overlay.UpdateState();
                Require(save.IsEnabled && overlay.SaveAction.IsEnabled && Shows("Replay paused"),
                    "Confirmed history did not enable both paused Save actions.");
                // This panel has no Window from which to inherit application styles.
                Ui.AddStyles(overlay.Styles);
                Prepare(overlay);
                overlay.Measure(new Size(440, 900));
                overlay.Arrange(new Rect(0, 0, 440, 900));
                Require(overlay.SaveAction.Background == Ui.Accent && overlay.SaveAction.Bounds.Height >= 76,
                    "Offscreen overlay lost the primary Save styling or layout.");
                using (var bitmap = new RenderTargetBitmap(new PixelSize(440, 900)))
                {
                    bitmap.Render(overlay);
                    bitmap.Save(Path.Combine(root, "paused-overlay.png"), PngBitmapEncoderOptions.Default);
                }
                response = new WorkerReply { ReplayAccepted = true, Status = Paused(false) };
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                overlay.UpdateState();
                Require(commands == 5 && client.Paused && !client.Ready && !save.IsEnabled && !overlay.SaveAction.IsEnabled,
                    "Saving paused footage resumed capture or ignored the worker's new admission state.");
                checks.Add("paused-history-settings-and-overlay-follow-worker-admission");
                CheckStorageAndConnection(client, panel, overlay, Status, Paused);
                checks.Add("desktop-hold-disconnect-and-playback-status");

                var reconnecting = Status(false);
                reconnecting.Phase = CapturePhase.Reconnecting;
                client.Update(reconnecting);
                Require(!save.IsEnabled && !overlaySave.IsEnabled, "Reconnection exposed stale availability.");
                var blocked = Status(false);
                blocked.ProfileStatus.ActivationRequired = true;
                client.Update(blocked);
                Require(!save.IsEnabled, "Settings ignored profile activation.");
                var applying = Status(false);
                applying.Applying = true;
                client.Update(applying);
                Require(!save.IsEnabled && !overlaySave.IsEnabled, "Apply exposed stale availability.");
                client.Update(Status(false));
                Require(save.IsEnabled && overlaySave.IsEnabled, "Save stayed blocked after local guards cleared.");
                checks.Add("reconnect-profile-and-apply-guard-replay-actions");
                var firstReply = new TaskCompletionSource<WorkerReply>(TaskCreationOptions.RunContinuationsAsynchronously);
                var submitted = new List<long>();
                int warnings = 0;
                using var delayed = new WorkerRecorder(Status(false), request =>
                {
                    submitted.Add(request.ReadReplayTrigger());
                    return submitted.Count == 1 ? firstReply.Task : Task.FromResult(new WorkerReply { ReplayAccepted = true });
                }, root);
                delayed.Notification += item =>
                {
                    if (item.Kind == NotificationKind.Warning)
                    {
                        warnings++;
                    }
                };
                var bounds = new List<(long Before, long After)>();
                for (int i = 0; i < 4; i++)
                {
                    long before = System.Diagnostics.Stopwatch.GetTimestamp();
                    delayed.SaveReplay();
                    bounds.Add((before, System.Diagnostics.Stopwatch.GetTimestamp()));
                }
                Require(submitted.Count == 1 && warnings == 1, "Overlapping sends or unbounded pending admissions.");
                foreach (var operation in new Func<Task>[] { delayed.StopAsync, () => delayed.ApplyAsync(new Settings(), false) })
                {
                    bool deferred = false;
                    try { await operation(); }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("confirm the replay requests")) { deferred = true; }
                    Require(deferred && submitted.Count == 1, "Quit or Apply overtook an unconfirmed save.");
                }
                firstReply.SetResult(new WorkerReply { ReplayAccepted = true });
                for (int i = 0; i < 100 && submitted.Count < 3; i++)
                {
                    await Task.Delay(10);
                }
                Require(submitted.Count == 3 && submitted.Select((qpc, i) => qpc >= bounds[i].Before && qpc <= bounds[i].After).All(ok => ok),
                    "Delayed acknowledgement changed the order or timestamps of rapid presses.");
                checks.Add("press-time-and-bounded-ordered-dispatch");
                checks.Add("quit-and-apply-cannot-strand-or-overtake-presses");
                await DesktopStatusChecks.RunAsync(root, checks);
                passed = true;

                WorkerStatus Status(bool saving) => new() { Instance = "replay-action-controlled-worker", Revision = ++sequence,
                    Config = new Settings { CaptureMode = "window" }, ProfileStatus = new ProfileStatus { ExistingProfile = true },
                    Phase = CapturePhase.Buffering, Ready = true, CanSave = true, SaveRegistered = true, Saving = saving,
                    Metrics = new RecorderMetrics { BufferedSeconds = 2.5 } };
                WorkerEvent Event(string kind, string message, string title = null, bool success = false) => new() {
                    Sequence = ++sequence, Kind = kind, Message = message, Title = title, Success = success,
                    NotificationKind = (int)(success ? NotificationKind.Success : kind == "notification" && title == "Saving replay…" ? NotificationKind.Info : NotificationKind.Warning) };
            }
            catch (Exception failure) { error = failure.ToString(); }
            finally { done.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(done.Token);
        File.WriteAllText(Path.Combine(root, "verification.json"), JsonSerializer.Serialize(new { result = passed ? "passed" : "failed", error, checks,
            effects = "Actual offscreen Settings button and WorkerRecorder with controlled transport/events; no Window, worker, engine, capture, native input, startup/preferences or vendor changes.",
            limits = "UI event policy only. Media validity and real worker publication are verified separately." }));
        return passed ? 0 : 1;
    }
    static void CheckStorageAndConnection(WorkerRecorder client, SettingsPanel panel, OverlayPanel overlay,
        Func<bool, WorkerStatus> status, Func<bool, WorkerStatus> paused)
    {
        bool Shows(string text) => panel.GetLogicalDescendants().OfType<TextBlock>()
            .Any(label => label.Text?.Contains(text) == true);
        string Hint() => ((StackPanel)overlay.SaveAction.Content).Children.OfType<TextBlock>().Last().Text;
        var active = status(false);
        active.Metrics.PlaybackUnavailable = true;
        client.Update(active);
        overlay.UpdateState();
        Require(Shows("Recording continues with silence") && Hint().Contains(active.Config.HotkeyText),
            "An active capture lost the playback warning or the Save hint.");

        var mismatch = status(false);
        mismatch.Metrics.PlaybackFormatMismatch = true;
        client.Update(mismatch);
        Require(Shows("Playback format incompatible.") && Shows("Recording uses silence"),
            "An active capture lost the incompatible format warning.");

        var stopped = paused(true);
        stopped.Metrics.PlaybackUnavailable = true;
        client.Update(stopped);
        bool stalePause = Shows("Recording continues with silence") || !Shows("Playback device unavailable.");
        stopped = paused(false);
        stopped.Metrics.PlaybackFormatMismatch = true;
        client.Update(stopped);
        Require(Shows("Playback format incompatible.") && !Shows("Recording uses silence") &&
            !Shows("Playback device unavailable."), "A paused format warning claimed active recording or stale loss.");

        var held = status(false);
        held.Metrics.ReplayStorageSafetyHeld = true;
        held.Metrics.PlaybackFormatMismatch = true;
        client.Update(held.ForClient());
        overlay.UpdateState();
        bool staleHold = Shows("Recording uses silence") || Shows("Playback format incompatible.") ||
            !Shows("Storage safety hold") ||
            overlay.SaveAction.IsEnabled || Hint().Contains(active.Config.HotkeyText);

        var disconnected = status(false);
        disconnected.Phase = CapturePhase.Reconnecting;
        disconnected.Ready = disconnected.CanSave = false;
        disconnected.Metrics = held.Metrics;
        client.Update(disconnected);
        overlay.UpdateState();
        bool staleConnection = Shows("Recording uses silence") || Shows("Playback format incompatible.") ||
            Hint().Contains("Storage safety hold") ||
            Hint().Contains(active.Config.HotkeyText) || overlay.SaveAction.IsEnabled;
        Require(!stalePause && !staleHold && !staleConnection,
            $"Stale playback or Save hints. Pause={stalePause}, hold={staleHold}, disconnected={staleConnection}.");
    }

    static void Require(bool value, string reason)
    {
        if (!value)
        {
            throw new IOException(reason);
        }
    }
}
