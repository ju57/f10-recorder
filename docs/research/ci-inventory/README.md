# CI coverage before Windows suite migration

Refs #172

The [command map](commands.md) accounts for **71 steps across two jobs** at
[9259dc2aa20fc48dd85e11c94d0c8b7027df0669](https://github.com/ju57/f10-recorder/blob/9259dc2aa20fc48dd85e11c94d0c8b7027df0669/.github/workflows/ci.yml)
(CI, Git blob `df5dc8152a657bb4306191d6d0676028d5f2bd31`). Each row gives the
global step number, proposed grouping, source line and exact invocation.
The groups are proposals only. No job moved or timing comparison ran.

## Current jobs and shared inputs

PRs including drafts, pushes to main or any tag, and manual dispatch run
both jobs with read-only contents. Feature pushes alone do not trigger CI.
First-attempt PR runs share a group per PR and cancel superseded work.
Retries, pushes and dispatches use run IDs without automatic cancellation.
Both jobs check out without persisted credentials and set up
.NET 10.0.401 with the action commits in the map. Retain the runner's
Python and shell context, working directory, exit propagation and timeouts.
All outputs are job-local. There is no artifact transfer or automatic retry.

- **1–8 · core-ubuntu · Core checks (Ubuntu)** on ubuntu-latest, 10 minutes.
  Full history feeds lint. Keep lint and its regression tests, locked restore
  then Release CoreChecks, portable artifact tests and isolated Codex verifier
  tests. The latter exercise decisions offline. The separate hosted review
  status still applies. The [Core pilot](../core-test-pilot.md) (Refs #118)
  found direct default and transport calls including the sticky worker join
  check. Keep the whole default run with packet, index and mutation fixtures.
  The two isolated xUnit cases neither replace it nor measure suite coverage.
- **9–71 · windows-build · Windows build** on windows-latest, 15 minutes.
  Steps 9–15 supply checkout, SDK, locked Desktop restore/build, Guards
  (including its sensitivity cases and baseline), locked WorkerChecks
  restore/build. Preserve the explicit product build and Guards independently
  of downstream compilation. Every WorkerChecks `--no-build` route needs
  matching Release outputs, dependencies and runtime files. WorkerChecks
  links CoreChecks MP4 and transport checks and writer. Steps 19–20 reference
  WorkerChecks and Desktop and can rebuild them. Verify actual binary identity
  before reuse, including after this build. A DLL alone cannot stand in for
  the checkout or runtime tree.

## Keep these producers and consumers together

Ranges refer to the map. Each command owns its listed artifact root unless
a reader is identified below. Keep generated inputs private to the run.
Steps 37 and 46 pass no root. Preserve their argument shapes. For PowerShell
blocks retain the entire pinned step including inline setup, throws, report
filters and final exit. Expected failures require their specific controls.

| Proposal | Steps | Fixtures, handoffs and failure conditions |
| --- | --- | --- |
| Desktop/UI | 19–27 | Locked MigrationTests restore with full audit then Release build feeds every offscreen invocation. Keep storage controls and dismissal, playback profile round trips, virtual mic gating, paused worker pipe and replay actions here even when their domains overlap storage, audio or replay. |
| Worker/replay | 28–30, 36–37, 57–58, 64–66 | Ownership and producer recovery print failed checks from verification.json and producer-recovery.json respectively and return the original code. Keep manifest publication, output reservations, staged workspace and process fixtures, capture status and bounded profile transport. Keep paired controls below. |
| Audio | 48–49, 59–63 | Playback storage and acquisition, generated packet timestamps, virtual endpoints and microphone, controlled switch catalog, interruption and simulated polling. LoopbackChecks builds separately with Core and linked audio sources. PlaybackRecoveryChecks and ReplayPlaybackSwitch handle delegated switches. Retain storage admission even if storage moves. |
| Storage | 16, 40, 50–56, 70–71 | Launcher and window regressions, artifact accounting and footprint chain, observation races, volume/ledger contention, phase fixtures, durable holds, controlled producers, retirement and host resume. Preserve calibration phase and pilot consumers here with WorkerChecks. |
| Calibration | 17–18, 31–35, 38–39, 41–47, 68–69 | Generated confirmation chain, exact limits, publication, resource and capture evidence, latency controller simulation, startup and fixture readiness, snapshot/history/archive, timing/model/duration and controlled catalog. Step 32 prints publication-check.json if present and returns the original exit. |
| Shared Windows quality | 67 | Keep verification-launch checks with the window, worker and capture-status plan wrappers. Exercise invalid GPU combinations and tampered launch plans without starting live routes. |

### Fixture changes since ec6bc57

PR 159 moved all 86 entries down seven
lines through event and concurrency changes. Its test_ci_events.py is an
offline contract test outside step 7's test_codex_review.py pattern.
PR 170 inserted step 8, shifting Windows steps by one and their lines by
eight. The Windows job content stayed identical to aa96962. PR 157 kept
restores uncached.

- **5 · PR 171** runs the reorganized [profile fixtures](../profile-migration-coverage.md)
  inside default CoreChecks (Refs #163). Keep the original legacy bytes
  for correction, separate directories for invalid inputs and the caller's
  profile report. The file-lock case is Windows-only. The focused
  `--profile-only --profile-sensitivity` route changes HEVC to H.264 and
  expects exit 1 in CheckLegacySettings. It is separate from Ubuntu CI
  and from step 21's offscreen control.
- **8 · PR 170** runs the [advisory metrics suite](../../../tests/quality-metrics.md)
  (Refs #119) under Bash timing. The Release build supplies
  tests/Metrics/bin/Release/net10.0/Metrics.dll to both Python consumers.
  Keep the temporary C# mutation, repeatability, shared-source and missing
  baseline cases. The report uses tracked Release MSBuild items, lint
  history and the Guards baseline. Preserve the log and report SHA-256.
  Tool and test failures matter even though metric values have no cutoff.

- **27 · PR 155** adds DesktopStatusChecks inside ReplayActionChecks.
  Keep the status/status.json fixture under the replay action root, the
  150 ms dispatcher probe, blocked writes and coalescing, failure recovery,
  shutdown, locked target and concurrent JSON readers with that suite.
- **5 and 13 · PR 158** extends Core transport, packet samples, prepared
  indexes and MP4 proof checks to separate audio tracks. Preserve shifted
  microphone and playback gap rejection and the long offset tables.
  Guards now has one fewer EmptyBroadCatch baseline entry for completed
  history. Use the baseline from the same checkout.
- **17–18** keep the exact-fallback-v7 exporter recipe in the generated
  package fixture, package validator and creator proof together. The
  previous-policy control now substitutes v6 and expects rejection before
  publication. Do not mix v6 and v7 inputs.
- **24 and 26** keep mixed defaults, draft versus applied track layout,
  reset and persistence with playback UI and paused worker tests. The
  latter also checks that a legacy Apply cannot overwrite separate tracks.
- **48 and 60** keep separate-track storage admission and rejection of
  legacy or relabelled mixed evidence with the playback storage checks.
  LoopbackChecks now exercises layout validation, calibration routing
  and both threaded transports. Preserve mix.mka with pipeline.json and
  separate.mka with separate.json under the loopback root.
  New WorkerChecks entry points such as `--audio-tracks-*` and
  `--playback-dual-*` have no direct workflow invocation. Do not infer
  live or dual-minute qualification from the existing acquisition command.
- **37 · PR 153** adds CheckUnfedJoinDuringLaunch to ReplayStagedProcessChecks
  under the same `--staged-process-checks` invocation. Keep the normal feed
  and blocked-write controls alongside the gated fake launch. An unfed Join
  fails and the 30 ms abort timeout must retain the borrowed owner through
  collection. A late successful exit allows cleanup but cannot certify the
  boundary. Pump must rethrow the original error. This uses no native child
  and produces no separate workflow artifact.
- **16 · PR 179** keeps the same test_window_measurement.py discovery
  command. Preserve its window_measurement.py helper and four new synthetic
  cases for distinct saved paints during notice display, native loss timing
  bounds, unexpected frame content including the right edge, and complete
  frame coverage. Offline discovery passed 10 tests at `ab51f9a` and 14 at
  `8071160`. To reproduce, copy both files from each revision into its own
  empty tests directory and run the step 16 window discovery command from
  the parent directory.
- **15 and 20** build the updated WorkerChecks and MigrationTests fixtures.
  The manual loss source (`--notice-loss-source`), loss witness and
  `--notice-measure-close` route have no CI invocation. Step 23 uses
  `--storage-notice-ui`, which dispatches to StorageNoticeChecks.
  Transition timestamps and notice-observation.json from attended runs
  are outside the CI handoffs. Passing synthetic checks cannot establish
  warning visibility or exclusion from actual saved footage.
- **20 · PR 194** builds NoticeFixture, NoticeTrial and NoticeWitness.
  For simulated loss, keep attempt.json, source logs, witness and result
  together through shutdown and reporting failures. The separate
  `--notice-fixture --check` writes synthetic cases under artifacts/notice-offline.
  Neither that check nor attended loss runs in CI. See the
  [pacing procedure](../../../tests/frame-pacing.md#fullscreen-notice-fixture)
  and [effects index](../../../tests/test-effects.md).
- **15 · PR 169** builds the expanded [capacity suite](../../capacity-shutdown.md).
  Its eleven cases include five shutdown fault controls. The dedicated
  `--replay-capacity-monitoring-checks` route is outside CI.

PR 166 added a standalone classifier under tools/ci-classifier. It does
not route either job at this pin. PR 167 added tests/PacketMeasurement,
a standalone allocation fixture for mixed and separate playback. Its
project, source and report trigger the broad tests/ drift check. CI does
not run this benchmark or consume its CSV. Step 59 still runs WorkerChecks
with generated playback packets. Keep the benchmark separate from its
regression coverage.

### Paired results

- **16** runs artifact inventory, preflight and recovery discovery again on
  Windows. Footprint creates pass, interrupted, partial and fixture under
  recording-footprint-ci. review-trial-copies verifies pass against fixture
  (0), interrupted alone (1), partial against fixture (1), in order.
- **21** creates a fresh profile-entry-ci GUID root. Pass normal and
  sensitivity verification.json plus each native exit to
  [the verifier](../../../tests/verify-profile-entry-report.ps1). Expect
  28 checks each, exit 0/passed/false then 1/failed/true with only
  `existing-context-fixture-sensitivity` failing. Keep native error preference
  disabled here so the verifier sees the expected failure.
- **65–66** require normal success then exit 1 and a failed sensitivity
  verification.json in the separate control root. Require exactly one
  nonpassing row among 13 (`unmatched-operation-cannot-report-correction-success`)
  or four (`missing-capability-response-must-reject`) respectively.

### Nested dispatch and environment

- **17** (2 minutes) checks CalibrationPresentationChecks,
  CalibrationPresentationMetadataChecks, ReplaySameCaptureChecks and
  ReplayCoverageRetained C# sources in WorkerChecks. All four exist.
  Partial presence throws. With all present, check five selectors in Program,
  set CONFIRMATION_CHECKS_SDK to dotnet for test_confirmation_package and
  run its generated template through `--replay-same-C00-envelope-checks`
  with a report. With none, clear SDK and defer managed cases only.
  GITHUB_ENV carries F10_CONFIRMATION_MANAGED_AVAILABLE to **18** (6 minutes).
- **18** plans then executes [pure checks](../../../tests/replay-confirmation-pure-checks.ps1)
  with the same fresh confirmation-ci GUID root, resolved SDK and Release
  net10.0-windows WorkerChecks assembly. Both scopes run controller, release-v9
  and release-v10 PowerShell checks (controller.json and two release roots).
  Integrated adds `--replay-presentation-offline-checks`,
  `--replay-presentation-protection-checks`,
  `--replay-presentation-metadata-checks` and
  `--replay-same-C00-offline-checks` for presentation.json, protection.json,
  metadata and same-C00.json respectively. Preserve logs, suite.json,
  deadlines, resource bounds and assembly hash verification.
- **35, 68–69** keep the worker latency pilot controller with its simulated
  harness, experiment contract discovery with runtime checks and runtime
  script, and pilot collector discovery with its preparation fixtures.
- **70–71** keep launch rejection and preview checks, then
  [pilot storage](../../../tests/pilot-storage.ps1) Checks and ProcessChecks
  (plan before process execution). Each step resolves dotnet and hashes its
  Release WorkerChecks DLL for ExpectedAssemblySha256. Execution uses NoBuild,
  fresh pilot-storage GUID roots and `--pilot-storage-checks` or
  `--pilot-stage-checks`. Preserve all tiny process cases including exit 7,
  timeout, cancel, flood, receipt collision, unknown cleanup and admission.

## Offline reconciliation

From repository root with Git history and Python 3.10+ run
`python -B docs/research/ci-inventory/reconcile.py --controls 9259dc2`.
The [reader](reconcile.py) compares the ordered map to the pinned workflow,
counts exact commands across steps and checks script paths, discovery globs
and switch literals in the owning sources. It compares the candidate workflow
and all tracked changes under tests, projects, src and .github/scripts plus
global.json. This deliberately flags unrelated changes there for inspection.
It reads committed inputs only, except for the local map.

| Input | Missing | Extra | Duplicate within step |
| --- | --- | --- | --- |
| Pinned source | 0 | 0 | 0 |
| Renumber every step by one | 0 | 0 | 0 |
| Delete step 59 command in memory | 1 | 0 | 0 |
| Repeat that command | 0 | 1 | 1 |
| Replace playback-packets with wrong | 1 | 1 | 0 |

The reader checks ordered step and command pairs separately. Renumbering
fails that comparison even when invocation counts match.

Four actions and 85 external commands across 67 run steps. Portable has
11 entries, shared 8, desktop 12, worker 12, audio 7, storage 19 and
calibration 20. Both jobs intentionally repeat setup and artifact discovery.
Ten distinct direct scripts, 14 discovery file matches including repeats,
46 WorkerChecks and eight MigrationTests distinct switches including controls
and nested checks. No missing paths, empty patterns or missing switch literals.

Use earlier commits to check detection of source and command changes.
Both comparisons exit 1. Counts cover only the reader's input paths.

| Revision | Changed paths | Missing commands | Extra commands | What needs inspection |
| --- | --- | --- | --- | --- |
| `46c1412` | 1 | 0 | 0 | Earlier profile migration fixtures with identical CI commands |
| `aa96962` | 15 | 3 | 0 | Earlier notice, profile and capacity fixtures and no Ubuntu metrics step |

PR 168 added the standalone Markdown validator outside the compared paths.
The [verification planner](../../../tools/verification-plan/README.md)
reads the committed map and profile report as unverified references.
Keep its full workflow checklist. Neither the planner nor the standalone
issue status tool adds a CI step.
Before migration fetch main and pass its full SHA instead of 9259dc2.
A nonzero exit requires review. Inspect the complete Git diff for new inputs
outside the compared paths too. Reconcile additions, deletions and moves
against the map and nested consumers before refreshing the pin and controls.
The extractor assumes this workflow syntax. Inline shell statements are
covered by whole-workflow identity, outside the invocation count. Literal
presence cannot prove reachability, actual discovery, binary equivalence,
hosted parity or hardware acceptance.

The [historical baseline](../ci-baseline/README.md) (Refs #137) measures runs
before these proposals. Refs #173 owns allocation, build transfer measurements,
hosted failure and cancellation parity after routing and cache decisions.
Keep both current job outcomes enforcing coverage. Roll back this inventory
by reverting this directory alone. No workflow or settings restoration needed.
