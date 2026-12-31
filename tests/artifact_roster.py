"""Assess a reviewed assignment roster. Retire only on explicit execution."""
import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import sys

from artifact_assignment import close, reviewed_json, verify_archive
from artifact_evidence import checked_path, destination, verify
from artifact_preflight import unique_fields
from artifact_startup import ledger, startup
from artifact_worktree import check_placement, git, registrations, verify_integration


def absolute(value):
    if not isinstance(value, str) or not Path(value).is_absolute() or ".." in Path(value).parts:
        raise ValueError("Provide an absolute checkout or release path")
    return Path(value)


def preflight(repo, value):
    path = checked_path(absolute(value))
    rows = list(registrations(repo))
    primary = checked_path(rows[0]["worktree"])
    if (path.parent.parent != primary.parent or path.parent == primary
            or not path.parent.is_dir() or os.path.lexists(path)
            or any(Path(row["worktree"]) == path for row in rows)):
        raise ValueError("Choose an unused path under an existing sibling directory")
    check_placement(rows, path)


def index(entries, fields):
    if not isinstance(entries, list):
        raise ValueError("Expected a list of roster items")
    result = {}
    for entry in entries:
        if not isinstance(entry, dict) or set(entry) != fields:
            raise ValueError(f"Expected roster fields {sorted(fields)}")
        path = absolute(entry["target"])
        if any(not isinstance(value, str) or not value.strip()
               for key, value in entry.items() if key != "integration"):
            raise ValueError(f"Expected nonempty roster fields for {path}")
        landing = entry.get("integration")
        if landing is not None and (not isinstance(landing, list) or len(landing) != 2):
            raise ValueError("Expected null or a before/after landing pair")
        if path in result:
            raise ValueError(f"Duplicate roster target {path}")
        result[path] = entry
    return result


def journal(path):
    if checked_path(path).lstat().st_nlink != 1:
        raise ValueError(f"Reconcile shared retirement journal: {path}")
    lines = path.read_bytes().splitlines(keepends=True)
    rows = [json.loads(line, object_pairs_hook=unique_fields) for line in lines]
    if rows and rows[-1]["stage"] == "reconciled":
        if hashlib.sha256(b"".join(lines[:-1])).hexdigest() != rows[-1]["reviewed"]:
            raise ValueError("Reconcile modified journal after owner review")
    return rows


def confirm_retired(database, release, digest, state, target):
    repo = database.parent.parent
    ref = "refs/heads/" + state["branch"]
    audit = checked_path(str(release) + ".jsonl")
    rows = journal(audit)
    stages = [row["stage"] for row in rows]
    prefix = ["pending", "transfer", "transferred"] if "metadata" in state else ["pending"]
    if (stages not in (prefix + ["retired"], prefix + ["reconciled"], prefix + ["retired", "reconciled"])
            or any(row["assignment"] != state or row["digest"] != digest for row in rows)
            or any(row["journal"] == str(audit) for row in startup(database)["pending"])):
        raise ValueError("Reconcile interrupted assignment journal")
    if "metadata" in state:
        archive = destination(database.parent / "evidence", state["issue"], state["execution"]).with_suffix(".metadata")
        seal = reviewed_json(release.with_suffix(".metadata.json"), state["metadata"])
        if rows[1]["files"] != seal["files"] or any(row["archive"] != str(archive) for row in rows[1:3]):
            raise ValueError("Reconcile assignment transfer journal with sealed metadata")
        verify_archive(target, archive, seal)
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


def read_release(database, entry):
    release = checked_path(absolute(entry["release"]))
    digest = entry["digest"]
    if release.parent != database.parent or release.suffix != ".json":
        raise ValueError("Keep the release JSON directly under primary artifacts")
    return release, reviewed_json(release, digest)


def process(database, expected, entry, execute, guard):
    target = checked_path(expected["target"])
    release, state = read_release(database, entry)
    digest = entry["digest"]
    if any(state.get(key) != value for key, value in expected.items()):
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
    expected = index(plan["expected"], {"owner", "branch", "tip", "target", "reviewedHead", "integration"})
    releases = index(plan["releases"], {"target", "release", "digest"})
    if set(plan) != {"expected", "releases"} or not expected or releases.keys() - expected.keys():
        raise ValueError("Require a nonempty roster and only expected release targets")
    if target is not None and (not execute or target not in expected):
        raise ValueError("Use --target with --execute and one exact expected path")
    branches = Counter(item["branch"] for item in expected.values())
    evidence = {}
    errors = {}
    for path, entry in releases.items():
        try:
            _, state = read_release(database, entry)
            evidence[path] = destination(database.parent / "evidence", state["issue"], state["execution"])
        except ERRORS as error:
            errors[path] = str(error)
    uses = Counter(evidence.values())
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
            if path in errors:
                raise ValueError(errors[path])
            if uses[evidence[path]] != 1:
                raise ValueError("Shared release evidence. Retain a unique execution per assignment")
            row["status"] = process(database, identity, releases[path], execute and target in (None, path), guard)
        except ERRORS as error:
            row.update(status="blocked", reason=str(error),
                       followUp="Resolve the reported blocker with the owner. Review journals before retry.")
    return dict(items=items, complete=all(row["status"] == "retired" for row in items))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group(required=True)
    modes.add_argument("--preflight")
    modes.add_argument("--roster", type=Path)
    parser.add_argument("--digest")
    parser.add_argument("--execute", action="store_true")
    parser.add_argument("--target", type=Path)
    args = parser.parse_args()
    try:
        if args.preflight is not None:
            if args.execute or args.target or args.digest is not None:
                parser.error("Use --preflight alone before creating a checkout")
            preflight(ledger().parent.parent, args.preflight)
            sys.exit(0)
        if not args.digest:
            parser.error("Provide the roster digest")
        report = run(args.roster, args.digest, ledger(), args.execute, args.target)
        print(json.dumps(report))
        sys.exit(int(any(row["status"] in ("missing", "blocked") for row in report["items"])))
    except ERRORS as error:
        sys.exit(f"Review assignment roster: {error}")
