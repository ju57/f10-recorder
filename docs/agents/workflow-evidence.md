# F10 workflow evidence, 17 December 2026

At `6cb0588` the five delivery issues under [the workflow epic](https://github.com/ju57/f10-recorder/issues/181)
were complete. Four comparable new sessions reported **five ready heads across
four PRs**. One base refresh repeated review. The sample cannot establish a
reduction in churn. The [consolidation issue](https://github.com/ju57/f10-recorder/issues/187)
and epic remain open pending delivery and separate closeout.

## Delivery audit

On 17 December, I recursively paged the GitHub sub-issues endpoint from 181
and compared 187's blocked-by list to the other children. The six children
were leaves. All five blockers were closed as completed. For each PR below
I checked merged state, head and merge commit, compared trees with
`git diff --exit-code <head> <merge>`, read the review records and checked
all review threads. Each pair matched, with independent review recorded,
zero unresolved threads and successful required head contexts (Ubuntu Core
checks, Windows build and Codex PR review). The last column links separate
main runs. Both jobs passed except where marked.

| Epic criterion and child | PR | Reviewed head → main | Delivered evidence | Main CI |
| --- | --- | --- | --- | --- |
| Single integration turn, 182 | [189](https://github.com/ju57/f10-recorder/pull/189) | `6a1b7f9` → `fb6797a` | [Sequencing](issue-tracker.md#final-integration), parallel work, conflict, transfer and two gate checks | [Passed](https://github.com/ju57/f10-recorder/actions/runs/50079697538) |
| Role boundaries, 182 follow-up | [191](https://github.com/ju57/f10-recorder/pull/191) | `0346906` → `07125ec` | [Dispatch](../../.agents/skills/f10-orchestrator/SKILL.md#implementation-dispatch) for new and replacement owners, read-only exclusion | [Windows failed](https://github.com/ju57/f10-recorder/actions/runs/50086445352) |
| Reproducible handoff, 183 | [190](https://github.com/ju57/f10-recorder/pull/190) | `a9b97dd` → `5e17623` | [Resumption](issue-tracker.md#resume-from-the-checkpoint), two independent readers, six routing cases | [Passed](https://github.com/ju57/f10-recorder/actions/runs/50092994056) |
| Read-only status, 184 | [192](https://github.com/ju57/f10-recorder/pull/192) | `11a5c05` → `447074e` | [Status](../../tools/issue-status/README.md), paged GitHub and local evidence, live comparison and warnings | [Passed](https://github.com/ju57/f10-recorder/actions/runs/50099474061) |
| Check effects and consent, 185 | [193](https://github.com/ju57/f10-recorder/pull/193) | `420b3fa` → `cf3f3ce` | [Planner](../../tools/verification-plan/README.md), docs, linked C# and capture examples, conservative fallback | [Passed](https://github.com/ju57/f10-recorder/actions/runs/50104528215) |
| Failed attended check evidence, 186 | [194](https://github.com/ju57/f10-recorder/pull/194) | `397b231` → `6cb0588` | [Runner](../../projects/F10Recorder.MigrationTests/NoticeTrial.cs) and [witness](../../projects/F10Recorder.MigrationTests/NoticeWitness.cs), ten synthetic cases | [Passed](https://github.com/ju57/f10-recorder/actions/runs/50113946728) |

The dispatch change touched only the orchestration instructions. Windows
failed at capture storage supervision with controlled producers on its merge.
Later passing builds include that guidance but do not explain or reverse
the failed run. On PR 194, Windows failed in [presentation](https://github.com/ju57/f10-recorder/actions/runs/50107793822/attempts/1)
then [storage runtime](https://github.com/ju57/f10-recorder/actions/runs/50107793822/attempts/2).
[Attempt three](https://github.com/ju57/f10-recorder/actions/runs/50107793822/attempts/3)
passed on the unchanged head. Both failure logs were retained. Causes remain
unknown. These are hosted retries, outside the attended measure.

## Combined offline rehearsal

At `6cb0588` run from the repository root with Python 3.12+ and Git.
The commands exercise separate fixtures. Carry decisions between them on
paper. The fictional replay and notice cases concern different targets of
verification. A notice result cannot establish replay delivery.

```sh
python -B -m unittest discover -s tools/issue-status
python -I -B -m unittest discover -s tools/verification-plan
python -I -B tools/verification-plan/plan.py --range cf3f3ce 6cb0588
python -I -B tools/verification-plan/plan.py --range deadbeef 6cb0588
```

1. **Find the owner.** All 11 status tests passed. The control reported two
   successful checks and one reported verified row. Removing local Git left
   the assignment visible and the checkpoint uncertain. Duplicate claims
   required reconciliation. I withheld dispatch until the owner was clear.
   For a new or authorized replacement implementation owner, check current
   assignment and limits at dispatch. A reviewer stays read-only. Missing
   authority stops writes.
2. **Resume.** Substitute the [worked checkpoint](handoff-example.md) and
   [current evidence](handoff-evidence.md). R7 still owns B. A accepted
   request 41 but neither overlay trace showed publication. Admission and
   cleanup changed, so both B rows remain unverified. Only the custodian
   can restore the missing A ledger. Keep first release unresolved, inspect
   available evidence offline and preserve the pause. Skip the overlay
   repeat unless its path or comparative evidence changes. No feature draft.
3. **Plan recovery.** For the separate notice change the valid range called
   for project and consumer inspection, source and product checks and
   Markdown review. The optional profile, inventory and impact inputs were
   missing. The second range used an unresolved object (substitute another
   missing ID if needed). It reported missing history and an empty change
   list. Recover the range before choosing checks. Keep the full applicable
   checklist in both cases. Six planner tests passed. The [effects index](../../tests/test-effects.md)
   separates synthetic writes from an attended display. No plan gives consent.
4. **Recover observations.** I inspected the retained final synthetic suite
   from 186 instead of launching a trial. To reproduce, follow the
   [fixture procedure](../../tests/frame-pacing.md#fullscreen-notice-fixture)
   with the matching MigrationTests build, preview `--notice-fixture --plan`
   and use only `--notice-fixture --check` in a fresh checkout. Compare each
   attempt ID to the result or fallback. All ten matched. The control verified
   mechanics only. Assertion rejection stayed a product failure even in the
   cleanup case with a second error. Click and timeout were inconclusive.
   Early exit 7 and missing frames were infrastructure failures. Bad FPS
   was invalid setup. A blocked witness retained challenge 123 and the
   original timeout alongside the reporting error. A blocked result retained
   the deadline in `reporting-failure.json`. The fixture checks launch counts
   and directory reuse. Before the fix a writer exception could hide the
   timeout. Hard termination or storage loss can still prevent reporting.
   Do not infer a live pass, visual corroboration or permission to retry.
5. **Sequence eligible work.** Keep F blocked. Replay the two independent
   candidates in the [exercise](integration-exercise.md). C selected 11
   on T1, froze on D's conflicting claim and resumed only after withdrawal.
   A finding forced acknowledged release, then 12 took T3. Main advanced
   from M0 to M1. Only 12 refreshed. B2 invalidated B1 reviews and consent
   even with green checks. Interruption preserved T3. Transfer needed a
   confirmed stop and release before D issued T4. Fresh checks, both reviews,
   clear threads and new fictional consent allowed the pinned simulation.
   A final head change blocked it. With B2 unchanged, simulated delivery on
   M2 released T4 before 11 took T5. No second active turn or stale consent
   survived. This tests cooperative decisions, without live exclusion.

## Review and approval churn

The [epic baseline](https://github.com/ju57/f10-recorder/issues/181) reports
31 distinct ready heads across 14 PRs (2.21 per PR), including fixes.
I used the retrospective's completion at 14:17:22 UTC on 17 December as
the boundary and froze before this session at 17:35:56 UTC. Count new
top-level F10 sessions by start time, taking up to 30 that owned a new
implementation or workflow delivery PR with an observable final readiness
report. Exclude subagents, coordination, inherited PR status, investigations
without a new delivery and this report. Of seven available starts, four
qualified. Three lacked a qualifying new delivery. This leaves 26 of 30
unsampled. Older active work and unavailable history cannot be reconstructed
from the PR list.

Count each (PR, SHA) once when reported ready or handed back after both
reviews and passing gates with merge held. Match abbreviated IDs to PR
commits. Exclude drafts, intermediate review fixes, CI retries and repeated
summaries of the same head. Corroborate with checks, review records and Git.
Git alone cannot show whether someone reported readiness.

| PR | Reported ready heads | Change evidence |
| --- | --- | --- |
| 190 | `a6e8b42`, `a9b97dd` | Base-only. Compare `git diff fb6797a a6e8b42` with `git diff 07125ec a9b97dd`. Byte-identical five-file patches. |
| 192 | `11a5c05` | Earlier fixes addressed author handling, incidental main mentions and blank checkpoint states. |
| 193 | `420b3fa` | Impact validation changed before readiness. |
| 194 | `397b231` | Review fixes preceded the reported head. Windows retries reused it. |

**5/4 = 1.25** heads per PR. The sole observed repeat was base-only.
For sensitivity, including 189 and 191 from the already active retrospective
session adds one head each (7/6 = 1.17). This is a separate PR view.
The baseline's fix split is unavailable. The small, mostly sequential
sample, differing task mix and incomplete history preclude causal attribution.

PR 190 surfaced the consent requirement twice for different heads. A gate
reminder need not be a direct request. Repeated explicit approval requests
cannot be counted reliably across sessions. Dispatch records lack a complete
attempt ledger, so duplicate dispatch frequency is unknown. The earlier
146 collision is outside this sample. No comparable attended retry ledger
or timed handoff interval was available. Avoidable retries and reconstruction
time remain unknown. Session duration includes unrelated waiting. No
permission decision can be attributed from missing records.

## Maintenance and closeout

At the next on-demand review, freeze the window, record eligible session
and PR counts separately, retain both base/head pairs and compare diffs and
verification records. Keep mixed or uncertain updates separate. Record
request counts, duplicate assignments, retry reasons and active reconstruction
minutes only when observed. Repeat the fixtures when routing, effects or
report formats change. Leave CI efficiency to [145](https://github.com/ju57/f10-recorder/issues/145)
and C# evidence to [150](https://github.com/ju57/f10-recorder/issues/150).
No product or release qualification follows.

This report addresses the remaining epic comparison and integration criterion.
Before [closeout](issue-tracker.md#after-merge), verify the reviewed report
on main, required checks, artifact availability, findings and holds again.
Post criterion evidence and verify completed closure of 187 separately.
The epic owner must recheck the full tree, historical failures and any new
gaps before deciding on epic closure. No deferrals are assumed.
