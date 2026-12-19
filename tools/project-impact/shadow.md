# CI suite proposals, version 1

Refs #176 and #143. This is a shadow rollout. All applicable code suites
remain mandatory. No job consumes the proposal.

## Map and coverage

[shadow.py](shadow.py) pins the two reviewed workflow blobs at the
[Windows split](../../docs/research/ci-inventory/migration.md) and this
reporting change. Recheck the command allocation with
`python -B docs/research/ci-inventory/test_migration.py` (PyYAML).
The test compares every Windows step with the original job, checks the
exact additional reporting block by digest and compares the remaining
workflow with 7ab0d58. Reconcile command or fixture changes before
refreshing either pin. Run the [graph tests](README.md) as well.

| Suite | Project roots and indirect work | Proposal |
| --- | --- | --- |
| core-ubuntu | CoreChecks, Metrics, repository lint, routing and accounting | Always keep |
| desktop-calibration | Desktop, Guards, WorkerChecks, MigrationTests, confirmation and calibration | Always keep for Guards |
| worker-storage-audio | WorkerChecks and LoopbackChecks, storage, pilot and virtual audio fixtures | Only propose exclusion for fully mapped edits without either root |

The [graph](impact.py) checks the build inventory at both ends, follows
literal links and transitive references and includes conditional edges.
Both Windows groups build WorkerChecks. LoopbackAudio.cs reaches Windows
and LoopbackChecks directly, Desktop and WorkerChecks through Windows and
MigrationTests transitively. ReplayMp4Checks.cs reaches CoreChecks,
WorkerChecks by link and MigrationTests through WorkerChecks. Keep all
three suites for either edit.

From a550e93 through 87d14c3 no project, props or lock file changed.
Refs #188 and #197 supplied Markdown and draft routing. Refs #198
changed acknowledgement checks, #199 and #200 changed Core and Desktop
sources and #201 assigned the Windows commands. Refs #202 added teardown
fixtures, changed endpoint, platform and audio sources and updated the
Guards baseline and audit. Keep the entire mixed range. No fixture
crosses the Windows split. Recheck future script or runtime dependencies
before considering any exclusion.

Through bc2d3c1, the review and skill updates changed guidance only.
The [profile checks](https://github.com/ju57/f10-recorder/actions/runs/50293925229)
added a report alongside MigrationTests edits. The
[exception audit](https://github.com/ju57/f10-recorder/actions/runs/50296623635)
added WorkerChecks fixtures alongside audit and check edits. Replaying
each landed range keeps all groups. Both full runs passed. Neither
changed the workflow or project pins. Actual savings were zero.

## Worker script coverage

A wrapper can start reading a Desktop file without changing the workflow.
The wrapper edit itself keeps all suites. To catch a later Desktop-only
edit, the trusted reporter compares the script inventory at **both ends
of every range** against one reviewed digest. It never imports scripts
from the trees under analysis. A mismatch returns exit 2 and keeps all
groups, even when the changed wrapper is absent from the current diff.

The numbers refer to the [command inventory](../../docs/research/ci-inventory/commands.md).
Paths below are relative to `tests/`.

- Step 16 runs `test_recording_launch_coverage.py`, `test_window_measurement.py`,
  discovered `test_artifact_*.py` tests and `review-trial-copies.py`. Include
  the local imports `window_measurement.py`, `artifact_inventory.py` and
  `artifact_preflight.py`. To cover new discovery matches and local imports,
  include all Python modules under `tests/`, even those outside the current
  import graph. Also include top-level modules and package initializers in
  the checkout root. An added `unittest.py` there can change what
  `python -m unittest` executes. Match `.py`, `.pyc` and `.pyd` without
  regard to case.
- Steps 70 and 71 use `pilot-storage.ps1`. Step 70 also runs
  `pilot-storage-launch-checks.ps1`, which invokes the wrapper. Step 16
  reads every `*.ps1` under `tests/` as input, so even a change to a
  launcher read only as text requires review.

At eafd02e the inventory covers 35 Python and 90 PowerShell files.
The digest binds the original path and Git blob ID of each entry, including
the membership of discovered sets. This check covers the reviewed scripts.
It does not establish independence of compiled code, external packages or
runtime loading.

### Reviewing a change

From the repository root, use a trusted copy of the tool and a committed
snapshot. To inspect another revision replace HEAD with its full commit ID.

```sh
python -I -B -c "import sys; sys.path.insert(0, 'tools/project-impact'); import shadow, impact; scripts = shadow.worker_scripts(impact.snapshot('HEAD')); print(*sorted(scripts.items()), sep=chr(10)); print(impact.snapshot_digest(scripts))"
```

Compare the listed paths and blobs with the last reviewed tree. Inspect
new imports, discovery rules and runtime dependencies. If the worker now
depends on another root, keep all suites until the map covers it. Update
the inventory rules and tests as needed before changing
`WORKER_SCRIPT_DIGEST` in the trusted reporter. Run the [graph and suite
tests](README.md) and review the diff. The script change itself still
gets full verification. Only later ranges with both trees matching the
reviewed inventory can produce a proposal again.

## Ranges and controls

The [router](../../.github/workflows/ci.yml) supplies merge-base to PR
head plus base to merge when diverged, or before to after on main.
The trusted base supplies the inventory and Python files. Candidate
tests run separately in portable CI. On initial deployment the base
lacks shadow.py and the route reports unavailable. Subsequent full
runs append one reason per group. Existing [event rules](../../docs/ci-events.md)
still govern drafts, docs, full-ci, release tags and manual runs.

Run `python -I -B tools/project-impact/shadow.py START END` with full
commit IDs and optionally a second pair. Use the complete router pairs.
Exit 2 indicates an uncertain result. A missing object or any nonzero
exit means keep all. The tool unions
ordinary edits across both snapshots and ranges. Empty, shallow,
ambiguous, unknown, build, mode, added and removed inputs keep all.
Renames include deletion because rename detection is off. Treat a
missing report or timeout the same way. The summary cannot select jobs.

## Replay against completed PRs

Each head below has the exact tree of its squash on main. Replay the
listed range with the CLI. Suite seconds are completed minus started
from each linked run's jobs, excluding queue, route and gates.
All listed jobs passed.

| PR and run | Base to head | Paths | Portable | Windows before split or desktop + worker | Shadow result |
| --- | --- | ---: | ---: | --- | --- |
| [198](https://github.com/ju57/f10-recorder/actions/runs/50268895291) | 96623df to b07508d | 2 | 95 | 381 | Full, addition |
| [199](https://github.com/ju57/f10-recorder/actions/runs/50272326702) | 0f8c2af to 628ce09 | 33 | 72 | 364 | Full, earlier workflow |
| [200](https://github.com/ju57/f10-recorder/actions/runs/50276324873) | 712db85 to bf20d8e | 14 | 78 | 389 | Full, earlier workflow |
| [201](https://github.com/ju57/f10-recorder/actions/runs/50279980828) | 7ab0d58 to 414d173 | 4 | 83 | 167 + 222 | Full, allocation change |
| [202](https://github.com/ju57/f10-recorder/actions/runs/50282619723) | 361fecb to fbda377 | 7 | 95 | 305 + 247 | Full, mixed fixtures |

Five of five kept all available suites, 12 of 12 suite jobs green,
zero observed missed failures and zero proposed runner seconds saved
out of 2,498. These successful runs alone cannot estimate failure
sensitivity. Replaying only the 14 Desktop paths from #200 on the
87d14c3 graph proposes dropping worker-storage-audio. The original
job was combined so there is no measured saving for that proposal.
The split worker times above describe other workloads. Actual savings
remain zero and the 30% target is open.

[Failure fixtures](test_shadow.py) replace Desktop, linked audio and
linked MP4 sources with the same compiler directive (verified separately
as CS1029 with SDK 10.0.401). The Desktop case retains its build and
proposes excluding worker only. Both linked cases retain every build
that consumes the error. Zero missed affected groups in three injections.
This checks selection against known compile errors without running three
broken builds. A multi-commit edit and two-range union restore worker.
[Routing tests](../../.github/scripts/test_ci_routing.py) inject a failed
suite into the actual gate, check both override paths and tags, and show
that a proposal printing a fake selection leaves full checks required.

## Rollback

Apply full-ci to force all suites immediately. The routing fixture
verifies the bypass and full output. Manual dispatch and release tags
also use full verification. To remove reporting revert this change,
including its exact-block migration assertion, preserving any later
changes. No settings or scheduling changes are needed. Keep exclusions
disabled until representative split runs show parity and benefit,
runtime dependencies are reviewed and the owner explicitly approves.
