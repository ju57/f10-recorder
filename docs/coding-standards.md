# F10 coding standards

Use these conventions for new and changed code. Keep unrelated formatting and migrations out of the diff. The [glossary](../GLOSSARY.md) defines names, the [ADRs](adr/) explain design decisions and the [beta specification](beta-spec.md) owns product requirements.

## Choose the owner first

| If the change concerns | Put it in | Check it with |
| --- | --- | --- |
| Portable settings rules, interval selection, clock arithmetic or media parsing | [Core](../projects/F10Recorder.Core/) | [CoreChecks](../projects/F10Recorder.CoreChecks/) with deterministic inputs |
| Capture, audio devices, native handles or engine interaction | [Windows](../projects/F10Recorder.Windows/) | Focused [worker](../projects/F10Recorder.WorkerChecks/) or [loopback](../projects/F10Recorder.LoopbackChecks/) checks |
| Avalonia controls, commands and worker integration | [Desktop](../projects/F10Recorder.Desktop/) | Presentation checks and the affected native flow from [test effects](../tests/test-effects.md) |

Inspect the consuming project files before changing linked files under `src/`. For example, [Settings.cs](../src/Settings.cs) compiles into [Core](../projects/F10Recorder.Core/F10Recorder.Core.csproj). Keep platform discovery outside portable validation. Pass the discovered values to the rule so tests can supply them directly.

Keep capture and export alive independently of UI controls. Send commands asynchronously and display worker results on the UI thread. Keep frame buffers, blocking I/O and waits for worker shutdown off that thread.

## Write readable C#

- Follow [.editorconfig](../.editorconfig) and [.gitattributes](../.gitattributes). Use four spaces, one statement per line and braces on their own lines around control flow, including single statements. Match the file's namespace style. Aim for 120 columns, wrapping long calls and object initializers at logical boundaries.
- Use PascalCase for types, methods, properties and constants, an `I` prefix for interfaces, and camelCase for parameters and locals. Name private instance fields `_camelCase` and private static fields `s_camelCase`. Keep names fixed by contracts, including serialization and native interop. Leave unrelated legacy names alone.
- Name functions for their effect and booleans as predicates such as `canSave`. Prefer focused methods, early returns and pure rules with explicit inputs. Explain the constraint behind a non-obvious branch, lock or limit.
- Use the narrowest useful visibility. Keep implementation types internal. Prefer immutable inputs and group related values in a named type when swapping them could change the result. A `readonly` reference still allows mutation of the referenced object.
- Start new C# files under `projects/` and `src/` with `#nullable enable` on the first line. Model absence explicitly, for example `string?` for an optional label. Validate external data at entry. Avoid using `!` to silence a warning without establishing why the value exists. Migrate legacy files separately.
- Name units and clock domains at boundaries. In [ReplaySaveClock](../src/ReplaySaveClock.cs), `triggerQpc` and `EpochQpc` share a counter. Subtract them before converting the elapsed ticks to seconds using the counter frequency. Keep wall time for human timestamps.

## Handle asynchronous work and errors

- Return `Task` or `Task<T>` for asynchronous operations and use the `Async` suffix unless an existing contract fixes the name. Reserve `async void` for callbacks that require it. Observe their failures at the callback boundary. Give background work an owner that observes completion, errors and shutdown.
- Await work without blocking the UI with `.Result`, `.Wait()` or `.GetAwaiter().GetResult()`. Forward the caller's cancellation token when supported. If an operation must finish despite cancellation, make that choice explicit and explain the boundary. Consume a `ValueTask` only once.
- Catch specific exceptions where recovery is possible. Distinguish cancellation from failure, preserve the stack with `throw;` when rethrowing, and give the caller an actionable diagnostic. Explain intentionally ignored failures. Avoid repeated logging on every captured frame.

## SDK selection

From the repository root in PowerShell 7, run `$sdk = ./resolve-sdk.ps1`
to print the selected version and capture the absolute host path. Use
`& $sdk` in place of bare `dotnet` in the checks below when the SDK is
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

Only [explicit setup](../setup-development.ps1) downloads a missing SDK.
Windows x64 setup needs 3 GiB free and verifies the zip against the
[approved SHA-512](../sdk-checksums.json) before staging. Update this
digest independently from the Microsoft release checksum when changing
the pin. Use `-ArchivePath` for an existing zip. Setup preserves supplied
archives, failed attempts and existing versions. It removes its own
download only after successful publication. No system SDK or PATH changes
are required. Other platforms need an existing compatible host.

Use `./resolve-sdk.ps1 -Inspect` for a file-only lookup before preparing
a frozen plan. Recheck the selected host against the reviewed inputs
before execution. When a producer records its own host (for example
WorkerChecks using `Environment.ProcessPath`), launch through the single
reviewed absolute `dotnet.exe` binding. Prepare those plans with
`& $sdk <path-to-WorkerChecks.dll> <arguments>` so the producer records
the selected host. The counterfactual Python pilots
also resolve the host only during preparation. Changing PATH or an override
does not redirect a frozen launch.

Plans that invoke the resolver **during execution** must bind `resolve-sdk.ps1`,
`sdk-policy.ps1`, `global.json` and `sdk-checksums.json` alongside the host.
The precision controller also binds `tests/sdk-verification.ps1`.
Regenerate and review a plan if any input changes or a binding is missing.
Run `./tests/sdk.ps1` for offline fixture checks under ignored `artifacts/`.

## Desktop builds

Run [build.ps1](../build.ps1) from PowerShell 7 on Windows. Use
`Get-Help ./build.ps1 -Full` for options and `-Verbose` for SDK arguments.
Release and `-Configuration Debug` both write to `bin/avalonia`.
`-Clean` asks MSBuild to rebuild that configuration. It does not purge the
directory, profiles, evidence or publications. `-Publish` is separate and
uses the win-x64 locks for a self-contained publication.

The command serializes builds in this checkout. Keep direct SDK commands
out of the same checkout during a build. Other checkouts can build in
parallel. They share downloaded packages under
`%LOCALAPPDATA%/F10Recorder/nuget/packages` by default. To choose another
private local cache, set `F10_NUGET_CACHE` to an absolute directory.
CLI home, intermediate files and outputs stay in the checkout.

Desktop depends on Windows, which depends on Core. The build uses one
MSBuild node (`-m:1`) because those projects compile in sequence.
The compiler can still use multiple threads.
`--disable-build-servers` ignores persistent build servers and
`-p:UseSharedCompilation=false` keeps C# compilation out of the shared
compiler server. When comparing settings, keep restore time separate
and measure both elapsed time and peak memory across concurrent builds.
Avoid shutting down servers that other checkouts may be using.

- Ordinary builds restore in locked mode with transitive auditing and
  warnings as errors. To change dependencies deliberately, edit the project
  and run `dotnet restore projects/F10Recorder.Desktop --force-evaluate`
  and again with `-r win-x64` using the selected SDK. Review and commit
  both sets of lock changes with the project. Verify both build targets.
- Use `-NoRestore` immediately after a matching locked restore. The caller
  is responsible for keeping restore inputs unchanged.
- For disconnected work, first build online in that checkout. Repeat the
  same command with `-Offline` to reuse its last successful restore and
  audit. No fresh vulnerability data is available offline. Changes to
  the SDK, cache, target, configuration, projects, locks or restore outputs
  can require another online build. Source edits alone do not. Signed
  notification host packaging requires a separate, fresh destination and
  its own online restore. Omit `-NoRestore` and `-Offline` for that route.

Run [tests/build.ps1](../tests/build.ps1) with network access for the
build command checks. It creates two local checkouts of HEAD under
`artifacts/`, overlays the current build scripts and checks cleanup in
the second checkout. No application window or capture session is needed.

### Development storage

On Windows, start with [clean.ps1](../clean.ps1). With no arguments it
reports logical bytes before cleanup. Hard links count once across roots.
Inspect `Exclusions` for duplicate, inaccessible, redirected or protected
paths. Free space can change by a different amount. Run the report again
after cleanup to include retained records and any concurrent writes.
`AuditBytes` counts retained local build and HTTP cache ownership records,
inventories and retirement logs. Publication records count under `Publish`.

```powershell
./clean.ps1 -Report | ConvertTo-Json -Depth 4
./clean.ps1 -Build -WhatIf
./clean.ps1 -Publish -WhatIf
./clean.ps1 -Dependencies -WhatIf
```

Omit `-WhatIf` on **one** selected scope to retire verified outputs.
`-Build` covers this checkout's idle `bin/avalonia`. `-Publish` applies
the ordinary rotation rules below. `-Dependencies` covers the private
NuGet HTTP cache in `.tools/nuget-http` created by online builds.
Build cleanup retains the entire output if it contains an optional
`engine/ffmpeg-queue.exe` variant. These externally supplied executables
fall outside the ordinary Desktop cleanup scope.
The next restore may download data again. SDKs and extracted NuGet packages
can serve other checkouts and remain protected. Project intermediates,
profiles, media, evidence and installed applications are outside the sweep.

Keep build and cache directories private to the checkout. Before sharing
an output with another checkout or retaining it for investigation, hold
`.tools/build.lock` exclusively while creating an adjacent `.reference` or
`.retain` file with the owner and reason. Release the marker only after
the final dependency ends. Follow the package lease protocol below for
publications. Keep direct SDK commands out of this checkout during cleanup.

Successful builds seal new or previously verified trees. Legacy, changed,
failed or interrupted outputs may have no usable owner receipt. Preserve
them for inspection. Keep sibling ownership records, inventories and
`.retirement.log` files, including after a partial failure. A failed
removal stops the command and reports `RemovedBytes` as null (unknown).
Recheck the files and journal before acting. Never replay a journal as
a deletion list. [tests/clean.ps1](../tests/clean.ps1) exercises
the command offline with disposable Windows fixtures under `artifacts/`.

### Application publications

Run `./build.ps1 -Publish` with at least 3 GiB free in the checkout.
The command stages a fresh self-contained Windows x64 package under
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

Ordinary publication keeps the latest pair per worktree. Only previously
promoted packages with matching file identities, sizes and hashes can
rotate. The publisher preserves inventories and retirement logs beside
the packages. It warns and skips active, changed or protected packages
and retries eligible skips after a later promotion. Keep interrupted
retirements for inspection. Candidates and signed-host output stay separate.

Readers that will use a package after verification should pass
`-AcquireLease` and call `$package.Lease.Dispose()` in `finally`. While
holding that lease, put a sibling marker at `<PackagePath>.retain` for
protected evidence or `<PackagePath>.reference` for an external dependency.
Record the owner and reason there. Keep the marker until all dependencies
release the package. A marker inside a package invalidates the inventory.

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
[Signed notification host packaging](architecture.md#build-and-packaging)
remains separate. Supply the same `-NoticeHostSha256` when verifying its
explicit package path. Neither route changes the ordinary selection.

Run [tests/publication.ps1](../tests/publication.ps1) in a disposable Windows
checkout with the selected SDK. It retains altered copies and failed
publications, exercises interrupted selection and never opens a window.
Run [tests/publication-rotation.ps1](../tests/publication-rotation.ps1)
for successive edits, shared readers and protected history. It retires
ordinary packages, so use a disposable checkout. Both checks accept
`-Offline` after a successful ordinary online `-Publish`.

## Development installation

Use [install.ps1](../install.ps1) on x64 Windows only for a deliberate
per-user installation. Use `./run.ps1` for isolated UI inspection.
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
  the pending pair, even without the original publication. If verification
  fails, preserve both roots for inspection. Never manually combine files.
- For damaged files with an intact installation manifest, use
  `./install.ps1 -Reinstall -PackagePath <original-package>`.
  Only the identical verified publication is eligible. A missing or
  damaged manifest needs separate investigation.
- Preserve `%LOCALAPPDATA%\F10Recorder.Security` including pending,
  staging and previous directories. `./uninstall.ps1 -WhatIf` previews
  removal. Pending recovery blocks uninstall. Only verified installation
  files and the sign-in entry are selected by default. Add `-RemoveSettings`
  for `settings.json`. Backups, logs, cache, media and unknown files remain.
  Uninstall refuses unexpected installation contents and changes during
  confirmation. Close readers and preserve unexpected files before retrying.
  If final cleanup fails, preserve the reported detached directories.
  A fresh install can proceed without reusing them.

In a disposable Windows checkout after publication and engine setup, preview
[tests/install.ps1](../tests/install.ps1) with `-Plan`, then run it
without that switch. It redirects LOCALAPPDATA to a fresh directory
under `artifacts/`, temporarily adds source and payload markers, exercises
concurrent previews and retains two application copies. It intercepts
launch requests without starting F10. Allow 2 GiB beyond setup and publication.
Pass `-OlderPackage <directory>` for an earlier revision. To check
cross-worktree replacement, publish with a local source change in a
second trusted checkout of the same revision and pass its root via
`-DirtyCheckout`. This retains a third installation. Use `-CheckStartup`
only in a disposable Windows account to compare the sign-in entry
after default installation and at completion.

Preview [recovery checks](../tests/install-recovery.ps1) with
`./tests/install-recovery.ps1 -Plan`, then run without `-Plan`. Allow
3 GiB more for retained staging, installation and recovery fixtures.
This exercises real file locks, damage, repair and read-only uninstall
previews. Supply `-CheckStartup` only in a disposable Windows account.
Both tests redirect LOCALAPPDATA, intercept launches and leave evidence
under `artifacts/`.

For [uninstall checks](../tests/uninstall.ps1), preview
`./tests/uninstall.ps1 -Installed -Plan` before dropping `-Plan`. This
installs and removes a separate disposable pair, intercepts registry
access and retains preservation sentinels. Allow another 1 GiB.
Omit `-Installed` for the synthetic profile and registry checks alone.

## Prepare a development recording engine

Ordinary UI work needs no engine. On Windows x64, reserve 2 GiB free on
the worktree drive and run `./setup-development.ps1 -RecordingEngine`.
Use `-ArchivePath <zip>` for an offline first setup with the approved
[FFmpeg archive](../THIRD_PARTY_NOTICES). For a patched build, pass the
same `-QueueEnginePath <exe>` to setup and build. The
[approved SHA-256 digests](../engine-checksums.json) must match
[the worker](../src/MediaDependency.cs) and the
[Windows project](../projects/F10Recorder.Windows/F10Recorder.Windows.csproj).
Update them together when changing a trusted input.

Setup checks the archive before extraction, then verifies both tools
before publishing the package and upstream notices in a private directory
under `artifacts/development/engines`. Rerunning setup reuses verified
files offline. Inspect them without setup using
`./development-engine.ps1 -Variant Stock` (or `Queue`, `WindowStop`,
`WindowClock`). Each variant has its own root. Setup never installs F10,
activates recording or changes startup. Verification alone does not
establish capture or storage readiness.

If interrupted, preserve staged files and retry. If a published engine
fails verification, preserve it and prepare in a fresh worktree.
Use the [artifact lifecycle](../tests/artifact-lifecycle.md) for retained
downloads and failed attempts. Run `./tests/development-engine.ps1`
for offline Windows fixtures with inert binaries.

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
Run [the diagnostics fixtures](../tests/development-check.ps1) offline
with `./tests/development-check.ps1`.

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

## Run the C# checks

Use the [pinned SDK](../global.json) on PATH from the repository root.

| Purpose | Route |
| --- | --- |
| Reproduce CI for affected C# changes | Run the source check below, build the consuming projects and run the [locked Release build and Guards](#check-product-behaviour). |
| Exercise the local app or worker | Use [`./build.ps1`](../build.ps1) for `bin/avalonia`. Some launchers already run it. Check their plan first. |
| Verify a C# change through the running app | Use both routes on the same candidate. Verify the launched binaries and record any custom variant. |

[Core checks on Ubuntu](../.github/workflows/ci.yml) run the same source check.

```sh
python tests/lint_csharp.py
```

The [checker](../tests/lint_csharp.py) compares paths against the fixed pre-adoption commit `be2a00d`. Use a checkout containing that commit. It checks tracked and non-ignored untracked C# files under `projects/` and `src/` that were absent there. New files stay covered in later changes. Moving a legacy file to a new path opts it in. Existing paths remain exempt from this formatting and nullable migration.

The check requires the nullable directive, a final newline and clean `dotnet format whitespace` output. It verifies temporary copies. To format a new file, run `dotnet format whitespace --folder --include projects/F10Recorder.Core/Example.cs` with its actual path. Review the diff before staging.

Build the consuming project too. [Project builds](../projects/Directory.Build.props) treat warnings as errors. Analyzer rules apply to compiled code including existing files.

| Diagnostic | What to fix | Scope |
| --- | --- | --- |
| CA2012 | Unsafe consumption of a ValueTask | projects and src |
| CA2200 | Lost stack information on rethrow | projects and src |
| CA2016 | Missed cancellation forwarding | Core, Windows, Desktop and src |

Private field naming and brace insertion are editor suggestions. Reviewers check those conventions, resource ownership, thread boundaries and replay behaviour. Fix the cause of failures. Before adding any suppression, weakening enforcement or reducing coverage, obtain [explicit owner approval](../README.md#protected-changes). Explain the approved exception in review.

### Identify a Desktop build

The final `F10 build` line from [build.ps1](../build.ps1) contains JSON from the built application. To inspect an existing build without opening a profile or starting the worker, run `dotnet bin/avalonia/F10Recorder.Desktop.dll --build-info` with the selected SDK. For a self-contained publication use `(./verify-publication.ps1).Build`.

Compare `BuildId` with `DesktopBuild` and `WorkerBuild` in the profile's `status.json`, `Build` in `worker-status.json`, and the startup entries in `recorder.log` and `worker.log`. A missing worker identity is unknown. A reused worker can have a different build. The identifier hashes the loaded Desktop, Windows and Core module IDs. Use separate file hashes for integrity and qualification.

The assembly records the Git revision and modified state at build time, including untracked files outside Git ignores. The input fingerprint covers product sources, resources, project and build rules, SDK policy and lock files using relative paths. Configuration, target runtime and SDK are reported separately. In a clean, disposable Windows worktree with a restored Release build, run [tests/build-identity.ps1](../tests/build-identity.ps1) to check successive temporary source and resource edits, binary reuse and restoration.

## Check product behaviour

From the repository root on Windows, build the Release app before running the [product checks](../tests/Guards/Program.cs). These checks use the SDK compiler and the evaluated project inputs, including linked source. They inspect the ordinary Release configuration. Check other build variants separately when affected.

```sh
dotnet restore projects/F10Recorder.Desktop/F10Recorder.Desktop.csproj --locked-mode
dotnet build projects/F10Recorder.Desktop/F10Recorder.Desktop.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true
dotnet run --project tests/Guards -c Release
```

[Windows CI](../.github/workflows/ci.yml) runs the same checks. Unlike the new-file formatting check, these [rules](../tests/Guards/Rules.cs) apply inside existing product files.

| Area | Blocking check |
| --- | --- |
| Dependencies | Core targets portable .NET 10 with no project references. Windows may reference Core. Desktop may reference Windows and Core. Only Desktop may take direct Avalonia packages. |
| Platform boundaries | Core cannot declare P/Invoke or COM imports or directly use identified Windows, registry, native loader or Avalonia types. |
| Asynchronous work | Desktop cannot introduce synchronous task waits, including `Task.Result` and task awaiter `GetResult()`. This covers Desktop helpers too. |
| Failures and capacity | Reject empty catch-all and empty `System.Exception` handlers and calls to `Channel.CreateUnbounded`. |
| Diagnostics | Keep analyzers and warnings as errors enabled. Check warning pragmas, suppression attributes and project warning exclusions. |
| Replay | Inspect actual segment output arguments for all three codecs with synthetic input and real-input command variants with and without system audio. Reject `-segment_wrap`. The test constructs commands without recording. |

The [baseline](../tests/Guards/baseline.txt) identifies existing cases by operation, location and count. It includes a bounded command-line wait before UI startup. A changed operation may need reassessment. Delete the matching entry when fixing a finding. Duplicate, new and stale entries fail. Never regenerate the baseline to clear CI. Follow the [owner approval process](../README.md#protected-changes) for exceptions. Every new rule needs a passing example and a failing example in the [sensitivity tests](../tests/Guards/GuardTests.cs).

Inspect advisories about allocations, waits, I/O, task creation and logging in the audio capture loop and packet handlers. Review other capture paths manually for the same costs, uncontrolled background work and unbounded queues. Measure before claiming an improvement. These diagnostics identify review sites and cannot establish a performance regression.

## Keep the design proportionate

Start with the simplest change that meets the current behaviour and failure cases. Explain the current need for a new interface, factory, dependency injection framework or external package. Prefer an existing .NET facility when it meets the requirements. Reviewers should ask which concrete boundary, test seam or alternative implementation justifies the extra code. Defer speculative extension points.

## Preserve identity and lifetime

- Separate persisted intent, applied values and transient identities. A saved preference can be pending. Bind the selected window to its original lifetime. Windows can reuse the same numeric handle for a replacement window. A device label can match multiple endpoints. Test replacement and loss without silently widening capture.
- Keep profile ownership and control access within the [account boundary](adr/0001-windows-account-security-boundary.md). Follow the [profile lease rules](adr/0003-protected-profile-ownership.md) across aliases and sessions. Use the [managed engine](adr/0002-managed-recording-engine.md).
- Identify who releases every handle, buffer, reservation and temporary file. Use scoped disposal for local resources. When transferring ownership to queued work, cover rejection, cancellation, failure and normal completion. Retain shared inputs until the last reader releases them.
- Make competing state transitions explicit. Keep locks short, keep callbacks outside critical sections where possible and avoid waiting for external work under a lock. Bound queues and background work. Define what the caller sees when capacity runs out.
- Validate lengths, offsets and counts before allocating or seeking. Check arithmetic for overflow. Reject incomplete data with an actionable diagnostic. After publication, report cleanup problems separately and keep the save successful. Before publication, report Failed if uncertain resource release prevents confirming a cancellation or skip.

## Review a replay change

Use the [session ownership decision](adr/0005-replay-save-and-session-ownership.md), [save validation contract](replay-save-validation.md) and [storage admission rules](storage-admission.md) together.

1. Freeze the original request identity, time, source, session, policy and destination. Use the shared acquisition clock for audio and video. Protect independently decodable completed segments before pruning or export. Never use `-segment_wrap`.
2. Keep a published checkpoint in the buffer. While A exports, queue new-footage save B in the same capture session with at least one second of footage after A's requested endpoint. If A fails before publication, B starts at the prior checkpoint. Change only A's outcome to successful publication and verify B starts at A's endpoint. Protect enough history for either outcome.
3. Test cancellation on both sides of publication. A canceled job leaves the checkpoint unchanged. Once the final file is published, preserve Saved even if cancellation arrives or the notice fails. Check the file, the result and the owning session's checkpoint together. See [queue implementation](../projects/F10Recorder.Windows/ReplayCache.Queue.cs) and [ownership checks](../tests/replay-ownership.md).

## Make verification reproducible

- In scripts, declare inputs and output locations, check native exit codes and return failure on invalid or incomplete results. Keep evidence separate from user media. Restrict cleanup to owned resources and preserve failed results.
- Pair a behavior change with a check that distinguishes the previous behavior from the new one. Include the relevant boundary or failure case. For audio layout changes, verify the exported track count, order, timing and independently decoded content. Distinguish known silence from missing or corrupt audio.
- Exercise the application path early for product changes. Keep release qualification separate unless assigned.
- Follow the [build routes](#run-the-c-checks) and applicable [CI commands](../.github/workflows/ci.yml). Keep dependency changes and corresponding lock files together. Follow [recording permission](../tests/experiment-contract.md#recording-permission) and [artifact limits](../tests/artifact-lifecycle.md#before-a-trial).
- For performance claims report end-to-end request-to-publication latency alongside capture CPU, GPU, RAM and disk I/O. Include work moved to acquisition or background preparation. State the tested build, duration, workload and evidence limits.

When a change introduces a shared product term or changes its meaning, update the glossary in the same change. Keep implementation details in code or [architecture](architecture.md). Flag conflicts with an ADR for explicit resolution.
