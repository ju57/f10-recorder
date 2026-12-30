#nullable enable
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
namespace F10Recorder;

internal static class AudioSaveChecks
{
    sealed class CapacityFiles(ReplayVolumeCapacity capacity) : ReplayFiles
    {
        internal override ReplayVolumeCapacity ObserveCapacity(string directory) => capacity;
    }

    internal static void CheckStorage(string root)
    {
        var profile = Path.Combine(root, "profile");
        var cache = Path.Combine(profile, "buffer");
        var authority = Path.Combine(root, "authority");
        var output = Path.Combine(root, "clips");
        foreach (var path in new[] { root, profile, cache, authority, output })
        {
            TrustedStorage.CreatePrivateDirectory(path);
        }
        var capacity = ReplayStorage.ObserveCapacity(root) with
        {
            AvailableBytes = 120L << 30
        };
        using var scope = new ActiveSaveScope(root, new(0, 0, 0, Guid.Empty),
            BoundedVolume.Plan(capacity), endpoint: "fixture");
        using var watch = new FunctionalWatchdog(TimeSpan.FromSeconds(10), () => TimeSpan.Zero,
            () => throw new IOException("Unexpected offline timeout."));
        scope.Writer.Start(0, watch, () => { });
        try
        {
            scope.Writer.BeforeWrite(scope.Writer.Volume.StopBytes);
            using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(profile, authority),
                new ReplayVolumeReservations(authority), new CapacityFiles(capacity), bounded: scope);
            var settings = scope.Configuration("fixture.exe", "fixture");
            storage.RequireAdmission(cache, output, settings);
            var key = ReplayPlaybackKey.From(settings);
            bool stopped = false;
            void Begin(ReplayPlaybackKey candidate, bool window = true, int minutes = 1) =>
                storage.BeginCapture(null, cache, output, () => stopped = true, replayMinutes: minutes,
                    playback: candidate, window: window);
            void Reject(ReplayPlaybackKey candidate, bool window = true, int minutes = 1)
            {
                try
                {
                    Begin(candidate, window, minutes);
                }
                catch (IOException)
                {
                    return;
                }
                storage.CompleteCapture(true);
                throw new IOException("Unexpected private audio key admitted.");
            }
            Reject(new(1, false, ""));
            Reject(new(1, true, ""));
            Reject(new(1, true, "different"));
            Reject(new(5, true, "fixture"));
            Reject(key, window: false);
            Reject(key with
            {
                TrackLayout = AudioTrackLayout.Separate
            });
            Reject(key with
            {
                Canvas = WindowCanvas.Native900
            });
            Reject(key, minutes: 5);
            Begin(key);
            storage.CompleteCapture(true);
            if (stopped || storage.Hold.Held)
            {
                throw new IOException("Private audio capture guard failed.");
            }
            Console.WriteLine("Passed bounded audio storage admission, BeginCapture and closure without devices.");
        }
        finally
        {
            scope.Writer.Stop();
        }
    }

    static void CheckExportClosure()
    {
        foreach (var uncertainty in new[] { "none", "decoder", "mux", "source" })
        {
            var lifetime = new ReplayExportLifetime();
            var request = new ReplayExportRequest(new("unused", "", 60, 20, 60, "h264_nvenc", ".ts", true, true),
                new(0, 9, 9), [], "unused", "unused", new());
            try
            {
                AudioSave.Observe(lifetime, request, running =>
                {
                    if (uncertainty == "mux")
                    {
                        request.Closure.BeginPacketMux();
                    }
                    if (uncertainty == "source")
                    {
                        request.Closure.SourceOpened();
                    }
                    running(true);
                    if (uncertainty != "decoder")
                    {
                        running(false);
                    }
                    throw new AudioSave.InconclusiveException("No usable marker.");
                });
                throw new IOException("Inconclusive audio result was swallowed.");
            }
            catch (AudioSave.InconclusiveException)
            {
                if (lifetime.Stopped != (uncertainty == "none"))
                {
                    throw new IOException("Unexpected audio reservation state with uncertainty: " + uncertainty);
                }
            }
        }
    }

    static void CheckRetainedInputs()
    {
        var clock = new MediaClock(100, 10, 0, 1);
        JsonElement Parse(string json) => JsonSerializer.Deserialize<JsonElement>(json);
        JsonElement Read(string name) => name switch
        {
            "audio.json" => Parse("""{"QpcEpoch":100,"QpcFrequency":10,"BridgeUncertaintyTicks":1,"cutoff":230}"""),
            "admission.json" => Parse("""{"ReplayRequestedQpc":240}"""),
            _ => throw new IOException("Unexpected retained metadata.")
        };
        var current = Parse("""{"workerSaveSubmitted":false,"audioCutoffQpc":220}""");
        var prior = Parse("""{"workerSaveSubmitted":false}""");
        if (ActiveSave.RetainedInputs(current, clock, Read) != (220L, false)
            || ActiveSave.RetainedInputs(prior, clock, Read) != (230L, false)
            || ActiveSave.RetainedInputs(Parse("{}"), clock, Read) != (240L, true))
        {
            throw new IOException("Wrong audio cutoff or transport source.");
        }
        try
        {
            ActiveSave.RetainedInputs(prior, new MediaClock(101, 10, 0, 1), Read);
            throw new InvalidOperationException("Accepted a cutoff from another acquisition.");
        }
        catch (IOException)
        {
            // A successful older export must match the retained worker clock.
        }
    }

    internal static void Run()
    {
        CheckRetainedInputs();
        CheckExportClosure();
        var interval = AudioSave.Interior(226500);
        if (interval.Start != 211d / 60 || interval.End != 751d / 60 || interval.Seconds != 9)
        {
            throw new IOException("Interior save did not preserve the acquisition phase or complete priming chunk.");
        }
        using var release = new ManualResetEventSlim();
        var thread = new Thread(() => release.Wait(5000));
        var render = new RenderLifetime();
        render.Track(thread);
        if (render.Closed)
        {
            throw new IOException("Render startup treated as completed.");
        }
        thread.Start();
        try
        {
            if (render.Closed)
            {
                throw new IOException("Unjoined render startup permitted reservation release.");
            }
        }
        finally
        {
            release.Set();
            thread.Join();
        }
        if (!render.Closed)
        {
            throw new IOException("Missing positive render closure.");
        }
        var quiet = new PlaybackReadiness(true, 5, true, false, .4f, 0, 0);
        if (!quiet.Ready || (quiet with
        {
            Local = false
        }).Ready || (quiet with
        {
            Idle = null
        }).Ready
            || (quiet with
            {
                Idle = 4
            }).Ready || (quiet with
            {
                Connected = false
            }).Ready
            || (quiet with
            {
                Muted = true
            }).Ready || (quiet with
            {
                Volume = 0
            }).Ready
            || (quiet with
            {
                Peak = float.NaN
            }).Ready || (quiet with
            {
                Peak = .01f
            }).Ready
            || (quiet with
            {
                Active = 1
            }).Ready)
        {
            throw new IOException("Unverified or busy playback host accepted.");
        }
        const int seconds = 9;
        var pcm = new float[seconds * 8000 * 2];
        for (int i = 0; i < pcm.Length / 2; i++)
        {
            pcm[2 * i] = pcm[2 * i + 1] = CalibrationSourceReference.Signal(i * 6);
        }
        var paints = Enumerable.Range(0, seconds * 60)
            .Select(i => new AudioSave.Paint(i, i / 60d, i / 60d + .003)).ToArray();
        var clock = Enumerable.Range(0, seconds * 100 + 1)
            .Select(i => new AudioSave.Position(i / 100d, i / 100d)).ToArray();
        var markers = AudioSave.Measure(pcm, seconds, clock, paints, .0001);
        if (markers.Length != 3 || markers.Any(m => m.BoundSeconds >= .05))
        {
            throw new IOException("Expected three complete synchronized coded markers.");
        }
        void Reject(float[] data, string reason)
        {
            try
            {
                AudioSave.Measure(data, seconds, clock, paints, .0001);
                throw new InvalidOperationException("Accepted " + reason);
            }
            catch (IOException)
            {
            }
        }
        Reject([], "missing audio");
        Reject(new float[pcm.Length], "silent audio");
        var dropout = pcm.ToArray();
        Array.Clear(dropout, 8000, 1600);
        Reject(dropout, "100 ms dropout outside the first complete marker");
        var oneChannel = pcm.ToArray();
        for (int i = 8001; i < 9600; i += 2)
        {
            oneChannel[i] = 0;
        }
        Reject(oneChannel, "single-channel dropout");
        var delayed = new float[pcm.Length];
        Array.Copy(pcm, 0, delayed, 640, pcm.Length - 640);
        Reject(delayed, "40 ms A/V shift exceeding the bound with uncertainty");
        clock[300] = clock[290];
        try
        {
            AudioSave.Measure(pcm, seconds, clock, paints, .0001);
            throw new InvalidOperationException("Accepted a reset render clock.");
        }
        catch (AudioSave.InconclusiveException)
        {
        }
        Console.WriteLine("Passed coded stereo, missing audio, dropout, A/V offset and uncertain clock controls.");
    }
}

internal sealed partial class ActiveSave
{
    internal static void CheckAudioRoundTrip(string root)
    {
        string source = Path.Combine(root, "audio-source");
        string destination = Path.Combine(root, "audio-retained");
        TrustedStorage.CreatePrivateDirectory(source);
        TrustedStorage.CreatePrivateDirectory(destination);
        var witness = new AcquisitionWitness();
        for (int i = 0; i <= 11; i++)
        {
            witness.Record(i, [(byte)i], i);
            witness.Complete(i);
        }
        witness.BeforeSave();
        const long CutoffQpc = 12_345_678_901;
        var volume = BoundedVolume.Plan(ReplayStorage.ObserveCapacity(source));
        var scenario = new ActiveSave(source, volume, Stopwatch.StartNew(), true) { _audioCutoffQpc = CutoffQpc };
        scenario.WriteAudioSegments(witness, () => { });
        scenario.WriteCheckpoint(Manifest, "audio-save", "passed", failure: null, released: true,
            launch: (true, false, 1), turn: null, controllerStartedUtcTicks: 0);

        // Stub the external observations, then inventory what the writer actually produced.
        File.WriteAllText(Path.Combine(source, "worker.log"),
            "Media clock: QPC=100; frequency=10000000; UTC microseconds=1; bridge bracket ticks=1");
        File.WriteAllText(Path.Combine(source, "paint.csv"), "");
        File.WriteAllText(Path.Combine(source, "source-render-clock.csv"), "");
        var files = Directory.GetFiles(source).Select(path => new Evidence(path, new FileInfo(path).Length,
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))).ToArray();
        var prepared = PrepareRetained(source, destination, files, () => { });
        if (prepared.CutoffQpc != CutoffQpc)
        {
            throw new IOException("Retained audio cutoff changed before export.");
        }
        for (int i = 1; i <= 11; i++)
        {
            if (!File.ReadAllBytes(AudioSave.ExportSource(destination, i)).AsSpan().SequenceEqual([(byte)i]))
            {
                throw new IOException($"Retained audio segment {i} changed before export.");
            }
        }
        Console.WriteLine("Passed retained audio cutoff and eleven ordered segment checks.");
    }
}
