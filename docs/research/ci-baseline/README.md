# CI before selection · Refs #137

All 18 PR runs had a feature push for the same head. Those pushes consumed
6,454 runner seconds before retries (36.1% of all measured work). This is
potential overlap. A PR can test a different merge tree and two initial
pushes failed despite successful PR verification. Preserve applicable checks.

## Scope and reconciliation

Use the complete CI window from 2026-12-16 12:00 UTC through 2026-12-17
10:20 UTC, ending after main reached 1412cded01a6d57a8087e8941aeda206b63735a3.
This includes 12 consecutive integrations after the previous main build,
with documentation, product, tooling, draft and superseded updates. It is
a short development sample with a workflow change, unsuitable for forecasting
monthly usage. Exclude the separate Codex review workflow and review wait.

[Job ledger](jobs.csv) covers ju57/f10-recorder exclusively. GitHub returned
48 CI run IDs (30 push, 18 PR), 46 latest successes and two cancellations.
Two failed feature pushes succeeded on retry. Thus 50 attempts produced
100 job records. On runs 49796495575 and 50026908941 the retry lists the
original successful Ubuntu interval under a new ID, ending before retry
start (12:30:46Z and 10:07:11Z respectively). Count each once, leaving
98 executions, zero missing job intervals. Sum end minus start even for
overlapping jobs. This measures runner occupancy in seconds. Billing data,
rounding and multipliers are unavailable.

| Event | Docs | Code | Mixed | Success / failure / cancelled | Ubuntu s | Windows s |
|---|---:|---:|---:|---:|---:|---:|
| Feature push | 6 | 5 | 7 | 15 / 2 / 1 | 636 | 5,818 |
| PR | 6 | 5 | 7 | 17 / 0 / 1 | 680 | 5,647 |
| Main push | 4 | 3 | 5 | 12 / 0 / 0 | 431 | 3,964 |
| Push retry only | 1 | 0 | 1 | 2 / 0 / 0 | 0 | 687 |
| Total | 17 | 13 | 20 | 46 / 2 / 2 | 1,747 | 16,116 |

17,863 seconds (297.72 runner minutes) include 528 seconds on cancelled
attempts and 474 on failed attempts, including their successful siblings.
Match first attempts one-to-one by head repository, branch and full SHA,
excluding main. All 18 pairs are unique including one cancelled pair.
There were 18 potentially redundant Windows starts on feature pushes plus
two retry starts. Separately, the conservative ordinary-docs subset (PR
134 and its integration) had three potentially avoidable Windows builds
(318 + 279 + 306 seconds), one already in the 18. This is a scenario
estimate subject to the final selector and overrides.

## PR timing

Successful initial PR runs only. Queue is creation to earliest job start,
including dispatch. Verification spans earliest start through last completion,
including any stagger between jobs. All values in seconds.

| Sample | n | Mean | Median |
|---|---:|---:|---:|
| Queue | 17 | 2.82 | 3 |
| Verification | 17 | 319.35 | 312 |
| Docs | 6 | 343.33 | 355 |
| Code | 5 | 288.20 | 262 |
| Mixed | 6 | 321.33 | 313.5 |
| Draft | 3 | 339.67 | 355 |
| Ready | 12 | 307.25 | 311 |
| Unknown stage | 2 | 361.50 | 361.5 |

Stage overlaps content. One additional ready run was cancelled. The single
ordinary-docs PR took 279 seconds excluding queue and was draft at creation.

## Reproduction

From this directory with Python 3.11+ run `python -B baseline.py` and
`python -B -m unittest -v`. The offline analyzer assumes this fixed
two-job workflow, UTC seconds and reviewed classifications. It rejects
duplicate job IDs and incomplete job sets. Missing or reversed intervals
are counted and excluded from duration and whole-run latency, retaining
valid sibling costs. Missing creation excludes only queue.

To audit the frozen inputs with read access while history remains available,
use these GitHub CLI queries (replace RUN, A and PR with ledger values).

```sh
gh api 'repos/ju57/f10-recorder/actions/workflows/ci.yml/runs?created=2026-12-16T12:00:00Z..2026-12-17T10:20:00Z&per_page=100'
gh api 'repos/ju57/f10-recorder/actions/runs/RUN/attempts/A/jobs?per_page=100'
gh api 'repos/ju57/f10-recorder/issues/PR/timeline?per_page=100'
```

- Check total_count and follow any next links. For every run and attempt
  1 through run_attempt retain run ID, original created_at, event,
  head_branch, head_sha and job ID, runner label, conclusion, started_at
  and completed_at. Check head_repository.full_name before pairing.
- Match branch and commits to the merged PR on main (ledger pr), using
  the timeline at run creation. All merged ready with no draft conversions.
  Before ready_for_review count draft, equal seconds unknown (110 and 111),
  otherwise ready. This estimates creation state only.
- Main uses its first parent as base. For feature heads use the latest
  main commit at creation via `git rev-list -1 --before=CREATED 1412cde`.
  Run `git diff --name-only BASE...HEAD` on those ledger objects. All
  Markdown means docs, none means code (including tooling), otherwise
  mixed. Conservatively exclude AGENTS, docs/agents, docs/coding, tests/
  and skills/ prefixes from ordinary docs. This analytical split grants
  no exemption. Deleted branch objects may require retained local history.
- Workflow records `git rev-parse HEAD:.github/workflows/ci.yml` at each
  sampled head. Blob b44f02e precedes the standards checks, 1065445
  includes them from PR 111. These identify source revisions, without
  claiming historical synthetic merge commits are still available.

## Matched comparison and rollback

For the final report sample consecutive integrations under stable selection.
Match feature heads by content, ordinary status and stage, combining both
events and retries per head. Match main separately by content. Compare
runner seconds per head weighted to baseline stratum counts, with OS,
cancellation and retry splits. Report missing strata and coverage, keep
unknowns separate and show sensitivity using only 1065445. Separate forced
full runs and changed suite scope. Compare successful PR latency and queue
as above, counting ready transitions separately. Check the 30% reduction
and ordinary documentation verification under 60 seconds alongside duplicate
and Windows starts and a full required-check audit. A single draft sample
cannot establish ready-doc performance. Leave unmatched comparisons open.

This snapshot follows the explicit denominators and missing-data conventions
of issue 119. Modernization measures remain there. Revert this directory
to roll back. No CI, protection or scheduling changes are needed.
