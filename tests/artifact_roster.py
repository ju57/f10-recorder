"""Assess a reviewed assignment roster. Retire only on explicit execution."""
import argparse
from collections import Counter
import json
import os
from pathlib import Path
import sqlite3
import sys

from artifact_assignment import close, reviewed_json
from artifact_evidence import checked_path, verify
from artifact_preflight import unique_fields
from artifact_startup import ledger, startup
from artifact_worktree import git, registrations, verify_integration


def absolute(value):
    if not isinstance(value, str) or not Path(value).is_absolute() or ".." in Path(value).parts:
        raise ValueError("Provide an absolute checkout or release path")
    return Path(value)


def index(entries, fields):
    if not isinstance(entries, list):
        raise ValueError("Expected a list of roster items")
    result = {}
    for entry in entries:
        if not isinstance(entry, dict) or set(entry) != fields:
            raise ValueError(f"Expected roster fields {sorted(fields)}")
        path = absolute(entry["target"])
        if any(not isinstance(value, str) or not value.strip() for value in entry.values()):
            raise ValueError(f"Expected nonempty roster fields for {path}")
        if path in result:
            raise ValueError(f"Duplicate roster target {path}")
        result[path] = entry
    return result


def journal(path):
    if checked_path(path).lstat().st_nlink != 1:
        raise ValueError(f"Reconcile shared retirement journal: {path}")
    with path.open(encoding="utf-8") as stream:
        return [json.loads(line, object_pairs_hook=unique_fields) for line in stream]


def confirm_retired(database, release, digest, state, target):
    repo = database.parent.parent
    ref = "refs/heads/" + state["branch"]
    audit = checked_path(str(release) + ".jsonl")
    rows = journal(audit)
    if (len(rows) < 2 or rows[0]["stage"] != "pending" or rows[-1]["stage"] != "retired"
            or any(row["assignment"] != state or row["digest"] != digest for row in rows)
            or any(row["journal"] == str(audit) for row in startup(database)["pending"])):
        raise ValueError("Reconcile interrupted assignment journal")
    proof = database.parent / "evidence" / str(state["issue"]) / (state["execution"] + ".worktree.jsonl")
    pending, verified = journal(proof)
    identity = dict(owner=state["owner"], branch=ref, tip=state["tip"], path=str(target),
                    sha256=state["sha256"], main="refs/remotes/origin/main",
                    integration=state.get("integration"), reviewedHead=state["reviewedHead"])
    if (pending["stage"] != "pending" or verified["stage"] != "verified"
            or any(row[key] != value for row in (pending, verified) for key, value in identity.items())
            or os.path.lexists(target) or any(Path(row["worktree"]) == target for row in registrations(repo))
            or git(repo, "rev-parse", "--verify", ref) != state["tip"]):
        raise ValueError("Reconcile worktree journal, branch and registration")
    verify_integration(repo, state["tip"], identity["main"], identity["integration"], state["reviewedHead"])


def process(database, expected, entry, execute, guard):
    target = checked_path(expected["target"])
    release = checked_path(absolute(entry["release"]))
    digest = entry["digest"]
    if release.parent != database.parent or release.suffix != ".json":
        raise ValueError("Keep the release JSON directly under primary artifacts")
    state = reviewed_json(release, digest)
    if any(state[key] != value for key, value in expected.items()) or not state.get("reviewedHead"):
        raise ValueError("Match release, exact reviewed head and expected assignment identity")
    receipt = verify(database.parent / "evidence", state["issue"], state["execution"], sha256=state["sha256"])
    if reviewed_json(receipt["path"], state["sha256"])["build"] != expected["tip"]:
        raise ValueError("Retain external evidence for this exact task tip")
    if os.path.lexists(str(release) + ".jsonl"):
        confirm_retired(database, release, digest, state, target)
        return "retired"
    close(release, digest, database, protected=(__file__,), assess=True, guard=guard)
    if not execute:
        return "eligible"
    close(release, digest, database, protected=(__file__,), guard=guard)
    return "retired"


ERRORS = (OSError, ValueError, TypeError, KeyError, sqlite3.Error)


def run(roster, digest, database, execute=False, target=None):
    if checked_path(roster).parent != database.parent or roster.suffix != ".json":
        raise ValueError("Keep the reviewed roster JSON directly under primary artifacts")

    def guard():
        return reviewed_json(roster, digest)

    plan = guard()
    expected = index(plan["expected"], {"owner", "branch", "tip", "target"})
    releases = index(plan["releases"], {"target", "release", "digest"})
    if set(plan) != {"expected", "releases"} or not expected or releases.keys() - expected.keys():
        raise ValueError("Require a nonempty roster and only expected release targets")
    if target is not None and (not execute or target not in expected):
        raise ValueError("Use --target with --execute and one exact expected path")
    branches = Counter(item["branch"] for item in expected.values())
    items = []
    for path, identity in expected.items():
        row = dict(identity)
        items.append(row)
        if branches[identity["branch"]] != 1:
            row.update(status="blocked", reason="Ambiguous branch", followUp="Reconcile duplicate roster branches.")
            continue
        if path not in releases:
            row.update(status="missing", reason="No release", followUp="Obtain a reviewed release from the owner.")
            continue
        try:
            row["status"] = process(database, identity, releases[path], execute and target in (None, path), guard)
        except ERRORS as error:
            row.update(status="blocked", reason=str(error),
                       followUp="Resolve the reported blocker with the owner. Review journals before retry.")
    return dict(items=items, complete=all(row["status"] == "retired" for row in items))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--roster", type=Path, required=True)
    parser.add_argument("--digest", required=True)
    parser.add_argument("--execute", action="store_true")
    parser.add_argument("--target", type=Path)
    args = parser.parse_args()
    try:
        report = run(args.roster, args.digest, ledger(), args.execute, args.target)
        print(json.dumps(report))
        sys.exit(int(any(row["status"] in ("missing", "blocked") for row in report["items"])))
    except ERRORS as error:
        sys.exit(f"Review assignment roster: {error}")
