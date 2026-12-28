# Windows suite migration

Refs #173. This implements the command allocation proposed in Refs #142.
Use the [numbered commands](commands.md) and [fixture notes](README.md)
together with the [workflow](../../../.github/workflows/ci.yml).

## Allocation

The comparison from 9259dc2 to fd92457 (Refs #188) found zero removed
commands and three additions. The 89 entries remain in order. Ubuntu
also runs test_classifier.py, test_validator.py and test_ci_routing.py
before lint. The standalone project impact tool adds no invocation.
No project, fixture source, lock or selector changed between those pins.
The new route fetches history, classifies the range, validates Markdown
and explains fallback. The required matrix consumes the route and suite
results. This migration leaves those jobs, the portable job, event and
concurrency rules and separate Codex review intact.

| Windows matrix group | Original steps | Work kept together |
| --- | --- | --- |
| Both | 9–10, 14–15 | Credential-free checkout, SDK, locked WorkerChecks restore and Release build on that runner |
| desktop-calibration | 11–13, 19–27 | Desktop restore and build, Guards and its baseline, audited MigrationTests build, profile pair and all offscreen controls including the paused pipe |
| desktop-calibration | 17–18, 31–35, 38–39, 41–47, 67–69 | Confirmation availability through GITHUB_ENV, managed and standalone checks, publication diagnostics, snapshots, timing, catalog, launch quality and pilot preparation |
| worker-storage-audio | 28–30, 36–37, 57–58, 64–66 | Replay and process fixtures, recovery reports, status, acknowledgement and capability sensitivity pairs |
| worker-storage-audio | 16, 40, 50–56, 70–71 | Footprint and its three readers, ledger and storage phases, supervision, verified local pilot assembly and process plan |
| worker-storage-audio | 48–49, 59–63 | Playback storage and acquisition, packets, LoopbackChecks build, virtual recovery, switching and polling |

Each group follows source order. The 35 and 32 steps include four shared
steps, accounting for all 63 Windows steps. No shared writable directory
or binary crosses runners. The job predicate still applies before matrix
expansion. Both legs must succeed for a full Windows result. Disabling
fail-fast lets the other leg finish when one fails. There is no automatic
retry. Use **Re-run failed jobs** for diagnostics.
After Refs #197 only the latest automatic first-attempt ready PR run
can supply required CI results. Confirm its head, event, labels and
outcomes using the [rollout guide](../../ci-events.md).

### Integration on 7ab0d58

Refs #197 added draft quality checks, overrides, event handling and
diagnostic gate names. The split preserves the entire workflow outside
Windows allocation, including the lightweight predicate on both suites.
The two draft discovery commands repeat the artifact and review tests
on a separate route. They cannot replace full verification.
Refs #198 changed the [acknowledgement fixtures](../apply-acknowledgements.md)
inside step 65. Keep the 13 normal cases, the separate sensitivity run,
its exact single failure and exit checks. Refs #199 and Refs #200 updated
Core and Desktop sources without changing the job inputs or selectors.
Use the current checkout for all builds and tests.

The [ready PR before migration](https://github.com/ju57/f10-recorder/actions/runs/50276324873)
took 389 Windows seconds. The [main push](https://github.com/ju57/f10-recorder/actions/runs/50277895532)
took 438, including 145 seconds for Desktop restore versus 16 on the PR.
Compare ready runs first. Report both summed Windows durations and the
interval from first Windows start to last finish. The earlier dispatch
measurements below describe their own revisions.

## Build decision

The [dispatch comparison](https://github.com/ju57/f10-recorder/actions/runs/50264240928)
on 1563114 kept the original workflow running alongside three temporary
jobs. Compare the same completed-segment publication check (step 29)
with a fresh locked WorkerChecks build and with the runtime tree from
the Desktop job after MigrationTests built. Both passed.

| Job | Checkout + SDK | Build work | Transfer | Check | Total runner seconds |
| --- | ---: | ---: | ---: | ---: | ---: |
| producer | 8 + 24 | 79 | 0 pack + 3 upload | — | 121 |
| independent | 6 + 27 | 8 restore + 16 build | 0 | 2 | 65 |
| reuse | 6 + 23 | 0 | 1 download + 1 verify and extract | 10 | 48 |

Times in seconds from the jobs API, rounded by GitHub. Total uses job
completion minus start including runner overhead and cleanup. Producer
build work includes Guards. To reproduce, read the workflow at 1563114
and the jobs endpoint for that run. Compare producer plus one consumer,
excluding the unchanged suites and initial queues. Remove the three
upload seconds for the independent estimate.

| Alternative | Runner minutes | Wall seconds |
| --- | ---: | ---: |
| Independent | (118 + 65) / 60 = 3.05 | max(118, 65) = 118 |
| Reuse | (121 + 48) / 60 = 2.82 | 121 + 2 handoff + 48 = 171 |

The producer checked HEAD against GITHUB_SHA, archived only the Release
WorkerChecks runtime directory and supplied the tar SHA-256 separately
as a job output. The consumer checked its revision and the downloaded
tar hash before extraction. No checkout credentials, profiles, logs,
package cache or repository archive were included. The same-run artifact
name included revision and attempt. Retention was one day. The compressed
archive was 2,915,744 bytes, digest
`sha256:a7d1404af31d2430272878574afaf0a4baa5db4c9678931a0d72475469d9605b`.
Reproduce with a new run rather than relying on retained binaries.

Reuse saved an estimated 14 runner seconds in this sample but ties a
consumer retry to a successful producer from a previous attempt. A fresh
attempt cannot assume that archive still exists. Independent builds avoid
that failure mode and avoid serializing the jobs. Keep two groups to
limit repeated SDK setup. The first carries the product and UI builds,
the second carries the long replay ownership, storage and polling checks.
The single job avoids the extra setup on every successful run and
remains the lower-cost rollback if failures are rare. At the full-run
timings below, a worker retry costs 220 seconds versus 303 for a full
monolithic retry. Recovering 112 extra seconds per run at that rate
would require about 135 worker retries per 100 full runs. No such
retry rate has been established. Refs #136 prioritizes runner cost
over latency. This split buys failure isolation with measurable overhead.
More groups would repeat setup again. One sample cannot establish
typical savings or hardware performance.

## Failure and coverage checks

- [Negative dispatch](https://github.com/ju57/f10-recorder/actions/runs/50264787874/attempts/1)
  at 0f695e1 added a temporary invocation of the engine capability
  sensitivity control immediately after the worker build. Its unhandled
  exit 1 failed the worker leg and Windows build. Desktop and Core passed.
  The original paired assertion remains unchanged in the final workflow.
- On [manual failed-job rerun](https://github.com/ju57/f10-recorder/actions/runs/50264787874/attempts/2),
  the same control failed again. Compare timestamps and runner IDs via
  the two attempts' jobs endpoints. Desktop kept 09:18:05–09:20:38 UTC,
  portable kept 09:18:04–09:19:09 and routing kept 09:17:59–09:18:02.
  GitHub issued new job IDs for those results. Only the worker group
  (09:21:10–09:22:26) and the two dependent gates ran again.
- [Cancellation dispatch](https://github.com/ju57/f10-recorder/actions/runs/50265375284)
  at 5c96957 was explicitly cancelled while both groups were running.
  Both Windows groups and portable were cancelled. Both required gates
  failed. Separately, running step 29 locally with SDK 10.0.401 and an
  absent Release tree exited 1 for the missing WorkerChecks executable.
  There is no artifact download or fallback in the final workflow.
- For an offline cross-check use a checkout with history, Python and
  PyYAML. Run `python -B docs/research/ci-inventory/test_migration.py`
  at the migration revision. It compares each group's complete ordered
  step objects against 7ab0d58, including shell, timeouts, selector
  arguments, inline report checks and handoffs. This is a migration
  snapshot. Reconcile later inventory changes before using it again.
  Run `python -B .github/scripts/test_ci_events.py` and
  `python -I -B .github/scripts/test_ci_routing.py` for event and gate
  cases. The original checks passed in a disposable three-way
  combination with f1416ca (Refs #140), including full failures, bad
  skips, draft deferral, override and cancellation. That preliminary combination
  was offline only. The migration test now also compares all event,
  routing, draft, portable and gate definitions with 7ab0d58.

## Full workflow result and rollback

The [split dispatch](https://github.com/ju57/f10-recorder/actions/runs/50265073377)
on 5c96957 ran the same 63 Windows steps as the original Windows job
in the comparison dispatch. In each jobs response, match step numbers
2–64 to original steps 9–71 by adding seven. Check the names, require
success for each assigned step and skipped for each unassigned step.
All 35 desktop and 32 worker executions matched, including both copies
of checkout, SDK and WorkerChecks restore/build. Both required gates
and portable passed.

The original Windows job took 303 seconds (5.05 runner minutes). The
groups started together and took 195 and 220 seconds (6.92 combined
runner minutes, 220 seconds wall). This sample saved 83 seconds of
Windows wall time but **added 112 runner seconds** per successful full
run. It does not meet the parent CI runner-minute reduction target on
this workload. A worker-only retry avoids 195 seconds of desktop work
compared with repeating both split groups. Compare more runs before extrapolating. The initial
run had concurrent probes and setup times varied. These are elapsed
times excluding queue, unrelated jobs and billing adjustments.

To roll back, revert the migration diff in the windows-build job only.
Restore the single Windows suite name, remove the group strategy and
step predicates, and leave all commands in order. Preserve later
routing and required gate changes. Verify against the numbered map
and run the event and routing tests, then full hosted verification.
No settings, cache or artifact restoration is needed.
