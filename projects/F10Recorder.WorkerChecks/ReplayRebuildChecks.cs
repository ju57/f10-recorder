#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationCatalogChecks
{
    static void CheckBuildProof(string directory, ReplayPlaybackReceipt envelope, Action<string, bool> check,
        Action<string, Action> reject)
    {
        var measured = envelope.Measurement;
        var proof = measured.Build ?? throw new IOException("Missing SDK storage identity in the ordinary build.");
        string exporter = measured.ExporterIdentity;
        string[] fields = exporter.Split('/');
        var current = ReplayExporterIdentity.ForCurrentEngine(exporter);
        check("both-compiler-identities", current != null && proof.Matches(current) && proof == ReplayBuildEvidence.Read(
            typeof(CaptureSession).Assembly.Location, typeof(Settings).Assembly.Location, current));
        for (int i = 0; i < fields.Length; i++)
        {
            string[] changed = fields.ToArray();
            changed[i] = Hash("different");
            check($"build-proof-binds-exporter-{i}", !proof.Matches(ReplayExporterIdentity.ForCurrentEngine(string.Join('/', changed))));
        }
        static ReplayCalibrationReceipt Read(ReplayPlaybackReceipt value) =>
            ReplayCalibrationCatalog.ReadExportBaseline(JsonSerializer.SerializeToUtf8Bytes(value));
        check("offline-original-envelope", Read(envelope).ReceiptHash == measured.ReceiptHash);
        var oversized = new byte[ReplayCalibrationCatalog.MaximumBytes + 1];
        oversized.AsSpan().Fill((byte)' ');
        JsonSerializer.SerializeToUtf8Bytes(envelope).CopyTo(oversized, 0);
        reject("offline-envelope-size-limit", () => ReplayCalibrationCatalog.ReadExportBaseline(oversized));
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
        CheckReviewPins(directory, reject);
    }

    static void CheckReviewPins(string directory, Action<string, Action> reject)
    {
        string root = Path.GetFullPath("artifacts");
        string engine = Path.Combine(root, "ffmpeg-" + MediaDependency.PackageVersion, "bin", "ffmpeg.exe");
        string receipt = Path.Combine(root, "receipt.json");
        string selection = Path.Combine(root, "selection.jsonl");
        string review = Path.Combine(root, "review.md");
        string media = Path.Combine(root, "retained.ts");
        string[] required = [
            Environment.ProcessPath!, typeof(ReplayCalibrationRun).Assembly.Location,
            typeof(CaptureSession).Assembly.Location, typeof(Settings).Assembly.Location,
            engine, receipt, selection, review
        ];
        var files = required.ToDictionary(file => file, file => Hash(file));
        var resources = new CalibrationPlan(root, root, "offline", files, ["T01"], [], 0, 0);
        var pair = new ReplayCalibrationRun.RetainedCoveragePlan(resources, receipt, files[receipt],
            selection, files[selection], [new(media, media, Hash(media))], files[review], "reviewer", DateTime.UtcNow);
        var plan = new ReplayCalibrationRun.ExportReview(pair, "T01", Hash("packet"), Hash("exact"), review);
        ReplayCalibrationRun.ValidateReviewPins(plan);
        string marker = Path.Combine(directory, "synthetic.ts");
        string alias = Path.Combine(directory, "review.md");
        File.WriteAllBytes(marker, [1, 2]);
        ReplayCalibrationRun.ValidateReviewFile(marker, 2);
        reject("offline-pre-hash-limit", () => ReplayCalibrationRun.ValidateReviewFile(marker, 1));
        Require(Native.CreateHardLink(alias, marker, IntPtr.Zero), "Missing synthetic review alias.");
        reject("offline-media-alias", () => ReplayCalibrationRun.ValidateReviewFile(alias, 2));
        reject("offline-media-hash", () => ReplayCalibrationRun.ValidateReviewPins(plan with
        {
            Pair = pair with
            {
                Inputs = [new(media, media, files[review])]
            }
        }));
        reject("offline-null-input", () => ReplayCalibrationRun.ValidateReviewPins(plan with
        {
            Pair = pair with
            {
                Inputs = [null!]
            }
        }));
        reject("offline-receipt-as-review", () => ReplayCalibrationRun.ValidateReviewPins(plan with
        {
            MappingReviewPath = receipt,
            Pair = pair with
            {
                MappingReviewHash = files[receipt]
            }
        }));
        files[review] = files[receipt];
        reject("offline-copy-as-review", () => ReplayCalibrationRun.ValidateReviewPins(plan with
        {
            Pair = pair with
            {
                MappingReviewHash = files[receipt]
            }
        }));
        files[review] = pair.MappingReviewHash;
        files.Add(media, Hash(media));
        reject("offline-unexpected-media-pin", () => ReplayCalibrationRun.ValidateReviewPins(plan));
        files.Remove(receipt);
        reject("offline-substituted-media-pin", () => ReplayCalibrationRun.ValidateReviewPins(plan));
    }

    internal static int BuildProof(string directory, string exporter)
    {
        string windows = Path.Combine(directory, "F10Recorder.Windows.dll");
        string core = Path.Combine(directory, "F10Recorder.Core.dll");
        var source = ReplayExporterIdentity.ForCurrentEngine(exporter)
            ?? throw new IOException("Missing or incompatible measured exporter.");
        var proof = ReplayBuildEvidence.Read(windows, core, source);
        Require(proof?.Matches(source) == true, "Missing or incompatible measured build.");
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Windows = source.WindowsArchive,
            WindowsDigest = Path.ChangeExtension(source.WindowsArchive, "storage.sha256"),
            Core = source.CoreArchive,
            CoreDigest = Path.ChangeExtension(source.CoreArchive, "storage.sha256")
        }));
        return 0;
    }

    internal static int Rebuild(string action, string root)
    {
        if (action == "assessment")
        {
            Require(WorkerChecks.IsAssessmentCommand(["fresh-root", "--assess-calibration", "10", "--live"])
                && WorkerChecks.IsAssessmentCommand(["root", " --ASSESS-CALIBRATION "])
                && WorkerChecks.Main(["--assess-calibration", "qualification", root, root, "monitor",
                    "1", "mixed", "--assess-calibration"]) == 2,
                "Misplaced assessment selectors must be rejected before dispatch.");
            Require(CalibrationAssessment.Select(["existing"]).Decision == "ReuseEvidence"
                && CalibrationAssessment.Select(["offline"]).Decision == "Offline"
                && CalibrationAssessment.Select(["bounded"]).Decision == "BoundedFunctional"
                && CalibrationAssessment.Select(["qualification"]).Decision == "InspectCatalog",
                "The claim must determine the next verification step.");
            string[] profile = ["qualification", root, root, "monitor", "1", "mixed", "controlled"];
            var decision = CalibrationAssessment.Select(profile, ControlledHost);
            Require(decision.Decision == "ReuseCalibration" && decision.Scope != null,
                "Applicable storage evidence should preserve scope. " + decision);
            var absent = CalibrationAssessment.Select(
                ["qualification", root, root, "monitor", "5", "video", "-"], ControlledHost);
            Require(absent.Decision == "MissingMeasurement" && absent.Next.Contains("T01", StringComparison.Ordinal)
                && absent.Next.Contains("H03", StringComparison.Ordinal) && absent.Profile?.Contains("5m") == true,
                "Identify the missing duration and all required pairs. " + absent);
            Require(CalibrationAssessment.Select(
                ["qualification", root, root, "monitor", "30", "video", "-"], ControlledHost).Decision == "Rejected",
                "A blocked catalog entry must not prompt fresh measurements.");
            Require(CalibrationAssessment.Select(profile, Hash("wrong host")).Decision == "Rejected",
                "A different host must not inherit evidence.");
            Require(CalibrationAssessment.Select(
                ["qualification", root, root, "window", "1", "video", "-"], ControlledHost).Decision
                == "IncompatibleSettings", "Do not prescribe a batch for an unsupported window profile.");
            var capacity = ReplayStorage.ObserveCapacity(root);
            Require(CalibrationAssessment.Select(profile, ControlledHost, capacity with
            {
                AvailableBytes = ReplayStorageSafety.MinimumBytes
            }).Decision == "InsufficientCapacity", "A full disk needs space, not another measurement.");
            return 0;
        }
        var key = new ReplayPlaybackKey(1, true, "controlled");
        var silent = new ReplayPlaybackKey(1, false, "");
        var separate = key with
        {
            TrackLayout = AudioTrackLayout.Separate
        };
        string dual = Path.Combine(root, "dual");
        string file = Path.Combine(root, key.FileName);
        if (action is "issue" or "historical" or "unverified")
        {
            Require(!Directory.Exists(root), "Use a fresh fixture directory.");
            TrustedStorage.CreatePrivateDirectory(root);
            var fixture = PlaybackFixture(root, key);
            if (action == "unverified")
            {
                Require(fixture.Measurement.Build == ReplayBuildEvidence.ExactOnly && ReplayBuildEvidence.Current == null,
                    "A producer without a matching build digest must explicitly prohibit migration.");
            }
            else if (action == "historical")
            {
                fixture = Rehash(fixture, null);
                Directory.CreateDirectory(Path.Combine(root, new ReplayPlaybackKey(30, false, "").FileName));
            }
            else
            {
                WriteWindowFixture(root, key, fixture.Measurement);
                WriteNativeWindowFixture(root, key with
                {
                    Canvas = WindowCanvas.Native900
                });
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
        byte[] bytes = ReplayCalibrationCatalog.ReadPlaybackFile(root, key);
        var original = ReplayCalibrationCatalog.ReadEvidence<ReplayPlaybackReceipt>(bytes);
        var result = ReplayCalibrationCatalog.LoadPlaybackFrom(root, key, ControlledHost);
        var advice = CalibrationAssessment.Select(
            ["qualification", root, root, "monitor", "1", "mixed", "controlled"], ControlledHost);
        string expected = action switch
        {
            "reuse" => "ReuseCalibration",
            "missing-package" => "RepairPackage",
            "missing-proof" => "RecoverProof",
            _ => "ReviewCompatibility"
        };
        Require(advice.Decision == expected, $"Expected {expected}. Got {advice}");
        if (expected == "ReviewCompatibility")
        {
            Require(advice.Next.Contains("--storage-revalidate-export-check", StringComparison.Ordinal)
                && advice.Next.Contains("independence", StringComparison.Ordinal)
                && !advice.Next.Contains("direct model", StringComparison.Ordinal),
                "Unknown independence must prompt export review before recommending any acquisitions.");
        }
        if (action == "missing-package")
        {
            Require(result.Model == null && result.BuildProblem == ReplayBuildProblem.MissingPackage
                && result.Reason.Contains("Restore the recorder package", StringComparison.Ordinal),
                "Missing local proof should request package repair. " + result.Reason);
            return 0;
        }
        Require(original.Measurement.ExporterIdentity != ReplayReferenceModel.ExporterIdentity, "Need distinct builds.");
        if (original.Measurement.Build != null && original.Measurement.Build != ReplayBuildEvidence.ExactOnly)
        {
            CheckLayout(root, silent);
            CheckLayout(dual, separate);
            CheckRebuiltWindow(root, key, action == "reuse");
            CheckRebuiltWindow(root, key with
            {
                Canvas = WindowCanvas.Native900
            }, action == "reuse");
            Require(ReplayCalibrationCatalog.LoadPlaybackFrom(root, key, Hash("wrong host")).Model == null
                && ReplayCalibrationCatalog.LoadPlaybackFrom(root, key with
                {
                    Minutes = 5
                }, ControlledHost).Model == null
                && ReplayCalibrationCatalog.LoadPlaybackFrom(root, separate, ControlledHost).Model == null,
                "A receipt crossed a host, duration or audio boundary.");
        }
        if (action is "reject" or "unsupported" or "incompatible" or "missing-proof")
        {
            Require(result.Model == null && result.BuildProblem != ReplayBuildProblem.None,
                "Expected an exporter rejection.");
            if (action == "unsupported")
            {
                Require(ReplayBuildEvidence.Current == null, "Unknown dependency did not block proof generation.");
            }
            if (action == "incompatible")
            {
                Require(result.BuildProblem == ReplayBuildProblem.Incompatible,
                    "Incompatible builds must not request more historical evidence.");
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
                foreach (int index in new[] { 0, 3 })
                {
                    string[] parts = original.Measurement.ExporterIdentity.Split('/');
                    parts[index] = Hash("different");
                    var changed = original.Measurement with
                    {
                        ExporterIdentity = string.Join('/', parts)
                    };
                    Write(negatives, Rehash(original with
                    {
                        Measurement = changed
                    }, null).Measurement);
                    var refused = ReplayCalibrationCatalog.LoadFrom(negatives, ControlledHost, 1);
                    Require(refused.BuildProblem == ReplayBuildProblem.Incompatible && refused.Model == null,
                        "A known engine or policy change must not request historical evidence.");
                }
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
        Require(bytes.SequenceEqual(ReplayCalibrationCatalog.ReadPlaybackFile(root, key)), "Original measurement changed.");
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
            Reject(() => ReplayCalibrationRun.VerifyMp4Hash(Hash("original"), Hash("other")));
        }
    }

    static void WriteNativeWindowFixture(string root, ReplayPlaybackKey key)
    {
        var profile = WindowReplayProfile.FromContext(CaptureSession.WindowReferenceRecipe(key));
        var (observations, measure) = ClientMeasurement(root, profile, key, 1600, 900);
        var receipt = new WindowReplayReceipt(profile, measure(observations));
        File.WriteAllBytes(Path.Combine(root, "window-native-1600x900-1m-v2.json"),
            JsonSerializer.SerializeToUtf8Bytes(receipt));
        var exact = ReplayCalibrationCatalog.LoadFrom(root, ControlledHost, 1, window: true, canvas: key.Canvas);
        Require(exact.Model?.Revision == receipt.Measurement.Model.Revision && exact.Model.Measurement == null
            && Applicable(exact.Model, root), "Native measurement failed on its own build. " + exact.Reason);
    }

    static void CheckRebuiltWindow(string root, ReplayPlaybackKey key, bool reuse)
    {
        string file = ReplayCalibrationCatalog.WindowReceiptName(key.Minutes, key.Canvas);
        byte[] bytes = File.ReadAllBytes(Path.Combine(root, file));
        var pin = new WindowReceiptBinding(root, key.Minutes, ReplayCalibrationCatalog.ByteHash(bytes))
        {
            Canvas = key.Canvas
        };
        var current = ReplayCalibrationCatalog.LoadPrivateWindow(pin, key, ControlledHost);
        string sourceName = key.Canvas == WindowCanvas.Native900 ? "native900" : "window";
        var advice = CalibrationAssessment.Select(
            ["qualification", root, root, sourceName, "1", "mixed", key.Endpoint], ControlledHost);
        Require((advice.Decision == "ReuseCalibration") == reuse, "Unexpected window assessment. " + advice);
        Require(!advice.Next.Contains("--storage-revalidate-export-check", StringComparison.Ordinal),
            "A selected window has no supported retained monitor comparison.");
        if (!reuse)
        {
            Require(current.Model == null && current.BuildProblem != ReplayBuildProblem.None,
                "A storage-incompatible build accepted a window receipt. " + current.Reason);
            return;
        }

        var source = ReplayCalibrationCatalog.ReadEvidence<WindowReplayReceipt>(bytes);
        var model = current.Model ?? throw new IOException(current.Reason);
        var profile = WindowReplayProfile.FromContext(CaptureSession.WindowReferenceRecipe(key));
        string scope = profile.Scope(key.Minutes);
        var origin = new ReplayMeasurementOrigin(source.Measurement.ReceiptHash,
            source.Measurement.ExporterIdentity, source.Measurement.Model.Revision);
        Require(model.Scope == scope && model.CaptureHeadroom.Scope == scope && model.Measurement == origin
            && model.WindowReceipt == pin && model.WindowProfile == profile && Applicable(model, root)
            && !model.SameMeasurement(model with
            {
                Measurement = null
            }),
            "The projected window lost its original measurement or client scope.");
        var other = key.Canvas == WindowCanvas.Native900 ? WindowCanvas.FullHd : WindowCanvas.Native900;
        Require(ReplayCalibrationCatalog.LoadPrivateWindow(pin, key with
        {
            Canvas = other
        }, ControlledHost).Model == null
            && ReplayCalibrationCatalog.LoadPrivateWindow(pin, key with
            {
                Endpoint = "other"
            }, ControlledHost).Model == null,
            "The projected window crossed the measured client or audio boundary.");

        // Invalidate only a copy. Both original receipts remain available for the other consumers.
        string copy = Path.Combine(root, "withdraw-" + key.Canvas);
        TrustedStorage.CreatePrivateDirectory(copy);
        string path = Path.Combine(copy, file);
        File.WriteAllBytes(path, bytes);
        var copied = pin with
        {
            Directory = copy
        };
        var held = ReplayCalibrationCatalog.LoadPrivateWindow(copied, key, ControlledHost).Model
            ?? throw new IOException("Independent private receipt could not be pinned.");
        Require(Applicable(held, copy), "The pinned copy was inapplicable before replacement.");
        File.AppendAllText(path, " ");
        var changed = ReplayCalibrationCatalog.LoadFrom(copy, ControlledHost, key.Minutes, window: true, canvas: key.Canvas);
        Require(changed.Model?.Revision == held.Revision && !held.SameMeasurement(changed.Model)
            && !Applicable(held, copy) && ReplayCalibrationCatalog.LoadPrivateWindow(copied, key, ControlledHost).Model == null
            && File.ReadAllBytes(Path.Combine(root, file)).SequenceEqual(bytes),
            "An equivalent replacement kept a stale window binding alive or changed the original file.");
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
