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
files, do not predict reclaimed space. Inventory is read-only. Report
candidate paths, exact owners, unique bytes, active consumers, recovery
options and exclusions in one local plan. Reuse verified inputs in place.

On closed roots, run `python -B tests/artifact_inventory.py --duplicates <root1> <root2>`.
The report includes the full hashed inventory. Each `duplicateCandidates`
group matches byte count and SHA-256 and lists one path per distinct volume
and file ID. Inspect the full path records for hard links and consumers.
An identical copy is a reuse candidate, never proof that it can be deleted.

## Scoped cleanup

Check the [current assignment and grant](issue-tracker.md#verify-permission)
before acting. A verified user authorization can cover either case below
without repeated prompts. Apply it only to the responsible executor or
assigned maintenance agent. A review, coordination role, inventory or
merged badge alone grants no permission. Respect later limits and holds.
Group any uncovered operations for a separate decision.

Keep the plan, inventory, results and deletion journal outside the targets.
Record exact targets and reasons before removal. Recheck each target
immediately before acting. Stop on drift or uncertain ownership. Record
the outcome, retained dependencies and measured space change afterwards.
Use narrow managed command review when needed. Never grant a blanket delete
rule or retry an uncertain removal without reconciling its result.

### Generated artifacts and recordings

1. Establish F10 test ownership from the plan, manifest and actual output
   roots. Confirm shutdown, closed readers and writers, and release by all
   dependent comparisons, reviews and recovery plans. Check across worktrees.
   Never infer eligibility from age, extension or ignored status.
2. Seal the [per-file inventory](../../tests/artifact-lifecycle.md#inspect-both-roots)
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
   working tree, locked, detached, redirected or nested worktrees and any
   active session, process or reservation. Confirm the owner has released
   it. Keep required evidence and checkpoints outside it.
2. Refresh the verified origin. Confirm that the **current tip** was merged
   into `main`. Check the merged PR's repository, branch, exact original
   head, base and merge commit on current `main`. This also covers squash
   and rebase merges. For a direct Git merge verify the integration record
   and ancestry of the tip on current `main`. An old merge of the same
   branch name, a closed PR or a newer local commit does not qualify.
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
