namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    // Only the staged owner can provide the callback. Never infer recovery
    // from a missing video receipt on an ordinary switching or Save command.
    sealed record PlaybackRequest(string File, string PlanHash, string AudioHash, string Folder,
        string Video = null, string VideoHash = null)
    {
        internal bool NamedOnly => Video == null;
        internal static PlaybackRequest Parse(string[] args, bool owner) => (owner, args) switch
        {
            (true, ["--playback-switch-recovery-owner", var f, var p, var a, var r]) => new(f, p, a, r),
            (false, ["--playback-switch-recovery-only-preflight", var f, var p, var a, var r]) => new(f, p, a, r),
            (false, ["--playback-switch-separate-preflight", var f, var p, var a, var r]) => new(f, p, a, r),
            (false, ["--playback-switch-check" or "--playback-switch-prelaunch" or "--playback-switch-recovery-preflight",
                var f, var p, var a, var v, var h, var r]) when !string.IsNullOrWhiteSpace(v) && !string.IsNullOrWhiteSpace(h)
                => new(f, p, a, r, v, h),
            _ => null
        };
    }

    sealed record PlaybackCatalog(PlaybackRequest Request, ReplayPlaybackKey Key, string DirectoryPath,
        string Host, string Exporter, int Display, string Volume, long AllocationUnit, string Cache, string Output)
    {
        internal ReplayQualificationContext Recipe(ReplayPlaybackKey request) =>
            CaptureSession.ReferenceRecipe(request, Display);

        internal ReplayCalibrationAvailability Read(ReplayPlaybackKey request)
        {
            if (request != Key && (Request.NamedOnly || request != s_videoCell))
            {
                return new(null, "Playback key outside this test.");
            }
            var result = ReplayCalibrationCatalog.LoadPlaybackFrom(DirectoryPath, request, Host);
            if (result.Model == null)
            {
                return result;
            }
            var digest = request == Key ? Request.AudioHash : Request.VideoHash;
            return result.Model.Playback?.Key == request && result.Model.Playback.FileHash == digest
                ? result : new(null, "Private playback receipt changed.");
        }

        internal void Prepare(string namedDirectory)
        {
            Require(Key.Minutes == 1 && Key.Audio && !string.IsNullOrWhiteSpace(Key.Endpoint),
                "Recovery and switching require a named one-minute source.");
            Copy(Key, Path.Combine(namedDirectory, Key.FileName), Request.AudioHash);
            if (!Request.NamedOnly)
            {
                Copy(s_videoCell, Path.GetFullPath(Request.Video), Request.VideoHash);
            }
            Validate();
        }

        void Copy(ReplayPlaybackKey expected, string path, string digest)
        {
            string source = Path.GetDirectoryName(path);
            Require(path.StartsWith(PilotStorageObservation.Artifacts + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(path) == expected.FileName, "Expected private receipt with the exact key.");
            using var lease = TrustedStorage.Acquire(source);
            using var input = File.OpenRead(path);
            TrustedStorage.ValidateFile(path);
            var original = ReplayCalibrationCatalog.LoadPlaybackFrom(source, expected, Host);
            Require(original.Model?.Playback?.FileHash == digest, original.Reason ?? "Receipt identity changed.");
            var bytes = AdmissionInput(path, digest, ReplayCalibrationCatalog.MaximumBytes);
            using var copy = new FileStream(Path.Combine(DirectoryPath, expected.FileName), FileMode.CreateNew, FileAccess.Write);
            copy.Write(bytes);
        }

        internal void Validate()
        {
            Validate(Key);
            if (!Request.NamedOnly)
            {
                Validate(s_videoCell);
            }
            else
            {
                Require(!Directory.EnumerateFileSystemEntries(DirectoryPath).Any(path => Path.GetFileName(path) != Key.FileName),
                "Recovery requires a private catalog containing only the selected playback receipt.");
            }
        }

        void Validate(ReplayPlaybackKey request)
        {
            var loaded = Read(request);
            Require(loaded.Model is { } model && model.Scope == Recipe(request).Scope(Exporter, 1)
                && model.Volume == Volume && model.AllocationUnit == AllocationUnit
                && ReplayCalibrationCatalog.IsApplicableToDestination(model, Cache, Host)
                && ReplayCalibrationCatalog.IsApplicableToDestination(model, Output, Host),
                loaded.Reason ?? "The playback catalog or destination changed.");
        }
    }
}
