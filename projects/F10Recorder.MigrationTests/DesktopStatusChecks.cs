#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace F10Recorder;

internal static class DesktopStatusChecks
{
    internal static async Task RunAsync(string root, List<string> checks)
    {
        Dispatcher.UIThread.VerifyAccess();
        const int delayMs = 150;
        static Task<double> ProbeAsync(Action submit)
        {
            var elapsed = Stopwatch.StartNew();
            var probe = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(() => probe.SetResult(elapsed.Elapsed.TotalMilliseconds));
            submit();
            return probe.Task;
        }

        string directory = Directory.CreateDirectory(Path.Combine(root, "status")).FullName;
        string path = Path.Combine(directory, "status.json");
        void SlowWrite(string json)
        {
            Thread.Sleep(delayMs);
            DesktopStatusWriter.Replace(directory, json);
        }

        double before = await ProbeAsync(() => SlowWrite("0"));
        var slow = new DesktopStatusWriter(SlowWrite);
        double after = await ProbeAsync(() => slow.Publish("1"));
        await slow.CompleteAsync();
        Require(before >= delayMs - 5 && after < before && File.ReadAllText(path) == "1");
        checks.Add(FormattableString.Invariant($"dispatcher probe with {delayMs} ms write: {before:F2} -> {after:F2} ms"));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var attempts = new List<string>();
        var writer = new DesktopStatusWriter(json =>
        {
            attempts.Add(json);
            if (json == "2")
            {
                entered.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(4)))
                {
                    throw new TimeoutException();
                }
                throw new IOException("Controlled failure");
            }
            DesktopStatusWriter.Replace(directory, json);
        });
        Require(writer.Publish("2"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Run(() => Parallel.For(0, 100, i => writer.Publish(i.ToString())));
        Dispatcher.UIThread.VerifyAccess();
        Require(writer.Publish("999"));
        Task drain = writer.CompleteAsync();
        Require(!drain.IsCompleted && !writer.Publish("1000") && File.ReadAllText(path) == "1");
        release.Set();
        await drain;
        Require(attempts is ["2", "999"] && File.ReadAllText(path) == "999");
        checks.Add("blocked write, concurrent coalescing, failure recovery and shutdown");

        string payload = new string('x', 32768);
        string encoded = JsonSerializer.Serialize(payload);
        await Task.Run(async () =>
        {
            using (var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var denied = new DesktopStatusWriter(json => DesktopStatusWriter.Replace(directory, json));
                Require(denied.Publish(encoded));
                await denied.CompleteAsync();
                using var previous = JsonDocument.Parse(held);
                Require(previous.RootElement.GetInt32() == 999 && File.ReadAllText(path) == "999");
                Require(Directory.GetFiles(directory).Length == 1);
            }
            DesktopStatusWriter.Replace(directory, encoded);
            Require(File.ReadAllText(path) == encoded);
        });

        var reader = Task.Run(() =>
        {
            for (int i = 0; i < 200; i++)
            {
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var document = JsonDocument.Parse(input);
                var value = document.RootElement;
                Require(value.GetString() == payload || value.GetString() == "short");
            }
        });
        var replacements = Task.Run(async () =>
        {
            for (int i = 0; i < 40; i++)
            {
                var replacement = new DesktopStatusWriter(json => DesktopStatusWriter.Replace(directory, json));
                Require(replacement.Publish(i % 2 == 0 ? encoded : JsonSerializer.Serialize("short")));
                await replacement.CompleteAsync();
            }
        });
        await Task.WhenAll(reader, replacements);
        await Task.Run(() => DesktopStatusWriter.Replace(directory, encoded));
        Require(File.ReadAllText(path) == encoded);
        Require(Directory.GetFiles(directory).Length == 1);
        checks.Add("locked target retained and concurrent JSON readers saw complete files");
    }

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Desktop status contract failed.");
        }
    }
}
