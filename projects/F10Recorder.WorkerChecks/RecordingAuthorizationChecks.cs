#nullable enable
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Pure inputs to the same validator used after preflight. No launch or grant files.
    static void CheckRecordingAuthorization()
    {
        DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        string hash = new('A', 64);
        string manifestHash = new('B', 64);
        JsonElement Plan(string kind, string[] order) => JsonSerializer.SerializeToElement(new
        {
            plan = new
            {
                Order = order,
                FreshCandidateAdmission = kind,
                Files = new Dictionary<string, string> { ["manifest"] = manifestHash }
            },
            createdUtc = now,
            expiresUtc = now.AddHours(1),
            originalPurposeDeadlineUtc = now.AddMinutes(30),
            aggregatePromiseBytes = 100L,
            proposedAggregateEarlyBytes = 120L,
            proposedAggregateHardBytes = 130L
        });
        var plan = Plan(FiveMinuteStorageAdmission, ["H03"]);
        var grant = new JsonObject
        {
            ["approvedPlanSha256"] = hash,
            ["approvedCaptures"] = 1,
            ["approvedUtc"] = now,
            ["originalPurposeDeadlineUtc"] = now.AddMinutes(30),
            ["aggregatePromisesBytes"] = 100L,
            ["approvedAggregateEarlyBytes"] = 120L,
            ["approvedAggregateHardBytes"] = 130L,
            ["minimumFreeBytes"] = 60_000_000_000L,
            ["questionItemId"] = "nonempirical-control"
        };
        byte[] Bytes() => JsonSerializer.SerializeToUtf8Bytes(grant);
        void Reject(string name, Action<JsonNode> change, string? pin = null,
            Func<(byte[] Bytes, string Pin)>? readRelease = null)
        {
            var copy = grant.DeepClone();
            change(copy);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(copy);
            try
            {
                ValidateRecordingAuthorization(bytes, hash, plan, pin ?? Convert.ToHexString(SHA256.HashData(bytes)),
                    now, readRelease);
            }
            catch (Exception error) when (error is IOException or KeyNotFoundException or InvalidOperationException)
            {
                return;
            }
            throw new IOException("Recording admission accepted " + name);
        }

        ValidateRecordingAuthorization(Bytes(), hash, plan, null, now);
        Reject("manual fallback with a launch pin", _ => { });
        Reject("an empty manual reference", row => row["questionItemId"] = " ", "");
        Reject("an expired manual release", row => row["approvedUtc"] = now.AddMinutes(-16), "");
        Reject("a missing authority", row => row.AsObject().Remove("questionItemId"), "");
        var v9 = ContextFixturePlan();
        var v10 = v9 with
        {
            FreshCandidateAdmission = SameCaptureContextAdmission
        };
        Require(FinalControllerKind(v9) == "issue83-owned-history-cohort-v1"
            && FinalControllerKind(v10) == "issue83-two-confirmation-owner-v2",
            "The historical and maintained C00 preflight controllers must stay distinct.");
        ValidateRecordingAuthorization(Bytes(), hash, Plan(ContextConfirmationAdmission, ["H03"]), null, now);
        grant.Remove("questionItemId");
        grant["executor"] = new JsonObject
        {
            ["role"] = "executor",
            ["assignmentRef"] = "fixture-assignment",
            ["runId"] = "fixture-run",
            ["reviewRef"] = "fixture-review",
            ["sources"] = "primary-monitor+system-audio",
            ["holdsClear"] = true,
            ["verifiedUtc"] = now
        };
        byte[] bytes = Bytes();
        string pin = Convert.ToHexString(SHA256.HashData(bytes));
        ValidateRecordingAuthorization(bytes, hash, plan, pin, now);
        Reject("missing launch pin", _ => { }, "");
        static JsonObject Executor(JsonNode row) =>
            row["executor"]?.AsObject() ?? throw new InvalidOperationException("Missing executor fixture.");

        Reject("another run with the previous pin", row => Executor(row)["runId"] = "changed", pin);
        Reject("mixed authority", row => row["questionItemId"] = "nonempirical-control");
        Reject("reviewer", row => Executor(row)["role"] = "reviewer");
        Reject("coordinator", row => Executor(row)["role"] = "coordinator");
        Reject("missing assignment", row => Executor(row).Remove("assignmentRef"));
        Reject("blank run", row => Executor(row)["runId"] = " ");
        Reject("missing review", row => Executor(row)["reviewRef"] = "");
        Reject("active hold", row => Executor(row)["holdsClear"] = false);
        Reject("microphone", row => Executor(row)["sources"] = "microphone");
        Reject("additional input", row => Executor(row)["microphone"] = true);
        Reject("different source", row => Executor(row)["sources"] = "selected-window+system-audio");
        Reject("future verification", row => Executor(row)["verifiedUtc"] = now.AddSeconds(1));
        Reject("changed plan", row => row["approvedPlanSha256"] = new string('B', 64));
        Reject("additional capture", row => row["approvedCaptures"] = 2);
        Reject("shifted deadline", row => row["originalPurposeDeadlineUtc"] = now.AddMinutes(31));
        Reject("different promises", row => row["aggregatePromisesBytes"] = 101);
        Reject("different early stop", row => row["approvedAggregateEarlyBytes"] = 121);
        Reject("different hard stop", row => row["approvedAggregateHardBytes"] = 131);
        Reject("lower reserve", row => row["minimumFreeBytes"] = 1);

        plan = Plan(ContextConfirmationAdmission, ["H03"]);
        Reject("v9 confirmation without an independent release", _ => { });
        plan = Plan(SameCaptureContextAdmission, ["H03"]);
        Reject("direct confirmation without an independent release", _ => { });
        var release = new JsonObject
        {
            ["kind"] = "issue83-two-confirmation-release-v1",
            ["questionItemId"] = "nonempirical-invariant",
            ["planSha256"] = hash,
            ["approvedUtc"] = now,
            ["invariantManifest"] = "manifest",
            ["invariantManifestSha256"] = manifestHash
        };
        (byte[] Bytes, string Pin) ReadRelease()
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(release);
            return (data, Convert.ToHexString(SHA256.HashData(data)));
        }
        grant["invariantApprovalId"] = "nonempirical-invariant";
        grant["invariantManifestSha256"] = manifestHash;
        var manual = grant.DeepClone().AsObject();
        manual.Remove("executor");
        manual.Remove("invariantApprovalId");
        manual["questionItemId"] = "nonempirical-invariant";
        ValidateRecordingAuthorization(JsonSerializer.SerializeToUtf8Bytes(manual), hash, plan, null, now, ReadRelease);
        bytes = Bytes();
        ValidateRecordingAuthorization(bytes, hash, plan, Convert.ToHexString(SHA256.HashData(bytes)), now, ReadRelease);
        plan = Plan(ContextConfirmationAdmission, ["H03"]);
        Reject("v9 executor with a release from the incompatible two-operation owner", _ => { }, readRelease: ReadRelease);
        plan = Plan(SameCaptureContextAdmission, ["H03"]);
        Reject("missing release pin", _ => { }, readRelease: () => (ReadRelease().Bytes, ""));
        Reject("another invariant approval", row => row["invariantApprovalId"] = "changed", readRelease: ReadRelease);
        Reject("another manifest", row => row["invariantManifestSha256"] = hash, readRelease: ReadRelease);
        release["approvedUtc"] = DateTime.SpecifyKind(now, DateTimeKind.Unspecified);
        Reject("ambiguous release clock", _ => { }, readRelease: ReadRelease);
        release["approvedUtc"] = now.AddSeconds(-1);
        Reject("shifted release clock", _ => { }, readRelease: ReadRelease);
        release["approvedUtc"] = now;
        release["planSha256"] = manifestHash;
        Reject("another release plan", _ => { }, readRelease: ReadRelease);
        release["planSha256"] = hash;
        release["invariantManifestSha256"] = hash;
        Reject("unbound manifest", row => row["invariantManifestSha256"] = hash, readRelease: ReadRelease);
        grant.Remove("invariantApprovalId");
        grant.Remove("invariantManifestSha256");

        Executor(grant)["sources"] = "selected-window+system-audio";
        grant["approvedUtc"] = now.AddMinutes(-20);
        foreach (string kind in new[] { WindowAdmission, NativeWindowAdmission, WindowRecoveryAdmission })
        {
            string[] order = kind == WindowRecoveryAdmission ? ["H03"] : s_order;
            plan = Plan(kind, order);
            grant["approvedCaptures"] = order.Length;
            bytes = Bytes();
            ValidateRecordingAuthorization(bytes, hash, plan, Convert.ToHexString(SHA256.HashData(bytes)), now);
            Reject("a monitor instead of a window", row => Executor(row)["sources"] = "primary-monitor+system-audio");
            Reject("stale verification", row => Executor(row)["verifiedUtc"] = now.AddMinutes(-16));
        }
        grant.Remove("executor");
        grant["questionItemId"] = "nonempirical-window";
        ValidateRecordingAuthorization(Bytes(), hash, plan, null, now);
        Reject("ambiguous window release time",
            row => row["approvedUtc"] = DateTime.SpecifyKind(now, DateTimeKind.Unspecified), "");
        Reject("future window release", row => row["approvedUtc"] = now.AddSeconds(1), "");
    }
}
