## When CI runs

Open a PR for automatic checks on a feature branch. Ordinary drafts
run classification and inexpensive checks. Marking a PR ready starts
a new run on the same head. The [full-ci override](../tools/ci-classifier/README.md#hosted-routing)
requests both suites even on drafts. Full Windows verification runs
[two groups](research/ci-inventory/migration.md) under one Windows build
gate. Both required CI checks report on Ubuntu. Reviewed docs alone
skip the portable and Windows suites unless full verification is requested.
To check a branch without a PR, use **Actions → CI → Run workflow** and
select the branch, or run `gh workflow run ci.yml --ref BRANCH`.
Dispatch requires the trigger on the default branch and the selected ref.
Update older branches from main to pick up the new triggers.

Pushes to main select suites over the complete push range. Dispatch and
every tag (including names containing slashes) run both suites. Each push and manual run has its own concurrency group. Automatic
updates share a group per PR so a new update cancels superseded work.
Retries run separately to prevent retrying an old commit from cancelling
the latest update. Always verify the current head and the separate Codex
review before merging.

### Verify a rollout

Run `python -B .github/scripts/test_ci_events.py` with PyYAML (tested with
6.0.3). These offline fixtures check the workflow contract and model the
event cases. GitHub evaluates the actual expressions.

1. Push a fresh feature branch containing the workflow. Before opening a
   PR, check that its SHA has no CI push run. Open a draft and push an
   update while the first run is active. For each SHA inspect
   `gh run list -w ci.yml --commit SHA --json databaseId,event,headSha,status,conclusion`.
   Expect one pull_request run per update, no paired push, and cancellation
   of superseded active work. Compare with [the baseline](research/ci-baseline/README.md)
   where 18 of 18 PR heads had paired pushes costing 6,454 runner seconds
   before retries. Measure actual savings separately.
2. Mark the draft ready. Check `gh pr view NUMBER --json headRefOid,statusCheckRollup` and the run
   jobs. Require Core checks (Ubuntu), Windows build and Codex PR review
   for the latest head. Match both CI gates to the latest automatic ready
   PR event, first attempt, head and current labels. A failed-job rerun
   reports diagnostic gates. Check the separate Codex review on that head.
3. After merge check the main push by merge SHA and dispatch a full run
   on a branch containing the change. Verify separate run IDs, both diagnostic
   CI gates and the expected suite outcomes on each. Keep tag testing offline.

If a required event disappears, pause merges and restore the unfiltered
`push:` and `pull_request:` entries from d283bf3 in a reviewed repair PR.
Keep manual dispatch and update the routing fixtures. If cancellation
caused the failure, remove the concurrency block to allow all runs.
Preserve later job changes and recheck affected events before resuming.
Never bypass missing checks.
