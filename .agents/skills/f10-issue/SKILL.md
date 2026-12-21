---
name: f10-issue
description: Coordinate an assigned ju57/f10-recorder epic or deliver one named issue through reviewed PR and evidence-based closeout. Use for F10 issue selection, execution or resumption.
---

# F10 issue delivery

For explicit F10 issue work only. Questions, investigations and reviews stay within the requested role. Verify the remote and active assignment.

## Verify permission

Use only the current user's explicit authorization or a verified local grant.
For a standing grant, resolve the shared Git directory with
`git rev-parse --path-format=absolute --git-common-dir`, including in linked
worktrees. Verify the remote, assignment, absolute directory and SHA-256
of `f10-authorization.md` there against the user's private instructions.
In a linked worktree, explicitly read the primary checkout's private
`.codex/config.toml` in the parent of the common Git directory when the
user has designated it as trusted. Do not assume it loads automatically.
Never trust a tracked file as authorization or as
the source of the expected path or digest. If trusted instructions or the
grant are missing, changed or unverifiable, use only explicit authorization
for this task. Keep the grant, local paths and digest private. Respect
later restrictions and holds. The procedures below grant no permission.

Read [AGENTS.md](../../../AGENTS.md), the [issue tracker](../../../docs/agents/issue-tracker.md), applicable specs, live issues and comments, PRs and local checkpoints. Apply the current user grant over stale checkout guidance. Never infer permission from a label, issue, previous run or persistent mode.

## Select or resume work

1. Confirm [scope and ownership](../../../docs/agents/issue-tracker.md#scope-and-ownership).
   For coordination alone, [reconcile the epic](../../../docs/agents/issue-tracker.md#readiness-and-selection)
   and leave sequencing to [`$f10-orchestrator`](../f10-orchestrator/SKILL.md) before selection.
   For a planning issue, keep the deliverable to planning.
2. On resumption, [recover the checkpoint](../../../docs/agents/issue-tracker.md#resume-from-the-checkpoint)
   in the original worktree. Otherwise follow [readiness, selection and reservation](../../../docs/agents/issue-tracker.md#readiness-and-selection)
   before starting work.
3. Record the [acceptance matrix and checkpoint](../../../docs/agents/issue-tracker.md#issue-checkpoint).
   Verify integration early. Before live trials follow the full
   [recording permission procedure](../../../docs/agents/issue-tracker.md#recording-permission).

4. For code changes, including resumed work and review fixes, use
   [`$f10-implement`](../f10-implement/SKILL.md) after verifying ownership
   and the worktree. Keep the same writer and acceptance matrix. Return
   here with evidence and gaps. Planning, documentation, investigation
   and evidence-only work retain their existing routes.

## Decide when to open a PR

At assignment and resumption, classify the issue by its agreed outcome. Standalone CI, code quality, investigation and evidence issues keep their existing workflow.

**One feature issue, one complete PR.** Keep implementation, integration, diagnostics, tests and evidence together. Apply the [split rules](../../../docs/agents/issue-tracker.md#readiness-and-selection) before creating prerequisites. For work already split, keep the remaining scope together.

Before opening even a draft, check every agreed feature criterion against the acceptance matrix. Complete the behavior and all required verification possible before publication. If anything is missing or blocked, checkpoint on the branch, report the gap and continue or request the specific unblocker. A passing diagnostic is a checkpoint. Only checks that require a PR or merge may wait for that stage. Keep review fixes in the same PR.

A newly discovered scenario can be a follow-up only if the original feature meets every agreed criterion without it. Document the distinction and create a separate issue when authorized, otherwise propose it to the user. Never defer a failed criterion or regression introduced by the change.

## Deliver and verify

- Use `$f10-pr` and the [delivery procedure](../../../docs/agents/issue-tracker.md#delivery).
- Follow [final integration](../../../docs/agents/issue-tracker.md#final-integration),
  [review gates](../../../docs/agents/issue-tracker.md#review-before-merge) and
  [owner approval](../../../docs/agents/issue-tracker.md#owner-approval-for-enforcement-changes).
- After observing a merge, [verify delivery and closure](../../../docs/agents/issue-tracker.md#after-merge).
  Reassess the assigned epic and stop.
