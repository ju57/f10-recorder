"""Coordinate development disk budgets across F10 worktrees. Never starts or deletes a trial."""
import argparse
from contextlib import closing, contextmanager
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import stat
import subprocess
import sys
import uuid

from artifact_inventory import inventory, redirected
from artifact_preflight import capacity, check_capacity, measure, unique_fields


APPLICATION_ID = 0x46313041  # F10A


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


def initialize(path):
    path.touch(exist_ok=False)
    with closing(sqlite3.connect(path.as_uri() + "?mode=rw", uri=True)) as db, db:
        db.execute("BEGIN IMMEDIATE")
        db.execute(f"PRAGMA application_id = {APPLICATION_ID}")
        db.execute("""CREATE TABLE allocations (
            run TEXT, owner TEXT, volume TEXT, budget INTEGER, reserve INTEGER,
            released TEXT, PRIMARY KEY (run, volume))""")


@contextmanager
def transaction(path, *, write=False):
    mode = "rw" if write else "ro"
    with closing(sqlite3.connect(path.as_uri() + "?mode=" + mode, uri=True)) as db, db:
        db.execute("BEGIN IMMEDIATE" if write else "BEGIN")
        if db.execute("PRAGMA application_id").fetchone()[0] != APPLICATION_ID:
            raise ValueError("Invalid reservation ledger. Reconcile existing commitments before recovery")
        yield db


def active(path):
    with transaction(path) as db:
        db.row_factory = sqlite3.Row
        return [dict(row) for row in db.execute(
            "SELECT run, owner, volume, budget, reserve FROM allocations WHERE released IS NULL ORDER BY run, volume")]


def reserve(path, run, owner, plan, probe=capacity):
    # Finish any directory walks before serializing the capacity probe and admission.
    measurements = measure(plan)
    return admit(path, run, owner, measurements, probe)


def commitments(db, exclude=None):
    return {
        volume: dict(committed=budget, reserve=floor)
        for volume, budget, floor in db.execute("""
            SELECT volume, SUM(budget), MAX(reserve) FROM allocations
            WHERE released IS NULL AND (? IS NULL OR run IS NOT ?) GROUP BY volume""", (exclude, exclude))
    }


def development(path, run, owner, plan, probe=capacity, system=None, *,
                check=False, remaining=None, stopped=False):
    rows = measure(plan)
    substantial = sum(row["budget"] for row in rows) >= 500_000_000
    if remaining is not None:
        if not stopped:
            raise ValueError("Confirm cancellation or shutdown before reconciliation")
        leftovers = inventory(remaining)
        if leftovers["skippedLinks"]:
            raise ValueError("Cannot reconcile redirected outputs")
        if not substantial:
            with transaction(path) as db:
                if db.execute("SELECT 1 FROM allocations WHERE run = ?", (run,)).fetchone():
                    raise ValueError("Unexpected reservation for lightweight operation")
            return dict(run=run, owner=owner, remaining=leftovers, released=False)
    if not substantial:
        return admit(path, run, owner, rows, probe, register=False)

    if system is None:
        system, _ = probe(os.environ.get("SystemRoot") if os.name == "nt" else "/")
    for row in rows:
        device, _ = probe(row["parent"])
        floor = 20_000_000_000 if device == system else 10_000_000_000
        row["reserve"] = max(row["reserve"], floor)
        row["volume"] = device

    signature = hashlib.sha256(json.dumps([str(Path.cwd()), plan, rows], sort_keys=True).encode()).hexdigest()
    if remaining is not None:
        with transaction(path, write=True) as db:
            verify_run(db, run, owner, signature, rows)
            release_owner(db, run, owner)
        return dict(run=run, owner=owner, remaining=leftovers, released=True)
    if not check:
        return admit(path, run, owner, rows, probe, signature=signature)

    # Real free space already reflects our writes. Preserve other owners' full
    # commitments plus our own shutdown margin on every destination.
    with transaction(path) as db:
        verify_run(db, run, owner, signature, rows)
        for row, item in zip(rows, plan):
            row.update(budget=item["shutdown"], required=item["shutdown"], margin=0, outputs={})
        report = capacity_report(rows, probe, commitments(db, run))
        return dict(report, run=run, owner=owner, reserved=True)


def verify_run(db, run, owner, signature, rows):
    stored = db.execute("""SELECT volume, budget, reserve FROM allocations JOIN development USING (run)
                           WHERE run=? AND owner=? AND signature=? AND released IS NULL""",
                        (run, owner, signature)).fetchall()
    expected = {}
    for row in rows:
        budget, floor = expected.get(row["volume"], (0, 0))
        expected[row["volume"]] = budget + row["budget"], max(floor, row["reserve"])
    if sorted(stored) != sorted((volume, *value) for volume, value in expected.items()):
        raise ValueError("No matching active development reservation for this session and plan")


def capacity_report(measurements, probe, outstanding):
    report = check_capacity(measurements, probe, outstanding)
    for row, observed in zip(measurements, report["destinations"]):
        if row.get("volume", observed["volume"]) != observed["volume"]:
            raise ValueError("Destination volume changed during admission")
    return report


def admit(path, run, owner, measurements, probe, *, register=True, signature=None):
    with transaction(path, write=register) as db:
        if db.execute("SELECT 1 FROM allocations WHERE run = ?", (run,)).fetchone():
            raise ValueError("Run ID already used. Reconcile status before a new attempt")
        report = capacity_report(measurements, probe, commitments(db))
        if register and report["estimateFits"]:
            if signature:
                db.execute("CREATE TABLE IF NOT EXISTS development (run TEXT PRIMARY KEY, signature TEXT)")
                db.execute("INSERT INTO development VALUES (?, ?)", (run, signature))
            for device, totals in report["volumes"].items():
                db.execute("INSERT INTO allocations (run, owner, volume, budget, reserve) VALUES (?, ?, ?, ?, ?)",
                           (run, owner, device, totals["committed"], totals["reserve"]))
        return dict(report, run=run, owner=owner, reserved=register and report["estimateFits"])


def release(path, run, owner):
    with transaction(path, write=True) as db:
        if (db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='development'").fetchone()
                and db.execute("SELECT 1 FROM development WHERE run=?", (run,)).fetchone()):
            raise ValueError("Reconcile development outputs with finish before releasing")
        release_owner(db, run, owner)
    return dict(run=run, owner=owner, released=True)


def release_owner(db, run, owner):
    result = db.execute("""UPDATE allocations SET released = CURRENT_TIMESTAMP
                           WHERE run = ? AND owner = ? AND released IS NULL""", (run, owner))
    if not result.rowcount:
        raise ValueError("No matching active reservation for this session and run")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    commands.add_parser("init", help="First use only, after verifying no outstanding commitments")
    commands.add_parser("status")
    for action in ("reserve", "development", "check", "finish"):
        add = commands.add_parser(action)
        add.add_argument("run")
        add.add_argument("plan", type=Path)
        if action == "finish":
            add.add_argument("--stopped", action="store_true", required=True)
            outputs = add.add_mutually_exclusive_group(required=True)
            outputs.add_argument("--remaining", nargs="+", type=Path, help="Quiescent output directories")
            outputs.add_argument("--empty", action="store_true", help="Confirm no files remain")
    done = commands.add_parser("release")
    done.add_argument("run")
    done.add_argument("--stopped", action="store_true", required=True,
                      help="Confirm all writers have stopped or the run never started")
    args = parser.parse_args()
    try:
        path = ledger()
        if args.action == "status":
            print(json.dumps(dict(active=active(path)), indent=2))
            return 0
        if args.action == "init":
            initialize(path)
            print(json.dumps(dict(initialized=True)))
            return 0
        try:
            owner = str(uuid.UUID(os.environ.get("CODEX_THREAD_ID", "")))
        except ValueError as error:
            raise ValueError("Missing or invalid CODEX_THREAD_ID. Run from the assigned Codex session "
                             "and resume the original session for release") from error
        if not args.run.strip():
            raise ValueError("Missing run ID")
        if args.action == "release":
            result = release(path, args.run, owner)
        else:
            plan = json.loads(args.plan.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_fields)
            if args.action == "reserve":
                result = reserve(path, args.run, owner, plan)
            elif args.action == "finish":
                result = development(path, args.run, owner, plan, stopped=args.stopped, remaining=args.remaining or [])
            else:
                result = development(path, args.run, owner, plan, check=args.action == "check")
    except (OSError, ValueError, OverflowError, sqlite3.Error, subprocess.CalledProcessError) as error:
        parser.exit(2, f"Cannot confirm reservation state: {error}\n")
    print(json.dumps(result, indent=2))
    return 0 if result.get("estimateFits", True) else 1


if __name__ == "__main__":
    sys.exit(main())
