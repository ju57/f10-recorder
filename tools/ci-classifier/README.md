# CI classifier

Run from the target Git repository with Python 3.10+ and recent Git
(tested with 2.53, requires --no-lazy-fetch). Use a trusted copy of
[classify.py](classify.py) outside the compared content. Pass full lowercase
40-character commit IDs as separate arguments. For example, in PowerShell:

~~~powershell
$base = git rev-parse HEAD~
$head = git rev-parse HEAD
python -I -B tools/ci-classifier/classify.py pr $base $head
python -I -B tools/ci-classifier/classify.py push $base $head
python -I -B tools/ci-classifier/test_classifier.py -v
~~~

For a PR use the event base tip and actual PR head. The tool compares the
unique merge base to the head, excluding base-only changes. For a main push
use the event before and after commits directly, including force pushes.
Both compare net trees. Never substitute the last commit, a synthetic merge
or a truncated file list. Fetch complete history first in a trusted repository
with normal Git configuration. The classifier reads metadata only, does
no checkout or fetch and disables external diff and text conversion.
It does not verify blob availability for later validation.

## Integration contract for #162

Exit 0 emits one JSON object. For example, comparing the documentation
report in 280794d against its parent gave the following result.

~~~json
{"classification":"docs-only","validate_docs":true,"reasons":["reviewed-markdown"],"base":"520474a796326feb0b2ba03d57b6031002d9208d","head":"280794d04cd8bfb49e186a3cce358d3925afd60a"}
~~~

- Use the returned base and head for validation. Only docs-only permits
  consideration of a lighter route. The exact inventory covers README.md,
  GLOSSARY.md, AGENTS.md and reviewed Markdown under docs/ at 280794d.
  Check for build and fixture consumers before adding paths. New names,
  tests/ Markdown, workflow edits and unusual modes require full CI.
- Union reasons across paths. Moves count as deletion plus addition.
  Run documentation validation whenever validate_docs is true, including
  mixed Markdown and code changes and deletions or type changes that could
  break inbound links. Both .md and .markdown trigger validation regardless
  of case. Unreviewed paths still require full CI, including every .markdown
  file. Keep independent protected review on every route.
  The protected-guidance reason is informational and covers the reviewed
  guidance files only.
- Exit 1 requests full CI and documentation validation with a reason and
  no trusted range. Any failure, missing or malformed result requires full
  verification. Recover a complete comparison independently or fail the
  required result if applicable checks cannot run. Keep manual, tag and
  full-ci override runs full. Never evaluate output as shell commands.

The [fixture suite](test_classifier.py) uses isolated temporary Git repositories.
It distinguishes a README-only final commit from the complete code plus README
range and checks divergence, protected paths, frozen test input, moves, raw
filename bytes, missing history and ambiguous ancestry.

## Hosted routing

[CI](../../.github/workflows/ci.yml) fetches the event commit with complete
ancestry and no checkout in the selection job. Both tools come from the PR
base tip or the main push before commit. PR classification and validation also check the merge
against the base tip if the branch diverged. No candidate tool runs in that
job. The full suites still test the candidate in separate read-only jobs.

Every PR opening, update, reopen, draft conversion, ready transition and
label change compares the complete PR again, even at the same head.
Drafts run classification, applicable [Markdown validation](../markdown-validator/README.md)
and offline artifact and review tests on Ubuntu. The selection output
still describes the applicable suites. A separate lightweight flag defers
them until ready. A routing failure requests both suites and blocks success.
Invalid reviewed docs alone fail without starting either suite.

Ready PRs and main pushes run both suites unless only reviewed documentation
changed. Applying the full-ci label immediately requests both suites, even
on drafts or docs. Updates while labeled retain that override. Removing it
starts a fresh decision under ordinary policy. Other label changes also
recompute the decision so they cannot cancel a run without replacing it.
Manual dispatch and tags run both suites without a comparison range.

Only first-attempt ready PR events use the required names Core checks
(Ubuntu) and Windows build. Each requires successful routing and its own
successful suite, or an intentional skip for reviewed docs. Other events
and retries use diagnostic names. Automatic PR events supersede earlier
runs for that PR. Retries and manual runs have isolated concurrency groups.
Cancellation fails the final gate even if the suites already succeeded.

Before merge, match both required jobs to the **latest automatic PR run**
for the current head, ready state and labels in Actions. Check its event in
the summary, run ID and successful conclusion. A historical green result
can remain visible on the same SHA. Read-only CI cannot revoke it. Reject
missing, pending, cancelled, failed or mismatched runs. Trigger a fresh PR
event if needed. Codex review and protected consent remain independent.

Verify transitions by opening a draft with a workflow change, checking
that neither suite started, then marking it ready without pushing. Confirm
a distinct run on that head with both suites and both required names.
If transitions prove unreliable, disable draft deferral and force full
selection for every PR in a reviewed change. For a broken router restore
unconditional suites under the two required names on ready PRs, retaining
all suite steps and isolation of diagnostic runs. Keep protection unchanged.

Run the fixture suites above and in the validator guide, then run
`python -I -B .github/scripts/test_ci_routing.py` (Git Bash on Windows)
and `python .github/scripts/test_ci_events.py` (PyYAML). Compare the first
hosted ordinary docs run from first job start to last required CI finish
against the [279-second ordinary docs baseline](../../docs/research/ci-baseline/README.md).
Exclude queue time and separate Codex review. Fixture timing excludes job
startup and reporting and cannot establish the under-60-second target.
