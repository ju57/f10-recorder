#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationCatalogChecks
{
    static void CheckSeparateAdmission(string root, string input, string digest, ReplayPlaybackKey key,
        ReplayPlaybackReceipt mixed, ReplayCalibrationRun.SeparateReport report, Action<string, bool> check,
        Action<string, Action> reject)
    {
        string assembled = Path.Combine(root, "dual-private");
        void Assemble() => ReplayCalibrationRun.WritePlaybackEvidence(input, digest, assembled,
            ControlledHost, AudioTrackLayout.Separate);
        Assemble();
        reject("dual-assembly-no-overwrite", Assemble);
        var original = File.ReadAllBytes(Path.Combine(assembled, key.FileName));
        var valid = ReplayCalibrationCatalog.ReadEvidence<ReplayPlaybackReceipt>(original);
        var evidence = valid.Separate;
        var proofs = evidence.Proofs;
        var accepted = ReplayCalibrationCatalog.LoadPlaybackFrom(assembled, key, ControlledHost);
        check("dual-duration-bound", accepted.Model?.Playback?.Key == key && Applicable(accepted.Model, root)
            && accepted.Model.ReplayMinutes == key.Minutes && valid.Measurement.ReceiptHash == report.MeasurementHash);
        if (key.Minutes != 5)
        {
            return;
        }
        // Keep the assembled receipt and its readback report untouched.
        string directory = Path.Combine(root, "dual-mutations");
        TrustedStorage.CreatePrivateDirectory(directory);
        string file = Path.Combine(directory, key.FileName);
        File.WriteAllBytes(file, original);
        ReplayCalibrationAvailability Read(ReplayPlaybackKey requested) =>
            ReplayCalibrationCatalog.LoadPlaybackFrom(directory, requested, ControlledHost);
        var loaded = Read(key);
        var model = loaded.Model ?? throw new IOException(loaded.Reason);
        check("dual-private-readback", model.Playback?.Key == key && Applicable(model, root)
            && valid.Revision == ReplayCalibrationCatalog.SeparatePlaybackRevision && evidence.InputHash == digest
            && valid.Measurement.ReceiptHash == report.MeasurementHash && model.Scope != mixed.Measurement.Model.Scope
            && valid.Measurement.RecipeHash != mixed.Measurement.RecipeHash
            && original.Length <= ReplayCalibrationCatalog.MaximumBytes);
        check("dual-host-mismatch", ReplayCalibrationCatalog.LoadPlaybackFrom(directory, key, Hash("wrong")).Model == null);
        check("dual-model-tamper", !Applicable(model with
        {
            Volume = @"\\?\Volume{00000000-0000-0000-0000-000000000000}\"
        }, root));
        // Use the unchanged model on a second real volume when available.
        // ObserveCapacity reads metadata only. Never write into the system directory.
        string system = Environment.SystemDirectory;
        if (ReplayStorage.ObserveCapacity(system).Volume != model.Volume)
        {
            check("dual-other-destination-volume", !Applicable(model, system) && Applicable(model, root));
        }
        check("dual-no-default-endpoint", Read(key with
        {
            Endpoint = ""
        }).Model == null);
        // Reseal every changed envelope. Prove the loader validates operands
        // even when syntactically valid evidence bypasses the assembler.
        void Refuse(string name, ReplayPlaybackReceipt changed, ReplayPlaybackKey? target = null)
        {
            var requested = target ?? key;
            var sealedReceipt = changed with
            {
                ReceiptHash = ReplayReferenceModel.Hash(changed with
                {
                    ReceiptHash = null
                })
            };
            File.WriteAllBytes(Path.Combine(directory, requested.FileName), JsonSerializer.SerializeToUtf8Bytes(sealedReceipt));
            check("dual-loader-" + name, Read(requested).Model == null);
        }
        Refuse("mixed-key", valid, key with
        {
            TrackLayout = AudioTrackLayout.Mixed
        });
        Refuse("different-endpoint", valid, key with
        {
            Endpoint = key.Endpoint.ToLowerInvariant()
        });
        Refuse("different-duration", valid, key with
        {
            Minutes = 1
        });
        Refuse("changed-display", valid with
        {
            DisplayOutput = 1
        });
        Refuse("mixed-measurement", valid with
        {
            Measurement = mixed.Measurement
        });
        Refuse("old-envelope", valid with
        {
            Revision = ReplayCalibrationCatalog.PlaybackRevision
        });
        Refuse("old-separate", valid with
        {
            Revision = "reference-playback-separate-v2"
        });
        Refuse("wrong-recipe", valid with
        {
            Measurement = Reseal(valid.Measurement with
            {
                RecipeHash = mixed.Measurement.RecipeHash
            })
        });
        static ReplayCalibrationReceipt Reseal(ReplayCalibrationReceipt receipt) =>
            receipt with
            {
                ReceiptHash = ReplayReferenceModel.Hash(receipt with
                {
                    ReceiptHash = null
                })
            };
        var sources = valid.Measurement.Sources.ToArray();
        var normal = sources[0].NormalValidation;
        sources[0] = sources[0] with
        {
            NormalValidation = normal with
            {
                AudioPackets = normal.AudioPackets / 2
            }
        };
        Refuse("single-lane-packet-count", valid with
        {
            Measurement = Reseal(valid.Measurement with
            {
                Sources = sources
            })
        });
        Refuse("missing-evidence", valid with
        {
            Separate = null
        });
        Refuse("missing-proof", valid with
        {
            Separate = evidence with
            {
                Proofs = proofs[..^1]
            }
        });
        Refuse("missing-hash", valid with
        {
            Separate = evidence with
            {
                InputHash = null
            }
        });
        Refuse("altered-freeze", valid with
        {
            Separate = evidence with
            {
                FrozenHash = Hash("new")
            }
        });
        Refuse("mixed-inventory", valid with
        {
            Inventories = mixed.Inventories
        });
        void Alter(string name, SeparateProof changed)
        {
            var altered = proofs.ToArray();
            altered[^1] = changed with
            {
                Digest = ReplayReferenceModel.Hash(changed with
                {
                    Digest = null
                })
            };
            Refuse(name, valid with
            {
                Separate = evidence with
                {
                    Proofs = altered
                }
            });
        }
        var last = proofs[^1];
        Alter("swapped-proof", proofs[0]);
        Alter("wrong-logical-end", last with
        {
            Microphone = last.Microphone with
            {
                Samples = last.System.Samples - 1
            }
        });
        Alter("swapped-tracks", last with
        {
            System = last.Microphone,
            Microphone = last.System
        });
        Alter("wrong-channel", last with
        {
            System = last.System with
            {
                Right = last.System.Left
            }
        });
        var mic = last.Microphone;
        Alter("missing-signal", last with
        {
            Microphone = mic with
            {
                Right = mic.Right with
                {
                    Hz997 = new(0, 0)
                }
            }
        });
        Alter("missing-component", last with
        {
            Microphone = mic with
            {
                Left = mic.Left with
                {
                    Hz660 = new(null, 0)
                }
            }
        });
        Alter("system-in-mic", last with
        {
            Microphone = mic with
            {
                Left = mic.Left with
                {
                    Hz440 = new(.01, 0)
                }
            }
        });
        Alter("mic-in-system", last with
        {
            System = last.System with
            {
                Right = last.System.Right with
                {
                    Hz997 = new(0, .01)
                }
            }
        });
        Alter("probe-reuse", last with
        {
            ProbeReceiptHash = proofs[0].ProbeReceiptHash
        });
        Alter("wrong-decode", last with
        {
            DecodeHash = proofs[0].DecodeHash
        });
        File.WriteAllText(file, "{}");
        check("dual-malformed", Read(key).Model == null && !Applicable(model, root));
        File.WriteAllBytes(file, original);
        CheckSeparateGuard(root, key, mixed, loaded, Read, file, original, check, reject);
        File.WriteAllText(Path.Combine(directory, ReplayCalibrationCatalog.PrivateFiveMinuteFile), "{}");
        check("dual-private-conflict", Read(key).Model == null && !Applicable(model, root));
    }

    static void CheckSeparateGuard(string root, ReplayPlaybackKey key, ReplayPlaybackReceipt mixed,
        ReplayCalibrationAvailability loaded, Func<ReplayPlaybackKey, ReplayCalibrationAvailability> read,
        string file, byte[] original, Action<string, bool> check, Action<string, Action> reject)
    {
        var settings = new Settings
        {
            SystemAudio = true,
            AudioTracks = "separate",
            PlaybackEndpointId = key.Endpoint,
            ReplayMinutes = key.Minutes
        };
        string profile = Path.Combine(root, "dual-profile"), authority = Path.Combine(root, "dual-authority");
        Directory.CreateDirectory(profile);
        string input = Path.Combine(profile, "000.ts");
        File.WriteAllBytes(input, [0]);
        var model = loaded.Model ?? throw new IOException(loaded.Reason);
        var selection = new ReplayOutputSelection(Hash("fixture"), ReplayReferenceModel.ExporterIdentity, root, 1, true,
            [new(input, 0, 1, ReplayStorage.Observe(input))]);
        ReplayOutputEvidenceKind Demand() => loaded.Estimate(selection, model.Scope, profile, ControlledHost).Kind;
        using var guard = new ReplayStorageCoordinator(new(profile, authority), new(authority),
            applicable: Applicable, playbackCatalog: read);
        guard.RequireAdmission(profile, root, settings);
        guard.RequireResume(profile, root, key);
        check("dual-preflight-resume-switch", guard.RequirePlaybackModel(mixed.Context, settings, false).Revision == model.Revision
            && Demand() == ReplayOutputEvidenceKind.CalibratedEstimate);
        reject("dual-window-blocked", () => guard.RequireResume(profile, root, key, window: true));
        int stops = 0;
        void Begin(string scope, bool resume, string? revision = null) => guard.BeginCapture(scope, profile, root,
            () => Interlocked.Increment(ref stops), explicitResume: resume, replayMinutes: key.Minutes,
            playback: key, expectedRevision: revision ?? model.Revision);
        reject("dual-mixed-scope-before-launch", () => Begin(mixed.Measurement.Model.Scope, false));
        check("dual-mismatch-durable", guard.Stopped && guard.Hold.Durable && guard.Hold.Held && !guard.CapturePending && stops == 1);
        guard.RequireResume(profile, root, key);
        Begin(model.Scope, true);
        check("dual-guard-armed", guard.CapturePending && !guard.Stopped);
        // Whitespace leaves the measurement valid but changes the bound file hash.
        string replacement = file + ".replacement";
        File.WriteAllBytes(replacement, [.. original, (byte)' ']);
        File.Replace(replacement, file, null);
        var fresh = read(key).Model ?? throw new IOException("Missing replacement model.");
        check("dual-replacement-valid", fresh.Scope == model.Scope && fresh.Revision != model.Revision && Applicable(fresh, root));
        var wait = Stopwatch.StartNew();
        while (!guard.Stopped && wait.Elapsed.TotalSeconds < 5)
        {
            guard.Poll();
            Thread.Sleep(5);
        }
        check("dual-replacement-stop", guard.Stopped && guard.Hold.Durable && guard.Hold.Held && stops == 2);
        check("dual-queued-estimate-withdrawn", Demand() == ReplayOutputEvidenceKind.Unmeasured);
        guard.CompleteCapture(true);
        reject("dual-no-automatic-retry", () => Begin(fresh.Scope, false, fresh.Revision));
    }
}
