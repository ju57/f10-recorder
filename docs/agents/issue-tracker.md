# Issue tracker: GitHub

Issues and specs live in GitHub Issues for `ju57/f10-recorder`.
Read current issue state and criteria through the connected GitHub tools or the
`gh` CLI from this repository. The CLI commands below are equivalent examples.
See the [documentation responsibilities](../../README.md#documentation); agreed
amendments identify the requirement and approval and link back from affected docs.

## Conventions

- Create: `gh issue create --title "..." --body-file <path>`.
- Read: `gh issue view <number> --json number,title,body,labels,comments`.
- List: `gh issue list --state open --json number,title,body,labels,comments`.
  Add label and state filters as needed.
- Edit a body: `gh issue edit <number> --body-file <path>`.
- Comment: `gh issue comment <number> --body-file <path>`.
- Apply or remove labels: `gh issue edit <number> --add-label "..."` or
  `--remove-label "..."`.
- Close: `gh issue close <number>`.
- Create a child issue: `gh issue create --parent <number> ...`.
- Link an existing child: `gh issue edit <parent> --add-sub-issue <child>`.
- Record a dependency: `gh issue edit <number> --add-blocked-by <blocker>`.

For multiline content, write the exact text to a temporary file and use
`--body-file`. Use `docs/agents/triage-labels.md` for triage label names.

## Issue checkpoint

For multi-stage work, keep one local `artifacts/i<number>/STATUS.md` per
issue in the working checkout. Link to it from the handoff. Keep trial
directories separate. Update it when a criterion changes, before a handoff
or when blocked. Skip it for a single self-contained change.

Record the issue URL, agreed outcome, branch, candidate commit and any
uncommitted changes. Copy one row per agreed criterion, including any
unverified product behavior. Link existing reports instead of copying logs.

| Criterion | State | Evidence and candidate | Remaining dependency |
| --- | --- | --- | --- |
| Example – save during shutdown | Simulated only | Test report and build hash | Verify on the target worker |

Record holds, outstanding findings and the next executable step. For a
blocker, state exactly what would unblock it and continue independent work.
On resumption reconcile with the current issue, checkout, evidence and user
instructions. A checkpoint cannot grant permission or transfer a recording
approval to another task. Keep machine-specific evidence local.

During review, tie each mechanical finding to a failing regression case and
verify the fix. Reuse an existing suite and check its CI invocation. For
timing, ownership, compatibility, interruption and evidence checks, pair a
valid control with one changed condition that must fail. Explain any gap
that requires physical verification or reviewer judgment.

## Blocker recovery

1. Identify the failed assumption from the available evidence. Try a targeted
   correction and check whether it resolves the failure.
2. If it fails, use the result to try a materially different approach and
   verify it. Repeating the same attempt counts once. Keep pursuing promising
   alternatives and continue independent work on other criteria.
3. If no authorized path remains, report the impact, attempts and results,
   why further attempts are unavailable and the smallest action needed to
   resume. If fewer than two approaches were feasible, explain the constraint.

Respect holds, safety checks and the scope of each approval throughout.
For example, after a one-run recording grant is spent, inspect logs and
test the controller offline where possible. A retry that records again
requires fresh permission.

## Review before merge

Every pull request into `main` needs both reviews, regardless of size or file type.

1. Have an independent local reviewer check the diff against the criteria,
   failure paths and user-visible behavior. When the issue requires naming a
   reviewer before implementation and tests, do so. Record the reviewer,
   evidence and limits in the PR. Address findings and recheck fixes locally.
2. With publication authorized, mark the draft ready for [GitHub Codex code
   review](https://learn.chatgpt.com/docs/third-party/github). Check the Codex
   Review Summary for the current PR head. If review does not start or a push
   makes the result stale, request `@codex review` on the PR with permission.
   Wait for completion. An emoji, a security review or passing builds alone
   cannot establish a completed code review.
3. Investigate every finding. Fix confirmed issues, document the evidence for
   any disagreement and resolve conversations only after verification. Recheck
   changed code locally and obtain a fresh GitHub review after every push.
4. Immediately before an authorized merge, verify the current head, both
   reviews, no unresolved findings or threads, and all required checks. Pin the
   merge to the verified SHA. A new commit restarts this check.

The [review workflow](../../.github/workflows/codex-review.yml) publishes
**Codex PR review** on the PR head. The [verifier](../../.github/scripts/codex_review.py)
reads the GitHub app's versioned code review summary. Drafts, absent or
unrecognized results, other commits and unresolved findings block merge.
The workflow never checks out PR code or requests a review. Keep automatic
review enabled for all PRs in Codex repository settings. GitHub commit statuses
are shared by SHA. If multiple open PRs into `main` use the same head, give each
a distinct commit or close the duplicate, then recheck.

If delivery is delayed, run **Verify Codex review** from Actions on `main`
with the PR number. This rereads the existing result. If the app or summary
format changes, verify the new contract and update the parser and tests.
Keep the required check in place. GitHub enforces the hosted check. Local
review and maintainer authorization remain separate responsibilities.

## PR and issue closeout

An issue records its accepted deliverable. Release gates and parent epics have
separate criteria and authorization; completing a task leaves those states
unchanged unless their own completion is established and authorized.

1. **Map acceptance before PR preparation or merge review.** Read every original
   issue referenced by the PR. Map each criterion to delivered behavior or
   documents, verification evidence and any remaining work. Record required task
   acceptance; evaluate the entire issue even when CI passes. Include this
   disposition in an implementation handoff.

2. **Choose the reference that matches the scope.**

   | Original issue outcome | PR body | After an authorized merge |
   | --- | --- | --- |
   | All criteria delivered, required acceptance recorded, completed by this merge | `Closes #123` for each completed issue | Verify closure and its completion evidence |
   | Partial delivery or pending issue acceptance | `Refs #123` | Keep open with remaining criteria, next owner or linked work |
   | User explicitly requests the issue stay open | `Refs #123` | Keep open and record the reason |

   Before merging, check the PR's closing-issue references and commit messages
   against this disposition; partial or explicitly kept-open issues must have no
   automatic closing reference.

   Preserve the original criteria. Record gaps as remaining work; moving or
   reducing that scope requires agreement. A research ticket requesting a draft
   can complete with the reviewed draft while external approval or operational
   integration remains pending in the appropriate gate or follow-up work.

3. **Respect the current action authorization.** A ready implementation or
   completed checklist does not authorize a merge. Once the user authorizes a
   merge, routine closeout of that PR's fully completed original issues is
   included, unless the user directs otherwise. Limit state changes to those
   scoped issues; keep explicitly open issues, release gates and unrelated work
   in their existing states.

4. **Verify after merge before declaring closeout complete.** Confirm the live
   merged commit and each original issue's state. Closing keywords may not fire
   for a PR targeting another branch; older PRs may have used only `Refs`. For a
   fully completed scoped issue still open, update its checklist and record
   criterion-to-evidence links, required acceptance, merged PR/commit and material
   limits, then close as completed:

   ```powershell
   gh issue close <number> --reason completed
   gh issue view <number> --json number,state,stateReason,closedAt
   ```

   For partial work, leave the issue open and record the gaps rather than marking
   the issue complete. Verify the resulting states, including any explicitly
   preserved release gates. If a closeout action fails or required acceptance is
   missing, report the pending disposition and reason. Correct an unexpected
   closure only within the agreed scope and authorization; otherwise report the
   discrepancy.

The final handoff reports the merged PR/commit, original issues closed or left
open with reasons, verification limits and the disposition of affected release
gates. A merged PR alone is not the closeout completion criterion.

## Skill instructions

When a skill says "publish to the issue tracker", create a GitHub issue.
When it says "fetch the relevant ticket", read the referenced GitHub issue.

## Pull requests as a triage surface

Track requested implementation scope in issues. PRs describe delivery and review;
link their scope and closeout disposition to the owning issues.

## Owner approval for enforcement changes

The maintainer can dictate or type “Merge this PR” in chat. When the PR and reviewed
revision are clear, this authorizes the agent to merge that revision after the
[merge checks](#review-before-merge) pass. No SHA or GitHub comment is needed for
ordinary fixes, added test cases or verified baseline reductions when no other protected changes are present. Record the head,
recheck it before merging and ask again if it changes. Chat consent grants no
standing merge permission. Never relay it as an owner comment.

The verifier exempts an in-place edit to `tests/Guards/baseline.txt` only when
GitHub reports deletions alone and the patch confirms the count. The Windows
guard still checks every remaining entry and rejects unlisted diagnostics.
Additions, replacements, file removal, renames and uncertain edits still require
the owner comment. Each other file is checked independently. Changes to enforcement
code can weaken checks even when intended to strengthen them, so they remain protected.

Before weakening a check, introducing an exception or reducing test coverage, explain the finding, alternatives and smallest proposed scope to the maintainer. Obtain explicit consent and document the reason in review. Agents must never create, edit or impersonate an approval, even with access to the owner's account.

Once the trusted workflow is on `main`, the existing **Codex PR review** status also requires a separate PR conversation comment from the repository owner for protected changes. After reviewing the exact diff, the owner personally posts `/approve-f10-policy <full-head-sha>` as the entire comment, replacing the placeholder with the current 40-character commit ID. A new commit needs a new comment. Removing or editing the comment triggers a recheck. This approval never overrides a failing test, unresolved finding, draft state or missing Codex review.

The [trusted verifier](../../.github/scripts/codex_review.py) checks both names of renamed files. Protected changes include workflows and GitHub scripts, guard code and baseline changes outside the exception above, lint tools, build and analyzer configuration, agent and coding guidance, recognized source suppression markers and test removals or renames. Deleting lines in test code also triggers review, even for harmless rewrites. This conservative check cannot establish whether arbitrary edits reduce coverage. Review those manually, including changes to test discovery, assertions and fixtures.

The workflow reads GitHub metadata without running PR code. It verifies the owner's account, not who operates its credentials. Keep approval credentials under human control. If file metadata is incomplete, inspect the workflow result and recheck or split the change. The first PR introducing this policy still runs the prior verifier from `main` and requires manual review of the trusted changes.
