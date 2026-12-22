---
name: f10-issue
description: Select, deliver or resume one explicitly assigned F10 execution issue, including planning, investigation and evidence deliverables. Excludes coordination alone, status questions and independent reviews.
---

# F10 issue delivery

## Select or resume work

1. Verify [permission](../../../docs/agents/issue-tracker.md#verify-permission)
   and [scope and ownership](../../../docs/agents/issue-tracker.md#scope-and-ownership).
   Reconcile the live issue, comments, applicable specs and local state.
   Check for [prior delivery](../../../docs/agents/issue-tracker.md#prior-delivery)
   before reserving, resuming implementation or opening a new PR.
   For a dispatched session, verify the original user mandate and the
   assigned child before reservation. Never substitute a sibling or
   dispatch another session. A coordinator personally assigned execution
   can reuse the epic assessment and refresh eligibility for one issue.
2. On resumption, [recover the checkpoint](../../../docs/agents/issue-tracker.md#resume-from-the-checkpoint)
   in the original worktree. For new work follow [readiness, selection and reservation](../../../docs/agents/issue-tracker.md#readiness-and-selection).
   Maintain the [acceptance matrix and checkpoint](../../../docs/agents/issue-tracker.md#issue-checkpoint)
   for multistage work and handoffs.
3. Deliver the agreed outcome. For code or test changes, including review fixes,
   use [`$f10-implement`](../f10-implement/SKILL.md) with the verified writer,
   worktree and criteria. Continue from its results and gaps. Planning,
   documentation, investigation and evidence alone need no implementation step.
   Verify integration early. Check [recording permission](../../../docs/agents/issue-tracker.md#recording-permission)
   before any live batch.

## Decide when to open a PR

At assignment and resumption, classify the issue by its agreed outcome. Standalone CI, code quality, investigation and evidence issues keep their existing workflow.

**One feature issue, one complete PR.** Keep implementation, integration, diagnostics, tests and evidence together. Apply the [split rules](../../../docs/agents/issue-tracker.md#readiness-and-selection) before creating prerequisites. For work already split, keep the remaining scope together.

Before opening even a draft, check every agreed feature criterion against the acceptance matrix. Complete the behavior and all required verification possible before publication. If anything is missing or blocked, checkpoint on the branch, report the gap and continue or request the specific unblocker. A passing diagnostic is a checkpoint. Only checks that require a PR or merge may wait for that stage. Keep review fixes in the same PR.

A newly discovered scenario can be a follow-up only if the original feature meets every agreed criterion without it. Document the distinction and create a separate issue when authorized, otherwise propose it to the user. Never defer a failed criterion or regression introduced by the change.

## Deliver and verify

- Follow the [delivery procedure](../../../docs/agents/issue-tracker.md#delivery) and [PR maintenance rules](../../../docs/agents/issue-tracker.md#pr-maintenance). Use [`$f10-pr`](../f10-pr/SKILL.md) when writing or updating the body.
- Follow [final integration](../../../docs/agents/issue-tracker.md#final-integration),
  [review gates](../../../docs/agents/issue-tracker.md#review-before-merge) and
  [owner approval](../../../docs/agents/issue-tracker.md#owner-approval-for-enforcement-changes).
- After observing a merge, [verify delivery and closure](../../../docs/agents/issue-tracker.md#after-merge).
  Reassess the assigned epic and stop.
