"""Retire released linked checkouts from a separate checkout under assignment coordination."""
import json
import os
import shutil
import stat
import time
from pathlib import Path
import subprocess

from artifact_evidence import checked_path, verify
from artifact_inventory import redirected


def git(repo, *args):
    if any(key in os.environ for key in ("GIT_DIR", "GIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_INDEX_FILE")):
        raise ValueError("Clear Git checkout overrides before retirement")
    result = subprocess.run(["git", "--no-replace-objects", *args], cwd=repo, capture_output=True)
    if result.returncode:
        raise ValueError(f"Git {args[0]} failed: {result.stderr.decode(errors='replace')}")
    return result.stdout.decode().removesuffix("\n")


def registrations(repo):
    rows = git(repo, "worktree", "list", "--porcelain", "-z")
    for record in rows.rstrip("\0").split("\0\0"):
        fields = {}
        for line in record.split("\0"):
            name, _, value = line.partition(" ")
            fields[name] = value
        yield fields


def verify_integration(repo, tip, main, integration):
    if integration is None:
        if git(repo, "merge-base", tip, main) != tip:
            raise ValueError(f"Released tip is not an ancestor of {main}")
    else:
        # Require independently confirmed main revisions bracketing the PR.
        before, landed = integration
        for revision in (before, landed):
            if (not isinstance(revision, str) or not revision.isalnum()
                    or git(repo, "rev-parse", "--verify", revision + "^{commit}") != revision):
                raise ValueError("Provide full before/after integration commit IDs")
        if git(repo, "merge-base", landed, main) != landed:
            raise ValueError("Landing is not integrated into main")
        base = git(repo, "merge-base", "--all", before, tip)
        if not base.isalnum() or base == tip:
            raise ValueError("Ambiguous topic base")
        commits = git(repo, "rev-list", "--parents", f"{before}..{landed}").splitlines()
        parent = before
        for commit in reversed(commits):
            fields = commit.split()
            if fields[1:] != [parent]:
                raise ValueError("Expected linear integration range")
            parent = fields[0]
        if parent != landed or not commits:
            raise ValueError("Missing integration range")

        def changes(start, end):
            return git(repo, "diff", "--no-ext-diff", "--no-textconv", "--no-renames",
                       "--binary", "--full-index", start, end, "--")

        patch = changes(base, tip)
        if not patch or patch != changes(before, landed):
            raise ValueError("Unverified squash or rebase. Check the exact PR revisions")


def check_contents(path):
    entries = git(path, "ls-files", "-v", "--stage", "-z")
    files = {path / ".git"}
    directories = set()
    for entry in entries.split("\0"):
        if not entry:
            continue
        if not entry.startswith(("H 100644 ", "H 100755 ")):
            raise ValueError("Check hidden index flags, links or submodules")
        relative = Path(entry.split("\t", 1)[1])
        files.add(path / relative)
        directories.update(path / parent for parent in relative.parents)
    pending = [path]
    while pending:
        for item in pending.pop().iterdir():
            info = item.lstat()
            if redirected(info):
                raise ValueError(f"Redirected checkout content: {item}")
            if stat.S_ISDIR(info.st_mode) and item in directories:
                pending.append(item)
            elif not stat.S_ISREG(info.st_mode) or item not in files:
                raise ValueError(f"Resolve untracked or ignored checkout content: {item}")
    if git(path, "-c", "core.fsmonitor=false", "-c", "core.untrackedCache=false",
           "status", "--porcelain=v1", "--ignored", "--untracked-files=all",
           "--ignore-submodules=none"):
        raise ValueError("Resolve tracked, untracked or ignored contents first")


def retire(repository, target, branch, tip, owner, read_state, store, issue, execution, sha256,
           *, main="refs/remotes/origin/main", integration=None, transfer=None):
    """Call from a separate checkout with assignment exclusion held throughout.

    Bind read_state to this exact branch, path and tip. Refresh owner (session),
    released and idle (booleans), consumers and unresolved artifacts (lists)
    on each invocation. Supply the verified external issue/execution digest,
    refresh origin/main beforehand and use local main only for offline fixtures.
    For a confirmed squash or rebase supply (main_before_sha, main_after_sha).
    On error retain pending journal and reconcile before a new execution.
    """
    repo = checked_path(repository)
    path = checked_path(target)
    ref = f"refs/heads/{branch}"

    def evidence():
        if not sha256 or checked_path(store).is_relative_to(path):
            raise ValueError("Require retained evidence outside checkout")
        return verify(store, issue, execution, sha256=sha256)

    def inspect(*, prepare=False):
        state = read_state()
        if not isinstance(owner, str) or not owner.strip() or not isinstance(state, dict):
            raise ValueError("Missing owner or assignment state")
        required = dict(owner=owner, released=True, idle=True, consumers=[], unresolved=[])
        for field, expected in required.items():
            value = state.get(field)
            if type(value) is not type(expected) or value != expected:
                raise ValueError(f"Resolve checkout {field}: {value!r}")
        rows = list(registrations(repo))
        matches = [row for row in rows if Path(row["worktree"]) == path]
        if (len(matches) != 1 or matches[0] == rows[0] or repo.is_relative_to(path)
                or Path.cwd().is_relative_to(path)):
            raise ValueError("Expected a separate registered linked checkout")
        if matches[0].keys() != {"worktree", "HEAD", "branch"}:
            raise ValueError("Locked, detached or unavailable checkout")
        if matches[0]["branch"] != ref or matches[0]["HEAD"] != tip:
            raise ValueError("Branch or released tip changed")
        if main not in ("refs/remotes/origin/main", "refs/heads/main") or main == ref:
            raise ValueError("Expected main integration reference")
        verify_integration(repo, tip, main, integration)
        evidence()
        checked_path(path / ".git")
        common = Path(git(repo, "rev-parse", "--path-format=absolute", "--git-common-dir"))
        admin = checked_path(git(path, "rev-parse", "--absolute-git-dir"))
        if (admin.parent != common / "worktrees" or not (path / ".git").is_file()
                or Path((admin / "gitdir").read_text().rstrip()) != path / ".git"):
            raise ValueError("Check linked checkout identity and redirection")
        pending = {"MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "BISECT_START",
                   "sequencer", "rebase-apply", "rebase-merge"}
        if any(p.name in pending or p.name.endswith(".lock") for p in admin.iterdir()):
            raise ValueError("Check pending Git operation or lock")
        if prepare and transfer:
            if git(path, "ls-files", "--", ".tools", "bin") or git(
                    path, "status", "--porcelain=v1", "--untracked-files=all", "--ignore-submodules=none"):
                raise ValueError("Resolve tracked or untracked changes before metadata transfer")
            transfer()
        check_contents(path)
        return path.stat().st_ino

    original = inspect(prepare=True)
    journal = checked_path(Path(store) / str(issue) / f"{execution}.worktree.jsonl")
    # Exclusive creation preserves interrupted attempts for explicit reconciliation.
    with journal.open("x", encoding="utf-8") as stream:
        def record(stage):
            row = dict(stage=stage, timestamp=time.time(), owner=owner, path=str(path),
                       freeBytes=shutil.disk_usage(path.parent).free,
                       branch=ref, tip=tip, main=main, integration=integration, sha256=sha256)
            stream.write(json.dumps(row) + "\n")
            stream.flush()
            os.fsync(stream.fileno())

        record("pending")
        if inspect() != original:
            raise ValueError("Checkout identity changed")
        git(repo, "worktree", "remove", "--", str(path))
        if (os.path.lexists(path) or any(Path(row["worktree"]) == path for row in registrations(repo))
                or git(repo, "rev-parse", "--verify", ref) != tip):
            raise ValueError("Removal incomplete or branch changed. Inspect Git state")
        result = evidence()
        record("verified")
        return result
