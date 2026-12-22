---
name: f10-implement
description: Change code or regression tests for one owned F10 issue, including fixes after review. Excludes issue selection, independent review, planning and evidence-only runs.
---

# Implement one F10 issue

Keep the same primary writer, assigned branch, worktree and criteria.
On direct entry, resumption or changed context, verify [permission](../../../docs/agents/issue-tracker.md#verify-permission),
[ownership](../../../docs/agents/issue-tracker.md#scope-and-ownership)
and [prior delivery on main](../../../docs/agents/issue-tracker.md#prior-delivery).
Reuse checks already completed for this entry. Recheck live authority and
ownership before writes. Without an authorized owner, stop before editing.
Check the current issue and actual diff against the candidate and any
[existing checkpoint](../../../docs/agents/issue-tracker.md#resume-from-the-checkpoint).
Never restart issue selection here.

## Choose the next behavior

Pick the smallest unresolved behavior that exercises the riskiest integration.
State what callers observe and what the check misses. Test at an existing
public boundary. Keep ordering, failure and ownership rules behind the
smallest interface callers need. Resolve genuine product ambiguity first.

For a hard bug, reproduce the exact symptom with the smallest authorized
fixture or retained trace. Compare a working control, rank plausible causes
by what would distinguish them and vary one condition at a time. Recheck
the original scenario after the fix. For timing claims use the required
measurements. Follow the [support limits](../../../docs/agents/issue-tracker.md#supporting-agents)
for delegated investigation or offline checks.

## Test one behavior at a time

1. **Red.** Add or reuse a focused regression case through the observable
   interface. Derive the expected result independently from the contract or
   a known example. Check fakes against the real contract or a verified trace.
   Confirm the intended failure on the current behavior. A broken fixture or
   missing dependency proves nothing.
2. **Green.** Make the smallest integrated change that satisfies the case.
   Run the focused check again and verify the neighboring success or failure
   path. Build affected projects early and after changes to shared contracts.
3. **Refactor.** Simplify while checks pass. Rerun them after cleanup.
   Exercise the authorized application path early. Use what it reveals to
   choose the next case. Keep all slices in the same issue and feature PR.

If the case already passes, check whether the criterion is satisfied or the
test misses the failure. If a deterministic failing test is infeasible, explain
why, reuse the strongest available evidence and record the missing proof.
Never weaken checks or bypass [protected change approval](../../../docs/agents/issue-tracker.md#owner-approval-for-enforcement-changes).

## Verify the candidate

For each correction, [choose the cheapest check that can expose the failure](../../../tests/experiment-contract.md#before-new-recordings).
Use the [planner](../../../tools/verification-plan/README.md#choose-an-observation)
to compare routes. Keep evidence for unaffected claims. Record what the
private diagnostic proved and which product observations remain open.

Before native or UI checks, inspect [test effects](../../../tests/test-effects.md)
and preview supported plans. Respect evidence reuse, experiment admission,
artifact budgets and retention. Follow the [recording policy](../../../docs/agents/issue-tracker.md#recording-permission)
before each bounded live batch.
Never overlap recordings. Keep required live proof open while working offline.

Run the applicable [builds and checks](../../../docs/coding-standards.md#run-the-c-checks)
and full applicable [CI](../../../.github/workflows/ci.yml) on the resulting candidate. Inspect the complete
diff against the agreed criteria. Report the candidate, checks, results,
evidence links, gaps and next step. Distinguish simulated
coverage from product verification. Update the existing matrix for multistage
work. Follow [blocker recovery](../../../docs/agents/issue-tracker.md#blocker-recovery)
when needed. Repeat for confirmed code fixes. Stop this step at verification.
Publication, independent review, merge and closure remain separate actions.
