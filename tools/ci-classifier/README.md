# Standalone CI classifier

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
filename bytes, missing history and ambiguous ancestry. No workflow consumes
the tool yet. Hosted routing, summary reporting, latency and Markdown validation
are separate work. Roll back by removing this directory.
