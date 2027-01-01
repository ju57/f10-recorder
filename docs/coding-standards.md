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

## Development command requirements

The [development guide](development.md) owns local development commands.
Preserve the following requirements when changing public commands.
Preview supported plans, check [effects](../tests/test-effects.md)
and follow [artifact safeguards](../tests/artifact-lifecycle.md) for all
verification routes below. Retain failed and inconclusive evidence.

### SDK and restore

Keep [SDK selection](development.md#sdk-selection) consistent with
[global.json](../global.json). Verify SDK archives against
[sdk-checksums.json](../sdk-checksums.json) before activation.
Update this digest independently from the Microsoft release checksum
when changing the pin.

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

Desktop depends on Windows, which depends on Core. The build uses one
MSBuild node (`-m:1`) because those projects compile in sequence.
The compiler can still use multiple threads.
`--disable-build-servers` ignores persistent build servers and
`-p:UseSharedCompilation=false` keeps C# compilation out of the shared
compiler server. When comparing settings, keep restore time separate
and measure both elapsed time and peak memory across concurrent builds.
Avoid shutting down servers that other checkouts may be using.

Ordinary builds restore in locked mode with transitive auditing and
warnings as errors. To change dependencies deliberately, edit the project
and run `dotnet restore projects/F10Recorder.Desktop --force-evaluate`
and again with `-r win-x64` using the selected SDK. Review and commit
both sets of lock changes with the project. Verify both build targets.

Run [tests/build.ps1](../tests/build.ps1) with network access for the
build command checks. Verify locked restore, offline behavior, independent
development environments, build identity, consumer protection, cleanup
and expected failures. Preserve meaningful integration coverage.
No application window or capture session is needed.

### Disposable test environments

On Windows initialize the [shared ledger](../tests/artifact-lifecycle.md#shared-disk-reservations)
once before the development checks. Build and visible launcher checks use
two working copies of HEAD with independent indexes and shared Git objects.
The build check overlays the scripts under test and uses one private package
cache because it deliberately damages package files. Allow 4 GiB per
scenario plus build admission. Supply a compatible SDK through the shared
cache, PATH or `F10_DOTNET`.

The [fixture runner](../tests/install_fixture.py) also manages the SDK,
diagnostic, engine, cleanup and non-visible launcher checks on Windows.
A passing check verifies the fixture again under exclusive handles before
retiring it. All passing Windows fixtures, including installation and
publication checks, keep the result with its inventory digest, owner,
logs and cleanup journals. The evidence receipt omits the duplicate
payload listing. Failed checks keep the full inventory. Inspect the
reported execution and retained diagnostics on failure.
Use the [recovery procedure](#recording-engine-and-installation) only
after resolving the cause and verifying all remaining contents. On Linux
the launcher, SDK and diagnostic fixtures remain under caller management.

Use the smallest fixture that faithfully exercises the behavior. Prefer
synthetic inputs, temporary directories and compatible immutable builds
where they preserve coverage. Use real builds, publications, installations
and isolated repositories when the behavior requires them.

Full repository cloning and nested repository creation require a specific
test need. Preserve real Git identity, isolation, compilation, recovery
and concurrency checks where relevant.

When testing operations that remove, replace or interrupt existing resources,
consider changes during confirmation, busy resources, partial failure, late
arrivals and retry. Verify the resulting state, preservation of unrelated
resources and safe recovery where applicable.

The creating test owns its disposable environment through retirement or
acknowledged handoff. Declare expected modifications, isolate destructive
cases from shared inputs and apply the
[retention policy](../tests/artifact-lifecycle.md#retention-policy).

Extend existing checks to verify that repeated equivalent workflows
leave no unnecessary disposable environments or unbounded retained
outputs. Include successful closeout, unexpected failures, interruption
and recovery.

Reuse existing maintenance, reservation and verification mechanisms.
Prefer removing unnecessary artifact creation and consolidating existing
responsibilities before adding infrastructure. Keep development
maintenance separate from recording and replay runtime paths.

### Desktop identity and launch

Keep development profiles separate from user data. Require a matching
paused editor and worker before reporting a successful launch. Recheck
ownership and pending work before any restart. Never force shutdown.
Follow [launcher checks](../tests/test-effects.md#development-launcher)
for both ordinary and published output.

In a clean, disposable Windows worktree with a restored Release build, run [tests/build-identity.ps1](../tests/build-identity.ps1) to check successive temporary source and resource edits, binary reuse and restoration.

Run [the diagnostics fixtures](../tests/development-check.ps1) offline
with `./tests/development-check.ps1`.

### Publication and retirement

Verify architecture, source and payload identity, engine pins and notices
before promotion. Keep candidates and signed notification hosts separate.
Preserve the selected pair during active development, required evidence,
external references and active users. Apply the
[retention policy](../tests/artifact-lifecycle.md#retention-policy)
at terminal disposable closeout.
Require proof of ownership and unchanged file identities before retirement.
Follow [the reader protocol](development.md#application-publications)
and [storage safeguards](development.md#development-storage).

Preview [publication](../tests/publication.ps1) and
[rotation](../tests/publication-rotation.ps1) checks with `-Plan`.
By default each uses an isolated Windows checkout of HEAD and retires
the publisher, including its final comparison packages, after success.
Allow 4 GiB plus build admission. Preserve failed checks, real interrupted
publications and ambiguous outputs.

Use a prepared disposable checkout for `-Offline` after a successful
online `-Publish`, or for rotation with a trusted linked
`-ConsumerCheckout`. These modes exercise existing checkout state and
leave it under caller ownership. Rotation may retire ordinary packages.

Run [tests/clean.ps1](../tests/clean.ps1) offline with disposable Windows
fixtures under `artifacts/`.

### Recording engine and installation

The [approved SHA-256 digests](../engine-checksums.json) must match
[the worker](../src/MediaDependency.cs) and the
[Windows project](../projects/F10Recorder.Windows/F10Recorder.Windows.csproj).
Update them together when changing a trusted input.

Run `./tests/development-engine.ps1` for offline Windows fixtures with
inert binaries. Preserve current-user controls, profile preferences, media,
startup and recovery during replacement. Require verified application and
engine inputs and refuse ambiguous downgrades. Check [recovery and removal](development.md#development-installation)
in disposable environments.

In a disposable Windows checkout after publication and engine setup, preview
[tests/install.ps1](../tests/install.ps1) with `-Plan`, then run it
without that switch. It redirects LOCALAPPDATA to a fresh directory
under `artifacts/`, temporarily adds source and payload markers, exercises
concurrent previews and stages two application copies. It intercepts
launch requests without starting F10. Allow 2 GiB beyond setup and publication.
Pass `-OlderPackage <directory>` for an earlier revision. To check
cross-worktree replacement, publish with a local source change in a
second trusted checkout of the same revision and pass its root via
`-DirtyCheckout`. Allow another 1 GiB for the third installation. Use `-CheckStartup`
only in a disposable Windows account to compare the sign-in entry
after default installation and at completion.

Preview [recovery checks](../tests/install-recovery.ps1) with
`./tests/install-recovery.ps1 -Plan`, then run without `-Plan`. Allow
3 GiB for staging, installation and recovery fixtures.
This exercises real file locks, damage, repair and read-only uninstall
previews. Supply `-CheckStartup` only in a disposable Windows account.
Both tests redirect LOCALAPPDATA, intercept launches and leave evidence
under `artifacts/`.

For [uninstall checks](../tests/uninstall.ps1), preview
`./tests/uninstall.ps1 -Installed -Plan` before dropping `-Plan`. This
installs and removes a separate disposable pair, intercepts registry
access and checks preservation sentinels. Allow another 1 GiB.
Omit `-Installed` for the synthetic profile and registry checks alone.

All three commands use Python and the initialized [shared ledger](../tests/artifact-lifecycle.md#shared-disk-reservations).
They include another 144 MiB for evidence and shutdown. A simulated interruption
passes only after the final recovery assertions. The commands archive verified
results in the primary checkout's `artifacts/evidence/287/<execution>` and
keep plans and journals under `artifacts/development/<execution>`. They retire
only the matching, exclusively held fixture. In linked checkouts they
transfer the verified completed journal to the execution directory and
preserve a new, still-empty fixture parent there. Other contents and
pre-existing parent directories stay in place. Cross-volume transfers
require separate reconciliation. Failed and interrupted runs stay
in place. Follow [interruption recovery](../tests/artifact-lifecycle.md#assignment-startup-and-interrupted-development)
for unfinished reservations or partial retirement.

After investigation, verify [cleanup authority](../tests/artifact-lifecycle.md#scoped-cleanup),
closed consumers and the original evidence digest from the journal. Only the
original session can reassess a reconciled, unchanged fixture in its checkout.
Run `python -B tests/install_fixture.py resolve <execution> <sha256> "<resolution and release reason>"`.
The original result remains available. A prior removal attempt with a deletion
log requires separate reconciliation.

## Check PowerShell and C# conventions

Run the [local lint command](development.md#lint-source-files) before a PR.
The portable CI suite runs the same [checker](../tests/lint.ps1).
It reads source without running the scripts, building projects or rewriting files.

### Native command results

Check or propagate native exit codes. A later native command can replace
the result before a failure is noticed. On maintained PowerShell scripts
and modules, F10PS000 reports parser errors. F10PS001 checks literal
calls to Git, dotnet, Python, Python 3, pwsh and chmod, including assignments
and common output filters. It flags a missing status read at script level,
a second known command that overwrites the result in the same block,
or an explicit exit with zero before checking.

A read of `$LASTEXITCODE` or `$?` can indicate a check, a saved result or
propagation. Review whether the read is timely, the saved value is used
and the expected success codes are correct. Verify process objects through
their own exit codes. Review dynamic calls, shadowed names, native error
preferences, complex pipelines, cross-block handling and inline workflow
commands separately. A preference assignment can make a finding advisory.

### C# source conventions

The checker uses PowerShell's Roslyn syntax parser across maintained C#
sources, including tests and prototypes. During migration, it checks
non-ignored untracked files, paths added since `0285d82` and paths added
since the comparison base, including moves. For edited legacy files it
blocks findings if the file was clean at the base. Existing debt in other
files does not block the change. Review edits to files still carrying debt.

Local checks compare against the merge base of HEAD and `origin/main`.
Fetch full history and refresh `origin/main` before checking. Portable CI
uses the pull request's base revision or the previous tip on a main push.
Missing history fails the check. When integrating a migration batch, pass
`-MigrationBase` with the previous integration tip's full SHA to also
protect files clean at that ancestor. Remove both historical comparisons
and this option when all C# files pass global enforcement.

- F10CS001 requires braces on conditional and loop bodies, allowing `else if`.
- F10CS002 checks the prefix and lowercase initial of private instance
  and static fields. Review the rest of the name and declarations with
  attributes on the field or containing type, where contracts can fix names.

Review interface, constant, method, parameter and local names in context,
including interop and positional record contracts. Check one statement per
line during review alongside the formatting check. These rules supplement
the existing build analyzers and product checks.

## Run the C# checks

Run from the repository root with the [pinned SDK](../global.json).
For an SDK outside PATH, follow [SDK selection](development.md#sdk-selection)
and substitute `& $sdk` for `dotnet` in PowerShell. Use the
[development guide](development.md) to build, launch and
[identify the running application](development.md#identify-a-desktop-build).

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

Keep the editor suggestions for fields and braces alongside the [source checks](#check-powershell-and-c-conventions). Review resource ownership, thread boundaries and replay behaviour. Fix the cause of failures. Follow the [protected change requirements](../CONTRIBUTING.md#protected-changes). Explain the approved exception in review.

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

The [baseline](../tests/Guards/baseline.txt) identifies existing cases by operation, location and count. It includes a bounded command-line wait before UI startup. A changed operation may need reassessment. Delete the matching entry when fixing a finding. Duplicate, new and stale entries fail. Never regenerate the baseline to clear CI. Follow the [owner approval process](../CONTRIBUTING.md#protected-changes) for exceptions. Every new rule needs a passing example and a failing example in the [sensitivity tests](../tests/Guards/GuardTests.cs).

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

The executor who completes or changes an interaction owns its verification.
For each affected interaction, test the real consumer with the real producer's
output at the first revision where both can run together. The coordinator resolves
unclear ownership. Prefer inexpensive offline checks. Reuse valid evidence
and repeat checks when changes could affect compatibility. If a check fails
or cannot run, leave compatibility unverified and block only work that depends on it.

- In scripts, declare inputs and output locations, check native exit codes and return failure on invalid or incomplete results. Keep evidence separate from user media. Restrict cleanup to owned resources and follow the [retention policy](../tests/artifact-lifecycle.md#retention-policy).
- Pair a behavior change with a check that distinguishes the previous behavior from the new one. Include the relevant boundary or failure case. For audio layout changes, verify the exported track count, order, timing and independently decoded content. Distinguish known silence from missing or corrupt audio.
- Exercise the application path early for product changes. Keep release qualification separate unless assigned.
- Follow the [build routes](#run-the-c-checks) and applicable [CI commands](../.github/workflows/ci.yml). Keep dependency changes and corresponding lock files together. Follow [recording permission](../tests/experiment-contract.md#recording-permission) and [artifact limits](../tests/artifact-lifecycle.md#before-a-trial).
- For performance claims report end-to-end request-to-publication latency alongside capture CPU, GPU, RAM and disk I/O. Include work moved to acquisition or background preparation. State the tested build, duration, workload and evidence limits.

When a change introduces a shared product term or changes its meaning, update the glossary in the same change. Keep implementation details in code or [architecture](architecture.md). Flag conflicts with an ADR for explicit resolution.
