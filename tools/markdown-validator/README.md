# Compare Markdown in two commits

From the repository root, use Git and PowerShell 7.4+ with its bundled
Markdig.Signed.dll. Supply two available commits in base, candidate order.
Use full commit IDs in automation. Run a trusted copy of the script with
a complete local object database and no checkout of candidate content.

```powershell
pwsh -NoProfile -File tools/markdown-validator/validate.ps1 -Base HEAD~1 -Candidate HEAD
python tools/markdown-validator/test_validator.py
```

The Python 3.10+ fixture suite creates disposable local repositories.
The first command returns 0 for no new findings, 1 for new findings and
2 for validation errors such as missing history or invalid UTF-8. Treat
any nonzero exit as blocking. Diagnostics identify source, line, rule
and value. Baseline matches consume one occurrence per source path, rule
and value, independent of line number. Moving a source document gives
it a fresh baseline identity.

Both entire Git trees are indexed, including unchanged inbound links.
Validation fails before loading a batch above 32 MiB of Markdown per
revision, counting repeated blobs at each path to bound memory use.
All UTF-8 .md and .markdown blobs are parsed with Markdig including pipe
tables and GitHub-style heading identifiers. Inline and reference-style
links and images resolve relative to the source or from the repository
root with a leading slash. Check exact path case, file existence, image
file targets and fragments on Markdown files. Ignore query strings.
In AGENTS.md, coding standards, the issue tracker and F10 skill files, each
local `$f10-` invocation must resolve to a tracked skill document. This
check also runs for guidance-only changes. Symlinks and submodules cannot
supply targets. External URLs are advisory
and never fetched. Raw HTML, unresolved reference labels, prose paths,
image decoding and fragments on other file formats are outside these rules.
Heading generation can differ from GitHub for unusual markup.

Formatting requires closed code fences, a final newline on nonempty
documents and no trailing spaces or tabs except two spaces for a hard break.

See [hosted routing](../ci-classifier/README.md#hosted-routing) for mixed changes and rollback.
