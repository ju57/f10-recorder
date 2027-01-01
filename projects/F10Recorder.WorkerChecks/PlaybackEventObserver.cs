using System.Diagnostics;
using System.Globalization;
using static F10Recorder.PlaybackEventStream;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Only the explicit display comparison creates this object. No observer
    // result enters the marker schedule, the primary clock or a Save decision.
    sealed class PlaybackEventObserver
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();

        internal readonly PlaybackEventStream Stream = new();
        internal ulong Swap;
        internal long Origin100ns;
        internal readonly List<(byte, PlaybackPresentation)> Transitions = new(8);

        internal Call[] Calls() => Transitions.Select(item =>
        {
            var (id, row) = item;
            long? target = id is >= 17 and <= 20 ? Origin100ns + PlaybackSignal.CueMs[id - 17] * 10000L : null;
            return new Call(id, row.Expected, row.Submit, row.PresentReturn, row.PresentResult, row.Displayed, target);
        }).ToArray();
    }

    static async Task<string> ReadEventErrors(TextReader reader)
    {
        char[] buffer = new char[1024];
        var text = new System.Text.StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            text.Append(buffer, 0, Math.Min(n, 4096 - text.Length));
        }
        return text.ToString();
    }

    static int ComparePlaybackEvents(string root, string tool)
    {
        const string sha = "B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF";
        using var pin = File.OpenRead(tool);
        Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pin)) == sha,
            "Expected pinned PresentMon 2.6.0 x64.");
        FreshPlaybackFolder(root);
        using var owner = TrustedStorage.Acquire(root);
        var observer = new PlaybackEventObserver();
        string session = "F10-Display-" + Guid.NewGuid().ToString("N");
        int pid = Environment.ProcessId;
        uint sourceThread = PlaybackEventObserver.GetCurrentThreadId();
        var info = new ProcessStartInfo(tool)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in OutputOptions)
        {
            info.ArgumentList.Add(arg);
        }
        foreach (string arg in new[] { "--process_id", pid.ToString(CultureInfo.InvariantCulture),
            "--session_name", session, "--timed", "16", "--terminate_after_timed", "--terminate_on_proc_exit" })
        {
            info.ArgumentList.Add(arg);
        }

        using var child = new Process { StartInfo = info };
        long launched = Stopwatch.GetTimestamp();
        bool started = false, timeout = false, complete = false;
        int? exit = null;
        string failure = null, shutdown = null, warnings = null;
        Task output = null;
        Task<string> errors = null;
        try
        {
            started = child.Start();
            Require(started, "Unable to start display observer.");
            output = Task.Run(() => observer.Stream.Read(child.StandardOutput));
            errors = Task.Run(() => ReadEventErrors(child.StandardError));
            // Startup allowance only. Missing rows remain missing.
            Require(!child.WaitForExit(1000), "Display observer exited before the cover.");
            RunPlaybackCover(root, includeGap: false, warmup: true, observer: observer);
            complete = true;
        }
        catch (Exception e) { failure = e.ToString(); throw; }
        finally
        {
            // The cover has been disposed. Late pipe output remains visible,
            // without assigning a synthetic controller delivery time.
            try
            {
                if (started)
                {
                    int remaining = Math.Max(0, 20000 - (int)Stopwatch.GetElapsedTime(launched).TotalMilliseconds);
                    if (!child.WaitForExit(remaining))
                    {
                        timeout = true;
                        child.Kill();
                        Require(child.WaitForExit(1000), "Observer did not exit.");
                    }
                    exit = child.ExitCode;
                    Require(Task.WaitAll([output, errors], 1500), "Observer pipes did not close.");
                    warnings = errors.Result;
                }
            }
            catch (Exception e) { shutdown = e.ToString(); }
            var frames = observer.Stream.Snapshot();
            var results = Compare(pid, observer.Swap, observer.Calls(), frames);
            bool clean = complete && results.Length == 8 && !timeout && exit == 0 && shutdown == null && observer.Stream.Error == null &&
                frames.Count(f => f.Pid == pid && f.Swap == observer.Swap && f.Begin >= results[0].Call.Submit) == 8 &&
                string.IsNullOrWhiteSpace(warnings) && results.All(x => x.Status == "Comparable");
            Write(Path.Combine(root, "events.json"), new
            {
                diagnosticOnly = true, capture = false, session, sha, pid, sourceThread, observer.Swap, observer.Origin100ns,
                Stopwatch.Frequency, launched, exit, timeout, failure, shutdown, warnings, observer.Stream.Error,
                complete, clean, frames, results
            }, 262144);
            if (failure == null)
            {
                Require(clean, "Display comparison inconclusive. Inspect events.json.");
            }
        }
        return 0;
    }
}
