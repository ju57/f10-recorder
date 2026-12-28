namespace F10Recorder
{
    // The timeline lost footage. Name a source only if it was observed
    // unavailable. A system change or producer error alone is inconclusive.
    internal enum ReplaySourceLoss
    {
        Window,
        Display,
        Interruption
    }

    // Measurements from encoder progress and owned processes, not GPU-wide estimates.
    public sealed class RecorderMetrics
    {
        public string SampledUtc;
        public int CaptureProcessId;
        // An optional worker clock tag distinguishes consecutive delayed launches, including before PID attachment.
        public long? PendingVideoStartQpc;
        public bool PlaybackUnavailable;
        public bool PlaybackFormatMismatch;
        public int WorkerProcessId;
        public double CaptureProgressSeconds;
        public int ConfiguredCaptureRateLimit;
        public int ConfiguredOutputFramesPerSecond;
        public double BufferedSeconds;
        public long EncodedFrames;
        public long EncoderReportedDrops;
        public long EncoderReportedDuplicates;
        public double EncodingSpeed;
        public double CaptureCpuPercent;
        public long CaptureWorkingSetBytes;
        public long WorkerWorkingSetBytes;
        public double WorkerCpuPercent;
        public long UiWorkingSetBytes;
        public double UiCpuPercent;
        public long CacheBytes;
        public string CacheBytesObservedUtc;
        // Missing fields from an older worker never imply measured output demand.
        public string ReplayOutputDemandKind = "Unmeasured";
        public string ReplayOutputDemandRevision;
        public string ReplayOutputDemandReason =
            "Output/finalization calibration is not available for this recording profile.";
        public string ReplayStorageError;
        public string ReplayStorageSafetyKind = "Unmeasured";
        public string ReplayStorageSafetyReason =
            "Capture poll and stop growth have not been qualified for this recording profile.";
        public bool ReplayStorageSafetyHeld;
        public string ReplayStorageSafetyHoldId;
        public bool ReplayStorageSafetyWarning;
        public int Recoveries;
        public double LastSaveMilliseconds;
        public long LastSaveBytes;
        public bool LastSaveSucceeded;
        public System.Guid? LastSaveRequestId;
        public string ReplaySaveState = "None";
        public double LastSaveRequestedSeconds, LastSaveAvailableSeconds, LastSaveStart, LastSaveEnd;
        public bool LastSaveLimitedHistory;
        public bool LastSaveOnlyNewFootage, LastSaveEarlierFootageExpired;
        internal ReplaySourceLoss? LastSaveAfterSourceLoss { get; set; }
        public string LastSaveValidation;
        public long LastSaveDecodedFrames;
        public long LastSaveCodedPictures, LastSaveAudioPackets;
        public double LastSaveValidationMilliseconds;
        public ReplaySaveTiming LastSaveTiming;
    }
}
