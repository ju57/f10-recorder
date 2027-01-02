#nullable enable

namespace F10Recorder;

internal static partial class ReplayOutputValidationChecks
{
    sealed class UnprintableFailure : Exception
    {
        internal int Attempts
        {
            get; private set;
        }

        public override string ToString()
        {
            Attempts++;
            throw new InvalidOperationException("Formatting failed.");
        }
    }

    static async Task CheckExceptionHandlersAsync(Func<string, Func<string, Task>, Task> check)
    {
        await check("transition-diagnostics-cannot-block-status", path =>
        {
            foreach (bool broken in new[] { false, true })
            {
                int reports = 0, delivered = 0;
                var capture = new CaptureLifecycle(false, _ =>
                {
                    reports++;
                    if (broken)
                    {
                        throw new IOException("Diagnostic unavailable.");
                    }
                });
                capture.CaptureStatusChanged += () => delivered++;
                Require(capture.TryBeginAttempt("Starting", out _) && reports == 1 && delivered == 1
                    && capture.ReadCaptureStatus().Phase == CapturePhase.Starting, "Transition lost.");
            }
            return Task.CompletedTask;
        });

        await check("save-path-validation", path =>
        {
            foreach (bool invalid in new[] { false, true })
            {
                string value = invalid ? path + '\0' : path;
                var settings = new Settings
                {
                    ReplayCacheDirectory = value,
                    OutputDirectory = value,
                    ScreenshotDirectory = value
                };
                Require(settings.FieldIssue(nameof(Settings.ReplayCacheDirectory)) ==
                    (invalid ? "Choose an absolute replay-cache folder." : null), "Unexpected cache validation.");
                foreach (string field in new[] { nameof(Settings.OutputDirectory), nameof(Settings.ScreenshotDirectory) })
                {
                    Require(settings.FieldIssue(field) == (invalid ? "Choose a valid save folder." : null), field);
                }
            }
            return Task.CompletedTask;
        });

        await check("optional-save-metadata-and-log", path =>
        {
            Directory.CreateDirectory(path);
            string missing = Path.Combine(path, "missing.exe");
            Require(ApplicationFolders.DisplayName(missing, "game") == "game"
                && ApplicationFolders.DisplayName(missing, null) == "missing"
                && ApplicationFolders.DisplayName(null, null) == "Unknown application", "Application fallback lost.");
            string? original = Log.DirectoryPath;
            try
            {
                Log.DirectoryPath = path;
                Log.Write("before");
                string file = Path.Combine(path, Log.FileName);
                string first = File.ReadAllText(file);
                Log.DirectoryPath = file;
                Log.Write("blocked");
                Require(first.Contains("before") && File.ReadAllText(file) == first, "Invalid sink changed the log.");
                Log.DirectoryPath = path;
                Log.Write("after");
                Require(File.ReadAllText(file).Contains("after"), "Logging did not recover.");
            }
            finally
            {
                Log.DirectoryPath = original;
            }
            return Task.CompletedTask;
        });

        foreach (bool broken in new[] { false, true })
        {
            await check($"publication-diagnostic-broken-{broken}", async path =>
            {
                int reports = 0;
                using var f = new Fixture(path, diagnostic: message =>
                {
                    if (message.StartsWith("Saved ", StringComparison.Ordinal))
                    {
                        reports++;
                        if (broken)
                        {
                            throw new IOException("Diagnostic unavailable.");
                        }
                    }
                });
                var result = await Finish(f.Save());
                Require(reports == 1 && result.Succeeded && File.Exists(result.File) && !f.Cache.IsSaving,
                    "Publication diagnostic lost or changed the save outcome.");
            });
        }

        await check("unprintable-notification-failure", async path =>
        {
            using var f = new Fixture(path);
            int started = 0, finished = 0;
            Action start = () => throw new IOException("Controlled start failure.");
            start += () => started++;
            Action<string, bool> finish = (_, _) => throw new IOException("Controlled finish failure.");
            var failure = new UnprintableFailure();
            finish += (_, _) => throw failure;
            finish += (_, success) =>
            {
                Require(success, "Observer saw an incorrect result.");
                finished++;
            };
            var save = f.Save();
            var observed = new ReplaySaveNotifications().Observe(save.Completion, start, finish);
            var result = await Finish(save);
            await observed.WaitAsync(s_deadline);
            Require(result.Succeeded && failure.Attempts == 1 && started == 1 && finished == 1 && !f.Cache.Status.Saving,
                "Observer error altered save completion.");
            Require((await Finish(f.Save())).Succeeded, "Observer failure stranded admission.");
        });
    }
}
