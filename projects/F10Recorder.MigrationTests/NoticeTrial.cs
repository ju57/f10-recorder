#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace F10Recorder;

internal sealed class NoticeAssertionException(string message) : IOException(message);
internal sealed class NoticeObservationException(string message) : IOException(message);

// One fresh directory per simulated loss attempt. Never expose the challenge on stdout.
internal sealed class NoticeTrial(string root, TextWriter errors)
{
    Exception? _first;
    string? _cleanupError;
    int? _pid, _exit;
    string? _witness;
    bool _verified;

    internal void Exited(int code) => _exit = code;
    internal void Started(int id) => _pid = id;
    internal void Fail(Exception error) => _first ??= error;

    internal async Task Cleanup(Func<Task<int>> shutdown)
    {
        try
        {
            _exit = await shutdown();
        }
        catch (Exception error)
        {
            _cleanupError = error.ToString();
            if (_first == null)
            {
                throw;
            }
        }
    }

    void Write(string name, string text)
    {
        using var file = new StreamWriter(File.Open(Path.Combine(root, name), FileMode.CreateNew));
        file.Write(text);
    }

    internal void WriteWitness(string json)
    {
        _witness = json;
        Write("witness.json", json);
        using var document = JsonDocument.Parse(json);
        _verified = document.RootElement.GetProperty("clickVerified").GetBoolean();
    }

    internal static int Run(string root, string mode, string fps, Func<NoticeDisplay, NoticeTrial, int> launch, TextWriter? diagnostics = null)
    {
        if (Path.Exists(root))
        {
            return 2;
        }
        var trial = new NoticeTrial(root, diagnostics ?? Console.Error);
        var identity = new
        {
            id = Guid.NewGuid(),
            candidate = typeof(StorageNoticeStack).Module.ModuleVersionId,
            runner = typeof(NoticeTrial).Module.ModuleVersionId,
            worker = typeof(NoticeDisplay).Module.ModuleVersionId,
            mode,
            fps,
            action = "loss"
        };
        try
        {
            Directory.CreateDirectory(root);
            trial.Write("attempt.json", JsonSerializer.Serialize(identity));
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }

        int result = 1;
        try
        {
            NoticeDisplay display;
            try
            {
                display = NoticeDisplay.Parse(mode, fps);
            }
            catch (ArgumentException error)
            {
                trial.Fail(error);
                return trial.Finish(identity, 2);
            }
            result = launch(display, trial);
        }
        catch (Exception error) { trial.Fail(error); }
        return trial.Finish(identity, result);
    }

    int Finish(object identity, int result)
    {
        string[] required = ["attempt.json", "notice.log", "source/ready.json", "source/source.log", "source/frames.csv", "witness.json"];
        bool Missing(string path)
        {
            var file = new FileInfo(Path.Combine(root, path));
            return !file.Exists || file.Length == 0;
        }
        try
        {
            var missing = required.Where(Missing).ToArray();
            string verdict = _first switch
            {
                ArgumentException when result == 2 => "invalid-setup",
                NoticeAssertionException => "product-failure",
                NoticeObservationException or TimeoutException => "inconclusive",
                null when result == 0 && _verified && _pid > 0 && _exit == 0 && missing.Length == 0 => "mechanics-verified",
                _ => "infrastructure-failure"
            };
            var report = JsonSerializer.Serialize(new
            {
                identity,
                verdict,
                pid = _pid,
                exit = _exit,
                cleanupError = _cleanupError,
                missing,
                failure = _first?.ToString(),
                reportingError = _first?.Data["witness"],
                partialWitness = missing.Contains("witness.json") || _first?.Data["witness"] != null || !_verified ? _witness : null,
                independentObserverRequired = true
            });
            Write("result.json", report);
            return verdict == "mechanics-verified" ? 0 : result == 2 ? 2 : 1;
        }
        catch (Exception reporting)
        {
            try
            {
                Write("reporting-failure.json", JsonSerializer.Serialize(new
                {
                    identity,
                    pid = _pid,
                    exit = _exit,
                    cleanupError = _cleanupError,
                    failure = _first?.ToString(),
                    witnessError = _first?.Data["witness"],
                    witness = _witness,
                    reporting = reporting.ToString()
                }));
            }
            catch (Exception fallback) { errors.WriteLine(fallback); }

            errors.WriteLine(_first);
            errors.WriteLine(_cleanupError);
            errors.WriteLine(_first?.Data["witness"]);
            errors.WriteLine(reporting);
            return 1;
        }
    }

    internal static void Check(NoticeWitness sample, string setup, string good)
    {
        string suite = Path.GetFullPath(Path.Combine("artifacts", "notice-offline", Guid.NewGuid().ToString("N")));
        void Case(string name, string expected, Exception? fault = null)
        {
            string root = Path.Combine(suite, name);
            int launches = 0;
            int Launch(NoticeDisplay display, NoticeTrial trial)
            {
                launches++;
                trial.Started(42);
                trial.Write("notice.log", "started");
                Directory.CreateDirectory(Path.Combine(root, "source"));
                trial.Write("source/source.log", name == "click" ? setup : setup + Environment.NewLine + good);
                if (name != "early")
                {
                    trial.Write("source/ready.json", "{}");
                }
                if (name != "missing")
                {
                    trial.Write("source/frames.csv", "partial");
                }
                if (name == "result")
                {
                    Directory.CreateDirectory(Path.Combine(root, "result.json"));
                }
                if (name == "writer")
                {
                    Directory.CreateDirectory(Path.Combine(root, "witness.json"));
                }
                async Task Observe()
                {
                    try
                    {
                        if (fault != null)
                        {
                            throw fault;
                        }
                    }
                    catch (Exception error) { trial.Fail(error); throw; }
                    finally
                    {
                        await trial.Cleanup(() => name == "cleanup"
                            ? Task.FromException<int>(new IOException("shutdown failed"))
                            : Task.FromResult(name == "early" ? 7 : 0));
                    }
                }
                sample.Observe(Observe, () => File.ReadLines(Path.Combine(root, "source/source.log")), trial.WriteWitness)
                    .GetAwaiter().GetResult();
                return 0;
            }
            using var diagnostics = new StringWriter();
            int code = Run(root, "windowed", name == "invalid" ? "bad" : "60", Launch, diagnostics);
            if (name == "result")
            {
                using var failed = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "reporting-failure.json")));
                if (code != 1 || launches != 1 || !diagnostics.ToString().Contains(fault!.Message) || failed.RootElement.GetProperty("failure").GetString()?.Contains(fault!.Message) != true)
                {
                    throw new IOException("Report error hid the original failure.");
                }
                return;
            }
            using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "result.json")));
            var row = report.RootElement;
            if (row.GetProperty("verdict").GetString() != expected ||
                code != (name == "control" ? 0 : name == "invalid" ? 2 : 1) ||
                Run(root, "windowed", "60", Launch) != 2 || launches != (name == "invalid" ? 0 : 1) ||
                row.GetProperty("identity").GetRawText() != File.ReadAllText(Path.Combine(root, "attempt.json")) ||
                fault != null && row.GetProperty("failure").GetString()?.Contains(fault.Message) != true ||
                name == "cleanup" && row.GetProperty("cleanupError").GetString()?.Contains("shutdown failed") != true ||
                name == "early" && row.GetProperty("exit").GetInt32() != 7 ||
                name == "missing" && !row.GetProperty("missing").GetRawText().Contains("frames.csv") ||
                name == "writer" && row.GetProperty("reportingError").ValueKind != JsonValueKind.String)
            {
                throw new IOException($"Unexpected handoff in {root}");
            }
            if (name == "invalid")
            {
                return;
            }
            using var partial = JsonDocument.Parse(name == "writer" ? row.GetProperty("partialWitness").GetString()! :
                File.ReadAllText(Path.Combine(root, "witness.json")));
            if (partial.RootElement.GetProperty("challenge").GetInt32() != 123)
            {
                throw new IOException("Partial challenge lost.");
            }
        }
        Case("control", "mechanics-verified");
        Case("click", "inconclusive");
        Case("assertion", "product-failure", new NoticeAssertionException("Stale warning"));
        Case("timeout", "inconclusive", new TimeoutException("Deadline"));
        Case("early", "infrastructure-failure", new IOException("Early exit"));
        Case("invalid", "invalid-setup");
        Case("missing", "infrastructure-failure");
        Case("cleanup", "product-failure", new NoticeAssertionException("Still visible"));
        Case("writer", "inconclusive", new TimeoutException("Original deadline"));
        Case("result", "reporting-failure", new TimeoutException("Report deadline"));
        Console.WriteLine($"Ten offline loss handoffs retained under {suite}");
    }
}
