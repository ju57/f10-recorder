# Issue tracker: GitHub

Issues and specifications live in GitHub Issues for
`ju57/f10-recorder`. Use the connected GitHub tools or `gh` CLI.

## Conventions

Use native GitHub relationships.

- Create a child with `gh issue create --parent <number> ...`.
- Link an existing child with `gh issue edit <parent> --add-sub-issue <child>`.
- Record a dependency with `gh issue edit <issue> --add-blocked-by <blocker>`.

Count only open blockers when assessing dependencies.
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

## Checkpoints and resumption

Keep a local checkpoint under `artifacts/` when interrupted work,
complex verification or a handoff requires persistent context.
Reference existing issues, commits and evidence instead of
duplicating them.

On resumption, verify current ownership, instructions and repository
state. Reuse applicable evidence and revalidate affected or
uncertain results. Preserve unresolved findings and active holds.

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
