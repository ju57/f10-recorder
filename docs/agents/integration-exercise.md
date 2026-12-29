# Offline integration exercise

Use the [procedure](issue-tracker.md#final-integration) and
[role selection](../../AGENTS.md#choose-the-task). Replay in order with
paper records. Cover the decision column on the first pass. All identifiers
are fictional. No network, recording, dispatch or real permission is involved.

Two epic coordinators C and D have equal-priority, independent candidates
PR 11 and PR 12 at main M0. The user designates C to sequence both.
Each PR retains its separate implementation owner.

| Input | Expected decision | Active turn after event |
| --- | --- | --- |
| Both request final integration simultaneously. | C records T1 for 11 by number. D waits and keeps 12 on its current branch. | T1 for 11 |
| D independently claims T2 for 12. | Both stop final actions. Check the user designation. D withdraws the conflicting claim before C confirms T1 again. | T1 for 11 after reconciliation |
| A finding remains on 11. | No consent request. Owner acknowledges stopping. C releases T1 and selects the eligible 12. | T3 for 12 |
| 12 has both reviews, passing checks, no open threads and synthetic consent for B1. Main advances externally to M1. | Stop. Reconcile and refresh 12 only. B2 supersedes B1. | T3 for 12 |
| B2 has passing checks but only B1 reviews and consent. | Reject all stale evidence. Repeat both reviews and get fresh consent after verification. | T3 for 12 |
| C disappears. D sees no update. | Preserve T3. No timeout or takeover. | T3 for 12 |
| User requests transfer to D. Owner confirms stop. C returns and confirms release. | D reconciles the checkpoint and live state before issuing a new turn. | T4 for 12 |
| Current B2 on M1 has both reviews, clear threads, required checks and fresh explicit consent including any protected changes. | Recheck and simulate a pinned merge. Verify delivery on M2, release T4. | None |
| 11 has resolved its finding and is eligible again. | D selects 11. Its owner refreshes against M2. | T5 for 11 |

## Handoff cases

Review the [worked checkpoint](handoff-example.md) using the
[resumption procedure](issue-tracker.md#resume-from-the-checkpoint).
Keep both B criteria unverified. Report the bounded overlay result on A
and the missing ledger. Preserve the pause and the current owner's turn.

- Without a current assignment, leave the checkpoint untouched.
- A read-only reviewer reports the missing evidence without editing it.
- A resumed owner checks for an authorized offline copy of the ledger.
  If none exists, identify the missing evidence and who can provide it.
- Reconcile competing ownership before writing or dispatching work.

The [original exercise](https://github.com/ju57/f10-recorder/blob/1e2c5f385af98406f969c489d9197c7ebb7c30a9/docs/agents/integration-exercise.md) contains the full set of scenarios.
