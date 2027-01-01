# Develop F10 on Windows

Use a Git checkout on a Windows 10/11 x64 desktop. Run commands from its
root in PowerShell 7. Start with the [quick start](../README.md#quick-start).
The default development loop is **edit → run → inspect → Quit**.

| Goal | Start here |
| --- | --- |
| Check a fresh checkout | [Readiness](#inspect-development-readiness) and [SDK selection](#sdk-selection) |
| See an edit, reuse a build or change profiles | [Open Settings](#open-development-settings) and [check identity](#identify-a-desktop-build) |
| Build without opening a window | [Desktop builds and offline reuse](#desktop-builds) |
| Test a self-contained app without installing | [Publish and inspect](#application-publications) |
| Prepare for recording tests | [Engine and recording prerequisites](#prepare-a-development-recording-engine) |
| Change an installed copy | [Installation, recovery and removal](#development-installation) |
| Estimate space or preview cleanup | [Development storage](#development-storage) |

Use `Get-Help ./run.ps1 -Full` for options and examples. Substitute the
script you need. For automation, run a script with `pwsh -NoProfile -File`
and check the process exit code before using its output. Keep warnings
and the failing command with your report. A previous build can remain
on disk after a failure.

For command changes, follow [the verification requirements](coding-standards.md#development-command-requirements).
Before launching, check [test effects](../tests/test-effects.md#development-launcher).
Reserve the desktop for disruptive checks. Get approval before installing
software, changing settings or deleting retained data. Use the
[artifact preflight](../tests/artifact-lifecycle.md#before-a-trial) for
large outputs and the [recording policy](../tests/experiment-contract.md#recording-permission)
before any capture. Use disposable Windows accounts for installation tests.
Local checks cannot establish [beta or release readiness](beta-spec.md).

## Lint source files

Run these offline checks from the checkout root before submitting changes.
The first uses PowerShell 7 and the working tree. The separate formatting
and nullable check needs the [selected SDK](#sdk-selection) and the
[historical comparison commit](coding-standards.md#run-the-c-checks).

```powershell
pwsh -NoProfile -File tests/lint.ps1
if ($LASTEXITCODE) { throw 'Source conventions failed.' }
python -B tests/lint_csharp.py
if ($LASTEXITCODE) { throw 'C# formatting or nullable checks failed.' }
```

For quick feedback, pass one or more files directly to the PowerShell
checker. Run the default commands for CI scope.
See [coverage and diagnostics](coding-standards.md#check-powershell-and-c-conventions).

```powershell
pwsh -NoProfile -File tests/lint.ps1 build.ps1 tests/sdk.ps1
```

## Inspect development readiness

Run `./setup-development.ps1 -Check` from the repository root in PowerShell 7.
It reads local files without running the SDK, starting F10, preparing a
profile or downloading dependencies. For automation, use
`$report = ./setup-development.ps1 -Check -Json | ConvertFrom-Json`.
`-Json` alone also selects inspection. Exit zero means the report completed.
Read each entry's `status` and `message` to decide what to do next.

- `ready` means the checked prerequisites are present.
- `missing` means an input was absent. `invalid` means inspection failed.
- `blocked` means a known prerequisite prevents the activity.
- `unknown` means the activity requires further verification.

`sdk` includes the selected source and version when found.
`dependencies` checks NuGet markers against the ordinary Desktop project
locks. `build` also looks for Git, project files, assets and a restore
receipt. Only a build validates compilation and offline reuse.
`ui` checks for the SDK and local Desktop output on Windows, including
managed libraries and native DLLs for the host architecture listed in
`F10Recorder.Desktop.deps.json`. File presence cannot establish freshness
or a successful launch. Rebuild before inspecting edits.

UI work does not require the stock development `engine`. Even when its
files verify, `calibration` remains unknown because replay storage depends
on the build and operating conditions. `recording` can only be blocked
or unknown. Follow [test effects](../tests/test-effects.md) before live checks.

On a fresh checkout, resolve SDK errors first. Missing packages or UI
output usually need the first online `./run.ps1` or `./build.ps1`.
A blocked recording check alone need not delay UI inspection.
If a restore fails, inspect the first error with `./build.ps1 -Verbose`.
Resolve missing feeds, lock mismatches or audit failures before retrying.
Keep auditing and warnings enabled.

## Open development Settings

Run [`./run.ps1`](../run.ps1) from PowerShell 7 on a Windows desktop.
Preview effects with `-Plan`. The default builds Release, stops on a failed
build and waits for visible **F10 (Development)** Settings and a matching
paused worker. No installation or recording engine is required. Even paused
Settings can interrupt NVIDIA Instant Replay. Global shortcuts are shared.
Closing Settings hides it. Choose **Quit** from the tray before rebuilding
or use the explicit restart below. A shortcut warning means some global
bindings are unavailable. Leave the other application's settings alone.

- `./run.ps1 -Offline` rebuilds after a successful online build of the same target.
- `./run.ps1 -NoBuild` reuses existing local output, ignoring source edits.
  Rebuild if the output predates development mode. An ordinary worker on
  the selected profile must quit before the development window can open.
- `./run.ps1 -Published` verifies the latest matching publication offline,
  prints its path and build identity and opens it without a build, SDK or
  installation. Use `-Plan` to check the selection without launching.
  Republish stale inputs or pass `-Published -PackagePath <directory>` to
  inspect a specific trusted [publication](#application-publications).
  Use `-FreshProfile` to avoid sharing preferences with a different version.
  Published restart requires the same executable as the running pair.
  Quit manually before switching packages on the same profile.
- `./run.ps1 -FreshProfile` selects a new `fresh-<guid>` directory every time.
  Combine with `-NoBuild` to compare profiles on one build.
- `./run.ps1 -Restart` asks the existing paused development instance on the
  selected profile to quit, waits for both processes to exit, then rebuilds
  and verifies the replacement. Use `-Restart -NoBuild` to reuse the binary.
  A fresh profile has no previous instance. Quit other profiles sharing
  the output before rebuilding.

An ordinary conflict reports the profile, process IDs and build IDs.
Wait for recording, finalization, saves and settings changes to finish.
If the worker is disconnected, the build predates restart support or
shutdown cannot be confirmed, inspect the profile logs and quit manually.
The launcher never forces termination. A failed rebuild leaves the previous
instance stopped.

The default development profile is `artifacts/development/profiles/default`.
Its logs, status, preferences and default `buffer`, `clips` and `screenshots`
destinations are separate from installed F10. Explicit folder preferences
persist. Startup registration is disabled in development. Preserve profiles
and media when managing ignored files. See [launcher checks](../tests/test-effects.md#development-launcher)
for the isolated verification procedure.

The recorder worker owns its profile independently of the editor.
Aliases of the same directory still identify one profile. Separate profiles
isolate files, while global shortcuts and
the desktop remain shared. See [profile ownership](adr/0003-protected-profile-ownership.md)
and [development isolation](adr/0009-isolate-development-runs.md).

## Identify a Desktop build

Read the final `F10 build` JSON from [build.ps1](../build.ps1). Check
`Revision` against `git rev-parse HEAD`, then confirm `Modified`, `Configuration`,
`Target` and `Sdk`. The launcher prints the build ID with the process IDs.

**Use `--build-info` only on trusted output from the current development scripts.**
Older versions can ignore the flag and start F10 with your ordinary profile.
For legacy or unknown output, build first with `./build.ps1` in a fresh,
trusted checkout. Continue there only after the build succeeds.

These commands inspect that build without opening a profile or starting a worker.

```powershell
$sdk = ./resolve-sdk.ps1
& $sdk bin/avalonia/F10Recorder.Desktop.dll --build-info
```

For a self-contained publication use `(./verify-publication.ps1).Build`.

Compare `BuildId` with `DesktopBuild` and `WorkerBuild` in the profile's `status.json`, `Build` in `worker-status.json`, and the startup entries in `recorder.log` and `worker.log`. A missing worker identity is unknown. A reused worker can have a different build. The identifier hashes the loaded Desktop, Windows and Core module IDs. Use separate file hashes for integrity and qualification.

The modified flag includes untracked files outside Git ignores. Compare
`InputFingerprint` to distinguish successive edits on one revision. It covers
product sources, resources, project and build rules, SDK policy and lock files
using relative paths.

## SDK selection

From the repository root in PowerShell 7, run `$sdk = ./resolve-sdk.ps1`
to print the selected version and capture the absolute host path. Use
`& $sdk` in place of bare `dotnet` in [C# checks](coding-standards.md#run-the-c-checks) when the SDK is
outside PATH. The Python source and metrics checks use `pwsh` for lookup.

Resolution follows [global.json](../global.json), including stable patches
in the same feature band. The first compatible host wins in this order.

1. `$env:F10_DOTNET`, an absolute path to the host executable. An invalid
   override stops selection. Remove the variable to resume automatic selection.
2. The worktree's existing `.tools/dotnet` host.
3. The verified version under `%LOCALAPPDATA%/F10Recorder/sdk/<version>`
   on Windows. Set `F10_SDK_CACHE` to an absolute, private local directory
   to isolate the cache. Use the same directory in all participating worktrees.
4. A compatible host on PATH.

If no compatible host exists, run [`./setup-development.ps1`](../setup-development.ps1)
after approval to download the pinned SDK. A build never downloads it.
Windows x64 setup needs 3 GiB free and verifies the zip against the
[approved SHA-512](../sdk-checksums.json) before staging. Use `-ArchivePath`
for an existing zip. Setup preserves supplied
archives, failed attempts and existing versions. It removes its own
download only after successful publication. No system SDK or PATH changes
are required. Other platforms need an existing compatible host.

For frozen experiments, bind the selected tools using the
[SDK and restore rules](coding-standards.md#sdk-and-restore).

## Desktop builds

Run [`./build.ps1`](../build.ps1) from PowerShell 7 on Windows. Use
`Get-Help ./build.ps1 -Full` for options and `-Verbose` for SDK arguments.
Release and `-Configuration Debug` both write to `bin/avalonia`.
`-Clean` asks MSBuild to rebuild that configuration. It does not purge the
directory, profiles, evidence or publications. `-Publish` is separate and
uses the win-x64 locks for a self-contained publication.

Complete the [first-use setup](../README.md#quick-start) in the primary
checkout. Python checks the [shared disk budget](../tests/artifact-lifecycle.md#ordinary-development-operations)
before launching MSBuild, including publication builds. Allow 1 GiB for
checkout writes, 512 MiB for scratch, 2 GiB for an online package restore
and 64 MiB per allocation for shutdown. Shared cache and temporary volumes
count even when they differ from the checkout. The command checks free
space and growth every two seconds and on exit. Checkout outputs, the
F10Recorder-SDK directory under TEMP and package versions named by the
target locks have separate limits even on one drive. Concurrent restores
can contribute to measured growth in these shared locations. Admission
refusal leaves the previous successful build receipts in place.
The primary checkout keeps admission and settlement receipts
in `artifacts/development`. If interrupted, inspect the pending run before
retrying. A new process cannot reclaim another owner's reservation.

The command serializes builds in this checkout. Keep direct SDK commands
out of the same checkout during a build. Other checkouts can build in
parallel. They share downloaded packages under
`%LOCALAPPDATA%/F10Recorder/nuget/packages` by default. To choose another
private local cache, set `F10_NUGET_CACHE` to an absolute directory.
The build keeps CLI home, HTTP cache, intermediate files and outputs
in the checkout and restores the caller's environment on exit. Direct
`dotnet` commands use your shell's CLI and cache settings.

- Ordinary builds restore in locked mode with transitive auditing and
  warnings as errors. Follow [the lock update procedure](coding-standards.md#sdk-and-restore)
  when deliberately changing dependencies.
- Use `-NoRestore` immediately after a matching locked restore. The caller
  is responsible for keeping restore inputs unchanged.
- For disconnected work, first build online in that checkout. Repeat the
  same command with `-Offline` to reuse its last successful restore and
  audit. No fresh vulnerability data is available offline. Changes to
  the SDK, cache, target, configuration, projects, locks or restore outputs
  can require another online build. Source edits alone do not.
  Prepare ordinary and published builds separately. Signed
  notification host packaging requires a separate, fresh destination and
  its own online restore. Omit `-NoRestore` and `-Offline` for that route.

## Application publications

Allow at least 3 GiB free in the checkout.
Publication can retire older packages. Mark protected packages before publishing.
To preview the selected app after publication, run these commands in order.

```powershell
./build.ps1 -Publish
(./verify-publication.ps1).Build
./run.ps1 -Published -Plan
```

Use `./run.ps1 -Published` when ready for the same paused desktop effects
as [local Settings](#open-development-settings). Quit before switching builds.

The build stages a fresh self-contained Windows x64 package under
`bin/publications/staging`. On success it prints the package path and
atomically replaces `bin/publications/latest.json`. The selection names
the current and previous ordinary package IDs. Preserve interrupted
staging directories, pending selection files and unselected packages.
The installer and published smoke check use the selected package by
default. Republish to migrate older output. Default verification requires
the selected Git revision and a fresh digest of the Desktop, Windows,
Core and shared sources, project inputs, notices and engine pins. This
detects successive edits on a dirty checkout, including new source files.
Republish after a source change or use an explicit path for comparison.

Ordinary publication keeps the latest pair while the development
environment remains active. Only previously promoted packages with
matching file identities, sizes and hashes can rotate. At terminal
disposable closeout, apply the
[retention policy](../tests/artifact-lifecycle.md#retention-policy). The publisher preserves inventories and retirement logs beside
the packages. It warns and skips active, changed or protected packages
and retries eligible skips after a later promotion. Keep interrupted
retirements for inspection. Candidates and signed-host output stay separate.

Readers that will use a package after verification should pass
`-AcquireLease` and call `$package.Lease.Dispose()` in `finally`. While
holding that lease, put a sibling marker at `<PackagePath>.retain` for
protected evidence or `<PackagePath>.reference` for an external dependency.
Record the owner and reason there. Keep the marker until all dependencies
release the package. A marker inside a package invalidates the inventory.
After releasing the last lease and archiving your own marker, run
`./clean.ps1 -Publish -PublicationId <id>` from the producer checkout
to reassess that package alone. The selected pair and all other protections
still apply. Keep the journal and remaining files if retirement is partial.

Run [verify-publication.ps1](../verify-publication.ps1) to inspect the
selection without executing the application. Add `-PackagePath <directory>`
for a specific package or `-ExpectedEngine Stock` to require the ordinary
engine. Patched variants are `Queue`, `WindowClock` and `WindowStop`.
The verifier checks `publication.json` against assembly metadata, runtime
dependencies, Windows x64 native headers, engine pins, required notices
and each payload file's size and SHA-256. These structural checks cannot
authenticate a publisher. Only run packages from trusted builds.

Local packages allow modified sources. Add `-ReleaseCandidate` to
`-Publish` to require a clean Release build under `bin/publications/candidates`.
Use a full checkout. Ignored product inputs and inputs marked
`assume-unchanged` or `skip-worktree` prevent candidate creation.
[Signed notification host packaging](architecture.md#build-and-packaging)
remains separate. Supply the same `-NoticeHostSha256` when verifying its
explicit package path. Neither route changes the ordinary selection.

## Prepare a development recording engine

Ordinary UI work needs no engine. On Windows x64, reserve 2 GiB free on
the worktree drive and run `./setup-development.ps1 -RecordingEngine`.
Use `-ArchivePath <zip>` for an offline first setup with the approved
[FFmpeg archive](../THIRD_PARTY_NOTICES). For a patched build, pass the
same `-QueueEnginePath <exe>` to setup and build.

Setup checks the archive before extraction, then verifies both tools
before publishing the package and upstream notices in a private directory
under `artifacts/development/engines`. Rerunning setup reuses verified
files offline. Inspect them without setup using
`./development-engine.ps1 -Variant Stock` (or `Queue`, `WindowStop`,
`WindowClock`). Each variant has its own root. Both ordinary and published
development runs use the variant compiled into the build under the launching
worktree's engine directory, even for an explicit package from another checkout.
Opening Settings leaves missing engines absent. Setup never installs F10,
activates recording or changes startup. Verification alone does not
establish capture or storage readiness.

If interrupted, preserve staged files and retry. If a published engine
fails verification, preserve it and prepare in a fresh worktree.
Use the [artifact lifecycle](../tests/artifact-lifecycle.md) for retained
downloads and failed attempts.

For recording, use a supported NVIDIA GPU with NVENC and verify codec
support on the actual driver and engine. Check [storage admission](storage-admission.md)
and applicable private calibration separately. F10 ignores FFmpeg on PATH.
A rejected engine needs explicit setup or repair. Worker restarts never
download it. See [managed engine trust](adr/0002-managed-recording-engine.md).

### Qualification variants

For the Issue #83 Windows qualification build, pass `-QueueEnginePath <path-to-ffmpeg.exe>` to `./build.ps1`. It verifies the delayed desktop sampler binary against the pinned SHA-256 and includes it in the build output. Explicit setup or repair uses that binary with the inspection tool and notices from the approved base archive. Omitting the option selects the stock engine.

The [production queue patch](../patches/ffmpeg-9.0.2-queue.patch) applies to FFmpeg 9.0.2. Its [Windows layout check](../tests/ffmpeg-queue-layout.c) reads the desktop filter’s options before queue initialization, while the queue lock is held, and after teardown without opening a capture device. The [sampler checks](../tests/ffmpeg-delay-capture.c) cover long sessions, bounded queues and the clocked and legacy frame-rate paths.

For selected-window minimize testing, use the [window shutdown build](../tests/window-capture.md#window-shutdown-build) with `-QueueEnginePath`. It includes the queue patch and lets the encoder finish when a minimized window stops delivering frames. The original queue and stock builds remain separate. Each application build accepts one exact engine digest at runtime.

## Development installation

Use [install.ps1](../install.ps1) on x64 Windows only for a deliberate
per-user installation under `%LOCALAPPDATA%\F10Recorder\application`.
This transitional installer consumes a verified self-contained application.
It never builds and needs no separate runtime. It does not qualify the
[consumer installer or release](../README.md#public-release-milestones). Use `./run.ps1` for isolated UI inspection.

Quit F10 first and wait for the worker and any accepted saves to finish.
[Prepare the matching engine](#prepare-a-development-recording-engine)
in the invoking checkout, even with an explicit package.
Run `./install.ps1 -WhatIf` to validate and preview, then `./install.ps1`
to install. Both serialize across worktrees for this Windows user.
Each invocation independently verifies the selected publication and
pins its files. Republish with `./build.ps1 -Publish` if missing or stale.

Use `./install.ps1 -PackagePath <directory>` for a trusted compatible
publication from another checkout. This skips checkout freshness only.
The manifest does not authenticate the publisher. Use a separate Windows
account for a legacy installation without a verifiable manifest or for
older or unrelated revisions. Replacement requires the same or a newer
runtime and local Git history proving ancestry when revisions differ.
Use a separate Windows account for a different build of the same
revision or to replace a dirty build with a different build. Ancestry
alone cannot establish that uncommitted changes survived.

Installation requires private, unredirected storage on a fixed drive and enough free
space for a second application and engine plus 64 MiB. It verifies both
before moving either one and switches the application last. Preferences,
shortcuts, pause intent, recoverable work, media and Windows startup are
left alone. Only `-Launch` opens F10 normally and can activate recording.

- Run `./install.ps1 -Check` for application, engine, interruption and
  sign-in diagnostics. Resolve inconsistent startup in F10 explicitly.
- On staging failure, preserve the failed stage and retry installation.
  On interruption, quit F10 and use `./install.ps1 -Recover -WhatIf`,
  then `./install.ps1 -Recover` to finish the verified switch. This uses
  the pending pair, even without the original publication. Recovery requires
  a receipt identifying both previous directories or their expected absence.
  If verification fails or an older receipt lacks these identities, preserve
  both roots for inspection. Never manually combine files.
- For damaged files with an intact installation manifest, use
  `./install.ps1 -Reinstall -PackagePath <original-package>`.
  Only the identical verified publication is eligible. A missing or
  damaged manifest needs separate investigation.
- Preserve `%LOCALAPPDATA%\F10Recorder.Security` including pending,
  staging and previous directories. `./uninstall.ps1 -WhatIf` previews
  removal. Use `./uninstall.ps1` after approval. Pending recovery blocks uninstall.
  Only verified installation
  files and the sign-in entry are selected by default. Add `-RemoveSettings`
  for `settings.json`. Backups, logs, cache, media and unknown files remain.
  Uninstall refuses unexpected installation contents and changes during
  confirmation. Close readers and preserve unexpected files before retrying.
  If final cleanup fails, preserve the reported detached directories.
  A fresh install can proceed without reusing them.

## Assignment maintenance

Every completed assignment must account for its development environments
and worktree, including cancellation, abandonment and handoff.

| Disposition | Requirement |
| --- | --- |
| Retired | Verify retirement and preservation of required records and branches. |
| Intentionally retained | Record the continuing purpose, responsible owner and next review trigger. |
| Blocked | Record the blocker, responsible owner and next resolution action. |

Report engineering completion separately from maintenance completion.
Keep unresolved maintenance visible until verified retirement or an
accepted retention decision. Follow the
[retention policy](../tests/artifact-lifecycle.md#retention-policy).

Use fresh dedicated worktrees for unrelated assignments. Keep temporary
test environments, shared dependencies and durable evidence separate from
source worktrees where practical. The creator remains responsible for
disposable outputs until retirement or acknowledged handoff.

1. At development assignment startup run the [compact ledger check](../tests/artifact-lifecycle.md#assignment-startup-and-interrupted-development)
   with the verified Git common directory. Inspect only flagged operations
   and pending handoff journals. Preserve ambiguous commitments. Create
   new linked checkouts in a dedicated sibling directory outside every
   checkout. Run `python -B tests/artifact_roster.py --preflight $absolutePath`
   immediately before `git worktree add` under exclusive coordination.
   Stop on a nonzero exit. Use the same unused absolute path directly
   under the existing sibling directory. The [legacy placement exception](../tests/artifact-lifecycle.md#merged-worktrees)
   applies only when retiring existing checkouts.
   For multiple writers, record the [roster](#multi-writer-closeout) as
   writers join, including integration, CI and follow-up work.
2. Register [build consumers](#development-storage) and [publication leases](#application-publications)
   before use. Record owner, checkout, purpose and release responsibility.
   At completion, cancellation or abandonment, confirm shutdown and account
   for remaining outputs before finishing reservations. Keep successful
   engineering results independent of maintenance failures. Preserve unique
   changes, investigations, partial results and holds. Record unresolved
   items, owner and next action in the handoff even without a PR.
3. After producer release, close eligible builds under the [storage rules](#development-storage).
   The last consumer triggers pending build cleanup. It or the coordinator
   must then reassess checkout retirement, even if the producer has left.
   Release of a dependency alone never authorizes checkout removal.
4. For one [authorized linked checkout](../tests/artifact-lifecycle.md#scoped-cleanup),
   from another checkout refresh origin/main and hold exclusive assignment
   coordination throughout review and execution. Confirm the original
   session release, idle state, integration and all consumers. Revoke a
   stale release immediately. Save [compact evidence](../tests/artifact-lifecycle.md#compact-development-evidence)
   outside the target. Use a fresh release JSON directly under the primary
   checkout's ignored `artifacts/`. For example, replace these placeholders
   with independently verified values.

```json
{
  "owner": "original session", "outcome": "completed",
  "target": "D:/absolute/linked/checkout", "branch": "topic", "tip": "full SHA",
  "released": true, "idle": true, "consumers": [], "unresolved": [],
  "issue": 291, "execution": "run-01", "sha256": "external evidence digest"
}
```

Use `cancelled` or `abandoned` when appropriate. For squash or rebase,
include `integration` with the full before and after main SHAs as an array.
Keep the actual blockers in the record. A release file grants no authority.
Review its exact bytes and use its lowercase SHA-256 as `$digest`.

```powershell
python -B tests/artifact_assignment.py --release $release --digest $digest
```

Success is quiet. Keep the adjacent `.json.jsonl` audit and external
worktree journal. On a nonzero exit or interruption, inspect both, verify
Git state, reconcile transfers and issue a fresh reviewed release only
after resolution. Never replay a pending removal.

If the original owner is unavailable, preserve the commitment and recovery
records for explicit custody transfer. A designated custodian may resolve
the obligation only through an authorized recovery procedure supporting
that transfer.

If assignment retirement was interrupted, first confirm that the original
operation has stopped. Review the release, adjacent audit and any worktree
journal. Only the original assignment owner can settle the startup entry
with the release digest and the current audit's lowercase SHA-256.

```powershell
python -B tests/artifact_assignment.py --release $release --digest $digest --reconcile $auditDigest --stopped
```

This records reconciliation without moving files or removing a checkout.
Any further removal needs fresh authorization and a new release file.

On low capacity, `tests/development_command.py` accepts this same pair of
options before `--` for one authorized recovery attempt. Exclude inputs to
the new command. Admission probes actual capacity again after the attempt.
For wrappers without these options, close the eligible assignment separately
and retry admission. Report remaining headroom by volume and preserve
all other commitments. Correct underestimated plans before retrying.

### Multi-writer closeout

The coordinator must account for every assignment before reporting
closeout. Compare the roster with claims, handoffs and Git registrations.
Keep each expected entry through final verification, including missing
releases. Never derive membership from available releases or a branch
prefix. Pin final tips, reviewed heads and landing ranges independently
of the releases using the verified PR and main history. Use
`"integration": null` for direct ancestry in each expected entry.

Use the [single-checkout safeguards](#assignment-maintenance) for each
entry. Include `reviewedHead` in each release with the full, independently
verified PR head SHA. For direct integration use the verified integration
commit. For squash or rebase include `integration` as above. Use unique
external evidence per release with the exact task tip as its `build`.
Keep the roster directly under primary `artifacts/` and review its bytes
and each release digest. A partial example follows.

```json
{
  "expected": [
    {"owner": "original session", "target": "D:/worktrees/task", "branch": "topic",
     "tip": "task SHA", "reviewedHead": "PR SHA", "integration": ["before SHA", "landed SHA"]},
    {"owner": "coordinator", "target": "D:/worktrees/integration", "branch": "integration",
     "tip": "PR SHA", "reviewedHead": "PR SHA", "integration": ["before SHA", "landed SHA"]}
  ],
  "releases": [
    {"target": "D:/worktrees/task", "release": "D:/primary/artifacts/task.json", "digest": "release SHA-256"}
  ]
}
```

From a separate checkout with exclusive coordination, assess first.
Use the roster's lowercase SHA-256. Execute only authorized targets.
Omit `--target` on execution only if every eligible item is authorized.

```powershell
python -B tests/artifact_roster.py --roster $roster --digest $digest
python -B tests/artifact_roster.py --roster $roster --digest $digest --execute --target $absolutePath
```

Save the JSON report externally. Missing and blocked entries return
nonzero even when another checkout retires. Report the reason, owner
and next action separately from engineering results. Only `complete: true`
means every item has retired. On interruption follow the
[reconciliation steps](#assignment-maintenance) before a fresh release.
Keep completed entries and their original releases. A rerun verifies
their journals, evidence, sealed metadata archives, integration, retained
branches and absent checkouts without replaying removal. If the worktree
journal already records verified removal but the assignment was interrupted,
reconcile with the original owner as above and rerun assessment with the
original release. Preserve incomplete proofs for investigation.
Review the new digest after edits.

## Development storage

Retain operational ownership records, inventories, releases and journals
while required by the active command, consumer, recovery or closeout
procedure. Apply the
[retention policy](../tests/artifact-lifecycle.md#retention-policy)
after verified completion. Required records remain protected while a
roster, pending operation or supported recovery procedure depends on them.

On Windows, start with [clean.ps1](../clean.ps1). With no arguments it
reports logical bytes before cleanup. Hard links count once across roots.
Inspect `Exclusions` for duplicate, inaccessible, redirected or protected
paths. Free space can change by a different amount. Run the report again
after cleanup to include retained records and any concurrent writes.
`AuditBytes` counts local build, intermediate and HTTP cache ownership records,
inventories and retirement logs. Publication records count under `Publish`.

```powershell
./clean.ps1 -Report | ConvertTo-Json -Depth 4
./clean.ps1 -Build -WhatIf
./clean.ps1 -Publish -WhatIf
./clean.ps1 -Dependencies -WhatIf
```

After [cleanup authorization](../tests/artifact-lifecycle.md#scoped-cleanup),
omit `-WhatIf` on **one** selected scope to retire verified outputs.
`-Build` covers this checkout's idle `bin/avalonia`. `-Publish` applies
the [ordinary rotation rules](#application-publications). `-Dependencies` covers the private
NuGet HTTP cache in `.tools/nuget-http` created by online builds.
Build cleanup retains the entire output if it contains an optional
`engine/ffmpeg-queue.exe` variant. These externally supplied executables
fall outside the ordinary Desktop cleanup scope.
The next restore may download data again. Protect shared SDKs, NuGet
packages, unique inputs and active dependencies. Retire verified private
reproducible copies only with their owning disposable environment under
[scoped cleanup](../tests/artifact-lifecycle.md#scoped-cleanup).
Profiles, media, evidence and installed applications remain outside the
ordinary build sweep.

For cross-checkout use, register each consumer and purpose in the producer
before reading its output. Supply the consumer's absolute checkout path.
Holds block builds and local output removal. After **producer release**
and cleanup authorization, use `-CloseBuild` with the issue and the primary
checkout's external `artifacts/evidence` store. It also covers verified
`obj` trees of Core, Windows and Desktop. The final consumer releases its
hold when finished, triggering any pending closeout under the build lock.

```powershell
./clean.ps1 -HoldBuild -Consumer $checkout -Purpose comparison
./clean.ps1 -CloseBuild -Issue $issue -EvidenceStore $store -WhatIf
./clean.ps1 -CloseBuild -Issue $issue -EvidenceStore $store
./clean.ps1 -ReleaseBuild -Consumer $checkout -Purpose comparison
```

Inspect `Consumers`, `ClosePending`, `Evidence` and `Exclusions`. Retry
`-CloseBuild` with the same issue and store after resolving blockers.
Closeout archives the verified inventory before each removal and the
journal afterwards. A partial retirement or failed journal transfer stops
the sweep. Keep `.tools/build-close.pending.journal` with the original
log. Retry verifies the transfer even if the output tree has gone.
Reconcile partial or damaged records before proceeding.
For worktree retirement, check local records separately. Match
`bin/avalonia`, `.tools/nuget-http` and `.tools/obj-{Core,Windows,Desktop}`
owner pointers to generation IDs, receipt SHA-256 and build IDs.
New Windows build generations store the SHA-256 of the complete held
inventory in a small JSON receipt. The owner hashes that receipt.
Reuse and cleanup recompute the full inventory and check both hashes.
Older build records and publications still use full inventories.
Do not downgrade tooling mid-assignment. Older tools cannot validate
compact receipts. Keep full records for formal evidence as required.
Match each completed retirement log to its generation and archived copy.
Retain `.tools/build-<id>/manifest.json`, `build-<id>.json` plans and journal receipts,
`build-consumer-<id>.json.released` and `build-close.pending.<id>.complete`
under `.tools` until verified transfer. Account for `.tools/restore.json`,
the CLI first-use sentinel under `.tools/home/.dotnet` and the idle
`.tools/build.lock` only after all users release the checkout. Names alone
never establish ownership.

After review, transfer these records with the [assignment release](#assignment-maintenance).
Use the same issue and primary evidence store as build closeout. After the
lock closes, seal the remaining roots in a sibling of the release file
(`release.metadata.json` for `release.json`). Omit `bin` if absent.

```powershell
python -B tests/artifact_inventory.py --hash-files "$target/.tools" "$target/bin" > $seal
```

Check the full inventory and add its file's lowercase SHA-256 as `metadata`
in the release **before** reviewing the final release digest. Keep writers
excluded. The command checks file identities, completed closeout, generation
hashes, logs and archived manifests, then moves the intact directories on
the same volume to `evidence/<issue>/<execution>.metadata`. It rechecks
identities and hashes there before ordinary checkout removal. Other
ignored files and unresolved transfers need separate reconciliation.

Keep build and cache directories private to the checkout. Before sharing
an output with another checkout or retaining it for investigation, hold
`.tools/build.lock` exclusively while creating an adjacent `.reference` or
`.retain` file with the owner and reason. Release the marker only after
the final dependency ends. Follow the package [lease protocol](#application-publications) for
publications. Keep direct SDK commands out of this checkout during cleanup.

Successful builds seal new or previously verified trees. Legacy, changed,
failed or interrupted outputs may have no usable owner receipt. Preserve
them for inspection. Keep sibling ownership records, inventories and
`.retirement.log` files, including after a partial failure. A failed
removal stops the command and reports `RemovedBytes` as null (unknown).
Recheck the files and journal before acting. Never replay a journal as
a deletion list.
