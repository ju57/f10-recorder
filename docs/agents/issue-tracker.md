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

## Scope and ownership

Verify the active user grant and remote before any write. These procedures
confer no permissions. A named issue permits work on that issue alone.
Read external dependencies and flag sibling opportunities without editing
them. An epic assignment covers coordination of the epic and its entire
descendant tree, plus execution of one issue in one session. Supporting
agents may only investigate, inspect evidence or review that issue read-only.
They cannot claim, write, publish or record.

At epic entry, on resumption and when a relevant merge is observed, page
through all native children recursively. Reconcile delivered work and assess
every candidate, even after the execution slot is spent. No background loop.
Only the user changes priorities or lifts holds. Recommend changes with
evidence and keep held work excluded until explicitly released.

Before each mutation refresh state, assignees, comments, linked PRs and
overlapping branches and worktrees. Check both endpoints of relationships.
For another session's active issue, only post a nonduplicate evidence comment.
Skip completed updates. Serialize competing writes where possible, preserve
intervening changes, re-read after writes and investigate ambiguous results
before retrying. Incomplete metadata cannot establish eligibility.

## Readiness and selection

1. Compare formal dependencies with the actual requirements on `main`.
   An unmerged prerequisite or missing indispensable artifact blocks work.
   Within the assigned epic, document and add proven missing links after
   checking for cycles. Before removing obsolete links, post proof that the requirement
   no longer applies and verify consistency with user decisions.
2. Fill specification gaps from cited authoritative sources, preserving intent
   and scope. Document changes. Ask the user about genuine product decisions.
   Check for duplicates before creating necessary missing prerequisites.
   Give each child explicit criteria and dependencies. Split only oversized
   unclaimed work into independently valuable, testable deliverables. Preserve
   every original criterion and relationship. Keep the parent open for
   coordination and exclude it from execution.
3. At initial epic assessment find or create one dedicated consolidation
   issue. Require a separate session and PR covering the epic evidence and
   integration checks below. Maintain dependencies on all other required
   work as it evolves. Exclude the consolidation issue itself and avoid
   cycles. Keep it unready until the prerequisites are satisfied.
4. Audit existing readiness labels even on excluded issues. Document and
   remove stale readiness from unowned coordination parents. Respect the
   [triage vocabulary](triage-labels.md). Do not promote or select human-only
   or declined work. Investigate conflicting dispositions without overwriting
   them. Assess agent eligibility even when readiness is missing. Require clear
   objective and scope, verifiable acceptance criteria, satisfied prerequisites,
   no pending decision or hold, and understood delivery and verification
   paths. A known recording procedure awaiting batch consent is compatible
   with readiness. Add `ready-for-agent` to **all** qualifying issues. Remove
   it on concrete contrary evidence. Document each change in a short comment
   with sources. Investigate uncertainty before demotion and skip unknowns.
5. Among open, unclaimed, ready executable issues follow explicit user
   direction, then established priority, then the greatest number of unique
   outstanding downstream issues reachable transitively within the epic,
   then lowest issue number. Count shared descendants once. If none qualify,
   report owners, dependencies, pending decisions, evidence gaps, corrections
   and the smallest action to unblock work. Stop.

Reserve with self-assignment and a GitHub claim comment identifying the
unique run and intended branch. Recheck before work. A shared account
cannot identify the owner. Prior active ownership wins, then the earliest
valid GitHub claim comment in server order. A loser yields without clearing
the winner's assignment and may reselect only before execution under an
epic assignment. Use an isolated worktree and unique feature branch. Check
shared outputs, storage and devices before parallel work across sessions.

Keep ownership through pauses and merge-ready status until merge, explicit
release, abandonment or authorized handoff. Inactivity never proves release.
Flag stale claims and skip them. Resume the original session for new findings
where possible. Never execute a second issue in the same session.

## Recording permission

Prepare offline first. Immediately before each live batch request permission
for the specific sources, purpose, run count, duration, disk limits, isolated
outputs and stop conditions. Include desktop and system audio even in
isolation. Require explicit microphone opt-in. Run approved trials serially
within those bounds. While waiting, finish independent work on this issue,
retain ownership and pause. Required recording remains mandatory.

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

### Delivery

Every execution issue needs a reviewed PR into `main`, including planning,
investigation, evidence and consolidation. Use `$mattpocock-skills:pr` for
every PR body. Use the glossary, a compact visual Summary, before/after
Evidence and Merge Danger covering reversibility and impact. For research,
show the initial unknown and supported result. Map each original criterion
to deliverables, verification and gaps. Preserve the agreed scope and
distinguish task acceptance from release qualification.

Use only `Refs #123` for issue references. Inspect PR descriptions, commit
messages and linked issues before merge. Prevent automatic closure even on
full delivery. Follow [both reviews](#review-before-merge) on the latest
head. Report evidence, remaining risks, review status and checkpoint.
Stop at merge-ready without continuous monitoring. Obtain separate user
authorization for any merge.

### Durable evidence

Commit a self-contained report for evidence work. Include candidate identity,
method, reproduction steps, measurements, findings, limitations, acceptance
results and implications for dependent work. Identify inconclusive results
honestly. Keep raw recordings, sensitive information and machine-specific
artifacts out of Git. For indispensable local evidence give safe identifiers,
hashes, availability, retention need and release conditions. A future session
must be able to understand the result without chat history. Keep dependent
work blocked until required reports reach `main` and essential inputs are
available.

### After merge

Within scope, independently verify even another session's delivered issue
once ownership ends. Check the live merged PR and commit on `main`, every
original criterion, successful required verification and available deliverables.
Check for remaining work, unresolved findings, holds and explicit keep-open
instructions. Any gap prevents closure. Record the gap and next action.

- A nested coordination parent may use its children's merged PRs and verified
  evidence without a separate PR. Track missing integration as separate work.
- An epic also requires all descendants successfully closed, independently
  satisfied epic criteria and completed integration and end-to-end checks.
  Require the merged consolidation report mapping criteria to PRs and
  evidence, verification results, limitations, agreed deferrals and implications
  for later epics. Deferrals cannot silently remove requirements.

Before closing, post a comment mapping every criterion to evidence and
merged revisions, including the epic completion report where applicable.
Refresh and verify the comment, ownership and gates, then close as completed
and verify the resulting state and reason. Reassess affected descendants
within the assigned epic. Never select already delivered work again.

Reopen a demonstrably incorrect closure with documented proof of the original
gap. For a later regression after valid delivery, preserve closure and track
a separate regression issue within epic authority. Otherwise report it.
Report merged revisions, issues closed or left open and why, verification
limits and affected release gates. Preserve unrelated work.

## Skill instructions

Create tracker issues only within the verified assignment and grant.
When it says "fetch the relevant ticket", read the referenced GitHub issue.

## Pull requests as a triage surface

Track requested implementation scope in issues. PRs describe delivery and review;
link their scope and closeout disposition to the owning issues.

## Owner approval for enforcement changes

Explicit maintainer approval in chat (typed or dictated) is sufficient.
For protected changes, explain the effect, alternatives and narrowest scope
before asking for consent. Identify the PR and reviewed revision clearly.
One instruction such as “I approve these policy changes and authorize merging
this PR” can cover both decisions. Approval to implement alone grants no merge
authority. Record the approved head in the session, recheck all
[merge checks](#review-before-merge) and pin the merge to that SHA. Obtain
fresh approval if the head changes. Never post or simulate owner approval.

The [trusted verifier](../../.github/scripts/codex_review.py) checks the
Codex review and flags protected changes in the successful status description.
GitHub cannot verify private chat consent. The agent must verify it before
merging. A green check cannot confer that authority. GitHub comments neither
grant nor revoke consent. The workflow still reads the Codex app's review
summary and never runs PR code.

Review both sides of renames, workflows, GitHub scripts, guard and lint code,
build and analyzer settings, agent and coding guidance, suppression markers
and test removals or rewrites. Inspect test discovery, assertions and fixtures
for lost coverage even if no advisory appears. A verified deletion-only edit
to `tests/Guards/baseline.txt` skips the advisory for that file alone. Other
changes are evaluated independently. Never weaken enforcement without
explicit user consent.
