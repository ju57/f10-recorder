"""Coordinate development disk budgets across F10 worktrees. Never starts or deletes a trial."""
import argparse
from contextlib import closing
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import stat
import subprocess
import sys
import uuid

from artifact_inventory import inventory, redirected, stable_hash
from artifact_startup import APPLICATION_ID, ledger, startup, transaction
from artifact_preflight import capacity, check_capacity, measure, unique_fields


def command_ledger():
    # Disposable clones under artifacts use the enclosing project's budget.
    for parent in Path.cwd().parents:
        if (parent / ".git").exists():
            break
        if parent.name == "artifacts" and (parent.parent / ".git").exists() and (
                parent.parent / "tests/artifact_reservations.py").is_file():
            common = subprocess.check_output(
                ["git", "rev-parse", "--path-format=absolute", "--git-common-dir"],
                cwd=parent.parent, text=True)
            return ledger(Path(common.strip()))
    return ledger()


def initialize(path):
    path.touch(exist_ok=False)
    with closing(sqlite3.connect(path.as_uri() + "?mode=rw", uri=True)) as db, db:
        db.execute("BEGIN IMMEDIATE")
        db.execute(f"PRAGMA application_id = {APPLICATION_ID}")
        db.execute("""CREATE TABLE allocations (
            run TEXT, owner TEXT, volume TEXT, budget INTEGER, reserve INTEGER,
            released TEXT, PRIMARY KEY (run, volume))""")


def active(path):
    with transaction(path) as db:
        db.row_factory = sqlite3.Row
        return [dict(row) for row in db.execute(
            "SELECT run, owner, volume, budget, reserve FROM allocations WHERE released IS NULL ORDER BY run, volume")]


def track_retirement(path, journal, cwd, owner, *, settled=False, build=False):
    with transaction(path, write=True) as db:
        db.execute("""CREATE TABLE IF NOT EXISTS retirements (
                      run TEXT PRIMARY KEY, owner TEXT, cwd TEXT, journal TEXT UNIQUE)""")
        if settled:
            if build:
                row = db.execute("SELECT run FROM retirements WHERE journal=? AND cwd=?",
                                 (str(journal), str(cwd))).fetchone()
                if (not row or os.path.lexists(journal) or os.path.lexists(str(journal) + ".journal")
                        or not Path(f"{journal}.{row[0].removeprefix('retire-')}.complete").is_file()):
                    raise ValueError("Missing matching completed closeout or journal still pending")
            if not db.execute("DELETE FROM retirements WHERE journal=? AND cwd=?",
                              (str(journal), str(cwd))).rowcount:
                raise ValueError("No matching retirement to settle")
        else:
            token = uuid.uuid4().hex
            db.execute("INSERT INTO retirements VALUES (?, ?, ?, ?)",
                       ("retire-" + token, owner, str(cwd), str(journal)))
            return token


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
                check=False, remaining=None, stopped=False, plan_path=None,
                journal=None, review=False, reviewed_journal=None):
    rows = measure(plan)
    substantial = sum(row["budget"] for row in rows) >= 500_000_000
    if (review or reviewed_journal is not None) and (remaining is None or not substantial):
        raise ValueError("Review requires a substantial operation and explicit remaining outputs")
    if journal is not None and (remaining is not None or check or not substantial):
        raise ValueError("Register a retirement journal at substantial admission")
    if remaining is not None:
        if not stopped:
            raise ValueError("Confirm cancellation or shutdown before reconciliation")
        if not substantial:
            leftovers = remaining_inventory(remaining)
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
        with transaction(path) as db:
            verify_run(db, run, owner, signature, rows)
            registered = registered_journal(db, run)
        receipt = dict(run=run, owner=owner, released=False,
                       remaining=remaining_inventory(remaining, hash_files=bool(registered)))
        if registered:
            receipt["journal"] = journal_identity(Path(registered))
            receipt["reviewDigest"] = hashlib.sha256(json.dumps(receipt, sort_keys=True).encode()).hexdigest()
        if review:
            return receipt
        if reviewed_journal != receipt.get("reviewDigest"):
            raise ValueError("Review the current journal and remaining outputs before finish")
        with transaction(path, write=True) as db:
            verify_run(db, run, owner, signature, rows)
            if registered != registered_journal(db, run):
                raise ValueError("Retirement journal registration changed")
            release_owner(db, run, owner)
        return dict(receipt, released=True)
    if not check:
        return admit(path, run, owner, rows, probe, signature=signature, plan_path=plan_path, journal=journal)

    # Real free space already reflects our writes. Preserve other owners' full
    # commitments plus our own shutdown margin on every destination.
    with transaction(path) as db:
        verify_run(db, run, owner, signature, rows)
        for row, item in zip(rows, plan):
            row.update(budget=item["shutdown"], required=item["shutdown"], margin=0, outputs={})
        report = capacity_report(rows, probe, commitments(db, run))
        return dict(report, run=run, owner=owner, reserved=True)


def remaining_inventory(remaining, *, hash_files=False):
    leftovers = inventory(remaining, hash_files=hash_files)
    if leftovers["skippedLinks"]:
        raise ValueError("Cannot reconcile redirected outputs")
    return leftovers


def registered_journal(db, run):
    if db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='operation_context'").fetchone():
        row = db.execute("SELECT journal FROM operation_context WHERE run=?", (run,)).fetchone()
        if row:
            return row[0]
    return None


def journal_identity(path):
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or not info.st_size
            or ".." in path.parts or any(redirected(p.lstat()) for p in (path, *path.parents))):
        raise ValueError("Expected a direct, nonempty retirement journal")
    return dict(path=str(path), volume=str(info.st_dev), fileId=str(info.st_ino),
                bytes=info.st_size, sha256=stable_hash(path, info))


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


def admit(path, run, owner, measurements, probe, *, register=True, signature=None, plan_path=None, journal=None):
    with transaction(path, write=register) as db:
        if db.execute("SELECT 1 FROM allocations WHERE run = ?", (run,)).fetchone():
            raise ValueError("Run ID already used. Reconcile status before a new attempt")
        report = capacity_report(measurements, probe, commitments(db))
        if register and report["estimateFits"]:
            if signature:
                db.execute("CREATE TABLE IF NOT EXISTS development (run TEXT PRIMARY KEY, signature TEXT)")
                db.execute("INSERT INTO development VALUES (?, ?)", (run, signature))
                db.execute("""CREATE INDEX IF NOT EXISTS pending_allocations
                              ON allocations(run, volume) WHERE released IS NULL""")
                db.execute("""CREATE TABLE IF NOT EXISTS operation_context (
                              run TEXT PRIMARY KEY, cwd TEXT, plan TEXT, journal TEXT)""")
                db.execute("INSERT INTO operation_context VALUES (?, ?, ?, ?)",
                           (run, str(Path.cwd()), str(Path(plan_path).absolute()) if plan_path else None,
                            str(Path(journal).absolute()) if journal is not None else None))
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
    commands.add_parser("startup")
    commands.add_parser("build-close")
    commands.add_parser("build-settled")
    for action in ("reserve", "development", "check", "review", "finish"):
        add = commands.add_parser(action)
        add.add_argument("run")
        add.add_argument("plan", type=Path)
        if action == "development":
            add.add_argument("--journal", type=Path)
        if action == "finish":
            add.add_argument("--reviewed-journal", help="Confirmed reviewDigest of journal and surviving files")
        if action in ("review", "finish"):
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
        if args.action in ("build-close", "build-settled"):
            pending = Path.cwd() / ".tools/build-close.pending"
            token = track_retirement(command_ledger(), pending, Path.cwd(), os.getenv("CODEX_THREAD_ID") or "local",
                                     build=True, settled=args.action == "build-settled")
            if token:
                print(token)
            return 0
        path = ledger()
        if args.action == "startup":
            print(json.dumps(startup(path)))
            return 0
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
            elif args.action in ("review", "finish"):
                result = development(path, args.run, owner, plan, stopped=args.stopped, remaining=args.remaining or [],
                                     review=args.action == "review", reviewed_journal=getattr(args, "reviewed_journal", None))
            else:
                result = development(path, args.run, owner, plan, check=args.action == "check",
                                     plan_path=args.plan, journal=getattr(args, "journal", None))
    except (OSError, ValueError, OverflowError, sqlite3.Error, subprocess.CalledProcessError) as error:
        parser.exit(2, f"Cannot confirm reservation state: {error}\n")
    print(json.dumps(result, indent=2))
    return 0 if result.get("estimateFits", True) else 1


if __name__ == "__main__":
    sys.exit(main())
