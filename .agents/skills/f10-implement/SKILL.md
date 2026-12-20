---
name: f10-implement
description: Implement, resume or fix code for one F10 Recorder issue already owned through $f10-issue. Use for code and regression tests within that assignment. Excludes selection, planning, read-only work and evidence-only runs.
---

# Implement one F10 issue

Use the primary writer's existing branch and worktree. On direct invocation or
resumption, verify the assignment, authorization, ownership and holds through
[$f10-issue](../f10-issue/SKILL.md) before editing. Without an authorized
implementation assignment, stay within the requested role. This skill grants
no permission. Follow [AGENTS.md](../../../AGENTS.md) throughout.

## Choose the next behavior

Read the current issue and reconcile the [checkpoint](../../../docs/agents/issue-tracker.md#issue-checkpoint)
with the actual diff and candidate. Pick the smallest unresolved behavior
that exercises the riskiest integration first. State what a caller should
observe, where to test it and what that check cannot prove. Resolve genuine
product ambiguity before coding. Reuse agreed boundaries and existing suites
from the [coding standards](../../../docs/coding-standards.md).

Keep one writer. When useful and permitted, give fresh read-only investigators
independent questions with pointers to the issue, revision, relevant files
and evidence. Request findings with locations. Keep edits, commands with
side effects and recording decisions with the owner.

## Test one behavior at a time

1. **Red.** Add or reuse a focused regression case through the observable
   interface. Derive the expected result independently from the contract or
   a known example. Run it against the current behavior and confirm the
   intended failure. A broken fixture or missing dependency proves nothing.
2. **Green.** Make the smallest integrated change that satisfies the case.
   Run the focused check again and verify the neighboring success or failure
   path. Build affected projects early and after changes to shared contracts.
3. **Refactor.** Simplify while checks pass. Rerun them after cleanup.
   Exercise the authorized application path early. Use what it reveals to
   choose the next case. Keep all slices in the same issue and feature PR.

For example, start with a published checkpoint still in the buffer. While
save A exports, queue new-footage save B in the same capture session with
at least one second of footage after A's requested endpoint. If A fails
before publication, verify B starts at the prior checkpoint. Change only
A's outcome to successful publication and verify B starts at A's endpoint.

If the case already passes, check whether the criterion is satisfied or the
test misses the failure. If a deterministic failing test is infeasible, explain
why, reuse the strongest available evidence and record the missing proof.
Never weaken checks or bypass [protected change approval](../../../docs/agents/issue-tracker.md#owner-approval-for-enforcement-changes).

## Verify and return to issue delivery

Before native or UI checks, inspect [test effects](../../../tests/test-effects.md)
and preview supported plans. Respect evidence reuse, experiment admission,
artifact budgets and retention. Check [recording permission](../../../docs/agents/issue-tracker.md#recording-permission)
before each bounded batch. Honor explicit ongoing recording permission
within its scope. Require separate microphone consent.
Never overlap recordings. Keep required live proof open while working offline.

Run the full applicable checks from [CI](../../../.github/workflows/ci.yml)
and the coding standards on the resulting candidate. Inspect the complete
diff against the agreed criteria. Report the candidate, checks, results,
evidence links, gaps and next step to $f10-issue. Distinguish simulated
coverage from product verification. Update the existing matrix for multistage
work. Follow [blocker recovery](../../../docs/agents/issue-tracker.md#blocker-recovery)
when needed. Repeat this loop for review fixes. Leave publication, independent
reviews, merge and closure to the existing issue and PR workflows.
