# Preview local verification

Use Python 3.10+ and Git with `--no-lazy-fetch` from the repository root.
Use a trusted checkout, Git configuration and executable search path.
Planning reads guidance from committed HEAD and prints JSON to stdout. It never runs the
listed commands. Treat all output as data, including candidate filenames.
For example, in PowerShell 7 run

```powershell
$plan = python -I -B tools/verification-plan/plan.py --range HEAD~1 HEAD | ConvertFrom-Json
$plan.first_review
$plan.verification
$plan.gaps
$plan.manual
$plan.local_commands.'tests/test-effects.md'
```

Supply two local revisions for a direct tree comparison or exact repository
paths with forward slashes. Include both names for renames. A range keeps
deletions and additions separately. Uncommitted edits require explicit paths.
The guidance always comes from HEAD, even for historical comparisons.

| Example arguments after `plan.py` | First review |
| --- | --- |
| `README.md` | Check content and links. Substitute the actual commit pair in the Markdown example. |
| `src/LoopbackAudio.cs` | Inspect linked Windows and LoopbackChecks projects and their consumers before choosing checks. |
| `tests/window-capture.ps1` | Compare synthetic GPU work with visible window and audio acquisition. Read the launch effects before previewing. |

## Choose an observation

Use `--claim` once per open question. The same file can require different
checks. For example, a notice policy change and a question about the saved
picture have different [evidence requirements](../../tests/experiment-contract.md#before-new-recordings).

```powershell
$plan = python -I -B tools/verification-plan/plan.py --claim notice --claim notice-exclusion src/RecorderNotifications.cs | ConvertFrom-Json
$plan.verification
```

| Question | Claim |
| --- | --- |
| Can controlled data, the policy or a closed Save reproduce the failure? | `notice`, `capture-status`, `storage`, `retained-save` |
| Does standalone capture stop on minimize, save after close or resume on restore? | `window-minimize`, `window-close`, `window-restore` |
| Does the visible card appear in saved footage? | `notice-exclusion` |
| Does the ordinary worker or game benchmark meet its criterion? | `worker`, `window-worker`, `benchmark` |

Each match shows its level, observation, calibration boundary and original
route from the effects index. Without a claim, `verification` stays empty.
A missing or ambiguous route adds a gap. Review it manually. The planner
does not inspect the private catalog, establish readiness or schedule tests.

Read the full [effects index](../../tests/test-effects.md) and owning procedures.
The hints only order review. Compare the [launch declarations](../../tests/verification-launch.ps1),
[product checks](../../docs/coding-standards.md) and [workflow](../../.github/workflows/ci.yml)
with the candidate. Workflow steps include hosted setup and shared fixture paths.
Never paste the workflow into a local shell. Verify prerequisites, fresh output
paths, budgets, holds and [recording scope](../../docs/agents/issue-tracker.md#recording-permission) separately. The preview grants no permission.

## Conservative fallback

Review every applicable step and route even for clean paths. Missing objects,
empty diffs, mixed changes, stale references and unknown effects require manual
reconciliation. Recover missing guidance before execution. Exit success means
a report was printed, even when incomplete. No CI routing decisions are made.

When present at HEAD, the profile migration coverage notes (#163) and command
inventory (#172) appear under `unverified_references_only`. For #175 an optional
`--impact -` accepts UTF-8 JSON on stdin. Alternatively supply a path to an
existing committed report at HEAD. Expect `affected` project names mapped to
lists of reasons and empty `uncertainty`. Never commit private reports.
These references cannot prove revision and path coverage. Check provenance,
both snapshots and all consumers manually. Missing or uncertain reports
leave the full checklist in place.

Run the offline fixtures separately with
`python -I -B -m unittest discover -s tools/verification-plan -v`.
They create a temporary Git repository, compare output with maintained
sources, verify required F10 skills and declared names, and audit Python
process launches and file opens during planning. The portable CI job runs them too.
