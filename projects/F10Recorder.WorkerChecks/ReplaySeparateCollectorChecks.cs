#nullable enable
using System.Text.Json;
using Collector = F10Recorder.ReplayCalibrationRun;

namespace F10Recorder;

internal static partial class ReplayCalibrationCatalogChecks
{
    static ChannelProof Channel(int hz)
    {
        MarkerProjection Marker(int frequency) => new(hz == frequency ? Math.Sqrt(.005) : 0, 0);
        return new(hz, -20, -20, Marker(440), Marker(660), Marker(997));
    }
    static SeparateProof Seal(SeparateProof proof) =>
        proof with
        {
            Digest = ReplayReferenceModel.Hash(proof with
            {
                Digest = null
            })
        };

    // Controlled metadata exercises pairing, the training freeze and review.
    // Real generated media separately exercises the decoder and signal checks.
    static Collector.PlaybackEvidence SeparateFixtureEvidence(ReplayPlaybackReceipt named)
    {
        var key = new ReplayPlaybackKey(named.Measurement.Model.ReplayMinutes, true, named.Context.Endpoint)
        {
            TrackLayout = AudioTrackLayout.Separate
        };
        var context = CaptureSession.ReferenceRecipe(key, named.DisplayOutput);
        string scope = context.Scope(ReplayReferenceModel.ExporterIdentity, key.Minutes);
        byte[] probe = """{"streams":[{"index":0,"codec_type":"video","codec_name":"h264"},{"index":1,"codec_type":"audio","codec_name":"aac"},{"index":2,"codec_type":"audio","codec_name":"aac"}]}"""u8.ToArray();
        Collector.PlaybackOutput Adapt(ReplayCalibrationSourceReceipt source)
        {
            var sample = source with
            {
                Scope = scope,
                AcquisitionIdentity = ReplayReferenceModel.Hash(new
                {
                    Scope = scope,
                    capture = source.Capture.EvidenceHash,
                    source = source.Source.EvidenceHash
                }),
                AudioRmsDb = -20,
                NormalValidation = source.NormalValidation with
                {
                    AudioPackets = source.NormalValidation.AudioPackets * 2
                }
            };
            long length = (long)Math.Round(sample.ExportSeconds * 48000);
            var proof = new SeparateProof(ReplayCalibrationCatalog.SeparateRevision, sample.QualificationOutput,
                ReplayCalibrationCatalog.ByteHash(probe), Hash("probe-" + sample.SampleHash), sample.Decode.EvidenceHash,
                Hash("log-" + sample.SampleHash), Hash("args-" + sample.SampleHash),
                new(1, length, Channel(440), Channel(660)), new(2, length, Channel(997), Channel(997)), null);
            return Collector.PlaybackOutput.Bind(sample, probe, Seal(proof));
        }
        var packet = named.Measurement.Sources.Select(Adapt).ToArray();
        var exact = named.Measurement.LegacyOutputs.Select(Adapt).ToArray();
        var batch = new Collector.PlaybackBatch(key, named.DisplayOutput, context, ControlledHostFacts);
        for (int i = 0; i < 3; i++)
        {
            batch.AddPair(packet[i], exact[i]);
        }
        return new Collector.PlaybackEvidence(key, named.DisplayOutput, context, ControlledHostFacts,
            batch.Frozen, packet, exact, 100, Hash("observer"), Hash("admission"));
    }

    internal static ReplayPlaybackReceipt SeparateFixtureReceipt(string directory, ReplayPlaybackKey key, int display)
    {
        var mixed = PlaybackFixture(directory, key with
        {
            TrackLayout = AudioTrackLayout.Mixed
        }, display);
        var data = SeparateFixtureEvidence(mixed);
        var batch = new Collector.PlaybackBatch(key, display, data.Context, ControlledHostFacts);
        for (int i = 0; i < data.Packet.Length; i++)
        {
            batch.AddPair(data.Packet[i], data.Exact[i]);
        }
        return batch.CompleteSeparate(data.MaximumGap, data.ObservationHash, data.AdmissionHash, ReplayReferenceModel.Hash(data));
    }

    static void CheckSeparateBatch(string root, ReplayPlaybackReceipt named, Action<string, bool> check,
        Action<string, Action> reject)
    {
        var data = SeparateFixtureEvidence(named);
        var (key, packet, exact) = (data.Key, data.Packet, data.Exact);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(data);
        string digest = ReplayCalibrationCatalog.ByteHash(bytes);
        string input = Path.Combine(root, "controlled-dual-batch.json"), output = Path.Combine(root, "controlled-dual-review");
        File.WriteAllBytes(input, bytes);
        Collector.WriteSeparateReview(input, digest, output, ControlledHost);
        var report = JsonSerializer.Deserialize<Collector.SeparateReport>(File.ReadAllBytes(Path.Combine(output, "review.json")))
            ?? throw new IOException("Missing separate review.");
        check("separate-review-only", !report.Activated && report.InputHash == digest &&
            report.FrozenRevision == data.Frozen.Revision && report.Revision == ReplayCalibrationCatalog.SeparateRevision &&
            report.PacketProofs.SequenceEqual(packet.Select(p => p.Separate.Digest)) &&
            report.ExactProofs.SequenceEqual(exact.Select(p => p.Separate.Digest)) &&
            Directory.GetFiles(output).Length == 1);
        CheckSeparateAdmission(root, input, digest, key, named, report, check, reject);
        if (key.Minutes != 5)
        {
            return;
        }
        reject("separate-no-overwrite", () => Collector.WriteSeparateReview(input, digest, output, ControlledHost));
        reject("separate-no-v1", () => Collector.AssemblePlayback(bytes, digest, ControlledHost));
        reject("separate-host", () => Collector.ReviewSeparateEvidence(bytes, digest, Hash("wrong-host")));
        reject("separate-changed-batch", () => Collector.ReviewSeparateEvidence(bytes, Hash("other"), ControlledHost));
        void Reject(string name, Collector.PlaybackEvidence changed)
        {
            byte[] updated = JsonSerializer.SerializeToUtf8Bytes(changed);
            reject("separate-" + name, () => Collector.ReviewSeparateEvidence(updated,
                ReplayCalibrationCatalog.ByteHash(updated), ControlledHost));
        }
        Reject("wrong-layout", data with
        {
            Key = key with
            {
                TrackLayout = AudioTrackLayout.Mixed
            }
        });
        Reject("missing-output", data with
        {
            Exact = exact[..^1]
        });
        Reject("changed-freeze", data with
        {
            Frozen = data.Frozen with
            {
                FinalResidual = 0
            }
        });
        var last = exact[^1];
        var proof = last.Separate;
        var mic = proof.Microphone;
        void Replace(string name, Collector.PlaybackOutput item) => Reject(name, data with
        {
            Exact = [.. exact[..^1], item]
        });
        void Alter(string name, SeparateProof changed) => Replace(name, last with
        {
            Separate = Seal(changed)
        });
        Replace("missing-proof", last with
        {
            Separate = null
        });
        Replace("cross-export", last with
        {
            Separate = packet[^1].Separate
        });
        Replace("stale-digest", last with
        {
            Separate = proof with
            {
                LogHash = Hash("new")
            }
        });
        Replace("wrong-inventory", Collector.PlaybackOutput.Bind(last.Sample, StreamReport(true), proof));
        Alter("wrong-decode", proof with
        {
            DecodeHash = packet[^1].Separate.DecodeHash
        });
        Alter("reused-probe", proof with
        {
            ProbeReceiptHash = packet[0].Separate.ProbeReceiptHash
        });
        Alter("reused-arguments", proof with
        {
            ArgumentsHash = packet[0].Separate.ArgumentsHash
        });
        Alter("swapped", proof with
        {
            System = mic,
            Microphone = proof.System
        });
        Alter("wrong-right", proof with
        {
            Microphone = mic with
            {
                Right = Channel(660)
            }
        });
        Alter("missing-tone", proof with
        {
            Microphone = mic with
            {
                Left = mic.Left with
                {
                    Hz997 = new(0, 0)
                }
            }
        });
        var incomplete = JsonSerializer.SerializeToElement(new
        {
            mic.Right.Hz,
            mic.Right.FullRmsDb,
            mic.Right.WindowRmsDb,
            mic.Right.Hz660,
            mic.Right.Hz997
        });
        Alter("missing-leakage", proof with
        {
            Microphone = mic with
            {
                Right = incomplete.Deserialize<ChannelProof>() ?? throw new IOException("Invalid channel fixture.")
            }
        });
        Alter("old-reference", proof with
        {
            Revision = "offline-separate-440-660-997-v2"
        });
        Alter("short", proof with
        {
            Microphone = mic with
            {
                Samples = mic.Samples - 1
            }
        });
        Alter("unequal-ends", proof with
        {
            Microphone = mic with
            {
                Samples = mic.Samples + 1
            }
        });
        Alter("changed-level", proof with
        {
            System = proof.System with
            {
                Left = proof.System.Left with
                {
                    FullRmsDb = -10
                }
            }
        });
    }
}
