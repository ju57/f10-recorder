#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationCatalogChecks
{
    static void CheckBuildProof(ReplayPlaybackReceipt envelope, Action<string, bool> check,
        Action<string, Action> reject)
    {
        var measured = envelope.Measurement;
        var proof = measured.Build ?? throw new IOException("Missing SDK storage identity in the ordinary build.");
        string exporter = measured.ExporterIdentity;
        string[] fields = exporter.Split('/');
        check("both-compiler-identities", proof.Matches(exporter) && proof == ReplayBuildEvidence.Read(
            typeof(CaptureSession).Assembly.Location, typeof(Settings).Assembly.Location, exporter));
        for (int i = 0; i < fields.Length; i++)
        {
            string[] changed = fields.ToArray();
            changed[i] = Hash("different");
            check($"build-proof-binds-exporter-{i}", !proof.Matches(string.Join('/', changed)));
        }
        static ReplayCalibrationReceipt Read(ReplayPlaybackReceipt value) =>
            ReplayCalibrationCatalog.ReadExportBaseline(JsonSerializer.SerializeToUtf8Bytes(value));
        check("offline-original-envelope", Read(envelope).ReceiptHash == measured.ReceiptHash);
        reject("offline-replaced-inventory", () => Read(Rehash(envelope with
        {
            Inventories = envelope.Inventories.Reverse().ToArray()
        }, proof)));
        reject("offline-unknown-policy", () => Read(Rehash(envelope with
        {
            Measurement = measured with
            {
                ExporterIdentity = exporter + "-future"
            }
        }, proof)));
        CheckExportEvidence(measured);
    }

    internal static int BuildProof(string directory, string exporter)
    {
        string windows = Path.Combine(directory, "F10Recorder.Windows.dll");
        string core = Path.Combine(directory, "F10Recorder.Core.dll");
        var proof = ReplayBuildEvidence.Read(windows, core, exporter);
        Require(proof?.Matches(exporter) == true, "Missing or incompatible measured build.");
        var parts = exporter.Split('/');
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Windows = ReplayBuildEvidence.ArchiveName(parts[1]),
            Core = ReplayBuildEvidence.ArchiveName(parts[2])
        }));
        return 0;
    }

    internal static int Rebuild(string action, string root)
    {
        var key = new ReplayPlaybackKey(1, true, "controlled");
        var silent = new ReplayPlaybackKey(1, false, "");
        var separate = key with
        {
            TrackLayout = AudioTrackLayout.Separate
        };
        string dual = Path.Combine(root, "dual");
        string file = Path.Combine(root, key.FileName);
        if (action is "issue" or "historical")
        {
            Require(!Directory.Exists(root), "Use a fresh fixture directory.");
            TrustedStorage.CreatePrivateDirectory(root);
            var fixture = PlaybackFixture(root, key);
            if (action == "historical")
            {
                fixture = Rehash(fixture, null);
            }
            else
            {
                WriteWindowFixture(root, key, fixture.Measurement);
                var legacy = Path.Combine(root, "legacy");
                TrustedStorage.CreatePrivateDirectory(legacy);
                Write(legacy, fixture.Measurement);
                CheckExportEvidence(fixture.Measurement);
                var video = PlaybackFixture(root, silent);
                File.WriteAllBytes(Path.Combine(root, silent.FileName), JsonSerializer.SerializeToUtf8Bytes(video));
                var data = JsonSerializer.SerializeToUtf8Bytes(SeparateFixtureEvidence(fixture));
                string input = Path.Combine(root, "dual-input.json");
                File.WriteAllBytes(input, data);
                ReplayCalibrationRun.WritePlaybackEvidence(input, ReplayCalibrationCatalog.ByteHash(data), dual,
                    ControlledHost, AudioTrackLayout.Separate);
            }
            File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(fixture));
            return 0;
        }
        byte[] bytes = File.ReadAllBytes(file);
        var original = ReplayCalibrationCatalog.ReadEvidence<ReplayPlaybackReceipt>(bytes);
        Require(original.Measurement.ExporterIdentity != ReplayReferenceModel.ExporterIdentity, "Need distinct builds.");
        var result = ReplayCalibrationCatalog.LoadPlaybackFrom(root, key, ControlledHost);
        if (original.Measurement.Build != null)
        {
            CheckLayout(root, silent);
            CheckLayout(dual, separate);
            Require(ReplayCalibrationCatalog.LoadPlaybackFrom(root, key, Hash("wrong host")).Model == null
                && ReplayCalibrationCatalog.LoadPlaybackFrom(root, key with
                {
                    Minutes = 5
                }, ControlledHost).Model == null
                && ReplayCalibrationCatalog.LoadPlaybackFrom(root, separate, ControlledHost).Model == null,
                "A receipt crossed a host, duration or audio boundary.");
        }
        if (action is "reject" or "unsupported")
        {
            Require(result.Model == null && result.BuildProblem != ReplayBuildProblem.None,
                "Expected an exporter rejection.");
            if (action == "unsupported")
            {
                Require(ReplayBuildEvidence.Current == null, "Unknown dependency did not block proof generation.");
            }
        }
        else
        {
            Require(action == "reuse", "Expected issue, reuse or reject.");
            var model = result.Model ?? throw new IOException(result.Reason);
            Require(model.Scope == original.Context.Scope(ReplayReferenceModel.ExporterIdentity, 1)
                && model.CaptureHeadroom.Scope == model.Scope && Applicable(model, root)
                && model.Measurement?.ReceiptHash == original.Measurement.ReceiptHash
                && model.Measurement.Exporter == original.Measurement.ExporterIdentity
                && model.FinalResidual == original.Measurement.Model.FinalResidual
                && model.Revision != original.Measurement.Model.Revision, "Runtime binding failed.");
            foreach (var capacity in new[] {
                new ReplayUnreservedCapacity(model.Volume, model.AllocationUnit, ReplayStorageSafety.MinimumBytes),
                new ReplayUnreservedCapacity(@"\\?\Volume{11111111-1111-1111-1111-111111111111}\", model.AllocationUnit, 10_000_000_000),
                new ReplayUnreservedCapacity(model.Volume, 8192, 10_000_000_000)
            })
            {
                Require(!ReplayStorageSafety.Assess(capacity, model.CaptureHeadroom).SafeToResume, "Unsafe capacity accepted.");
            }
            if (original.Measurement.Build is { } proof)
            {
                string legacy = Path.Combine(root, "legacy");
                var direct = ReplayCalibrationCatalog.LoadPlaybackFrom(legacy, key, ControlledHost);
                Require(direct.Model?.Scope == model.Scope && Applicable(direct.Model, root)
                    && ReplayCalibrationCatalog.LoadPlaybackFrom(legacy, key with
                    {
                        Endpoint = "other"
                    }, ControlledHost).Model == null,
                    "Original direct measurement must require the measured endpoint. " + direct.Reason);
                var window = ReplayCalibrationCatalog.LoadFrom(root, ControlledHost, 1, window: true);
                var profile = WindowReplayProfile.FromContext(CaptureSession.WindowReferenceRecipe(key));
                Require(window.Model?.Scope == profile.Scope(1) && window.Model.CaptureHeadroom.Scope == profile.Scope(1)
                    && window.Model.Measurement?.Exporter == original.Measurement.ExporterIdentity && Applicable(window.Model, root),
                    "Selected-window projection failed. " + window.Reason);
                using var storage = new ReplayStorageCoordinator(new ReplayStorageStopLatch(root, Path.Combine(root, "security")),
                    new ReplayVolumeReservations(Path.Combine(root, "security")), catalog: () => window, applicable: Applicable);
                storage.RequireAdmission(root, root, new Settings
                {
                    ReplayMinutes = 1,
                    SystemAudio = true,
                    PlaybackEndpointId = key.Endpoint,
                    CaptureMode = "window",
                    WindowExecutable = Path.Combine(root, "fixture.exe"),
                    WindowClass = "fixture"
                });
                storage.RequireResume(root, root, key, window: true);
                string negatives = Path.Combine(root, "negatives");
                TrustedStorage.CreatePrivateDirectory(negatives);
                foreach (var change in new ReplayBuildEvidence?[] {
                    null, proof with { Contract = "future" }, proof with { Windows = new string('0', 64) },
                    proof with { Core = new string('A', 64) }, proof with { Core = "bad" }, ReplayBuildEvidence.Current
                })
                {
                    File.WriteAllBytes(Path.Combine(negatives, key.FileName), JsonSerializer.SerializeToUtf8Bytes(Rehash(original, change)));
                    Require(ReplayCalibrationCatalog.LoadPlaybackFrom(negatives, key, ControlledHost).Model == null, "Altered proof accepted.");
                }
            }
        }
        Require(bytes.SequenceEqual(File.ReadAllBytes(file)), "Original measurement changed.");
        Console.WriteLine($"Storage rebuild {action} passed. {result.Reason}");
        return 0;

        void CheckLayout(string directory, ReplayPlaybackKey profile)
        {
            var read = ReplayCalibrationCatalog.LoadPlaybackFrom(directory, profile, ControlledHost);
            if (action == "reuse")
            {
                Require(read.Model?.Playback?.Key == profile && read.Model.Measurement?.Exporter == original.Measurement.ExporterIdentity
                    && Applicable(read.Model, root), "Layout could not reuse its own evidence. " + read.Reason);
            }
            else
            {
                Require(read.Model == null && read.BuildProblem != ReplayBuildProblem.None,
                    "Storage changes must also reject the other playback layouts.");
            }
        }
    }

    static void CheckExportEvidence(ReplayCalibrationReceipt receipt)
    {
        static void Reject(Action action)
        {
            try
            {
                action();
            }
            catch (IOException)
            {
                return;
            }
            throw new IOException("Invalid retained export passed.");
        }
        for (int i = 0; i < receipt.Sources.Length; i++)
        {
            var packet = receipt.Sources[i];
            var exact = receipt.LegacyOutputs[i];
            void Compare(ReplayCalibrationSourceReceipt first, ReplayCalibrationSourceReceipt second) =>
                ReplayCalibrationRun.VerifyRetainedOutputs(receipt.Model, first, second);
            Compare(packet, exact);
            Reject(() => Compare(packet, exact with { SelectionHash = Hash("different") }));
            Reject(() => Compare(packet with { AssemblyPeakAllocation = long.MaxValue }, exact));
            Reject(() => Compare(packet with
            {
                NativeExport = packet.NativeExport with
                {
                    PreparationSelected = !packet.NativeExport.PreparationSelected
                }
            }, exact));
            Reject(() => ReplayCalibrationRun.VerifyDecodedHash(Hash("original"), Hash("other")));
        }
    }

    static void WriteWindowFixture(string root, ReplayPlaybackKey key, ReplayCalibrationReceipt fixture)
    {
        var profile = WindowReplayProfile.FromContext(CaptureSession.WindowReferenceRecipe(key));
        string scope = profile.Scope(key.Minutes);
        var model = fixture.Model with
        {
            Scope = scope,
            CaptureHeadroom = fixture.Model.CaptureHeadroom with
            {
                Scope = scope
            }
        };
        model = model with
        {
            Revision = ReplayCalibrationCatalog.PlaybackModelRevision(model, true, ControlledHost)
        };
        ReplayCalibrationSourceReceipt Adapt(ReplayCalibrationSourceReceipt sample) =>
            sample with
            {
                Scope = scope,
                CaptureArgumentsHash = Hash("controlled window " + sample.Label)
            };
        var measurement = ReplayCalibrationCatalog.CreateReceipt(model, fixture.Sources.Select(Adapt).ToArray(),
            fixture.MaximumActiveGapMs, fixture.ObservationHash, fixture.AdmissionHash, ControlledHost,
            fixture.LegacyOutputs.Select(Adapt).ToArray(), ControlledHostFacts);
        File.WriteAllBytes(Path.Combine(root, "window-1m-v1.json"),
            JsonSerializer.SerializeToUtf8Bytes(new WindowReplayReceipt(profile, measurement)));
    }

    static ReplayPlaybackReceipt Rehash(ReplayPlaybackReceipt envelope, ReplayBuildEvidence? proof)
    {
        var inner = envelope.Measurement with
        {
            Build = proof,
            ReceiptHash = null
        };
        var outer = envelope with
        {
            Measurement = inner with
            {
                ReceiptHash = ReplayReferenceModel.Hash(inner)
            },
            ReceiptHash = null
        };
        return outer with
        {
            ReceiptHash = ReplayReferenceModel.Hash(outer)
        };
    }
}
