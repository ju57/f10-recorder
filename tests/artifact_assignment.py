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
from artifact_startup import ledger, startup
from artifact_worktree import retire


GENERATION = r"[a-f0-9]{32}"
BUILD_RECORD = re.compile(
    rf"(?:bin/avalonia|\.tools/(?:nuget-http|obj-(?:Core|Windows|Desktop)))"
    rf"\.(?:(?:{GENERATION})\.(?:inventory\.json|retirement\.log|owner)|owner)"
    rf"|\.tools/(?:build\.lock|restore\.json|home/\.dotnet/\d+\.\d+\.\d+\.dotnetFirstUseSentinel"
    rf"|build-{GENERATION}(?:\.json|/manifest\.json)|build-consumer-{GENERATION}\.json\.released"
    rf"|build-close\.pending\.{GENERATION}\.complete)")


def transfer_metadata(target, release, state, refresh, record):
    """Relocate reviewed compact build records intact after build lock release."""
    store = release.parent / "evidence"
    archive = destination(store, state["issue"], state["execution"]).with_suffix(".metadata")
    sealed = checked_path(release.with_suffix(".metadata.json")).read_bytes()
    if hashlib.sha256(sealed).hexdigest() != state["metadata"]:
        raise ValueError("Review metadata seal again")
    seal = json.loads(sealed, object_pairs_hook=unique_fields)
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

    archive.mkdir()
    record("transfer", archive=str(archive), files=expected)
    if refresh() != state or files(target) != expected:
        raise ValueError("Assignment or metadata changed before transfer")
    relocated = []
    for root in roots:
        checked_path(root).rename(checked_path(archive / root.name))
    for row in expected:
        relocated.append(dict(row, path=str(archive / Path(row["path"]).relative_to(target))))
    if files(archive) != relocated:
        raise ValueError("Reconcile incomplete build metadata transfer")
    record("transferred", archive=str(archive))


def close(release, digest, database, protected=()):
    release = checked_path(release)
    if release.parent != database.parent or release.suffix != ".json":
        raise ValueError("Expected reviewed release JSON directly under primary artifacts")

    def read_state():
        data = checked_path(release).read_bytes()
        if hashlib.sha256(data).hexdigest() != digest:
            raise ValueError("Assignment changed. Review release again")
        return json.loads(data, object_pairs_hook=unique_fields)

    assignment = read_state()

    def refresh():
        state = read_state()
        for row in startup(database)["pending"]:
            if not row["volumes"] and row["journal"] == str(audit):
                continue
            paths = [row[key] for key in ("cwd", "plan", "journal") if row[key]]
            if not row["cwd"] or any(checked_path(p).is_relative_to(target) for p in paths):
                raise ValueError(f"Reconcile unfinished operation {row['run']} owned by {row['owner']}")
        return state

    audit = checked_path(str(release) + ".jsonl")
    if not Path(assignment["target"]).is_absolute():
        raise ValueError("Provide the absolute released checkout path")
    target = checked_path(assignment["target"])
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
            if any(checked_path(p).is_relative_to(target) for p in (__file__, *protected)):
                raise ValueError("Active command depends on released checkout")
            if assignment["outcome"] not in ("completed", "cancelled", "abandoned"):
                raise ValueError("Confirm the terminal assignment outcome")

            def transfer():
                transfer_metadata(target, release, assignment, refresh, record)

            retire(database.parent.parent, target, assignment["branch"], assignment["tip"],
                   assignment["owner"], refresh, database.parent / "evidence", assignment["issue"],
                   assignment["execution"], assignment["sha256"], integration=assignment.get("integration"),
                   transfer=transfer if "metadata" in assignment else None)
        except (OSError, ValueError, TypeError, KeyError, sqlite3.Error) as error:
            finish("blocked", reason=str(error),
                   followUp="Retain results. Reconcile ownership, dependencies and journals before a fresh release.")
            raise
        finish("retired")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--release", required=True, type=Path)
    parser.add_argument("--digest", required=True)
    args = parser.parse_args()
    try:
        close(args.release, args.digest, ledger())
    except (OSError, ValueError, TypeError, KeyError, sqlite3.Error) as error:
        sys.exit(f"Review assignment closeout: {error}")
