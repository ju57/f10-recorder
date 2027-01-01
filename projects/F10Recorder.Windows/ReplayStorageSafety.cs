using System.Globalization;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace F10Recorder;

internal sealed record ReplayStorageHold(bool Held, string Reason, bool Durable, string HoldId = null);

// This hold is independent of recording intent/settings and Windows sessions.
// Capture supervision persists Stop before ceasing acquisition, reads it before
// every launch/recovery, and calls ClearAfterSafeResume only for explicit Resume.
internal sealed class ReplayStorageStopLatch
{
    const string Purpose = "replay-storage-stop";
    const string UnconfirmedCaptureReason = "Previous capture storage safety closure is unconfirmed; Resume explicitly.";
    const int MaximumDocumentBytes = 4096;
    readonly string _profileDirectory, _securityRoot;
    readonly object _gate = new();
    ReplayStorageHold _observedFailure;
    internal Action BeforeReadForChecks;
    sealed record HoldDocument(int Version, string ProfileIdentity, string HoldId, string Reason, string StoppedAtUtc,
        string Mode = null,
        ReplayProducerProof Producer = null, bool ProducerAbsent = false);
    sealed class ReadLease : IDisposable
    {
        internal IDisposable Profile, Storage, Parents;
        internal FileStream Lock;
        internal string BasePath, Identity;
        public void Dispose()
        {
            Lock?.Dispose();
            Parents?.Dispose();
            Storage?.Dispose();
            Profile?.Dispose();
        }
    }
    internal ReplayStorageStopLatch(string profileDirectory, string securityRoot = null)
    {
        this._profileDirectory = Path.GetFullPath(profileDirectory);
        this._securityRoot = Path.GetFullPath(securityRoot ?? ProfileOwnership.RootDirectory);
    }
    internal ReplayStorageHold Read()
    {
        lock (_gate)
        {
            try
            {
                using var lease = AcquireExisting();
                BeforeReadForChecks?.Invoke();
                var result = ReadHold(lease.BasePath, lease.Identity, out _);
                if (result.Held)
                {
                    return result;
                }
                return _observedFailure ?? result;
            }
            catch (Exception error) when (StorageFailure(error))
            {
                return Fail("Cannot verify the storage stop hold: " + error.Message);
            }
        }
    }
    internal ReplayStorageHold Stop(string reason, bool producerNeverLaunched = false)
    {
        lock (_gate)
        {
            try
            {
                if (!ValidReason(reason))
                {
                    throw new IOException("A storage stop needs a bounded, nonempty reason.");
                }
                using var lease = TrustedStorage.AcquireLock(_securityRoot, Purpose, _profileDirectory, out string bound);
                string identity = Native.DirectoryIdentity(bound), path = BasePath(identity);
                var previous = ReadHold(path, identity, out var document);
                if (previous.Held && (document == null || document.Mode != "guard"))
                {
                    return previous;
                }
                // Converting an owned capture guard to a stop may fail on a full
                // volume. Its existing durable record still prevents restart.
                // Only the current owner can attest that rejection preceded any
                // guard/launch. Existing unknown or interrupted guards never
                // gain absence evidence merely because their identity is null.
                bool absent = document?.ProducerAbsent == true
                    || producerNeverLaunched && document == null && !previous.Held;
                return Persist(path, identity, document?.HoldId ?? Guid.NewGuid().ToString("N"), reason, "stop",
                    document?.Producer, absent);
            }
            catch (Exception error) when (StorageFailure(error))
            {
                return Fail("Could not persist the storage stop hold: " + error.Message);
            }
        }
    }
    internal ReplayStorageCaptureGuardResult BeginCaptureGuard()
    {
        lock (_gate)
        {
            if (_observedFailure != null)
            {
                return new(null, _observedFailure);
            }
            try
            {
                using var lease = TrustedStorage.AcquireLock(_securityRoot, Purpose, _profileDirectory, out string bound);
                string identity = Native.DirectoryIdentity(bound), path = BasePath(identity);
                var previous = ReadHold(path, identity, out _);
                if (previous.Held)
                {
                    return new(null, previous);
                }
                string id = Guid.NewGuid().ToString("N");
                var held = Persist(path, identity, id, UnconfirmedCaptureReason, "guard");
                return new(new ReplayStorageCaptureGuard(this, id), held);
            }
            catch (Exception error) when (StorageFailure(error))
            {
                return new(null, Fail("Could not arm the capture storage guard: " + error.Message));
            }
        }
    }
    // The caller must already prove absence of every previous owned producer.
    // Replace the validated stop/abandoned guard directly; never delete the old
    // durable record before the next capture guard has been published.
    internal ReplayStorageCaptureGuardResult BeginCaptureGuardAfterSafeResume(ReplayStorageAssessment assessment)
    {
        lock (_gate)
        {
            var checkedAssessment = assessment == null ? null :
                ReplayStorageSafety.Assess(assessment.Capacity, assessment.Headroom);
            if (checkedAssessment == null || !checkedAssessment.HeadroomKnown || !checkedAssessment.SafeToResume)
            {
                return new(null,
                    new(true, "Explicit Resume requires current, matching qualified capacity above the stop boundary.",
                    false));
            }
            try
            {
                using var lease = AcquireExisting();
                var held = ReadHold(lease.BasePath, lease.Identity, out var document);
                if (document == null)
                {
                    return new(null,
                        held.Held ? held :
                        new(true, "Explicit Resume replacement requires a valid existing durable hold.", false));
                }
                string id = Guid.NewGuid().ToString("N");
                var guarded = Persist(lease.BasePath, lease.Identity, id, UnconfirmedCaptureReason, "guard");
                return new(new ReplayStorageCaptureGuard(this, id), guarded);
            }
            catch (Exception error) when (StorageFailure(error))
            {
                return new(null, Fail("Could not replace the storage hold with a Resume guard: " + error.Message));
            }
        }
    }
    internal ReplayStorageHold CompleteCaptureGuard(string holdId)
    {
        lock (_gate)
        {
            try
            {
                using var lease = AcquireExisting();
                var held = ReadHold(lease.BasePath, lease.Identity, out var document);
                if (document == null || document.Mode != "guard" || document.HoldId != holdId)
                {
                    return new(true, "The current hold is not this capture's valid owned guard.", held.Durable,
                        held.HoldId);
                }
                DeleteHold(lease.BasePath);
                _observedFailure = null;
                return new(false, null, true);
            }
            catch (Exception error) when (StorageFailure(error))
            {
                return Fail("Could not complete the capture storage guard: " + error.Message);
            }
        }
    }
    internal void RecordProducer(string holdId, ReplayProducerProof producer, bool absent = false)
    {
        lock (_gate)
        {
            if (producer != null && !ReplayProducerProof.Valid(producer))
            {
                throw new IOException("Capture producer identity is invalid.");
            }
            using var lease = AcquireExisting();
            ReadHold(lease.BasePath, lease.Identity, out var document);
            if (document == null || document.HoldId != holdId)
            {
                throw new IOException("Capture producer evidence no longer owns the durable hold.");
            }
            Persist(lease.BasePath, lease.Identity, holdId, document.Reason, document.Mode ?? "stop", producer, absent);
        }
    }
    internal bool ProducerAbsenceConfirmed()
    {
        lock (_gate)
        {
            try
            {
                using var lease = AcquireExisting();
                ReadHold(lease.BasePath, lease.Identity, out var document);
                return document != null && (document.ProducerAbsent || document.Producer?.ConfirmedAbsent() == true);
            }
            catch (Exception error) when (StorageFailure(error))
            {
                return false;
            }
        }
    }
    ReplayStorageHold Persist(string path, string identity, string holdId, string reason, string mode,
        ReplayProducerProof producer = null, bool absent = false)
    {
        var document = new HoldDocument(3, identity, holdId, reason,
            DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture), mode, producer, absent);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document);
        if (bytes.Length > MaximumDocumentBytes)
        {
            throw new IOException("The storage stop hold exceeds its byte limit.");
        }
        // A crash or failure before atomic publication leaves this named pending
        // file. Existing guards survive a failed stop update or a full volume.
        using (var file = new FileStream(path + ".pending", FileMode.CreateNew, FileAccess.Write, FileShare.None,
            MaximumDocumentBytes, FileOptions.WriteThrough))
        {
            TrustedStorage.ValidateFile(path + ".pending");
            file.Write(bytes);
            file.Flush(true);
        }
        File.Move(path + ".pending", path + ".json", true);
        _observedFailure = null;
        return new(true, reason, true, document.HoldId);
    }
    static void DeleteHold(string path)
    {
        File.Delete(path + ".json");
        if (Exists(path + ".json"))
        {
            throw new IOException("The storage stop hold was not removed.");
        }
    }
    internal ReplayStorageHold ClearAfterSafeResume(ReplayStorageAssessment assessment)
    {
        lock (_gate)
        {
            var checkedAssessment = assessment == null ? null :
                ReplayStorageSafety.Assess(assessment.Capacity, assessment.Headroom);
            if (checkedAssessment == null || !checkedAssessment.HeadroomKnown || !checkedAssessment.SafeToResume)
            {
                return new(true,
                    "Explicit Resume requires current, matching qualified capacity above the stop boundary.", false);
            }
            try
            {
                using var lease = AcquireExisting();
                var held = ReadHold(lease.BasePath, lease.Identity, out var document);
                if (held.Held && document == null)
                {
                    return held;
                }
                if (document != null)
                {
                    // Only the exact, validated named hold is removed. Unknown,
                    // pending and malformed state is retained for explicit repair.
                    File.Delete(lease.BasePath + ".json");
                    if (Exists(lease.BasePath + ".json"))
                    {
                        throw new IOException("The storage stop hold was not removed.");
                    }
                }
                _observedFailure = null;
                return new(false, null, true);
            }
            catch (Exception error) when (StorageFailure(error))
            {
                return Fail("Could not clear the storage stop hold: " + error.Message);
            }
        }
    }
    ReadLease AcquireExisting()
    {
        var lease = new ReadLease();
        try
        {
            var profile = new TrustedStorage.ProfileDirectoryLease(_profileDirectory);
            lease.Profile = profile;
            lease.Identity = Native.DirectoryIdentity(profile.DirectoryPath);
            if (!Exists(_securityRoot))
            {
                return lease;
            }
            lease.Storage = TrustedStorage.Acquire(_securityRoot);
            string profiles = Path.Combine(_securityRoot, "profiles");
            if (!Exists(profiles))
            {
                return lease;
            }
            lease.Parents = TrustedStorage.PinDirectories(profiles);
            lease.BasePath = BasePath(lease.Identity);
            string lockPath = lease.BasePath + ".lock";
            if (Exists(lockPath))
            {
                lease.Lock = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
                TrustedStorage.ValidateFile(lockPath);
            }
            else if (Exists(lease.BasePath + ".json") || Exists(lease.BasePath + ".pending"))
            {
                throw new IOException("The storage stop hold has no corresponding protected lock.");
            }
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }
    string BasePath(string identity)
    {
        using var account = WindowsIdentity.GetCurrent();
        string key = account.User.Value + ":" + Purpose + ":" + identity;
        return Path.Combine(_securityRoot, "profiles",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
    }
    static ReplayStorageHold ReadHold(string path, string identity, out HoldDocument document)
    {
        document = null;
        if (path == null)
        {
            return new(false, null, true);
        }
        if (Exists(path + ".pending"))
        {
            return new(true, "A storage stop write is pending or incomplete; the hold requires repair.", true);
        }
        if (!Exists(path + ".json"))
        {
            return new(false, null, true);
        }
        TrustedStorage.ValidateFile(path + ".json");
        using var file = new FileStream(path + ".json", FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length <= 0 || file.Length > MaximumDocumentBytes)
        {
            return new(true, "The storage stop hold has an invalid document length.", true);
        }
        byte[] bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
        var root = json.RootElement;
        bool versionOne = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Version", out var version) &&
            version.TryGetInt32(out int number) && number == 1;
        bool versionThree = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Version", out var v3) &&
            v3.TryGetInt32(out int n3) && n3 == 3;
        string[] names = versionOne ? ["Version", "ProfileIdentity", "HoldId", "Reason", "StoppedAtUtc"] : versionThree
            ? ["Version", "ProfileIdentity", "HoldId", "Reason", "StoppedAtUtc", "Mode", "Producer", "ProducerAbsent"]
            : ["Version", "ProfileIdentity", "HoldId", "Reason", "StoppedAtUtc", "Mode"];
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != names.Length
            || names.Any(name => root.EnumerateObject().Count(property => property.Name == name) != 1))
        {
            return new(true, "The storage stop hold has an unknown or malformed schema.", true);
        }
        var candidate = JsonSerializer.Deserialize<HoldDocument>(bytes);
        if (candidate == null || (candidate.Version != 1 && candidate.Version != 2 && candidate.Version != 3) ||
            candidate.ProfileIdentity != identity
            || (candidate.Version >= 2 && candidate.Mode != "guard" && candidate.Mode != "stop")
            || candidate.Producer != null && !ReplayProducerProof.Valid(candidate.Producer)
            || !Guid.TryParseExact(candidate.HoldId, "N", out _) || !ValidReason(candidate.Reason)
            || !DateTimeOffset.TryParseExact(candidate.StoppedAtUtc, "O", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
        {
            return new(true, "The storage stop hold has invalid or mismatched fields.", true);
        }
        document = candidate;
        return new(true, candidate.Reason, true, candidate.HoldId);
    }
    ReplayStorageHold Fail(string reason) => _observedFailure = new(true, reason, false);
    static bool ValidReason(string reason) => !string.IsNullOrWhiteSpace(reason) && reason.Length <= 1024 &&
        !reason.Any(char.IsControl) && Encoding.UTF8.GetByteCount(reason) <= 2048;
    static bool Exists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }
    static bool StorageFailure(Exception error) => error is IOException or UnauthorizedAccessException or
        System.ComponentModel.Win32Exception
        or System.Security.SecurityException or JsonException or ArgumentException or InvalidOperationException or
            NotSupportedException;
}

internal sealed record ReplayStorageCaptureGuardResult(ReplayStorageCaptureGuard Guard, ReplayStorageHold Hold);
internal sealed class ReplayStorageCaptureGuard
{
    readonly ReplayStorageStopLatch _latch;
    readonly object _gate = new();
    bool _stopped, _completed;
    internal string HoldId
    {
        get;
    }
    internal bool Stopped
    {
        get
        {
            lock (_gate)
            {
                return _stopped;
            }
        }
    }
    internal ReplayStorageCaptureGuard(ReplayStorageStopLatch latch, string holdId)
    {
        this._latch = latch;
        HoldId = holdId;
    }
    internal void RequestStop()
    {
        lock (_gate)
        {
            _stopped = true;
        }
    }
    internal ReplayStorageHold Stop(string reason)
    {
        lock (_gate)
        {
            if (_completed)
            {
                return new(true, "This capture guard has already completed.", false);
            }
            _stopped = true; // Set before any I/O; failed persistence cannot permit normal completion.
            return _latch.Stop(reason);
        }
    }
    internal ReplayStorageHold CompleteNormally(bool producerAbsent)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return new(true, "A stopped capture guard requires explicit qualified Resume.", false, HoldId);
            }
            if (_completed)
            {
                return _latch.Read();
            }
            if (!producerAbsent)
            {
                return new(true, "Capture producer absence is unconfirmed; the guard is retained.", true, HoldId);
            }
            var result = _latch.CompleteCaptureGuard(HoldId);
            if (!result.Held)
            {
                _completed = true;
            }
            return result;
        }
    }
}



