using System.Text.Json;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Private to a separately staged recovery owner. The normal command line
    // can exercise generated controls but cannot invoke the attended callback.
    sealed record RecoveryProof(string Schema, string Plan, string Audio, string Revision, string Endpoint,
        string Scope, string Host, string Exporter, string Volume, string Helper, string View, string Desktop,
        string Templates, string PreflightDirectory, string ReportHash)
    {
        internal const string Version = "named-recovery-v1";
        internal const string FileName = "owner-binding.json";

        void CheckReport()
        {
            string report = Path.Combine(PreflightDirectory, "prelaunch.json");
            TrustedStorage.ValidateFile(report);
            using var check = JsonDocument.Parse(AdmissionInput(report, ReportHash, 131072));
            var row = check.RootElement;
            Require(Schema == Version && row.GetProperty("failure").ValueKind == JsonValueKind.Null
                && row.GetProperty("recovery").GetBoolean() && row.GetProperty("namedOnly").GetBoolean()
                && !row.GetProperty("capture").GetBoolean() && !row.GetProperty("activated").GetBoolean()
                && row.GetProperty("starts").GetInt32() == 1 && row.GetProperty("revision").GetString() == Revision
                && row.GetProperty("helper").GetString() == Helper && row.GetProperty("sha").GetString() == Plan
                && row.GetProperty("digest").GetString() == Audio && row.GetProperty("IdHash").GetString() == Endpoint
                && row.GetProperty("Scope").GetString() == Scope && row.GetProperty("Host").GetString() == Host
                && row.GetProperty("Exporter").GetString() == Exporter, "Recovery preflight does not match.");
        }

        internal void Publish()
        {
            CheckReport();
            Write(Path.Combine(PreflightDirectory, FileName), this);
        }

        internal void Consume(string proof, string digest, string attempt)
        {
            Require(proof == Path.Combine(PreflightDirectory, FileName)
                && proof.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "Expected the original private recovery preflight.");
            using var lease = TrustedStorage.Acquire(PreflightDirectory);
            TrustedStorage.ValidateFile(proof);
            Require(ReplayCalibrationCatalog.ReadEvidence<RecoveryProof>(AdmissionInput(proof, digest, 16384)) == this,
                "Changed recovery inputs.");
            CheckReport();
            using var spent = File.Open(proof + ".spent", FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(spent, new { attempt, digest });
            spent.Flush(true);
        }
    }
}
