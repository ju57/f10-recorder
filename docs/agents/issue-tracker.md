# Issue tracker: GitHub

Issues and specifications live in GitHub Issues for
`ju57/f10-recorder`. Use the connected GitHub tools or `gh` CLI.

## Conventions

Use native GitHub relationships.

- Create a child with `gh issue create --parent <number> ...`.
- Link an existing child with `gh issue edit <parent> --add-sub-issue <child>`.
- Record a dependency with `gh issue edit <issue> --add-blocked-by <blocker>`.

Count only open blockers when assessing dependencies. For prerequisites
within a shared epic branch, see [Epic integration](#epic-integration).
Use the [triage label vocabulary](triage-labels.md).
For multiline CLI content, use `--body-file`.

### Concurrent work

Verify active ownership before claiming or resuming an issue.
A shared GitHub account does not establish session ownership.

Claim through self-assignment and a comment identifying the
executing session and branch. Existing valid claims take precedence.
Retain ownership through closeout unless released or handed off.

Before changing an issue or relationship, refresh the affected
records and preserve intervening changes. Verify writes and
reconcile uncertain outcomes before retrying.

## Skill instructions

- Publish to the issue tracker by creating a GitHub issue.
- Fetch a ticket by reading the issue, comments and relationships.
- Resolve a ticket by following [delivery and closeout](#delivery-and-closeout).

For `implement-spec`:

- Apply [delivery and closeout](#delivery-and-closeout) to draft PR
  references from the first integration merge.
- Follow [assignment maintenance](../development.md#assignment-maintenance)
  for all participating worktrees, including integration.

## Backlog maintenance

Limit maintenance to the assigned scope. Perform comprehensive
backlog audits only when requested. Only the user decides product
scope, changes priorities, lifts holds or chooses `wontfix`.

Check for existing issues, implementation, related PRs and prior
evidence before creating or starting work. Reuse verified results
and address remaining gaps.

Maintain dependencies and labels within the assigned scope.
Report newly discovered dependencies outside that scope.
Readiness alone does not authorize execution.

Preserve outstanding requirements, dependencies and evidence
when consolidating duplicates. Never classify duplicates as delivered.

Reserve GitHub comments for durable decisions, blockers, ownership,
handoffs, verification evidence and closure justification.

## Epic integration

For epics that collect multiple children on one branch before delivery
to `main`, the orchestrator updates the existing epic description at
meaningful milestones. Group related updates. Executors and reviewers
record evidence on the relevant issues or PRs. Link to it from the summary.

Report each fact independently against the current agreed scope.
Show counts and link each child by issue number. Explain significant
scope changes. Exclude [duplicates](#backlog-maintenance) and
cancellations from all counts. For non-code work use the agreed
deliverable and mark inapplicable stages N/A.
Exclude those children from the corresponding stage totals.

| Stage | Count a child when |
| --- | --- |
| Implemented | The agreed implementation is complete and committed. |
| Reviewed | Review covers the relevant changes and findings are resolved. |
| Integrated | The complete work is present on the current epic branch. |
| Delivered | The work is on `main` and meets its completion requirements. |

Keep children open until delivery, including any required post-merge
assessment. Track combined review separately. Reassess changed work
and interactions under [Review before merge](#review-before-merge).
Correct counts when work is undone or review coverage changes.
Retain earlier evidence.

Show the branch and current head. For each check or group of checks,
link the last successful revision and result. Distinguish changes
awaiting verification, failed checks and missing evidence. Keep outstanding
failures visible even when an earlier revision passed.

An open prerequisite can be satisfied for dependent work within the
same epic on the same integration branch. Verify that the revision the
dependent will use contains the required functionality, relevant conditions
and checks pass, and no findings, ownership conflicts, holds or permission
limits prevent progress. This does not grant execution authority.
Keep native links and external blockers intact. Reassess affected work
if the prerequisite regresses.

### Example epic summary

Use actual issue numbers, commit links and evidence links in place of
these illustrative values.

```text
Branch epic/setup at B
Implemented 2/3   #1 #2
Reviewed    1/3   #1
Integrated  2/3   #1 #2
Delivered   0/3   —
Pending implementation   #3
Combined review pending
Build passed at A (run link). Changes at B unverified.
Integration checks failed at B (run link). No earlier pass recorded.
Launcher smoke test has no recorded evidence.
```

At A, #1 supplied the build command required by #2. The prerequisite
checks passed and the conditions above held, so #2 could start while
#1 stayed open. Integrating #2 moved the head to B. The build result
still describes A. If #3 depends on #2, check whether the failure at B
affects #3 before starting it.

At [closeout](#delivery-and-closeout), retain the final summary with
links to the merged PR, resulting `main` commit and final verification.

## Checkpoints and resumption

Keep a local checkpoint under `artifacts/` when interrupted work,
complex verification or a handoff requires persistent context.
Reference existing issues, commits and evidence instead of
duplicating them. For shared epic branches, record the branch and
observed revision, working directories, unfinished changes, owners and
handoffs, evidence pointers, open findings, holds and next action.

On resumption, verify current ownership, instructions and repository
state. Reconcile local changes, branch contents and GitHub evidence even
if the checkpoint or original conversation is unavailable. Reuse applicable
evidence and revalidate affected or uncertain results. Preserve unfinished
work, unresolved findings and active holds. Correct stale summaries within
your authority. Pause affected work on unresolved conflicts.

For example, if the checkpoint says A and the epic lists only #1 but
the branch is at B, inspect the changes and linked reviews and runs.
If both implementations are present and only #1 has review evidence,
restore the counts in the [example](#example-epic-summary). Check the
failure at B before continuing.

## Review before merge

Use Matt Pocock's `code-review` skill for implementation,
infrastructure and [protected changes](../../CONTRIBUTING.md#protected-changes).

**Review assignments**

Supplement the skill's required inputs with neutral navigation pointers
already available from the task or review preparation. Do not investigate
solely to assemble pointers.

Use paths, section headings, issue references, symbols or search terms.
Omit interpretations, conclusions, expected findings and assertions about
applicability.

**Independent review**

Begin with the changed-file summary, targeted searches and relevant
excerpts. Expand to complete files, documents and related evidence as
needed. Inspect the full change before concluding.

Treat pointers as non-exhaustive. Independently determine applicable
requirements, dependencies and affected behaviour.

Reuse applicable reviews performed by the implementation workflow.
Recheck subsequent changes according to their impact.

Every PR requires GitHub Codex review and successful required
checks on the latest head. Request review if automatic review
does not start.

Investigate findings, verify corrections and document justified
disagreements. Resolve outstanding findings before merging.

Verify the current base, reviewed head and merge eligibility.
Assess intervening changes to main, refresh when necessary and
revalidate affected behaviour.

Verify the latest automatic CI run for the current PR head and labels.
Investigate failures using original logs. Manual runs and retries are
diagnostic only.

Verify authorization for the exact reviewed SHA and pin the merge
to it. Check the main push by merge SHA afterwards.

If a required event disappears, pause merges, repair the workflow
through review and recheck affected events before resuming.
Never bypass missing checks.

## Delivery and closeout

Use the `pr` skill for pull request descriptions.

Use closing references for fully delivered issues. Use `Refs`
for partial delivery, coordination issues or work requiring
post-merge verification.

Record issue-specific findings and verification results in the
issue or PR. Commit documentation when it provides lasting
project value or is an explicit deliverable.

Close epics when their own acceptance criteria and required
integration checks are satisfied.

Reopen incorrectly closed issues with evidence. Track subsequent
regressions separately.

## Pull requests as a triage surface

**PRs as a request surface: no.**
