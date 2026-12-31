# Development artifact lifecycle

Keep development outputs in owned locations separate from user data.
Use ignored `artifacts/` for test environments and local evidence.
Apply the [experiment contract](experiment-contract.md) and
[recording storage checks](replay-confirmation-package.md#recording-storage-checks)
where applicable. Runtime replay storage follows
[storage admission](../docs/storage-admission.md).

## Retention policy

Ordinary development requires functional reproducibility. Preserve
exact historical inputs and environments when required for qualification,
release, investigation or another documented purpose.

Classify outputs by their purpose and remaining dependencies.

| Class | Treatment |
| --- | --- |
| Disposable | Retire after successful use, verification and release. |
| Diagnostic | Preserve what an unresolved investigation needs. Reassess after resolution. |
| Protected | Follow the applicable qualification, release, ownership or explicit retention requirements. |

A test that successfully verifies an expected failure has passed.
Deliberately broken builds, invalid inputs, interrupted replacements and
corrupt fixtures do not independently create an unresolved investigation.

On unexpected failure, interruption or an inconclusive result, preserve
the evidence required for diagnosis and recovery. Keep the environment
while its contents or dependencies remain necessary or uncertain.
The responsible owner or designated custodian records resolution and
the disposition of the remaining material.

### Retention periods

| Record | Keep until |
| --- | --- |
| Successful routine build logs | Assignment closeout |
| Successful installation and publication logs | Assignment closeout |
| Compact assignment summary | Record in the issue or PR where appropriate |
| Detailed logs from resolved failures | 30 days after recorded resolution |
| Unresolved investigation evidence | Explicit resolution |
| Formal qualification evidence | Applicable qualification requirements |
| Release provenance and required audit records | Permanent |
| Cleanup journals | 90 days after verified completion |

Expiration establishes eligibility for cleanup. Active holds, remaining
dependencies, explicit retention and stronger requirements take precedence.
Use recorded completion and resolution events. Never infer eligibility
from file age alone.

Keep the records needed to verify active ownership, interrupted operations
and outstanding obligations until those obligations are settled.
Ordinary cleanup verification does not require permanent retention of
every file identity, size and hash.

### Disposable environments

The creator owns a disposable environment through retirement or an
acknowledged handoff. Establish its purpose, owner, filesystem boundary
and expected changes at creation. Keep required durable evidence outside
the disposable payload.

Prefer the smallest environment that exercises the behavior. Reuse
compatible immutable inputs. Create complete repositories and nested
repositories only when the behavior under test requires them.

Successful tests should leave no unnecessary disposable repositories,
installations, profiles, publications or fixtures. Verify the environment
is idle and retire it under [scoped cleanup](#scoped-cleanup).

Private reproducible dependency copies expire with their environment.
Protect shared dependencies, unique inputs and required packages.
Publication rotation ends when a disposable environment closes and its
consumers have released it. Preserve release candidates, signed output,
explicit retention and required provenance.

Keep engineering results and maintenance results separate. Record any
blocked retirement with its reason, responsible owner and next action.

Existing commands may require stronger verification or longer retention
while their recovery and ownership mechanisms depend on it. Follow those
requirements until the affected implementation is updated and verified.
A policy change alone does not establish historical eligibility, release
an active hold or authorize bypassing a safeguard.

## Before a trial

Declare all producer, decoder, observer and scratch paths. Combine commitments
on each physical volume, reserve space for shutdown and retained evidence,
and specify the monitored stop threshold. Check both free space and bytes written
against the declared limits before each trial and periodically during builds,
capture, export and shutdown. Document the disposition of each
large output in the plan.

The following detailed retention requirements apply to formal experiments,
recording correctness, performance qualification and other trials requiring
this evidence. Ordinary development follows the
[retention policy](#retention-policy).

| Class | Keep until | Examples |
| --- | --- | --- |
| Audit record | Permanent | Plan, result, failed or inconclusive verdict, logs, build identity, hashes, sizes and deletion journal |
| Active evidence | A named comparison, review or reproduction is complete and its retention decision is recorded | Published media, partial saves, traces, original A/V witnesses |
| Shared fixture | Every dependent run releases it and a reviewed recovery path exists | A pinned generated audio or video source |
| Disposable copy | Successful producer exit, reader closure and verified reproduction from retained bytes | An explicitly registered PCM lane input |

These are retention conditions. When they are satisfied, apply the
[cleanup procedure](#scoped-cleanup) to generated
artifacts, including previously protected test recordings. Preserve the
audit record even after retiring the underlying media.

Consume immutable input at its existing path with a pinned digest and a
read lease for each consumer. Budget any private copies separately. Avoid
copying every fixture into every rehearsal. A move between drives still
counts against the total retained budget. Do not collect new media to test
file management.

Before each trial, compare the proposed budgets with current free space
and measured outputs. Run `python tests/artifact_preflight.py <plan.json>`
from the checkout. Use existing unlinked parent directories on the intended
volumes. Paths are relative to the working directory. This example assumes a
quiescent comparable build including symbols under `artifacts/prior/build`.

```json
[
  {
    "parent": "artifacts", "budget": 3000000000, "reserve": 5000000000,
    "shutdown": 64000000,
    "outputs": {
      "build": {"directory": "artifacts/prior/build"},
      "dependencies": {"bytes": 50000000, "copies": 2},
      "capture": {"bytes": 800000000},
      "export": {"bytes": 800000000},
      "decode scratch": {"bytes": 100000000},
      "retained reports": {"bytes": 10000000}
    }
  }
]
```

All sizes are bytes. Include each new output once, including private copies
and competing commitments. Existing retained evidence and fixtures reused
in place already reduce free space. Supply explicit conservative estimates
for changed workloads, linked trees, allocation overhead and unmeasured
growth. Directory measurements count ordinary logical bytes. Add a row
per independent budget, including scratch on another drive. Each budget must
cover its outputs plus shutdown. Budgets sharing a volume add together and
the largest free-space floor applies. Exit 0 means the estimate fits, 1
means a shortfall and 2 means invalid or unavailable input. Keep the report
with the plan. This snapshot cannot reserve space or authorize a run.

Use a supported shutdown before a limit is reached. Preserve partial
evidence and reconcile the manifest across all volumes. Record what was
retired and why, along with any unresolved retention decisions. Resolve
the space problem before starting another trial.
If protected evidence prevents a safe run, report the space consumers and
stop. Never retire files based on age, location or extension alone.

## Development storage overview

Run `python -B tests/artifact_overview.py` from any registered checkout
for a read-only JSON summary. Check the counts of exclusions, blocked
checkouts, unfinished operations and review warnings. Null reservation
or pending counts mean unknown. Add `--details` for the full report with
paths, consumers, allocation estimates and reasons for exclusions.

Both modes scan the primary and linked checkouts,
including local builds, project intermediates, publications, test outputs,
compact evidence and shared SDK and NuGet caches. Allow time for a full
directory walk. The detailed report lists active build consumers, reservations by
volume and unfinished development runs by working directory. Unknown
checkout ownership requires separate coordination.

`logicalBytes` counts paths. The first group to encounter each volume and
file ID receives its `distinctBytes` and `distinctAllocatedBytes`. Allocation
uses Windows file allocation size or Linux allocated blocks. A null value
means measurement was unavailable. Check `exclusions` for gaps, including
redirected paths and unknown reservation state. Free space, registrations
and commitments are sampled separately and can change during the walk.

`potentiallyReclaimableBytes` estimates only single-link allocations for
Desktop builds and private HTTP caches with ownership and inventory records.
Known holds, active volume commitments and uncertain reservation state
exclude candidates. The overview skips content validation, open-handle
checks and actual retirement. Verify candidates with the
[checkout report](../docs/development.md#development-storage) and follow
[scoped cleanup](#scoped-cleanup) before acting. Evidence warnings use
the [compact evidence](#compact-development-evidence) review thresholds.

### Storage review thresholds

Review ordinary development storage against these initial targets.

| Category | Review threshold |
| --- | ---: |
| Unnecessary inactive worktrees | 0 |
| Disposable environments after successful closeout | 0 GB |
| Shared development dependencies | 10 GB |
| Evidence and diagnostic records | 1 GB |
| Overall ordinary development storage | 25 GB |

These are investigation thresholds. Validate them against representative
workflows. They grant no cleanup authority and impose no concurrency or
active worktree limits. Existing admission and resource safeguards remain
in effect. Active experiments and qualification retain their own budgets.

Report a concise summary by default. Provide detailed inventories,
measurement exclusions and dependency information when needed.
Distinguish logical bytes, distinct allocation and observed free-space
changes.

## Inspect both roots

Run `python tests/artifact_inventory.py <evidence-root> <repository-artifacts>`
against quiescent directories. The command is read-only. It counts logical
bytes once per volume and file ID across all roots. It charges shared objects
to the first group encountered, lists skipped links and exits with an error
on unreadable input. Sparse allocation, compression, other streams and links
outside these roots can change the space recovered. Measure free space on
each volume before and after maintenance. This report grants no deletion
authority.

For formal trials, protected evidence and cleanup requiring a complete
per-file receipt, close all writers and run
`python tests/artifact_inventory.py --hash-files <trial-root> <scratch-root>`.
Save its JSON outside the scanned trees alongside the build identity, plan,
trial result, logs and retention decisions before the next trial. Include
failed and inconclusive runs. The command streams SHA-256 for each path,
checks identity and metadata around each read and rejects links or changed
files. Count hard links once in storage totals. Keep the full set of path
records for recovery. A missing receipt, failed hash pass or moving file
requires preserving the entire run for reconciliation. Never treat a partial
inventory as permission to remove anything.

## Compact development evidence

Use this procedure when a sealed inventory or independently verifiable
evidence archive is required. Ordinary successful operations may retain
a compact summary under the [retention policy](#retention-policy).
Keep existing receipts and ownership records while active recovery,
verification or retention requirements depend on them.

Use the **primary checkout's** ignored `artifacts/evidence` as the dedicated
store, outside linked checkouts and all source directories. With writers
closed, select the exact test roots and the required compact audit records.
For example, set `$store` to that absolute store path, `$run` to the closed
fixture and `$build` to its build identity. Use a fresh execution ID per try.

```powershell
python -B tests/artifact_evidence.py capture --store $store --issue 284 --execution test-01 --build $build --outcome passed --source $run --record "$run/manifest.json" --record "$run/result.log"
```

Repeat `--source` for additional roots. Capture stores each path, volume,
file ID, link count, size and SHA-256. Supply `--sealed <inventory.json>` to
reuse a matching hashed inventory. Capture rechecks the inventory before
publishing. Only explicit `--record` files within those roots include content.
Use UTF-8 logs or text up to 1 MB each and JSON or JSONL up to 8 MB each.
Keep recordings, dumps, binaries and installs at their protected paths.
Include retention decisions and references in the manifest. Preserve the
closed deletion journal as a separate execution linked to the original digest.

Keep the returned `sha256` in the maintenance plan as `$digest`. Recheck the
exact source list immediately before any separately authorized retirement.

```powershell
python -B tests/artifact_evidence.py verify --store $store --issue 284 --execution test-01 --sha256 $digest --source $run
```

Omit `--source` for archive-only review after removal. Read the verified JSON
at the returned `path`. Only a checked source with outcome `passed` can return
`retirementReady`. This checks evidence integrity alone. Apply all
[scoped cleanup](#scoped-cleanup) checks independently. Preserve `failed`,
`partial` and `inconclusive` originals until settled. On interruption, mismatch
or error retain the originals and incomplete transfer and retry under a fresh
ID. Never overwrite an earlier execution.

Review `warnings` at 1 MB per execution, 25 MB per issue and 1 GB overall
(decimal logical bytes, including incomplete transfers in store totals).
Review excess and compact safely. Warnings never authorize deletion.

## Shared disk reservations

For agent recordings and large outputs across worktrees of one checkout,
reserve the plan before starting. Use the same plan format and directory
as the [preflight](#before-a-trial). Include commitments outside the ledger
once. Do not repeat registered budgets. Keep the primary checkout's ignored
`artifacts/` directory available. Choose a fresh run ID for each attempt.
For reserve and release, use the session UUID supplied by Codex in
`CODEX_THREAD_ID`. If missing or invalid, resume the assigned session.
Do not set the variable manually.

On first use only, after confirming with all owners that there are no
outstanding commitments, initialize once with
`python -B tests/artifact_reservations.py init`. This refuses an existing
file. Never initialize to recover missing or damaged state. Reconcile the
ledger with existing receipts and owners before proceeding.

```powershell
python -B tests/artifact_reservations.py status
python -B tests/artifact_reservations.py reserve $run $plan
```

The helper serializes admission in the primary checkout's local
`artifacts/f10-reservations.sqlite3`. It counts full outstanding budgets
on each requested volume and uses the largest free-space floor. This is
conservative while a trial is writing. Exit 0 with `reserved: true` admits
all volumes together. Exit 1 means insufficient budget or capacity. Exit 2
means invalid input or an unconfirmed state. In either case defer the run.
Save the receipt with the plan. Check active rows after interruption.
Never retire the ledger or its sidecars as test output.

The reservation coordinates participating sessions only. It cannot reserve
physical blocks, control other clones or replace live checks, source consent
or the [shared host turn](experiment-contract.md#shared-host-turn).
Recheck actual space at start and during execution. Stop only the owner's
trial through supported shutdown before exceeding a limit.

After confirming cancellation before launch or shutdown of all writers,
record the outcome and remaining files, then release the reservation.

```powershell
python -B tests/artifact_reservations.py release $run --stopped
```

Verify release with `status`. Only the originating session may release
its run. A timeout never frees capacity. Resume the original session
for release if possible. If it cannot return, keep the commitment and
report the run, owner, volumes and evidence of shutdown for an explicit
recovery decision. Never impersonate the owner or reset the ledger.

### Ordinary development operations

Use the same [plan](#before-a-trial), ledger and session for ordinary
development writes. Estimate unknown outputs before admission. Aggregate
related budgets across all drives, including scratch copies, outputs and
shutdown. Count unregistered commitments once. Leave registered budgets
out of the plan. Keep comparable directories quiescent and unchanged, or
use conservative explicit byte estimates to avoid repeated measurement.

Run the following stages separately from the same directory with an
unchanged plan. Keep each receipt with the operation evidence.

1. Before writing, run
   `python -B tests/artifact_reservations.py development $run $plan`.
   Below 500,000,000 bytes this checks available capacity and outstanding
   commitments without registering a budget. At or above that total it
   reserves all affected volumes together and preserves 20 GB on the
   Windows system volume (on Linux, the root volume) and 10 GB elsewhere.
   Stricter floors apply. Exit 0 admits either route. Exit 1 reports a
   shortfall. Exit 2 means uncertain state. Defer on either failure.
2. While writing, run
   `python -B tests/artifact_reservations.py check $run $plan`
   between bounded steps and periodically during longer ones. For a
   reservation, this checks real free space against shutdown needs,
   applicable floors and other owners' commitments. The caller must
   also track bytes written against each budget, allow for writes until
   the next check and safely stop its own work before exceeding limits.
   A failed check leaves the reservation active.
3. After confirming cancellation before launch or shutdown of all
   writers, account for every output. Run
   `python -B tests/artifact_reservations.py finish $run $plan --stopped --remaining $build $scratch`
   with all remaining output directories. Use `--empty` in place of
   `--remaining ...` only after verifying no files remain. This records
   the inventory in the response and releases any matching reservation.
   Verify with `status`. Preserve unresolved commitments for explicit
   reconciliation. Never use the recording release route to bypass this step.

### Assignment startup and interrupted development

Reuse the absolute Git common directory already verified for this assignment.
Run `python -SB tests/artifact_startup.py $common` once. Without that path,
`python -B tests/artifact_reservations.py startup` also runs Git discovery.
Both read only the shared ledger. An empty `pending` list needs no follow-up.
A missing or invalid ledger is an error. Follow the
[initialization safeguards](#shared-disk-reservations) before admission.

Build closeout and assignment retirement register their journal before
retirement. Entries with empty `volumes` refer to these operations. Check
the named checkout and journal before retrying. Keep interrupted entries
for explicit reconciliation. The storage overview also lists blocked
assignment releases and incomplete worktree journals by target checkout.

Substantial admission registers the run and its context atomically.
Startup lists each unfinished run with its owner, volume commitments,
working directory, plan location and any retirement journal. Older records
may lack context. Inspect only flagged operations. Verify session ownership
and the original plan against receipts. Leave live operations alone. On
ambiguous state, timeout or owner loss, keep the full commitment and report
the pending entry, last known writer state and evidence for explicit recovery.
Only the original owner may finish, even after a timeout.

If a substantial operation includes retirement, register its separate,
durable journal at admission with `development $run $plan --journal $journal`.
Start the journal with the run identity before retirement. Preserve it even
on cancellation. Once all writers are confirmed stopped, from the original
directory run:

```powershell
python -B tests/artifact_reservations.py review $run $plan --stopped --remaining $build $scratch
```

Compare journal entries to the sealed inventory, actual survivors and prior
receipts. Use `--empty` only after verifying no outputs remain. Preserve the
review and unresolved evidence. For registered journals, supply the confirmed
`reviewDigest` via `--reviewed-journal $digest` on the same `finish` command
described above. A changed journal or survivor invalidates the digest. Missing
or ambiguous evidence requires investigation. Neither command removes files.
Reassess [cleanup authority](#scoped-cleanup) independently before any retry.
Repeat startup to verify completion. The ledger retains the release timestamp.

## What the runners enforce

The managed launcher uses a fresh sibling scratch directory by default.
Set `F10_TEST_LAUNCHER_DISK_SCRATCH` before preparing the plan to use a
different volume. The launcher checks volume identity, combines commitments
on shared volumes and keeps 32 MiB of the 64 MiB scratch budget for shutdown
and the inventory. Checks are sampled. They cannot enforce a filesystem quota.
The scratch receipt `retention-inventory.json` records the helper build ID,
paths, sizes, volume identities, closure and retention. Keep the separate
post-run hashes with it so scanning large recordings stays outside timing.

| Route | Guard and evidence |
| --- | --- |
| [Closed worker](replay-ownership.md#closed-worker-checks) | 2.2 GB output, stop at 2 GB. Keep 64.5 GB free on the output and scratch volumes and 150 GB on the system drive. Each MP4 has its own hash in the trace. |
| [Worker soak](worker.md) | 4 GB plus 256 MB per live save slot or 80 MB per synthetic slot. One slot plus one per full 120 or 30 seconds respectively. Reserve 1 GB for closure and keep 60 GB free. |
| [Pacing](frame-pacing.md) and explicit live audio | Output and scratch checks cover capture, save waits and decoding. Pacing defaults to 6 GB with 1 GB for closure. Live audio uses 256 MB with 32 MB for closure. Both default to a 60 GB free-space floor. |
| Ordinary worker and calibration | Existing allocation and qualification rules remain in force alongside the [launcher checks](replay-confirmation-package.md#recording-storage-checks). Use newly prepared plans with matched helpers. |
| [Game experiments](experiment-contract.md#recording-storage-declarations) | Each measured trial keeps its build inputs and hashed inventory in its result. An unresolved inventory keeps collection blocked. |

Other routes, including standalone saved-clip reanalysis, window checks,
migration and private or archived launchers, need their own reviewed storage
controls. The Linux inventory supports ordinary files and hard links.
Automatic retirement uses Windows handle checks and is unavailable on Linux.

## Automatic retirement and recovery

The closed worker registers only its staged engine copy for retirement.
The generated segments remain shared, read-only inputs. Each session gets
private writable cache files for pruning. The engine is eligible only after
the worker exits and all decoder checks succeed.

The [v2 offline audio shard pilot](replay-latency.md#testsreplay-audio-shard-pilotps1--planfile)
uses [TrialCopies](../projects/F10Recorder.WorkerChecks/TrialCopies.cs).
Its 14 partition inputs share the existing output budget. Each is created
exclusively and registered by the writer. Once all 23 producers have exited
and the three cases pass, the helper durably records the source byte ranges,
identities, sizes and SHA-256 values in `trial-copies.json`. It rechecks the
retained source and the actual copy, requires exclusive access and a single
link and a single unnamed stream and removes only that verified file
through its open handle. The
original source, codec outputs, decodes, measurements and unknown files stay.
Other runners keep their existing retention policies. Old frozen packages
require their original helpers.

Run `python tests/review-trial-copies.py <trial-root>` after shutdown.
The default review compares the files with their recorded dispositions and
terminal summary. Protected copies may remain. Inspect their reasons in the
output. The default leaves `recoveryVerified` null and does not open recovery
sources named in the journal.

To check whether you can reproduce the copies, identify each retained source
from the original plan and supply its path explicitly. For example, after
the device-free check below, run

```powershell
python tests/review-trial-copies.py artifacts/recording-footprint-ci/pass --verify-source artifacts/recording-footprint-ci/fixture
```

Repeat `--verify-source` once per distinct file in a multi-source trial.
Use direct paths. The review rejects a symbolic link or junction in the
supplied path even when a later `..` would hide that component.
Keep the sources quiescent. The tool streams each recorded range and checks
its SHA-256 without recreating a copy. It reports `verified`, `missing`,
`truncated` or `changed` per range. A match establishes only the recorded
bytes. It cannot establish the integrity of unrelated bytes or resolve an
interrupted cleanup.

| Exit | Meaning |
| --- | --- |
| 0 | Dispositions agree with the summary and any requested range checks passed. |
| 1 | Preserve the run for review. Check both `reconciled` for the journal and `recoveryVerified` for the source bytes. |
| 2 | Review could not complete, for example because the supplied sources differ from the recorded set, a path was redirected or a file changed during hashing. Preserve the run. |

Both modes are read-only and can be repeated after interruption.

If the terminal summary is missing, keep the entire remaining run. Reconcile
each recorded range with its numbered disposition, current path, file ID,
size and digest. An absent path without a disposition is unresolved.
For recovery, read exactly `Bytes` from `Source` starting at `Offset` into a
fresh isolated file and verify `Sha256`. This recovers content only.
A changed or missing source, ambiguous ownership, a live reader or an
incomplete run blocks disposal. Never replay a file list as a deletion script.

For a device-free check, run the Release WorkerChecks assembly with
`--recording-footprint-checks <fresh-artifacts-root>` (CI uses
`artifacts/recording-footprint-ci`). This creates tiny
fixtures, one NTFS hard link, an alternate stream and synthetic receipts.
Verify `pass`, `interrupted` and `partial` with the review command above.
Expected exit codes are 0, 1 and 1. The last case interrupts retirement
after one disposition and preserves a replacement file at the original name.
No capture, audio device or encoder is used.

## Inventory

From the repository root, select explicit artifact roots for the review.

```powershell
git worktree list --porcelain
git --no-optional-locks -C $worktree status --short --branch
python -B tests/artifact_inventory.py $artifactRoot
```

Repeat status for each listed worktree. Check its branch, unique commits,
untracked work, active owner, checkpoint, PR and holds. A clean checkout
can still contain ignored evidence. Compare all relevant roots together
in one inventory for shared files. Report skipped links and inaccessible
roots as unknown. Do not follow them.

| Worktree or group | Owner and activity | Unique bytes and shared bytes by volume | Retention and evidence | Possible recovery |
| --- | --- | --- | --- | --- |
| Selected root | Branch, revision and pending work | First-observation attribution, identify overlaps | Active, protected, reproducible or unknown | Verified source and hash, or unknown |

Check manifests, readers and writers against the [trial plan](#before-a-trial).
Protect failed, partial and uncertain evidence and user media. Separate
reproducible dependencies from trials. Logical bytes, especially shared
files, do not predict reclaimed space. Inventory is read-only. Report
candidate paths, exact owners, unique bytes, active consumers, recovery
options and exclusions in one local plan. Reuse verified inputs in place.

On closed roots, run `python -B tests/artifact_inventory.py --duplicates <root1> <root2>`.
The report includes the full hashed inventory. Each `duplicateCandidates`
group matches byte count and SHA-256 and lists one path per distinct volume
and file ID. Inspect the full path records for hard links and consumers.
An identical copy is a reuse candidate, never proof that it can be deleted.

## Scoped cleanup

Check the [current assignment and grant](../AGENTS.md#choose-the-task)
before acting. Apply authorization only to the responsible executor or
designated maintenance agent. A review, coordination role, inventory,
expired retention period or merged badge alone grants no permission.
Respect later limits and holds.

Keep the required records outside the target. Identify the exact scope
and reason, verify ownership and remaining dependencies, and recheck
immediately before removal. Stop on unexpected changes, uncertain
boundaries or incomplete recovery. Verify the result and record any
remaining obligation. Measure storage recovery for maintenance operations.

Use the applicable procedure below. Preserve stronger requirements for
protected material. Never grant blanket deletion authority, force removal
or replay an uncertain operation without reconciliation.

### Ordinary disposable environments

1. Establish exclusive ownership, purpose, original root identity and
   expected contents from the creating operation. Confirm that the root
   is a disposable environment and contains no registered development
   worktree, user data or independent valuable work.
2. Confirm producer completion, closed readers and writers, released
   consumers, settled investigations and preservation of required
   evidence. Check nested environments and external dependencies.
3. Match the current root and contents to the declared scope. Expected
   test modifications may be retired with the environment. Preserve
   unexpected changes and independently valuable repository state.
4. Inspect links without following them. For an owned junction or
   symbolic link, verify its identity and destination and remove only
   the eligible link. Preserve external targets. For hard links, verify
   file identity and dependencies. Remove only eligible names and
   account separately for physical recovery. Stop on uncertain links,
   unexpected streams or changed boundaries.
5. Retire the verified environment as a unit using a supported operation
   that enforces these boundaries. Verify removal, preserve the required
   summary and journal, and reconcile outstanding commitments.

Use verification appropriate to the risk. A fresh, exclusively controlled
environment may use its creation and closure records without permanently
archiving a per-file inventory. Use stronger verification for historical,
shared, changed or sensitive material.

### Historical environments

Equivalent historical evidence may establish ownership when modern
creation records do not exist. Reconstruct the creating operation,
purpose, original source, expected modifications and custody from
independent evidence. Verify current contents, repository state,
dependencies, filesystem identities and retained evidence.

For test repositories, account for unique commits, references, staged
and unstaged changes, untracked and ignored material, nested repositories
and hidden changes. Verify expected modifications against the relevant
historical test behavior.

Missing modern receipts alone do not rule out retirement. Unresolved
provenance, unique work, remaining dependencies or uncertain boundaries
do. Record the disposition before acting.

### Expired ordinary records

Verify the applicable retention period, recorded completion or resolution,
ownership and absence of remaining obligations. Preserve records required
for interrupted operations, outstanding dispositions, qualification,
release or explicit retention. Retire only the identified eligible records
and verify the outcome.

### Generated artifacts and recordings

Use this procedure for generated recordings, protected outputs and
individual generated files outside the verified ordinary disposable
environment procedure.

1. Establish F10 test ownership from the plan, manifest and actual output
   roots. Confirm shutdown, closed readers and writers, and release by all
   dependent comparisons, reviews and recovery plans. Check across worktrees.
   Never infer eligibility from age, extension or ignored status.
2. Seal the [per-file inventory](#inspect-both-roots)
   with `--hash-files`. Keep the complete receipt and audit record, including
   logs, reports and failed, partial or inconclusive verdicts. A hash cannot
   restore footage. Record any loss of replay or reproduction capability.
3. If covered, retire the exact inventoried test recordings and other
   released generated evidence, including formerly protected outputs.
   No prior disposable label is needed for this maintenance operation.
   Preserve personal media, source files, active inputs, unresolved runs,
   missing receipts and any explicit retention requirement. Existing
   runner-specific recovery checks still apply.
4. Verify the direct path, volume, file ID, size, hash and exclusive access
   against the receipt. Skip links, additional streams, concurrent changes
   and ambiguous targets. Remove only the verified file, never a directory
   tree or a replayed list. Verify its absence and update the manifest.

### Merged worktrees

1. From another checkout, identify the exact registered linked worktree,
   full branch ref and current tip. Exclude the primary checkout, current
   working tree, locked, detached or redirected worktrees and any active
   session, process or reservation. Confirm the owner has released it.
   Keep required evidence and checkpoints outside it. Use a separate
   sibling location for new checkouts. Exclude nested checkouts in
   either direction. The only exception within the primary checkout is
   an independently registered leaf below its ignored `artifacts/` area,
   outside `evidence/`, with no primary tracked paths there, intervening
   repository or contained registration.
2. Refresh the verified origin. Confirm that the **current tip** was merged
   into `main`. Check the merged PR's repository, branch, exact original
   head, base and merge commit on current `main`. This also covers squash
   and rebase merges. For a direct Git merge verify the integration record
   and ancestry of the tip on current `main`. An old merge of the same
   branch name, a closed PR or a newer local commit does not qualify.
   For [multi-writer closeout](../docs/development.md#multi-writer-closeout),
   verify each exact released tip is an ancestor of the pinned reviewed
   head or is that head. Compare the entire reviewed change from its
   unique merge base with the exact linear landing range for squash
   or rebase. Reject partial matches or ambiguous history.
3. Recheck the registration, head, branch and contents. Inspect ignored
   paths explicitly because Git may remove ignored files in a clean tree.

   ```powershell
   git worktree list --porcelain
   git --no-optional-locks -C $worktree status --porcelain=v1 --untracked-files=all --ignored --ignore-submodules=none
   git -C $worktree ls-files -v
   ```

   Require clean tracked and staged state. Resolve hidden changes
   (including assume-unchanged or skip-worktree entries), untracked or
   ignored data, submodules and nested repositories before removal.
   Preserve unique work. Retire eligible artifacts separately under their
   own authority. Never discard changes to make the check pass.
4. With verified coverage, use `git worktree remove -- <absolute-path>`
   for that single released checkout. Never force, prune, delete the
   directory manually or delete the branch. Verify the registration and
   path are gone and the branch still points to the recorded tip.
