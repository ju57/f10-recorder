# F10 maintenance and integration

Use existing records and read-only queries. Keep private details in the
[issue checkpoint](issue-tracker.md#issue-checkpoint). Use the
[trial preparation report](../../tests/experiment-contract.md#trial-preparation)
for game measurements.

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

Check manifests, readers and writers against the [artifact lifecycle](../../tests/artifact-lifecycle.md).
Protect failed, partial and uncertain evidence and user media. Separate
reproducible dependencies from trials. Logical bytes, especially shared
files, do not predict reclaimed space. This procedure never removes files
or worktrees. Any cleanup requires separate explicit authorization.

## Integration snapshot

Read the coordinator's current turn and waiting list first. For each PR
use the same repository and record the time of the query.

```powershell
gh api repos/ju57/f10-recorder/commits/main --jq .sha
gh pr view $number --repo ju57/f10-recorder --json headRefOid,baseRefName,isDraft,mergeStateStatus,statusCheckRollup,reviews
gh pr checks $number --repo ju57/f10-recorder --required
```

| Turn and position | Owner and PR | Main and head SHA | CI | Standards and Spec | GitHub Codex and threads | Blocker |
| --- | --- | --- | --- | --- | --- | --- |
| Active or waiting | Coordinator confirmation | Observed pair and UTC | Required results | Local reports for head | Current review, verifier, unresolved threads | Next dependency |

Open the local reports and the PR review threads. Use unknown for missing
results and stale for mismatched revisions. A partial query, failed command
or green CI alone cannot establish readiness. Reconcile conflicts using
[final integration](issue-tracker.md#final-integration) and repeat the
[live checks](issue-tracker.md#review-before-merge) at both required points.

## Review after ten relevant sessions

At handoff, add one short line to the existing checkpoint for a session
that used a changed procedure. Record its date, session identifier, task
and applicable observations below. Count each session once across resumptions.
At the tenth distinct session after adoption, the agent preparing that
handoff compares the ten records with the preceding ten relevant sessions.
Use existing logs and timestamps only. Report missing values as unknown.

- CI failures diagnosed from the first log out of failures observed.
- Duplicate recording requests and avoidable retries, with reasons.
- Preparation time, repeated checks and blockers caught before launch.
- Integration queries, stale reviews and coordination errors.
- Inventory time and verified potentially recoverable bytes.
- Time to the first correct resumed action and any repeated work.
- Conflicting instructions, duplicated rules and maintenance time.

Compare like tasks, denominators and time spent maintaining the procedures.
Report examples, gaps and whether to keep, simplify or automate each step.
Do not infer savings from different workloads or introduce telemetry.
