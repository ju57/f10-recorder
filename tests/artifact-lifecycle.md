# Development artifact lifecycle

Use a fresh ignored run under `artifacts/` and apply the [experiment contract](experiment-contract.md)
and [recording storage checks](replay-confirmation-package.md#recording-storage-checks).
This workflow covers development tests. Runtime replay storage follows
[storage admission](../docs/storage-admission.md).

## Before a trial

Declare all producer, decoder, observer and scratch paths. Combine commitments
on each physical volume, reserve space for shutdown and retained evidence,
and specify the monitored stop threshold. Check both free space and bytes written
against the declared limits before each trial and periodically during builds,
capture, export and shutdown. Document the disposition of each
large output in the plan.

| Class | Keep until | Examples |
| --- | --- | --- |
| Audit record | Permanent | Plan, result, failed or inconclusive verdict, logs, build identity, hashes, sizes and deletion journal |
| Active evidence | A named comparison, review or reproduction is complete and its retention decision is recorded | Published media, partial saves, traces, original A/V witnesses |
| Shared fixture | Every dependent run releases it and a reviewed recovery path exists | A pinned generated audio or video source |
| Disposable copy | Successful producer exit, reader closure and verified reproduction from retained bytes | An explicitly registered PCM lane input |

These are retention conditions. When they are satisfied, apply the
[cleanup procedure](../docs/agents/operations.md#scoped-cleanup) to generated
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

## Inspect both roots

Run `python tests/artifact_inventory.py <evidence-root> <repository-artifacts>`
against quiescent directories. The command is read-only. It counts logical
bytes once per volume and file ID across all roots. It charges shared objects
to the first group encountered, lists skipped links and exits with an error
on unreadable input. Sparse allocation, compression, other streams and links
outside these roots can change the space recovered. Measure free space on
each volume before and after maintenance. This report grants no deletion
authority.

After all writers close, run
`python tests/artifact_inventory.py --hash-files <trial-root> <scratch-root>`.
Save its JSON outside the scanned trees alongside the build identity, plan,
trial result, logs and retention decisions before the next trial. Include
failed and inconclusive runs. The command streams SHA-256 for each path,
checks identity and metadata around each read and rejects links or changed
files. Count hard links once in storage totals. Keep the full set of path
records for recovery. A missing receipt, failed hash pass or moving file
requires preserving the entire run for reconciliation. Never treat a partial
inventory as permission to remove anything.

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
or the [shared host turn](../docs/agents/issue-tracker.md#shared-host-turn).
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
