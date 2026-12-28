# Read-only F10 issue status

From a trusted F10 checkout with Python 3.12+, Git and an authenticated
GitHub CLI with read access to ju57/f10-recorder, run

```sh
python -B tools/issue-status/status.py 184
```

Supply one positive issue or epic number. The command prints a JSON snapshot
to standard output. Exit 0 means no warnings were detected. Exit 1 means
pending work, uncertainty or a read failure. Exit 2 means invalid arguments.
No exit code grants permission or establishes readiness. Run the offline
fixtures with `python -B -m unittest discover -s tools/issue-status -v`.

- Follow each GitHub URL for detail and append `#issuecomment-<comment>`
  for claim wording and run ID. Claim, reservation, handoff and yield keywords
  are hints in server order. A shared login cannot settle ownership.
- REST sub-issues are followed recursively. Blockers show direct state.
  PR candidates come from incoming timeline references and full repository
  PR URLs in issue text and comments. Mentions can be incidental. Unresolved
  timeline links need manual inspection. Check counts combine latest check
  runs and newest status per context on each PR head. They cannot establish
  review or required gate completion.
- Branch and tree numbers are zero-based positions in local Git branch
  enumeration (`git for-each-ref refs/heads`) and `git worktree list`
  excluding bare entries. They can change between runs. Matches use an
  issue-number prefix such as `codex/184-`, a PR branch or a claim mention.
  Behind counts compare against live main using local history without fetching.
  The head beside a checkpoint belongs to its checkout. Inspect the original
  [checkpoint](../../docs/agents/issue-tracker.md#issue-checkpoint) for the
  actual evidence revision. Table state counts and issue checkboxes are
  reports only. Unknown wording stays unclassified.
- Possible overlap compares case-insensitive repository filenames from PR
  files and committed branch changes since the merge base across the issue
  tree and other local worktree tips. It excludes uncommitted edits and
  unrelated remote branches. Empty results cannot exclude conflicts.
- Reads are sequential, timestamped at completion and subject to drift,
  access limits and API rate limits. Missing pages leave partial observations.
  Raw remote prose, local paths, filenames, diagnostics and branch names
  stay out of the report. The output still identifies repository activity
  and accounts. Use it only with authorized readers.

## Backlog audit

Run `python -B tools/issue-status/backlog.py` for a read-only snapshot of
open F10 issues. The GitHub CLI needs the same read access. The report
lists issues labelled `ready-for-agent` with open native blockers first,
then all other open issues by number. Counts for assignees and children
are hints. Neither a label nor an empty blocker list authorizes execution.

Exit 0 means the query completed, even when conflicts need review. Exit 1
means the snapshot could not be established. The helper pages through
issues and rejects incomplete label or blocker lists (over 100 per issue),
external blockers, inconsistent states and observed changes in issue count
or main revision across pages. It cannot detect all concurrent edits.
Reconcile each candidate with [current evidence and owners](../../docs/agents/issue-tracker.md#backlog-maintenance)
before proposing or applying a change. The tool never writes to GitHub.
