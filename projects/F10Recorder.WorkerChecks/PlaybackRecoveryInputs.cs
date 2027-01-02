using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Monitor = F10Recorder.PlaybackRecoveryMonitor;
using Panel = F10Recorder.PlaybackRecoveryMonitor.Panel;

namespace F10Recorder;

// Compare actual status-card text pixels, independently of worker flags.
// Reference pairs are supplied for each supported layout and counter width.
// Ignore only the changing seconds digits and the separate animated switch.
internal sealed class PlaybackRecoveryPanel
{
    readonly List<(int Width, int Height, byte[] Clear, byte[] Warning)> _references = [];

    static byte[] Text(Bitmap image)
    {
        if (image.Width is < 640 or > 1200 || image.Height is < 70 or > 180)
        {
            throw new InvalidDataException("Unsupported card size");
        }
        int width = image.Width - 120;
        var area = new Rectangle(12, 12, width, image.Height - 24);
        var data = image.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var bytes = new byte[width * area.Height * 3];
            for (int y = 0; y < area.Height; y++)
            {
                int offset = y * width * 3;
                Marshal.Copy(data.Scan0 + y * data.Stride, bytes, offset, width * 3);
                if (y + area.Y is >= 42 and < 59)
                {
                    Array.Clear(bytes, offset + (54 - area.X) * 3, 16 * 3);
                }
            }
            return bytes;
        }
        finally { image.UnlockBits(data); }
    }

    internal void Add(Bitmap clear, Bitmap warning)
    {
        if (clear.Size != warning.Size)
        {
            throw new InvalidDataException("Mismatched panel geometry");
        }
        var a = Text(clear);
        var b = Text(warning);
        if (a.Zip(b).Count(p => p.First != p.Second) < 300)
        {
            throw new InvalidDataException("Indistinguishable warning");
        }
        _references.Add((clear.Width, clear.Height, a, b));
    }

    internal Panel Classify(Bitmap image)
    {
        if (image == null || !_references.Any(r => r.Width == image.Width && r.Height == image.Height))
        {
            return Panel.Unknown;
        }
        var pixels = Text(image);
        bool clear = false, warning = false;
        foreach (var r in _references.Where(r => r.Width == image.Width && r.Height == image.Height))
        {
            clear |= pixels.AsSpan().SequenceEqual(r.Clear);
            warning |= pixels.AsSpan().SequenceEqual(r.Warning);
        }
        if (clear == warning)
        {
            return Panel.Unknown;
        }
        return clear ? Panel.Clear : Panel.Unavailable;
    }
}

internal sealed class PlaybackRecoveryInputs
{
    internal readonly record struct Mix(string Id, bool Present, bool Compatible);
    internal readonly record struct Card(long Timestamp, bool FullyVisible, Bitmap Image);
    readonly CaptureSession _source;
    readonly PlaybackRecoverySegments _history;
    readonly string _endpoint;
    readonly string _revision;
    readonly Guid _session;
    readonly long _epoch;
    long _started, _finished;

    // Called in StartingForChecks, before replay registration. This never
    // starts acquisition, grants admission or removes the preflight veto.
    internal PlaybackRecoveryInputs(CaptureSession source, string endpoint, string digest, string revision)
    {
        string name = Path.GetFileName(source.DirectoryPath);
        if (!name.StartsWith("session-", StringComparison.Ordinal) || !Guid.TryParseExact(name.AsSpan(8), "N", out _session)
            || source.ProcessId != 0 || !source.CaptureProducerAbsent || source.AcquisitionClock == null
            || source.AcquisitionClock.QpcFrequency != Stopwatch.Frequency || string.IsNullOrWhiteSpace(endpoint)
            || source.PlaybackKey != new ReplayPlaybackKey(1, true, endpoint)
            || source.ReferenceContext is not { Valid: true } recipe || recipe.Endpoint != endpoint
            || string.IsNullOrWhiteSpace(revision) || source.OutputCalibration?.Revision != revision
            || source.OutputCalibration.Playback?.FileHash != digest || source.OutputCalibration.Scope != source.ReferenceScope)
        {
            throw new InvalidDataException("Invalid recovery capture binding");
        }
        this._source = source;
        this._endpoint = endpoint;
        this._revision = revision;
        _epoch = source.AcquisitionClock.QpcEpoch;
        _history = new(source.DirectoryPath, ((IReplaySessionSource)source).ReplayInfo.ExcludeInitialSegment);
        source.RetainEvidence = true;
    }

    internal static WorkerStatus Status(string profile, CancellationToken token)
    {
        // A monitor must not steal the Settings process's UI attachment.
        var reply = WorkerProtocol.CallAsync(profile, new WorkerRequest { AttachUi = false, AfterEvent = 0 }, token)
            .GetAwaiter().GetResult();
        if (reply.Error != null || reply.Status?.Metrics == null)
        {
            throw new IOException(reply.Error ?? "Missing worker status");
        }
        return reply.Status;
    }

    // Metadata only. Never open a default device or start a loopback stream.
    static Mix Selected(string id)
    {
        using var audio = new LoopbackAudio(id);
        if (audio.Incompatible)
        {
            throw new InvalidDataException("Incompatible selected device");
        }
        return new(audio.EndpointId, !audio.Unavailable, !audio.Unavailable && audio.MatchesStream(48000, 2, 8, "f32le"));
    }

    internal object CheckVeto(WorkerStatus status)
    {
        var mix = Selected(_endpoint);
        if (mix.Id != _endpoint || !mix.Present || !mix.Compatible || status.Config.PlaybackEndpointId != _endpoint
            || status.Ready || status.Metrics.CaptureProcessId != 0 || !_source.CaptureProducerAbsent
            || !_source.RetainEvidence || _epoch <= 0 || _session == Guid.Empty)
        {
            throw new InvalidDataException("Recovery preflight failed");
        }
        return new { session = _session, epoch = _epoch, storageRevision = _revision, mix.Present, mix.Compatible, status.Instance, status.Revision,
            status.Metrics.WorkerProcessId, status.Metrics.CaptureProcessId, RetainEvidence = _source.RetainEvidence };
    }

    internal static Monitor.Witness ReadWitness(PlaybackRecoveryPanel panel, Card frame, Mix mix, bool moving)
    {
        var visible = frame.FullyVisible ? panel.Classify(frame.Image) : Panel.Unknown;
        return new(frame.Timestamp, mix.Id, mix.Present, mix.Compatible, visible, moving && mix.Present && mix.Compatible);
    }

    // Only the owner of the joined, one-shot worker can supply these inputs.
    // The card provider must return a fresh, independently observed region.
    internal void Observe(string profile, WorkerStatus ready, long readyAt, Func<CancellationToken, string> safety,
        PlaybackRecoveryPanel panel, Func<WorkerStatus, CancellationToken, Card> card, PlaybackRecoveryStimulus stimulus,
        Action<object> record, CancellationToken stop)
    {
        if (readyAt <= _epoch || Interlocked.CompareExchange(ref _started, readyAt, 0) != 0)
        {
            throw new InvalidOperationException("Invalid or repeated observation");
        }
        var binding = new PlaybackRecoveryController.Binding(_endpoint, ready.Instance, ready.Metrics.WorkerProcessId,
            _source.ProcessId, _session, _epoch, _revision);
        Monitor.Witness Read(WorkerStatus status, CancellationToken token)
        {
            var mix = Selected(_endpoint);
            var segments = ((IReplaySessionSource)_source).ReadSegments();
            bool moving = _history.Observe(segments, Stopwatch.GetTimestamp(), Stopwatch.Frequency);
            token.ThrowIfCancellationRequested();
            var view = card(status, token);
            using var pixels = view.Image;
            return ReadWitness(panel, view, mix, moving);
        }
        stimulus.RequireReady(_endpoint);
        Monitor.ObserveAdmitted(binding, readyAt, _source, t => Status(profile, t), safety, Read,
            stimulus.Play, stimulus.Show, record, stop);
        stimulus.RequireComplete();
        _finished = Stopwatch.GetTimestamp();
    }

    internal PlaybackRecoverySegments.Closed[] Seal(bool workerJoined)
    {
        if (!workerJoined || !_source.CaptureProducerAbsent || !_source.RetainEvidence || _finished <= _started)
        {
            throw new InvalidDataException("Unconfirmed producer exit");
        }
        return _history.Seal(((IReplaySessionSource)_source).ReadSegments(), workerJoined, _source.CaptureProducerAbsent,
            (_finished - _epoch) / (double)Stopwatch.Frequency, (_started - _epoch) / (double)Stopwatch.Frequency);
    }
}
