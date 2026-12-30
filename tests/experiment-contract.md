# Expensive experiment admission

Game benchmark collection requires a prospective JSON plan. Ordinary builds and
core checks do not use this contract. All evidence stays in a fresh directory
under ignored `artifacts/`. The controller still owns game/source setup,
[recording scope](#recording-permission)
and restoration. These scripts do not launch a game or change
NVIDIA settings.

Use the [artifact lifecycle](artifact-lifecycle.md) for retained fixtures,
disposable copies and recovery after an interrupted trial.

## Recording permission

Before using a shared host for capture, calibration or benchmarks, a
dispatched executor must confirm its [exclusive turn](#shared-host-turn)
with the coordinator. Apply this check even when both sessions started
offline. An idle device alone cannot establish exclusivity.

Before each live batch or retry, verify [execution ownership](../docs/agents/issue-tracker.md#concurrent-work),
[current authorization](../AGENTS.md#choose-the-task), sources, limits and holds.
Coordination alone, all support roles and review exclude recording.
If the user's authorization covers bounded screen and system audio tests
under the assignment, proceed within those bounds without a duplicate request.
If it requires approval per batch, obtain it immediately before that batch.
Never carry approval into an uncovered retry. Stop the affected test on
missing or unclear permission, a hold or revocation. Real microphone input
always requires explicit opt-in. Synthetic input needs none. Preserve independent
plan review, other consent, attended steps and every safety gate across all guides.

Prefer retained evidence and equivalent passive or isolated checks. Before every
live batch record the purpose, necessary sources, run count, duration,
disk limits, isolated outputs and stop conditions. Check current holds,
announce the recording and disruptive effects, follow [trial preparation and interruption
handling](#trial-preparation) and run
serially. Continue independent work while blocked. Required live evidence
remains mandatory.

Coordinate unavoidable interference with
the user's activity, including focus changes, fullscreen and audible playback.
Finish independent preparation first. For an attended test, give the exact
action, timing and stop signal, wait for readiness and resume when the action
is complete. Ask only for outstanding decisions or participation.
For final calibration and window storage, follow the
[plan-bound authorization procedure](replay-calibration-effects.md#recording-authorization).

### Shared host turn

Use one coordinator for competing sessions on a host. Record one active
turn in the coordinator's checkpoint with a unique ID, host, executor and
bounded work. Both sides confirm the same current turn before each start
or retry. The turn grants no recording permission. If the record is
missing, disputed or stale, continue independent offline work only.
For contention outside the mandate, defer shared use until the user
settles coordination across scopes.

Keep the turn through interruptions. The executor confirms shutdown
and device release, or confirms cancellation before starting. The
coordinator records release before admitting the next session. Silence
or a timeout leaves the turn occupied.

For [bounded Worker and Desktop checks](test-effects.md#bounded-recording),
use the shared controller checkpoint. A standalone executor may coordinate
itself only after verifying that it has neither a parent nor an orchestrator.
For delegated work the parent, orchestrator or explicitly designated
coordinator prepares the turn. Verify this from the actual assignment.
A session ID identifies a participant but cannot prove parentage, consent
or absence of holds. If ownership is disputed or the parent disappears,
stop until explicitly reassigned. Never promote a delegated executor.

### Independent experiment plan review

Before confirmation, give a separate read-only reviewer the draft,
preview, history and relevant evidence. The reviewer checks the following.

- Identify the unanswered question and why existing or offline evidence
  cannot answer it. Check the method and observable pass and stop criteria.
- Verify sources, disruptive effects, permission boundaries, private
  profile and output isolation, and ownership of each process and device.
- Check time, acquisition and storage limits across retries, competing
  reservations, shutdown, evidence retention and recovery.
- After technical failure, check the diagnosis, correction and affected
  assumptions before another attempt.

The reviewer reports approval or rejection and the evidence to the coordinator,
who records it against the reviewed scope. This review grants no permission
to record. Implementation code review remains separate.
Reuse approval for unchanged eligible steps and retries. Renew it when
the build, sources, scenarios, effects, permission scope, limits or relevant
assumptions change. A new turn always requires fresh confirmation.

## Trial preparation

For [bounded recording](test-effects.md#bounded-recording), use the sequence
preview and existing checkpoint to cover the same prerequisites below.
Keep other routes' existing reports. Use the game benchmark as the first
route for this read-only report.
In the existing checkpoint below the summary, fill in each row with
**result, source and remaining check**. Use verified, blocked, unknown,
runtime-only or inapplicable with a reason. Stop on unknown prerequisites.
Do not launch, admit a trial or change a profile to prepare this report.

| Area | Source and question |
| --- | --- |
| Build | Compare plan identity hashes using `python tests/experiment_contract.py verify-inputs PLAN`. Check actual paths with `Assert-ExperimentInputs`. Running identities remain runtime-only. |
| Calibration | For a private check, cite its [test limits](#before-new-recordings). For ordinary recording, identify the [applicable measurement](../docs/storage-admission.md#reuse-after-rebuilding-the-recorder), profile, duration, volume and any gaps. |
| Evidence | Which retained result covers the claim? Apply [reuse rules](#before-new-recordings) and identify the smallest missing observation. |
| Disk | Link the [preflight](artifact-lifecycle.md#before-a-trial) for output, scratch, retention and reserves on each volume. Recheck live budgets at admission and during the trial. |
| Isolation | Review the plan, separate profile, output paths, sources, foreground requirement and shutdown route. Confirm worker ownership at runtime. |

`game-benchmark.ps1 -ValidatePlan -ExperimentPlan PLAN` checks the schema
only. This report never substitutes for live checks or permission.

## Trial interruptions

Declare whether foreground is essential before starting. Only invalidate
a trial for focus loss if it is required. Switching applications during
whole-display capture alone does not change the source. Before intrusive
work check for recent activity. Defer on unknown or busy input, never
take focus from the user. Prefer an equivalent background route.

For [click-free silent calibration](replay-output-demand.md#click-free-silent-calibration),
use the controller's activity checks before each launch and during handoff
and capture. Pointer motion and scrolling are allowed while the foreground
and source remain valid. A generic last-input timestamp cannot distinguish
either action from a click. Keep the original activity rules for other routes.

Both CS2 measurement modes require the game in front. The runner defers
before admission until five seconds of inactivity can be established.
During measurement the existing status polls include observation time,
previous and current window handles and process IDs, last input age,
controller operation and recorder state in the local samples. The worker
and failure reports include setup transitions with the last known worker
state, even if the scene never resumes. Keep a
timestamped record of external controller actions with the trial.
Polling can miss short transitions. Do not collect input content or
monitor outside the test. Preserve the failed run and confirm shutdown.

Review the timeline and record the reason, evidence and counters in the
checkpoint across fresh directories and handoffs for the same check.
Start at zero. Count an attempted retry before launching it. These limits
apply only to [authorized retries](#recording-permission).

| Classification | Evidence and action |
| --- | --- |
| Human | Corroborated user intervention, such as a confirmed window switch. Wait for idle and retry at most twice consecutively. Then suspend this check, report and continue independent work. |
| Technical | Evidence implicates the product, controller or environment. Investigate before repeating. |
| Inconclusive | Default for an unexplained mismatch, including recent input alone. Allow one diagnostic retry with a named additional observation, then investigate another way. |

Use the following decision before scheduling a retry. Supply the reviewed
classification and counts already attempted. Reset consecutive human
retries after a different outcome. Keep the diagnostic count across
interruptions until the check is resolved.

```powershell
. ./tests/experiment-runtime.ps1
Get-TrialDecision -Interruption $classification -HumanRetries $humanRetries -DiagnosticRetries $diagnosticRetries
```

Only `RetryWhenIdle` and `Diagnose` permit a new attempt after normal
preparation. Respect holds and stricter limits. Use a fresh experiment
and requalify as required. Never clear a blocked run, silently replace
a sample, extend a fixed batch or treat a passing retry as a diagnosis.

## Before new recordings

Choose the least costly route that answers each open criterion.
Skip any step whose evidence is already sufficient.

| Level | Use when | Evidence boundary |
| --- | --- | --- |
| Offline | A simulation, generated input or [verified closed segments](window-capture.md#retained-replay-from-closed-samples) can reproduce the failure. | No new recording. A closed Save cannot prove live acquisition or timing. |
| Functional | Use [bounded recording](test-effects.md#bounded-recording) for a controlled real worker. Attach Desktop when the observation requires it. | Only a documented isolated test route with its own limits can run without production calibration. Report the exact observation and its limits. |
| Qualification | The criterion prescribes operating conditions or gates such as ordinary storage admission, full duration, a benchmark or release evidence. | Use the required product path and its full checks. [Assess applicable calibration](../docs/storage-admission.md#assess-a-proposed-calibration) first. A private profile alone changes no admission rules. |

Before any recording, put four answers in the existing plan or checkpoint.

1. What behavior and decision require this observation?
2. Which evidence still applies, and why is it insufficient?
3. What is the shortest supported trial, including sources, count and stop rule?
4. Which calibration applies, or which private test limits cover this check?

After a correction repeat only the affected observations during development.
Retain mandatory regression and final checks. If no bounded route fits,
leave that claim open, explain the missing product evidence and continue
independent checks. Never substitute a private budget for ordinary admission.

For example, decoded source progression during a warm-up Save can settle
the functional overlap question. A claim about five-minute Save latency
still requires the repeated benchmark below. Keep prescribed full-duration
A/V, physical presentation, real-game and release checks even if all
functional observations pass. See [ADR 0008](../docs/adr/0008-bounded-recording-verification.md).

**A new build alone never justifies six recordings.** Before proposing a
training and held-out batch, identify the exact failed or missing check in
the [catalog and rebuild evidence](../docs/storage-admission.md#reuse-after-rebuilding-the-recorder).
Distinguish a changed profile or incompatible build from missing package
files, historical proof and insufficient free space. Recover available
proof first. New measurements cannot fix a disk shortfall. If a new model
is necessary, justify the affected profile and duration and keep all three
training and three held-out acquisitions for each required direct measurement.

Before investing in a new harness, identify the production entry point and
the decision the result will change. Trace the proposed route against that
entry point. Check source rate, timing resolution and observer readiness
against the criterion using retained data or a small authorized probe.
For example, a 64 fps source cannot establish a test requiring 90 fps input.
Record the minimum viable signal and a stopping condition. If the probe
misses it, change the route or report the gap before building the full
controller. Label simulated evidence separately from product results.

For replay qualification and performance work, first map the unanswered acceptance
claim to the relevant code change and existing evidence. Reuse reports and
retained inputs within their original product, recipe, duration, workload and
provenance limits. Propose the smallest missing check with a finite stop rule,
explaining why cheaper retained evidence cannot answer it. An active recording
hold remains in force until the user explicitly lifts it; guidance edits and
evidence review do not authorize capture.

Assess how changed product/helper hashes or host paths affect each claim before
repeating qualification or the full duration matrix. Review duration-specific
[storage calibration rules](../docs/storage-admission.md) and retained-data
alternatives before repeating acquisitions. Distinguish runtime safety requirements
from the chosen empirical sampling policy. Propose an evidence-contract amendment
explicitly, identifying its affected requirement and approval; existing acceptance
and runtime storage/catalog requirements remain in force until an agreed change
is implemented and verified.

Replay is configurable from one to thirty minutes. Five minutes is the primary
optimization, detailed-quality and repeated-performance benchmark under the
[beta numerical gates](../docs/beta-spec.md#accepted-numerical-gates). Check the
one- and thirty-minute endpoints for correct footage, A/V alignment, continued
capture and resource/storage scaling. Five-minute timings establish no latency
guarantee for other durations. This review applies before proposing collection;
the JSON schema below is specifically the game-benchmark admission protocol.
Other collectors retain their own declared plans and bounds.

## Required plan inputs

| Field | Meaning |
| --- | --- |
| `version` | `1` |
| `experiment_id` | Unique experiment identity |
| `environment` | Commit, machine, driver, display, game and measurement-tool identities |
| `source_qualification` | Evidence and method qualifying the workload/source phase; status alone is insufficient |
| `acceptance_criteria` | Nonempty object recording the intended claim, thresholds and decision method; admission freezes it but does not replace the statistical/media reviewer |
| `identity_files` | File paths mapped to SHA-256 hashes; repository-relative except that the managed capture engine may use its absolute per-account path |
| `collection_inputs` | Required roles `desktop_apphost`, `desktop_assembly`, `windows_assembly`, `core_assembly`, `capture_engine`, `presentmon`, `profile`; each maps to a distinct hashed file in `identity_files` |
| `window_seconds` | `[start,end]` relative to the collector trace, fixed across the batch; source-phase equivalence needs separate qualification |
| `sampling_interval_seconds` | Nominal status polling interval, retained from qualification |
| `maximum_sample_gap_seconds` | Largest admissible actual gap, including call and save waits |
| `trial_seconds` | Whole seconds, covering the window plus its end guard |
| `qualification` | One recording-on trial: `{"label":"qualification","mode":"On"}` |
| `trials` | Ordered finite list of unique label/mode objects; modes are `Off` or `On` |
| `storage` | Explicit byte limits described below |
| `retention` | Objects with experiment-relative `path`, `class` and `needed_for`; classes are `report`, `recording`, `build`, `worktree` |

In addition to the [scratch settings](#recording-storage-declarations), declare `expected_bytes`, `budget_bytes`,
`trial_reserve_bytes`, `finalization_reserve_bytes`, `poll_growth_reserve_bytes`
and `minimum_free_bytes`. Expected storage covers qualification, the complete
batch, pinned/copied inputs and planned derivatives. Trial reserve is a
conservative estimate for one further trial. Finalization reserve covers output
needed for stopping, save completion and failure receipts. Poll growth reserve
covers writes between storage observations, including blocking control calls.
Minimum free bytes protects disk headroom independently of the experiment cap.
Choose these values for the concrete workload; there is no universal budget.

## Collection sequence

Validate the schema without building, starting a worker, contacting a pipe,
capturing anything or creating evidence:

```powershell
./tests/game-benchmark.ps1 -ExperimentPlan <plan.json> -ValidatePlan
```

Admission requires all seven collection roles and verifies their file hashes.
The game runner binds the apphost/assemblies to `bin/avalonia`, PresentMon to its
pinned tool location, and the profile to the supplied settings file. Before
timing, it also compares the running worker/capture executable paths with those
roles. The managed production capture engine can live outside the repository;
this exception permits hashing it, without installing or altering it.
Build and prepare the isolated
profile first; use its explicit directory with the existing `-Action Start`.
For an authorized qualification, use:

```powershell
./tests/run-game-benchmark-batch.ps1 -ExperimentPlan <plan.json> -DataDirectory <experiment/worker> -Qualification
```

The controller prepares and resumes the game scene for the armed label using
the existing resume-marker procedure. Qualification output is retained separately
and contributes no batch observation. Review it, select the prospective window
and freeze the sample plan before running the batch with the same command without
`-Qualification`. The first batch admission stores the immutable plan snapshot.
Qualification source/environment/build identity and polling interval must match;
the final window must also fit the qualification trace. No individual window is
shifted automatically to accommodate late readiness.

Each admission checks trial order, prior validity, build/configuration hashes,
storage budget and disk reserve. An invalid or interrupted trial blocks the next
one, including manual invocations. Retain the rejected experiment and correct the
setup in a new experiment directory; do not clear its state to retry secretly.
The controller can explicitly resume a partially completed valid batch by
invoking the next declared trial through `game-benchmark.ps1`. The batch wrapper
always starts from the declared first trial and never skips existing receipts.

After the final save, every successful recording-on trial pauses the task-owned
worker and confirms that its capture process has stopped. Qualification review,
inter-trial setup and post-batch analysis therefore leave no unmonitored capture
producer running. Failure/finalization paths also attempt this confirmed pause.
After abrupt controller termination, explicitly pause the isolated worker before
analysis or closure; its incomplete receipt blocks further collection.

During collection, existing worker polls check readiness/control state, process
identity, recovery and gaps. Storage accounting runs in that same polling loop;
no new observer process runs per sample. Save waits contribute their existing
status polls too. Plan for their polling cadence and output growth. Sampling and
storage scans have observer cost and belong in setup qualification. Polling plus
declared reserves is an early-stop policy, not an operating-system disk quota.

Completion requires status samples bracketing both measurement boundaries,
acceptable gaps, a continuous capture identity, progressing capture, and complete
PresentMon window coverage. Failure and incomplete-trial receipts are retained.
Sampled health does not prove uninterrupted health between observations, image
identity, perceptual synchronization or overhead. Collector and presentation
clocks do not establish exact source-phase alignment.

The analyzer reads the frozen batch labels/window and checks receipt hashes.
Qualification is excluded. Valid but statistically inconclusive results stay
inconclusive: admission neither adds observations nor changes thresholds. The
older analyzer path remains available for historical evidence without a frozen
plan; it does not retrospectively qualify that evidence.

## Evidence closure

After the controller stops task-owned producers, inventory the experiment:

```powershell
python tests/experiment_contract.py close <plan.json> --root <experiment>
```

Closure streams file hashing with bounded buffers and records the plan, file
hashes/sizes, retention purposes and present/missing
availability. It deletes nothing and prevents further collection in that
experiment. Future authorized retirement must retain a dated receipt and explicit
availability update alongside the immutable inventory. Recordings, builds and
worktrees are distinct retention classes; ignored paths are not disposable by
default. Retired media cannot support fresh decoding, listening or lineage checks.

## Offline verification

```powershell
python -m unittest discover -s tests -p test_experiment_contract.py -v
./tests/experiment-runtime-checks.ps1
```

These use fabricated traces/files and exercise missing fields, readiness,
process/recovery changes, boundary coverage, sampling gaps, storage limits,
qualification, frozen order, interrupted/invalid batch stopping and closure.
They run in Windows CI without capture or a GPU. Live gaming acceptance remains
separate.

## Recording storage declarations

A game collection plan declares `storage.output_root` as `experiment` and `storage.scratch_root` as `profile/test-tmp`. The latter is the launched worker's private temporary directory inside the experiment. Declare positive `scratch_budget_bytes` and `scratch_shutdown_bytes` in addition to the existing trial, poll, finalization and free-space bounds. The scratch shutdown allowance must fit the shared finalization reserve. A fresh worker start records its PID, birth and scratch path. Existing workers without this binding require a new isolated start.

Both batch and single measured trials check storage before resuming the worker and during sampling and save wait. Standalone Resume and Save also require the plan. Resume monitors for at most `-Seconds` before pausing. Each operation records file paths, sizes and retention reasons. Failed trials keep their partial files and block further collection. Human approval governs retirement.
