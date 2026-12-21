# CI consolidation through c31348f

Refs #145 · [Epic and scope decisions](https://github.com/ju57/f10-recorder/issues/136) · [Operating guide](../ci-events.md)

Keep event and reviewed-documentation selection. Run all applicable groups
for code. The two CI gates and independent Codex review remain required.
**No measured 30% saving.** The two simplification PRs removed maintenance
work, with no product checks removed. One storage failure remains unexplained.

## What shipped

Each row identifies the issue, reviewed PR and main revision. Follow the
issue's closing evidence for tests, run links and review results. Parent
rows share their children's evidence.

| Scope | PR → main | Result |
|---|---|---|
| [137](https://github.com/ju57/f10-recorder/issues/137) | 151 → d283bf3 | [Baseline and job ledger](ci-baseline/README.md) |
| [138](https://github.com/ju57/f10-recorder/issues/138) | 159 → 6cfb5a5 | No feature push CI. Superseded PR updates cancel. Main selects over the push range. Dispatch and tags run full |
| [139](https://github.com/ju57/f10-recorder/issues/139) with 160, 161, 162 | 166 → e8a9f1c, 168 → aa96962, 188 → fd92457 | [Full diff classification](../../tools/ci-classifier/README.md), [Markdown validation](../../tools/markdown-validator/README.md) and visible routing decisions |
| [140](https://github.com/ju57/f10-recorder/issues/140) | 197 → 96623df | Lightweight drafts, fresh Ready runs and label overrides |
| [141](https://github.com/ju57/f10-recorder/issues/141) | 157 → 127258c | [Cache probe](ci-package-cache.md) took 11 s on reuse versus 9 s direct. No cache deployed |
| [142](https://github.com/ju57/f10-recorder/issues/142) with 172, 173 | 174 → a967f66, 201 → 361fecb | [Windows isolation](ci-inventory/migration.md). One comparison cut Windows elapsed time from 389 to 223 s at 389 runner seconds in both runs |
| [143](https://github.com/ju57/f10-recorder/issues/143#issuecomment-7871633739) with 175, [176](https://github.com/ju57/f10-recorder/issues/176#issuecomment-7871623365) | 177 → a550e93, 205 → 2763072, 211 → 9ba3467, 212 → 212d733 | Retained offline graph. Retired advisory predictions and eight exclusive tests. Further experiments and suite exclusions cancelled |
| [144](https://github.com/ju57/f10-recorder/issues/144#issuecomment-7872243791) | 210 → eafd02e, 213 → c31348f | Retired [unused offline observer](https://github.com/ju57/f10-recorder/tree/eafd02e3195cc030e091118a83a819430d7a4bdc/tools/ci-observer) and seven exclusive tests. Aggregate cancelled, protection migration deferred. Both rulesets unchanged |

The [historical command map](ci-inventory/commands.md) counts 89 entries
in 71 steps at 9259dc2. The [workflow](../../.github/workflows/ci.yml)
at c31348f declares **79 steps** before matrix expansion. Portable grew
from eight to nine with classifier, validator and routing tests in one
step. Route adds three, draft two and the gate template two. Windows
retains 63, running 35 Desktop and 32 Worker steps with four shared.
Count declarations separately from actual runs, conditional steps and
runner setup. Portable retains lint, locked restore, Core checks, artifact
and review controls and [119's advisory metrics](https://github.com/ju57/f10-recorder/issues/119)
(PR 170, 46c1412). Tool failures still matter. Routing tests also run graph tests.

Check [event fixtures](../../.github/scripts/test_ci_events.py),
[migration parity](ci-inventory/test_migration.py) and [planner tests](../../tools/verification-plan/test_plan.py)
offline. These complement hosted routing and do not establish live freshness.
[PR 205](https://github.com/ju57/f10-recorder/issues/144#issuecomment-7871946472)
had green draft and Ready runs with different coverage on one SHA.
PR 210 had green diagnostic gates on a cancelled draft. Match both
**Core checks (Ubuntu)** and **Windows build** to the latest applicable
automatic Ready event and require **Codex PR review** separately.
In 42 private synthetic observer cases, matching the final state alone
accepted stale attempts after four round trips (label, draft, head, base).
Independent event ordering was an input assumption, never a hosted guarantee.

## Cost and feedback

Read each CI run's attempt jobs with
`gh api --paginate repos/ju57/f10-recorder/actions/runs/RUN/attempts/A/jobs`.
Sum completion minus start across allocated jobs, including overlapping,
failed and cancelled work. Exclude skips and successful intervals carried
forward by retries. Only actual Windows runners count toward Windows.
Group feature push and PR events by repository, branch and head SHA.
Keep main separate. Minutes measure occupancy before billing. Codex is separate.

| Window | PR heads + main | Runs / attempts | Failed / cancelled attempts | Paired feature pushes | Total / Windows min |
|---|---:|---:|---:|---:|---:|
| Original ledger | 18 + 12 | 48 / 50 | 2 / 2 | 18 | 297.72 / 268.60 |
| Main 2763072 through 9ba3467 | 3 + 3 | 8 / 8 | 0 / 2 | 0 | 52.03 / 41.85 |
| PRs 212 and 213 with main | 2 + 2 | 8 / 8 | 1 / 0 | 0 | 43.23 / 34.02 |

Event ledger below uses **total / Windows seconds** in chronological order
within each cell. Each linked run used attempt 1. Both final PRs used the
same workflow blob c755505 as their main integrations.

| Head | PR events | Main |
|---|---|---|
| 205 integration only | Outside window | [439/361](https://github.com/ju57/f10-recorder/actions/runs/50300125724) |
| 209 controlled | [Ready 548/451](https://github.com/ju57/f10-recorder/actions/runs/50502742168) | Unmerged |
| 210 | [Cancelled draft 12/0](https://github.com/ju57/f10-recorder/actions/runs/50507927058), [Ready 563/463](https://github.com/ju57/f10-recorder/actions/runs/50507954493) | [493/401](https://github.com/ju57/f10-recorder/actions/runs/50509062425) |
| 211 | [Cancelled draft 18/0](https://github.com/ju57/f10-recorder/actions/runs/50511625687), [Ready 510/398](https://github.com/ju57/f10-recorder/actions/runs/50511657273) | [539/437](https://github.com/ju57/f10-recorder/actions/runs/50512864303) |
| 212 ea0c964 | [Draft 22/0](https://github.com/ju57/f10-recorder/actions/runs/50516693189), [Ready 529/434](https://github.com/ju57/f10-recorder/actions/runs/50516801602) | [529/436](https://github.com/ju57/f10-recorder/actions/runs/50517787753) |
| 213 6d95128 | [Draft 17/0](https://github.com/ju57/f10-recorder/actions/runs/50519158512), [Failed Ready 492/386](https://github.com/ju57/f10-recorder/actions/runs/50519253729), [Draft 19/0](https://github.com/ju57/f10-recorder/actions/runs/50519938901), [Ready 478/375](https://github.com/ju57/f10-recorder/actions/runs/50520011945) | [508/410](https://github.com/ju57/f10-recorder/actions/runs/50521608457) |

The final eight events consumed 2,594 s including 2,041 on Windows.
PR 213 cost **1,006 s** before main. [Worker step 47](https://github.com/ju57/f10-recorder/actions/runs/50519253729/job/155880758739)
reported 11/12 controlled storage producers 197 s after CI started.
Windows build blocked. The failed CI event lasted 236 s excluding queue.
The case detail stayed on the runner. [Recovery](https://github.com/ju57/f10-recorder/actions/runs/50520011945/job/155883182636)
on the same SHA and main passed 12/12. [Earlier occurrences](../agents/workflow-evidence.md)
do not establish a common cause. Preserve case details if it recurs.

### Comparable slices and limits

For merged mixed changes compare 210–211 with 212–213. PR cost per head
including all events rose from 551.5 to 778.5 s. Corresponding main means
were 516 and 518.5 s. Successful Ready events alone averaged 536.5 and
503.5 s. Each pair below has two observations in seconds. Use the ordinary
median and nearest-rank p90 (here the maximum). CI runs from first job
start to last finish, excluding queue.

| Median / p90 | 210–211 | 212–213 |
|---|---:|---:|
| Successful Ready CI | 272 / 280 | 226 / 244 |
| Main CI | 280 / 291 | 255.5 / 276 |
| Final Ready to completed Codex summary update | 117 / 120 | 86 / 97 |

Local reviewers finished before Ready. The summary update approximates
the last review, not merge eligibility. [210](https://github.com/ju57/f10-recorder/pull/210#issuecomment-7870104767),
[211](https://github.com/ju57/f10-recorder/pull/211#issuecomment-7870643264),
[212](https://github.com/ju57/f10-recorder/pull/212#issuecomment-7871404346)
and [213](https://github.com/ju57/f10-recorder/pull/213#issuecomment-7871756545)
took 114, 120, 97 and 75 s respectively. Later status refreshes can
include verifier work. PR 213's summary was edited in place. Its earlier
Ready also took 75 s. These four had independent Standards and Spec
reviews plus GitHub Codex. Apply the review rules then in force to older
PRs, including those before PR 206 required both local roles.

- **Duplicates and builds.** No paired feature push or associated Windows
  start on five observed heads versus 18 initial pairs in the baseline.
  This removes a trigger. The original 6,454 push seconds cannot be
  credited as measured savings. No Worker exclusion saved a build.
- **Documentation under 60 s.** Outside these windows the corrected
  [ordinary draft](https://github.com/ju57/f10-recorder/actions/runs/50158490436)
  took 22 s versus one historical 279 s draft. [Protected Ready 206](https://github.com/ju57/f10-recorder/actions/runs/50288159462)
  on c755505 took 22 s after 7 s queue and consumed 18 Ubuntu seconds.
  Both avoided Windows builds. Ordinary Ready performance remains unproven.
- **30% fewer minutes.** The original six mixed Ready heads averaged
  739.17 s including pushes and retries. The later samples lack matching
  draft histories, main code and docs strata, and command coverage changed.
  Neither a global percentage nor a causal speedup follows. The
  [27 final PR replays](https://github.com/ju57/f10-recorder/issues/143#issuecomment-7871633739)
  retained all groups. The 250 s Worker proposal on artificial PR 209 was
  hypothetical. Do not count those replays as additional runs.

## Maintenance and remaining decisions

`git diff --shortstat 9ba3467 c31348f` gives 10 files, 87 insertions
and 838 deletions. The intermediate observer pin edit disappears in the
net diff. Compare each of the 39 first-parent changes in
`d283bf3..9ba3467` with its parent using path and blob IDs and the
[historical script filter](https://github.com/ju57/f10-recorder/blob/9ba3467/tools/project-impact/shadow.py).
Three touched script inputs, six touched ci.yml, one touched both
(PR 170). Eight distinct changes would have exposed pins to review,
including PRs 158 and 179 without workflow edits. The predictor no
longer needs its 125 script inputs or workflow signatures maintained.
Most changes predated it. Actual refreshes and labor saved are unknown.

Weekly full-main automation is deferred. Nine private offline cases covered
unchanged inputs, validated docs, changed code or workflow, missing or
reversed history, timeouts, ambiguity and retaining the last successful
full verification after failure. No authenticated baseline store, new
schedule or permissions shipped. Existing schedules remain unchanged.
Reconsider selection only under separate scope with representative isolated
changes, safe coverage and measured net benefit. This report freezes at
PR 213. Verify the report PR separately on main before closing the epic.
