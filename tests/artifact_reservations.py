"""Coordinate development disk budgets across F10 worktrees. Never starts or deletes a trial."""
import argparse
from contextlib import closing
import json
import os
from pathlib import Path
import sqlite3
import stat
import subprocess
import sys
import uuid

from artifact_inventory import redirected
from artifact_preflight import capacity, estimate, unique_fields


def ledger():
    common = Path(subprocess.check_output(
        ["git", "rev-parse", "--path-format=absolute", "--git-common-dir"], text=True).strip())
    if common.name != ".git" or not common.is_dir():
        raise ValueError("Expected the shared Git directory of a non-bare checkout")
    root = common.parent / "artifacts"
    if not root.is_dir() or any(redirected(p.lstat()) for p in (root, *root.parents)):
        raise ValueError("Expected an existing, direct artifacts directory in the primary checkout")
    path = root / "f10-reservations.sqlite3"
    for suffix in ("", "-journal", "-wal", "-shm"):
        candidate = path.with_name(path.name + suffix)
        try:
            info = candidate.lstat()
        except FileNotFoundError:
            continue
        if redirected(info) or not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise ValueError("Unsafe reservation ledger path")
    return path


def active(path):
    with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as db:
        db.row_factory = sqlite3.Row
        return [dict(row) for row in db.execute(
            "SELECT run, owner, volume, budget, reserve FROM allocations WHERE released IS NULL ORDER BY run, volume")]


def reserve(path, run, owner, plan, probe=capacity):
    with closing(sqlite3.connect(path)) as db, db:
        # Serialize the capacity check and admission, including the first reservation.
        db.execute("BEGIN IMMEDIATE")
        db.execute("""CREATE TABLE IF NOT EXISTS allocations (
            run TEXT, owner TEXT, volume TEXT, budget INTEGER, reserve INTEGER,
            released TEXT, PRIMARY KEY (run, volume))""")
        if db.execute("SELECT 1 FROM allocations WHERE run = ?", (run,)).fetchone():
            raise ValueError("Run ID already used. Reconcile status before a new attempt")
        outstanding = {
            volume: dict(committed=budget, reserve=floor)
            for volume, budget, floor in db.execute(
                "SELECT volume, SUM(budget), MAX(reserve) FROM allocations WHERE released IS NULL GROUP BY volume")
        }
        report = estimate(plan, probe, outstanding=outstanding)
        if report["estimateFits"]:
            for device, totals in report["volumes"].items():
                db.execute("INSERT INTO allocations (run, owner, volume, budget, reserve) VALUES (?, ?, ?, ?, ?)",
                           (run, owner, device, totals["committed"], totals["reserve"]))
        return dict(report, run=run, owner=owner, reserved=report["estimateFits"])


def release(path, run, owner):
    with closing(sqlite3.connect(path.as_uri() + "?mode=rw", uri=True)) as db, db:
        result = db.execute("""UPDATE allocations SET released = CURRENT_TIMESTAMP
                               WHERE run = ? AND owner = ? AND released IS NULL""", (run, owner))
        if not result.rowcount:
            raise ValueError("No matching active reservation for this session and run")
    return dict(run=run, owner=owner, released=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    commands.add_parser("status")
    add = commands.add_parser("reserve")
    add.add_argument("run")
    add.add_argument("plan", type=Path)
    done = commands.add_parser("release")
    done.add_argument("run")
    done.add_argument("--stopped", action="store_true", required=True,
                      help="Confirm all writers have stopped or the run never started")
    args = parser.parse_args()
    try:
        path = ledger()
        if args.action == "status":
            initialized = path.is_file()
            print(json.dumps(dict(initialized=initialized, active=active(path) if initialized else []), indent=2))
            return 0
        owner = str(uuid.UUID(os.environ.get("CODEX_THREAD_ID", "")))
        if not args.run.strip():
            raise ValueError("Missing run ID")
        if args.action == "reserve":
            plan = json.loads(args.plan.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_fields)
            result = reserve(path, args.run, owner, plan)
        else:
            result = release(path, args.run, owner)
    except (OSError, ValueError, OverflowError, sqlite3.Error, subprocess.CalledProcessError) as error:
        parser.exit(2, f"Cannot confirm reservation state: {error}\n")
    print(json.dumps(result, indent=2))
    return 0 if result.get("reserved", True) else 1


if __name__ == "__main__":
    sys.exit(main())
