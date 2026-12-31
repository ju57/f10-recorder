"""Settle one released assignment under exclusive coordination from another checkout."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import sqlite3
import sys
import time

from artifact_evidence import checked_path, destination, verify
from artifact_inventory import inventory
from artifact_preflight import unique_fields
from artifact_reservations import track_retirement
from artifact_startup import ledger, startup, transaction
from artifact_worktree import retire


GENERATION = r"[a-f0-9]{32}"
BUILD_RECORD = re.compile(
    rf"(?:bin/avalonia|\.tools/(?:nuget-http|obj-(?:Core|Windows|Desktop)))"
    rf"\.(?:(?:{GENERATION})\.(?:inventory\.json|retirement\.log|owner)|owner)"
    rf"|\.tools/(?:build\.lock|restore\.json|home/\.dotnet/\d+\.\d+\.\d+\.dotnetFirstUseSentinel"
    rf"|build-{GENERATION}(?:\.json|/manifest\.json)|build-consumer-{GENERATION}\.json\.released"
    rf"|build-close\.pending\.{GENERATION}\.complete)")


def verify_archive(target, archive, seal):
    current = inventory([archive], hash_files=True)
    for key in ("directories", "files"):
        expected = [dict(row, path=str(archive / Path(row["path"]).relative_to(target)))
                    for row in seal[key]]
        actual = [row for row in current[key] if row["path"] != str(archive)]
        if actual != expected:
            raise ValueError("Reconcile incomplete build metadata transfer")


def transfer_metadata(target, release, state, refresh, record, *, assess=False):
    """Relocate reviewed compact build records intact after build lock release."""
    store = release.parent / "evidence"
    archive = destination(store, state["issue"], state["execution"]).with_suffix(".metadata")
    seal = reviewed_json(release.with_suffix(".metadata.json"), state["metadata"])
    expected = seal["files"]
    roots = [target / ".tools"]
    if os.path.lexists(target / "bin"):
        roots.append(target / "bin")

    def files(base):
        current = inventory([base / root.name for root in roots], hash_files=True)
        directories = [dict(row, path=str(base / Path(row["path"]).relative_to(target)))
                       for row in seal["directories"]]
        if current["directories"] != directories:
            raise ValueError("Build metadata changed: directory membership")
        return current["files"]

    if files(target) != expected:
        raise ValueError("Build metadata changed")
    complete = False
    inventories = {row["path"]: row["sha256"] for row in expected if row["path"].endswith(".inventory.json")}
    owners = {}
    logs = set()
    for row in expected:
        path = Path(row["path"])
        if (row["links"] != 1 or row["bytes"] > 8_000_000
                or not BUILD_RECORD.fullmatch(path.relative_to(target).as_posix())):
            raise ValueError(f"Unverified build record: {path}")
        data = path.read_text(encoding="utf-8-sig")
        if "\0" in data or (path.suffix in (".lock", ".dotnetFirstUseSentinel") and data):
            raise ValueError(f"Unexpected build record content: {path}")
        if path.suffix == ".owner":
            generation, digest, build = data.split()
            if not re.fullmatch(GENERATION, generation) or not re.fullmatch("[A-F0-9]{64}", build):
                raise ValueError(f"Unverified build identity: {path}")
            prefix = path.stem.split(".")[0]
            if path.stem == prefix:
                logs.add(path.with_name(f"{prefix}.{generation}.retirement.log"))
            elif path.stem != f"{prefix}.{generation}":
                raise ValueError(f"Unexpected build generation: {path}")
            owners[str(path.with_name(f"{prefix}.{generation}.inventory.json"))] = digest.lower()
        if path.suffix == ".log" and not re.search(r"Complete\. Free \d+\s*\Z", data):
            raise ValueError(f"Incomplete retirement: {path}")
        if path.name == "manifest.json":
            receipt = verify(store, state["issue"], path.parent.name, sources=[path.parent])
            if not receipt["retirementReady"]:
                raise ValueError(f"Unsettled build evidence: {path}")
        if path.suffix == ".complete":
            request = json.loads(data, object_pairs_hook=unique_fields)
            if request["Issue"] != state["issue"] or Path(request["Store"]) != store:
                raise ValueError("Check build closeout issue and evidence store")
            complete = True
    if owners != inventories or not logs.issubset({Path(row["path"]) for row in expected}):
        raise ValueError("Reconcile generation inventories and completed retirement logs")
    if not complete or not (target / ".tools/build.lock").is_file():
        raise ValueError("Expected completed build closeout and idle lock")

    if assess:
        if os.path.lexists(archive):
            raise ValueError("Reconcile existing metadata archive")
        return roots
    archive.mkdir()
    record("transfer", archive=str(archive), files=expected)
    if refresh() != state or files(target) != expected:
        raise ValueError("Assignment or metadata changed before transfer")
    for root in roots:
        checked_path(root).rename(checked_path(archive / root.name))
    verify_archive(target, archive, seal)
    record("transferred", archive=str(archive))


def reconcile(release, digest, database, reviewed):
    """Close the reviewed startup entry only. Never replay a transfer or removal."""
    release = checked_path(release)
    if release.parent != database.parent or release.suffix != ".json":
        raise ValueError("Expected reviewed release JSON under primary artifacts")
    audit = checked_path(str(release) + ".jsonl")
    owner = os.environ.get("CODEX_THREAD_ID")
    with transaction(database, write=True) as db, audit.open("r+b") as stream:
        data = release.read_bytes()
        state = json.loads(data, object_pairs_hook=unique_fields)
        if not owner or owner != state["owner"] or hashlib.sha256(data).hexdigest() != digest:
            raise ValueError("Expected the original assignment owner and reviewed release")
        target = checked_path(state["target"])
        current = stream.read()
        info = os.fstat(stream.fileno())
        if (info.st_nlink != 1 or not os.path.samestat(info, audit.lstat())
                or hashlib.sha256(current).hexdigest() != reviewed):
            raise ValueError("Review the current assignment journal")
        if current:
            first = json.loads(current.splitlines()[0], object_pairs_hook=unique_fields)
            if first["stage"] != "pending" or first["digest"] != digest or first["assignment"] != state:
                raise ValueError("Release differs from the original pending assignment")
        if not db.execute("DELETE FROM retirements WHERE journal=? AND cwd=? AND owner=?",
                          (str(audit), str(target), owner)).rowcount:
            raise ValueError("No matching interrupted assignment")
        row = dict(stage="reconciled", timestamp=time.time(), assignment=state, digest=digest,
                   reviewed=reviewed, followUp="Require a new authorized release before any removal.")
        if current and not current.endswith(b"\n"):
            stream.write(b"\n")
        stream.write(json.dumps(row).encode() + b"\n")
        stream.flush()
        os.fsync(stream.fileno())


def reviewed_json(path, digest):
    data = checked_path(path).read_bytes()
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError("Assignment changed. Review release again")
    state = json.loads(data, object_pairs_hook=unique_fields)
    if not isinstance(state, dict):
        raise ValueError("Expected reviewed JSON object")
    return state


def close(release, digest, database, protected=(), *, assess=False, guard=None):
    release = checked_path(release)
    if release.parent != database.parent or release.suffix != ".json":
        raise ValueError("Expected reviewed release JSON directly under primary artifacts")

    def read_state():
        if guard:
            guard()
        return reviewed_json(release, digest)

    assignment = read_state()

    def refresh():
        state = read_state()
        for row in startup(database)["pending"]:
            if not assess and not row["volumes"] and row["journal"] == str(audit):
                continue
            paths = [row[key] for key in ("cwd", "plan", "journal") if row[key]]
            if not row["cwd"] or any(checked_path(p).is_relative_to(target) for p in paths):
                raise ValueError(f"Reconcile unfinished operation {row['run']} owned by {row['owner']}")
        return state

    audit = checked_path(str(release) + ".jsonl")
    if not Path(assignment["target"]).is_absolute():
        raise ValueError("Provide the absolute released checkout path")
    target = checked_path(assignment["target"])

    def settle(record):
        if any(checked_path(p).is_relative_to(target) for p in (__file__, *protected)):
            raise ValueError("Active command depends on released checkout")
        if assignment["outcome"] not in ("completed", "cancelled", "abandoned"):
            raise ValueError("Confirm the terminal assignment outcome")

        def transfer():
            return transfer_metadata(target, release, assignment, refresh, record, assess=assess)

        retire(database.parent.parent, target, assignment["branch"], assignment["tip"],
               assignment["owner"], refresh, database.parent / "evidence", assignment["issue"],
               assignment["execution"], assignment["sha256"], integration=assignment.get("integration"),
               reviewed_head=assignment.get("reviewedHead"), assess=assess,
               transfer=transfer if "metadata" in assignment else None)

    if assess:
        if os.path.lexists(audit):
            raise ValueError(f"Reconcile existing assignment journal: {audit}")
        return settle(None)

    with audit.open("x", encoding="utf-8") as stream:
        def record(stage, **details):
            row = dict(stage=stage, timestamp=time.time(), digest=digest, assignment=assignment, **details)
            print(json.dumps(row), file=stream)
            stream.flush()
            os.fsync(stream.fileno())

        def finish(stage, **details):
            record(stage, **details)
            track_retirement(database, audit, target, assignment["owner"], settled=True)

        track_retirement(database, audit, target, assignment["owner"])
        record("pending")
        try:
            settle(record)
        except (OSError, ValueError, TypeError, KeyError, sqlite3.Error) as error:
            finish("blocked", reason=str(error),
                   followUp="Retain results. Reconcile ownership, dependencies and journals before a fresh release.")
            raise
        finish("retired")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--release", required=True, type=Path)
    parser.add_argument("--digest", required=True)
    parser.add_argument("--reconcile", help="Reviewed assignment journal SHA-256")
    parser.add_argument("--stopped", action="store_true", help="Confirm previous retirements have stopped")
    args = parser.parse_args()
    if (args.reconcile is not None) != args.stopped:
        parser.error("Provide --reconcile and --stopped together")
    try:
        if args.stopped:
            reconcile(args.release, args.digest, ledger(), args.reconcile)
        else:
            close(args.release, args.digest, ledger())
    except (OSError, ValueError, TypeError, KeyError, sqlite3.Error) as error:
        sys.exit(f"Review assignment closeout: {error}")
