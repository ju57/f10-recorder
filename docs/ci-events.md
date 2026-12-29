# When CI runs

CI checks all Markdown files with markdownlint-cli2 and Lychee on each run.
Formatting checks cover trailing whitespace and final newlines. Lychee
checks local files, images and heading links offline. A document can fail
when another file changes or disappears. Keep private artifact paths as
code spans so readers know they are available only in the original checkout.

Ordinary drafts also run artifact and review checks. Add the `full-ci` label
to run the portable suite and both [Windows groups](../.github/workflows/ci.yml)
on a draft. Marking a PR ready starts a fresh full run, even for documentation
changes. Both required gates check Markdown and their respective suite.

To check a branch without a PR, use **Actions → CI → Run workflow** and
select the branch, or run `gh workflow run ci.yml --ref BRANCH`.
Dispatch requires the trigger on the default branch and the selected ref.
Update older branches from main to pick up the new triggers.

Pushes to main, dispatch and
every tag (including names containing slashes) run both suites. Each push and manual run has its own concurrency group. Automatic
updates share a group per PR so a new update cancels superseded work.
Retries run separately to prevent retrying an old commit from cancelling
the latest update. Always verify the current head and the separate Codex review before merging.

## Diagnose a run

Check the current labels and draft state. Removing `full-ci` triggers
a new decision. Reject a cancelled event, a missing applicable group or
a stale or partial rerun even if another run on that SHA is green. Inspect
the failing job and preserve its evidence before any recovery. Compare the
latest automatic Ready attempt 1 with the current head and require a fresh
Codex PR review independently. [Review and integration rules](agents/issue-tracker.md#review-before-merge)
still apply.

## Verify a rollout

Run `python -B .github/scripts/test_ci_events.py` with PyYAML (tested with
6.0.3). The tests model event handling. Check the actual jobs on GitHub.
If a required event disappears, pause merges and repair the workflow
through review. Never bypass missing checks.
