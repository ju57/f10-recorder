# Actual task-root storage observations

This verification-only adapter measures a **fresh flat tiny-file root on Windows**.
It reuses `ReplayStorage.ObserveCapacity`, `Observe`, `Bytes`, `ReplayFiles` and
`Native` directory anchors. It does not change production recording/storage policy,
authenticate source media, or implement an engine/process lifecycle adapter.

```powershell
./tests/pilot-storage.ps1 -Plan
./tests/pilot-storage.ps1 -Plan -Observe -DataPath artifacts/request.json
```

Default/explicit preview returns the exact proposed host/assembly/arguments and
effects without stat/hash/resolve/build/mkdir or process/native observation.
Actual execution requires `-Observe` or `-Checks` and `-NoBuild`. Supply the
absolute pinned SDK host, this checkout's explicit task-built verification
assembly and its expected SHA-256 from the reviewed build receipt. There is no
default assembly fallback. Missing/mismatched build identity rejects before any
helper/PID/launch artifacts. Preview reports missing identity without hashing.
No PATH/engine discovery, provisioning or automatic build happens in the wrapper.

## Build and checks

Use the pinned SDK from `global.json`, an existing package cache and a dedicated
artifact output. Resolve the host before preview with `$sdk = ./resolve-sdk.ps1 -Inspect`.

```powershell
$build = Join-Path $PWD 'artifacts/pilot-storage-build'
& $sdk restore projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj --locked-mode --artifacts-path $build -p:NuGetAudit=true -p:NuGetAuditMode=all
& $sdk build projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-restore --artifacts-path $build -m:1 --disable-build-servers -p:UseSharedCompilation=false
$assembly = Join-Path $build 'bin/F10Recorder.WorkerChecks/release/F10Recorder.WorkerChecks.dll'
$assemblySha256 = (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash
./tests/pilot-storage-launch-checks.ps1
./tests/pilot-storage.ps1 -Plan -Checks -NoBuild -Sdk $sdk -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256
./tests/pilot-storage.ps1 -Checks -NoBuild -Sdk $sdk -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256
```

Set the normal SDK root, CLI home and package-cache variables consistently with
the existing local SDK/cache. No publish, RID duplication, lock update or package
provisioning is part of this route. The Windows CI job invokes the same checks
against its just-built explicit WorkerChecks assembly/hash, after the inert
launch-guard checks, and propagates both exit codes.
No hosted result is implied by a local run.

The wrapper starts only that DLL's early storage entry point through dotnet,
without a window. It records the exact invocation/PID/start time and retains
bounded raw stdout/stderr plus a receipt in new `artifacts/pilot-storage-launch-*`
files opened with CreateNew. Deadline is 55 seconds plus up to five seconds to
stop/verify the exact owned process; combined raw output is capped at 128 KiB.
There is no child tree/other-PID cleanup. Timeout, truncation or unconfirmed exit
cannot be reported as a successful observation. Only complete normally exited
child JSON is emitted as success. The helper itself spawns no processes.

The assembly is opened read-only, hashed and held against ordinary byte
write/delete for the invocation. Expected/actual matching hashes are retained in
the launch receipt. This binds a task build; it does not establish source/engine
trust or authorize arbitrary native/media work. `pilot-storage-launch-checks.ps1`
calls the wrapper in-process only: missing identity and a mismatched tiny literal
DLL sentinel reject without helper/launch artifacts. A held regular-file SDK
ancestor makes even the pre-fix negative control unable to start a host or load
any DLL. Rejections/sentinels are retained; the sentinel is never executed.

**Overall effects include writes:** initializer creates a fresh root/marker;
checks/Observe create fixed tiny nonmedia files; checks persist reports; wrapper
persists its three launch records. Observation itself opens metadata/read handles
and never writes, truncates or deletes observed files. No native UI, shortcut,
recorder, pipe, startup, NVIDIA/vendor, engine/probe, GPU or capture operation.

## Public session and bounded inventory

`PilotStorageObservation.Create(root, ReplayFiles?)` is the verification session
boundary. It restricts roots to the current checkout's `artifacts`, pins ordinary
ancestors, rejects unverified aliases/reparse ancestry and atomically creates the
root with the Windows create-directory primitive. Existing/colliding directories
or files are not reused. Marker allocation is part of the inventory; marker text
from caller JSON never establishes ownership. The creator retains the real root
identity and anchors until disposal. A rejected initializer may leave its own
partially initialized fresh root as evidence; it never deletes prior material.

`Observe(binding, declaredLeafFiles)` measures only that session's root. It
allows at most 31 declared ordinary leaf files plus its marker, each at most
1 MiB. Flat enumeration is bounded and rejects missing/unlisted/duplicate,
nested-directory or reparse entries. There is no recursive inventory. Read-only
file handles prevent write/delete while extents are observed and rechecked.
Root identity, frozen plan/source/cutoff bindings and destination volume/unit
must remain consistent. Unsupported unit sizes/aliases fail explicitly.

Complete output separates file identity, logical EOF, allocated bytes, actual
volume/allocation unit and caller-available capacity. The final capacity call
follows inventory; retained allocation already affects caller-free and must not
be subtracted again. Shared physical extents count once; contradictory shared
allocation/EOF/unit records and cross-volume surprises are incomplete results.
Native zero allocation/free is distinct from an unavailable observation.

If any member fails, `Complete=false` and `UsedBytes=null`; partial extents and
the reason remain. An observed first file followed by a denied/changed second
file can never become a cheaper complete total. No automatic retry/reset.
Native window timestamps and monotonic elapsed time/age describe only this
observation; a window over two seconds rejects. External growth after the window,
physical peak/scratch, quota enforcement and future output remain unmeasured.

`UsedBytes` covers the complete declared **flat root only**, including its marker.
Wrapper records, request/plan files, build outputs and other control artifacts
outside that root are separate retained evidence charged to the task's artifact
budget. They are not silently included in a root's native total. This slice does
not establish a complete physical allocation budget for an eventual media pilot;
that integration must account for all additional control/source/output paths and
unwritten finalization obligations. Fixture budgets do not consume or activate
the proposed 4.5 GB media experiment allowance.

## Native output and preparation assessment

`--pilot-storage-observe <request.json>` is distinct from preview. The request is
an ordinary UTF-8 JSON file under this checkout's artifacts, at most 1 MiB, with
only these fields (unknown properties are rejected):

```json
{
  "root": "ABSOLUTE FRESH ARTIFACT ROOT FROM THE PREVIEW",
  "plan_sha256": "EXACT PREVIEW DIGEST",
  "source_manifest_sha256": "64 HEX CHARACTERS, STILL SUPPLIED",
  "cutoff": "302/1"
}
```

Generate a preparation preview using that exact canonical absolute Windows root before creating
the request. Hashes must be 64 hex characters; source digest/cutoff/plan remain
opaque supplied bindings. The command atomically creates the root, marker and
two fixed literal text files (`first\n`, `second\n`), observes them and prints the
existing Python observation fields plus separate `native_storage` evidence.
It cannot open an old media root. Root/source/IDR/CSV/stream qualification is not
inferred from a hash-shaped string. Every `--pilot-storage*` option, including
bad counts/unknown routes, stays in the storage-only dispatcher and cannot fall
through to the general worker/UI/capture entry point.

Canonicalize the destination with `[IO.Path]::GetFullPath(...)` **before** making
the preview and request, and use no trailing directory separator. Unsupported
forms such as `C:/...` reject before root/fixture creation instead of silently
changing the destination to `C:\...`. A canonical native positive remains valid;
the rejection protects the preview's exact string binding.

```powershell
./tests/pilot-storage.ps1 -Plan -Observe -NoBuild -Sdk $sdk -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256 -DataPath artifacts/request.json
./tests/pilot-storage.ps1 -Observe -NoBuild -Sdk $sdk -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256 -DataPath artifacts/request.json > artifacts/native-storage.json
python -B tests/pilot_collector.py --assess artifacts/native-storage.json --root 'THE SAME ABSOLUTE ROOT'
```

Native command exit 0 means complete storage observation, 1 means incomplete,
2 means rejected input/launch. A Python assessment exit is its separate existing
storage/preparation contract. Feed only complete output to the assessment.
`provenance=caller-supplied-unverified`, `facts_verified_natively=false` and
`execution_enabled=false` remain unchanged in the assessment. A storage-eligible
toy-root example is only a contract demonstration, not complete pilot admission.

Fresh in-process native metadata has origin `native-storage`; fixtures injected
through `ReplayFiles` have origin `controlled-system-boundary`. JSON origin
labels cannot authenticate themselves after persistence. Re-reading an old
receipt performs no current OS check and its stored age does not advance.
Retain completion timestamps, source/binary/input hashes and provenance; rerun a
separately admitted observation for current facts. A snapshot cannot be rebound
to a changed supplied contract while converting it to preparation JSON.

## Frozen independent criteria mapping

| Criteria | Implementation/controlled checks and remaining limits |
| --- | --- |
| N01/N01b | Inert preview; explicit path/expected hash required before launch, mismatches reject without helper/PID; separate native route and fail-closed dispatcher. |
| N02 | Real fresh-root volume/unit/free and literal EOF/byte preservation, including marker allocation. |
| N03 | Separate native/controlled/supplied domains; forged request labels reject; Python flags stay false. |
| N04/N04b | Atomic creator, anchors, root identity, immutable bindings/snapshot conversion; noncanonical request roots reject before initialization. |
| N05 | Known-zero vs unavailable; missing/regular-file ancestry, invalid unit and lexical aliases reject. Physical permission/reparse/mount changes deferred. |
| N06 | Positive two-file control then second-file denial/change retains partial provenance with null total. |
| N07 | Controlled shared extents count once; allocation/EOF contradictions reject. No actual links created. |
| N08/N09 | Existing preparation arithmetic/reserve policy unchanged; native-to-assess format demonstration does not promote execution or full-budget proof. |
| N10 | Finite flat root, tiny files, unchanged bytes and retained failures. No recursive inventory or physical exhaustion. |
| N11 | Exact native interval/IDs, source/build/command receipts and bounded serialization/output; persistence/cleanup failures cannot be success. Old JSON stays supplied. |
| N12/N13 | Engine/process/trust/lease/producer cleanup adapters deferred. Wrapper only supervises its own nonmedia verification invocation. |
| N14 | Existing project links/seams reused; early kernel-storage route, maintained headless CI check, no production policy changes. |
| N15 | No system-audio/NVENC/source-clock/IDR/CSV/speed/tail/physical-peak/margin or release qualification. This check alone cannot satisfy the original #13 criteria. It leaves #12 and all release gates, including G-CAP, open. |

## Launch effects

These route-specific declarations are indexed by [test-effects.md](test-effects.md).
Read the selected route's complete effects and bounds before execution.

### ./tests/pilot-storage.ps1 -Plan

`./tests/pilot-storage.ps1 -Plan` (also the default) only describes the storage
route, without target stat/hash/build/mkdir or process/native observation.
Explicit `-Checks/-Observe -NoBuild` uses the task-built WorkerChecks DLL's early
storage-only entry point through the explicit pinned dotnet host. Execution
requires an explicit assembly path/reviewed SHA256; own-DLL hashing precedes
launch, missing/mismatched identities reject without a helper/PID. Inert
`pilot-storage-launch-checks.ps1` invokes rejection/preview cases in-process with
a harmless mismatched sentinel and impossible SDK path, never loading a DLL.
Overall effects
include fresh owned-root/marker/tiny-text initialization and bounded retained
report/launch-record writes; native metadata observation itself is read-only.
The wrapper limits its sole owned invocation to60seconds/128KiB, records exact
identity/exit and retains failures. The helper spawns no nested child and opens
no worker/UI/shortcut/engine/probe/GPU/capture/startup/vendor route. No prior
root/file is reused or deleted. See [actual tiny-root storage](pilot-storage.md)
for the bounded inventory, mixed provenance and deferred media/process domains.
