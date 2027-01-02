#nullable enable
using System.Runtime.InteropServices;

namespace F10Recorder;

public sealed partial class LoopbackAudio
{
    static Action<object>? s_onRelease;
    static void ReleaseReference(object instance) => s_onRelease?.Invoke(instance);

    static void CheckTeardown()
    {
        CheckClose(false);
        CheckClose(true);
        foreach (var fault in new[] { "normal", "lost", "negative", "throw", "release" })
        {
            if (fault == "throw")
            {
                s_stopReported = 0; // Exercise the exception independently of HRESULT suppression.
            }
            CheckEndpointCleanup(fault, true);
            CheckEndpointCleanup(fault, false);
        }
        var lines = File.ReadAllLines(Path.Combine(Log.DirectoryPath, Log.FileName));
        Require(lines.Any(line => line.Contains("Audio endpoint stop failed (0x80004005)")) &&
            lines.Any(line => line.Contains($"Audio endpoint stop failed (0x{new InvalidComObjectException().HResult:X8})")),
            "Incorrect stop diagnostics or device loss reported.");
        foreach (var operation in new[] { "destination close", "endpoint stop", "interface release" })
        {
            Require(lines.Count(line => line.Contains("Audio " + operation)) == (operation == "endpoint stop" ? 2 : 1), "Missing or repeated " + operation);
        }
    }

    sealed class BlockedOutput(bool fail) : MemoryStream
    {
        internal readonly ManualResetEventSlim Writing = new();
        internal readonly ManualResetEventSlim Resume = new();
        internal readonly IOException Error = new("close before wake");
        internal int Attempts;

        public override void Write(byte[] data, int offset, int count)
        {
            if (count < 5 * 48 * 8)
            {
                base.Write(data, offset, count);
                return;
            }
            Writing.Set();
            Require(Resume.Wait(8000), "Writer timed out.");
            base.Write(data, offset, count);
        }

        protected override void Dispose(bool disposing)
        {
            if (++Attempts == 1 && fail)
            {
                throw Error;
            }
            base.Dispose(disposing);
            Resume.Set();
        }
    }

    static LoopbackAudio OpenVirtualPlayback()
    {
        s_endpoint = new Endpoint(Scenario.Loss, Invalidated);
        s_endpoint.SaveClock = new ReplaySaveClock(s_endpoint.Clock);
        return s_endpoint.Owner = new LoopbackAudio(Selected);
    }

    static void CheckClose(bool fail)
    {
        using var audio = OpenVirtualPlayback();
        var output = new BlockedOutput(fail);
        try
        {
            audio.Start(output, s_endpoint.Clock);
            Require(output.Writing.Wait(3000), "No blocked writer.");
            Require(Task.Run(audio.Dispose).Wait(3000), "Unbounded audio disposal.");
            audio.Dispose();
            Require(output.Attempts == 1 && output.CanWrite == fail && audio.ProducerAbsent != fail,
                "Close attempts, stream state or worker liveness incorrect.");
        }
        finally
        {
            output.Resume.Set();
            Require(audio._worker.Join(3000) && audio.ProducerAbsent, "Writer did not exit.");
            Require(output.CanWrite == fail, "Writer exit changed stream ownership.");
            if (output.CanWrite)
            {
                output.Dispose(); // CaptureSession retains its pipe.
            }
            output.Resume.Dispose();
            output.Writing.Dispose();
        }
        Require(output.Attempts == (fail ? 2 : 1) && !output.CanWrite && audio.Failure == null && s_endpoint.Stops == 1, "Shutdown failed.");
    }

    static void CheckEndpointCleanup(string fault, bool transport)
    {
        using var audio = OpenVirtualPlayback();
        using var output = new ObservedOutput();
        var original = new IOException("transport");
        if (transport)
        {
            output.OnPayload = () => throw original;
        }
        var attempts = new List<int>();
        int released = 0;
        s_endpoint.OnStop = () =>
        {
            attempts.Add(0);
            if (s_endpoint.Stops > 1)
            {
                return 0;
            }
            return fault switch
            {
                "lost" => Invalidated,
                "negative" => unchecked((int)0x80004005),
                "throw" => throw new InvalidComObjectException(),
                _ => 0
            };
        };
        s_onRelease = instance =>
        {
            if (instance != s_endpoint || attempts.Count == 0)
            {
                return;
            }
            if (s_endpoint.Lookups.Count is 3 or 4)
            {
                return; // Missing and incompatible opens.
            }
            attempts[^1]++;
            if (fault == "release" && attempts.Count == 1 && attempts[0] == 1)
            {
                throw new ArgumentException("release");
            }
            released++;
        };
        try
        {
            audio.Start(output, s_endpoint.Clock);
            Require(audio._worker.Join(5000), "Cleanup stalled.");
        }
        finally
        {
            s_onRelease = null;
        }
        Require(audio.Failure == (transport ? original : null), $"Changed capture outcome ({fault}).");
        Require(s_endpoint.Stops == (transport ? 1 : 2) && s_endpoint.Stops == s_endpoint.Starts.Count &&
            attempts.All(count => count == 4) && attempts.Sum() - released == (fault == "release" ? 1 : 0),
            $"Missing cleanup ({fault}).");
        if (!transport)
        {
            CheckTransport(output.ToArray(), 4000);
        }
    }
}
