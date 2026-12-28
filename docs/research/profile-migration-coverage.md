# Profile migration coverage and test entry points

Refs #163

The [#118 pilot](core-test-pilot.md) found the same lifetime regression with both
runners. Its two xUnit facts covered one rule. Keep the existing executable
and dependency graph. Named methods now identify failing migration steps in
stack traces, while discovery and exit handling stay in the same runner.

## Portable comparison

Compared main at `46c1412` with the fixture refactor on Windows using SDK
10.0.401, locked restore and Release. Follow the [profile commands](../../tests/profile-migration.md#commands-and-effects)
with a fresh output root for every invocation. For the full run pass just
the root after `--`. Preserve all roots, including failed controls.

| Route | Before | After |
| --- | --- | --- |
| Default | Exit 0, 26 pass lines and two status lines | Exit 0, byte-identical output |
| `--profile-only` | Exit 0, passed JSON | Exit 0, passed JSON |
| Add `--profile-sensitivity` | Exit 1, combined sibling failure | Exit 1 in CheckLegacySettings, “Invalid FPS must preserve the valid HEVC codec.” |

Both controls wrote failed `profile-verification.json` with sensitivity enabled.
Only the input codec changes from HEVC to H.264. An unrelated exception or a
different exit code fails this comparison.

[Program](../../projects/F10Recorder.CoreChecks/Program.cs) calls the same 19
suite Run methods on the default path, plus inline checks including legacy
settings, replay selection and status. These are direct calls, so stdout
counts are not discovered test counts. Profile-only returns after the first
suite. The control stops inside its first fixture.

[Migration checks](../../projects/F10Recorder.CoreChecks/ProfileMigrationChecks.cs)
kept the following ordered scenarios in both successful routes on both revisions.

| Fixture | What actually runs |
| --- | --- |
| Legacy settings, absent bindings, future settings, missing activation | Preserve valid fields and original bytes, default only absent bindings, refuse downgrade, require activation |
| Correction on the same legacy bytes | Diagnose FPS, retain exact BOM/CRLF/Unicode backup, preserve stopped intent, commit and reload paused |
| Four incompatible documents × two files | Null, truncated, future and duplicate schema in settings or worker state. Block commits, compare bytes and retain valid settings for bad state |
| Five independent GUID folders | Zero or null duration, null audio, null or unknown mode. Require correction and activation, preserve disabled audio or constrain source where applicable |
| Opaque preferences and interrupted journal | Round-trip device, zero, mute and state fields before introducing interruption |
| Obstructed staging, blocked backup, Windows file lock | Observe failures and protect originals. The file lock runs only on Windows |
| Unicode expansion | Require reloadability on success or unchanged settings and absent state on rejection |

Each successful migration tree retained 19 immediate directories and 45 files
on Windows. The caller owns the root and report. The initial settings check
hands its byte array to the correction check. Other fixtures use separate
files or subdirectories. No cleanup or retry over evidence was added.

## Entry points and CI at 46c1412

[CI](../../.github/workflows/ci.yml) runs executables with explicit arguments.
It runs on pull requests, pushes to main, tags and manual dispatch. A feature
branch push updates PR verification without a duplicate branch push job.
The direct CoreChecks, WorkerChecks, MigrationTests and LoopbackChecks calls
are unchanged since the original 280794d inventory.

The audio changes on main updated ReplayTransportChecks (also compiled into
WorkerChecks), ReplayTransportPacketSampleChecks, ReplayMp4PacketWriterChecks
and ReplayPreparedIndexChecks. The generated thirty-minute tables now print
separate Mixed and Separate results in place of one pass line. The default
dispatcher and the profile fixture entry point stayed the same.

- Ubuntu restores CoreChecks locked and runs Release with ContinuousIntegrationBuild
  and `artifacts/core-checks-ci`. Focused profile, transport, storage, index,
  planning, capacity, boundary and external packet/media fixture switches
  are manual. Python unittest discovery covers C# lint, artifacts and Codex
  review tooling alongside the source lint. The #170 advisory step builds
  `tests/Metrics` in Release, discovers `test_quality_metrics.py` and runs
  [quality_metrics.py](../../tests/quality_metrics.py). Its project report
  lists test coverage as unavailable. Method counts cannot establish how
  many scenarios ran.
- Windows builds Desktop and runs Guards. [WorkerChecks](../../projects/F10Recorder.WorkerChecks/Program.cs)
  dispatches by argument and arity. Its [project](../../projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj)
  links CoreChecks ReplayMp4Checks, ReplayTransportChecks and ReplayTransportWriter,
  but does not link ProfileMigrationChecks. The 40 direct WorkerChecks runs
  use 38 switches and include sensitivity reruns for acknowledgements
  and capabilities.

  - `--recording-footprint-checks`, `--replay-ownership`, `--replay-manifest-stream`, `--replay-output-validation`
  - `--replay-calibration-issue14-checks`, `--replay-calibration-publication-checks`, `--replay-calibration-foreground-checks`, `--replay-calibration-capture-evidence-checks`
  - `--replay-staging-admission-checks`, `--staged-process-checks`, `--replay-calibration-startup-checks`, `--replay-calibration-fixture-publication-checks`
  - `--replay-storage-races`, `--replay-calibration-snapshot-inventory-checks`, `--replay-calibration-frozen-history-checks`, `--replay-calibration-archive-checks`
  - `--replay-calibration-timing-checks`, `--replay-calibration-model-checks`, `--replay-duration-admission-checks`, `--replay-calibration-catalog-checks`
  - `--playback-storage`, `--playback-acquisition-checks`, `--replay-volume-reservations`, `--replay-storage-contention`
  - `--replay-calibration-phase-checks`, `--replay-storage-safety`, `--replay-storage-runtime`, `--replay-retirement`
  - `--replay-storage-host-resume`, `--replay-producer-recovery`, `--capture-status`, `--playback-packets`
  - `--playback-switch-recovery-controls`, `--playback-recovery-check`, `--playback-recovery-monitor-check`, `--profile-status-transport`
  - `--apply-acknowledgements`, `--engine-capabilities`

- [MigrationTests](../../projects/F10Recorder.MigrationTests/Program.cs) references
  Desktop and WorkerChecks. CI passes a root then `--profile-entry-ui` twice
  (normal and sensitivity with report verification), `--storage-controls-ui`,
  `--storage-notice-ui`, `--playback-ui`, `--microphone-ui`, `--microphone-worker`
  and `--replay-action-checks` in separate runs. [LoopbackChecks](../../projects/F10Recorder.LoopbackChecks/F10Recorder.LoopbackChecks.csproj)
  compiles linked audio sources for virtual endpoint checks.
- Windows also exercises Python launch, measurement, artifact, confirmation,
  experiment and pilot tests, trial-copy review and PowerShell confirmation,
  latency controller, launch, experiment and pilot storage checks. Use the
  [route index](../../tests/test-effects.md#route-index) for integration effects
  and plans. WorkerChecks acceptance UI prepare/run uses a separate
  [AcceptanceUi host](../../projects/F10Recorder.AcceptanceUi/Program.cs).
- Separate routes added since the original inventory include WorkerChecks
  `--audio-tracks-*`, `--playback-dual-*`, `--notice-source` and
  `--notice-loss-source`, plus MigrationTests `--target-notice-ui`.
  These are outside the direct CI calls and the portable comparison.
- WorkerChecks `--replay-capacity-monitoring-plan` previews the separate
  `--replay-capacity-monitoring-checks` route including shutdown faults.
  The [MigrationTests notice fixture](../../tests/frame-pacing.md#fullscreen-notice-fixture)
  has its own `--notice-fixture --plan` and offline `--notice-fixture --check`.
  The #186 synthetic cases exercise witness and result writing across
  overlapping failures, retaining evidence under `artifacts/notice-offline`.
  Neither route runs in the portable suite.

The [#185 planner](../../tools/verification-plan/README.md) previews a Git
range without executing tests. For this change it flagged a missing
`docs/research/ci-inventory/commands.md` and supplied no project impact.
The inventory above uses the workflow, project references and dispatchers
directly. The profile file belongs only to CoreChecks.

## Remaining gaps

The portable runs do not exercise WorkerChecks `--profile-migration` or
`--profile-correction-real`, MigrationTests `--profile-migration-ui`, real
shortcuts, native recording, GPU, device recovery or replay qualification.
Those remain separate harnesses with their own permissions and evidence.
The Ubuntu default skips the Windows lock. CI does not directly run the
portable codec mutation. Inline CoreChecks scenarios and the worker and UI
dispatchers still lack individual runner discovery. Future work can separate
those groups with their own before/after controls. No workflow, product,
transport, capacity or framework changes are part of this comparison.
