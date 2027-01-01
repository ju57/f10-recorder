#nullable enable
using System.Diagnostics;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    const string DualPlanRevision = "issue24-dual-minute-offline-v2";
    const string DualFixture = "synthetic-pcm-stereo-440-660-" + GeneratedRevision;
    sealed record DualPlan(string InventoryFile, string InventoryHash, NamedEndpoint Endpoint, PlaybackPlan Schedule)
    {
        public GeneratedSignal[] Signals { get; init; } = [];
    }

    static GeneratedSignal[] OfflineSignals() =>
        s_order.Where(label => label != "H02").Select(ExpectedSignal).ToArray();

    // Not a stereo launch contract. Only the endpoint identity is carried
    // forward. Its current presence and mix still need independent confirmation.
    internal static int DualMinuteCommand(string[] args)
    {
        if (args is ["--playback-dual-minute-plan"])
        {
            Console.WriteLine("Rehearsal only. No stream initialization, desktop acquisition, playback, worker or activation. " +
                "Prepare from a private named inventory, its SHA256, endpoint ID hash, verified engine root and fresh folder. " +
                "Check dual.json SHA256 in fresh scratch. Reads display, host and volume metadata. " +
                "Checks five generated signals in memory, leaving H02 empty. Separately simulates six pairs, " +
                "fresh private guards, T03 freeze and v3 readback. 25 MB per check. " +
                "Media rehearsal additionally takes a reviewed one-second synthetic MP4 and SHA256. " +
                "Generated PCM and video only. 64 MB, three serial children, 30 s encode plus 80 s inspection and cleanup. " +
                "No live command. Prospective batch limits follow.");
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(PlaybackBounds()));
            return 0;
        }
        if (args is ["--playback-dual-minute-prepare", var inventory, var hash, var device, var engine, var target])
        {
            string folder = Path.GetFullPath(target);
            FreshPlaybackFolder(folder);
            var plan = BindDual(Path.GetFullPath(inventory), hash, device, Path.GetFullPath(engine), folder)
                with
            {
                Signals = OfflineSignals()
            };
            string file = Path.Combine(folder, "dual.json");
            Write(file, plan);
            Console.WriteLine("Prepared offline schedule. SHA256 " + HashFile(file));
            return 0;
        }
        if (args is ["--playback-dual-minute-check", var fileName, var sha, var scratch])
        {
            return DualMinute(Path.GetFullPath(fileName), sha, Path.GetFullPath(scratch));
        }
        if (args is ["--playback-dual-minute-media", var path, var digest, var source, var sourceHash, var output])
        {
            return DualMinute(Path.GetFullPath(path), digest, Path.GetFullPath(output), Path.GetFullPath(source), sourceHash);
        }
        return 2;
    }

    static DualPlan BindDual(string source, string hash, string device, string engine, string folder)
    {
        Require(source.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(source) == "named.json", "Expected a private named inventory.");
        using var owner = TrustedStorage.Acquire(Path.GetDirectoryName(source));
        TrustedStorage.ValidateFile(source);
        var named = ReplayCalibrationCatalog.ReadEvidence<NamedPlan>(AdmissionInput(source, hash, 131072));
        Require(named.Revision == "issue22-named-1m-offline-v1" && named.Devices is { Length: > 0 and <= NamedDeviceLimit }
            && named.Devices.All(d => d != null) && named.Devices.Count(d => d.IdHash == device) == 1,
            "Expected one selected playback device.");
        var endpoint = named.Devices.Single(d => d.IdHash == device);
        Require(endpoint is { Eligible: true, Rate: 48000, Channels: 2, Format: "f32le" }
            && !string.IsNullOrWhiteSpace(endpoint.Id) && ReplayReferenceModel.Hash(endpoint.Id) == device,
            "The supplied render identity or reference format is invalid.");
        var key = new ReplayPlaybackKey(1, true, endpoint.Id) { TrackLayout = AudioTrackLayout.Separate };
        var p = CurrentPlaybackPlan(folder, engine, key) with
        {
            Root = Path.Combine(folder, "dual-acquisition")
        };
        CheckPlaybackPlan(p, p, ReplayStorage.ObserveCapacity(folder).AvailableBytes,
            ReplayStorage.ObserveCapacity(Environment.SystemDirectory).AvailableBytes);
        Require(p.Context.Valid && p.Revision == DualPlanRevision && p.Fixture == DualFixture && p.Labels.SequenceEqual(s_order)
            && p.Context.Arguments.Contains("0:a:1") && p.ExactExport.Contains("0:a:1")
            && p.ExactValidation.Contains("0:a:1") && p.Inspection.Contains("0:a:1"),
            "The schedule lost a separate audio map.");
        return new(source, hash, endpoint with
        {
            Scope = p.Context.Scope(p.Exporter, 1),
            FileName = key.FileName
        }, p);
    }

    static int DualMinute(string path, string digest, string scratch, string? source = null, string? sourceHash = null)
    {
        var clock = Stopwatch.StartNew();
        Require(path.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(path) == "dual.json", "Expected the offline dual plan.");
        string folder = Path.GetDirectoryName(path) ?? throw new IOException("Missing plan folder.");
        using var owner = TrustedStorage.Acquire(folder);
        TrustedStorage.ValidateFile(path);
        var plan = ReplayCalibrationCatalog.ReadEvidence<DualPlan>(AdmissionInput(path, digest, 131072));
        var p = plan.Schedule;
        var expected = BindDual(plan.InventoryFile, plan.InventoryHash, plan.Endpoint.IdHash, p.EngineRoot, folder)
            with
        {
            Signals = OfflineSignals()
        };
        Require(ReplayReferenceModel.Hash(plan) == ReplayReferenceModel.Hash(expected) && !p.CaptureAuthorized,
            "Plan, build, engine, storage or capture context changed.");
        CheckRehearsalPath(p with
        {
            Root = folder
        }, scratch);
        CheckRehearsalPath(p with
        {
            Root = Path.GetDirectoryName(plan.InventoryFile)
        }, scratch);
        if (source != null)
        {
            return RehearseMinute(p, digest, source, sourceHash, scratch, plan.Signals.Single(s => s.Case == "T01"));
        }
        FreshPlaybackFolder(scratch);
        var simulated = p with
        {
            Root = Path.Combine(scratch, "controlled"),
            Host = ReplayCalibrationCatalogChecks.ControlledHost
        };
        var host = ReplayCalibrationCatalogChecks.ControlledHostFacts;
        var fixture = ReplayCalibrationCatalogChecks.SeparateFixtureReceipt(scratch, p.Key, p.DisplayOutput);
        void Refuse(Action action)
        {
            try
            {
                action();
            }
            catch (IOException) { return; }
            throw new IOException("Unexpected dual schedule acceptance.");
        }
        void Changed(PlaybackPlan changed) => Refuse(() => CheckPlaybackPlan(changed, p, long.MaxValue, long.MaxValue));
        Changed(p with
        {
            CaptureAuthorized = true
        });
        Changed(p with
        {
            Key = p.Key with
            {
                TrackLayout = AudioTrackLayout.Mixed
            }
        });
        Changed(p with
        {
            Fixture = NamedCalibrationTone.Recipe
        });
        Changed(p with
        {
            Labels = p.Labels[..^1]
        });
        Changed(p with
        {
            Helper = "other"
        });
        Changed(p with
        {
            Inspection = p.Inspection.Where(s => s != "0:a:1").ToArray()
        });
        Refuse(() => CheckPlaybackPlan(p, p, p.Limits.RequiredFree - 1, long.MaxValue));
        Refuse(() => new PlaybackSequence(simulated, host).ImportFirst(SimulatedOutput(fixture, 0, false),
            SimulatedOutput(fixture, 0, true)));
        Refuse(() => new PlaybackSequence(simulated, host).Begin("H02", 0, long.MaxValue, long.MaxValue, 0, 0, 0, 0, 0));
        CheckGeneratedSignals(plan, digest, scratch, Refuse);
        int code = RunPlaybackBatch(simulated, plan, digest, null, clock, fixture, plan.Endpoint);
        if (code != 0)
        {
            return code;
        }
        var output = Path.Combine(simulated.Root, "private-readback");
        var loaded = ReplayCalibrationCatalog.LoadPlaybackFrom(output, p.Key, host.Identity);
        Require(loaded.Model?.Playback?.Key == p.Key && loaded.Model.Scope == plan.Endpoint.Scope
            && ReplayCalibrationCatalog.LoadPlaybackFrom(output, p.Key, p.Host).Model == null
            && ReplayCalibrationCatalog.LoadPlaybackFrom(output, p.Key with
            {
                TrackLayout = AudioTrackLayout.Mixed
            }, host.Identity).Model == null
            && !Path.Exists(p.Root), "Controlled evidence escaped the private two-track rehearsal.");
        CheckDualFreeze(simulated, scratch, p.Host);
        Console.WriteLine("Verified six private pairs, plan controls, restricted training and rejection on the real host. No recording.");
        return 0;
    }

    static void CheckDualFreeze(PlaybackPlan p, string scratch, string realHost)
    {
        string file = Path.Combine(p.Root, ReplayPlaybackTraining.FileName);
        string hash = HashFile(file);
        var frozen = ReplayCalibrationCatalog.ReadEvidence<ReplayReferenceModel>(AdmissionInput(file, hash, 16384));
        var binding = new ReplayPlaybackTraining(p.Root, p.Key, hash, p.DisplayOutput);
        var held = frozen with
        {
            Training = binding
        };
        bool Applies(ReplayReferenceModel m, string path, string host) =>
            ReplayCalibrationCatalog.IsApplicableToDestination(m, path, host);
        string destination = Path.Combine(p.Root, "H02");
        Require(frozen.Training == null && !Applies(frozen, destination, p.Host)
            && Applies(held, destination, p.Host) && !Applies(held, destination, realHost)
            && !Applies(held, Path.Combine(p.Root, "T03"), p.Host)
            && !Applies(held, Path.Combine(scratch, "H02"), p.Host)
            && !Applies(held with
            {
                Training = binding with
                {
                    Key = p.Key with
                    {
                        Endpoint = p.Key.Endpoint + "-other"
                    }
                }
            }, destination, p.Host)
            && !Applies(held with
            {
                Training = binding with
                {
                    Key = p.Key with
                    {
                        TrackLayout = AudioTrackLayout.Mixed
                    }
                }
            }, destination, p.Host),
            "The provisional model escaped its held-out scope.");
        // Change a private copy only. Preserve the original training file.
        string control = Path.Combine(scratch, "changed-freeze");
        FreshPlaybackFolder(control);
        string changed = Path.Combine(control, ReplayPlaybackTraining.FileName);
        File.WriteAllBytes(changed, [.. File.ReadAllBytes(file), (byte)' ']);
        Require(!Applies(held with
        {
            Training = binding with
            {
                Root = control
            }
        }, Path.Combine(control, "H02"), p.Host)
            && HashFile(file) == hash, "Changed training bytes accepted.");
        Write(Path.Combine(scratch, "freeze-check.json"), new
        {
            hash,
            synthetic = true,
            activated = false,
            checkedPaths = s_order.Skip(3).ToArray(),
            alteredCopyRejected = true
        });
    }
}
