"""Run one synchronous development writer within the checkout's shared disk budget."""
import argparse
import json
import os
from pathlib import Path
import re
import sqlite3
import subprocess
import sys
import uuid

from artifact_preflight import unique_fields
from artifact_inventory import inventory, redirected
from artifact_reservations import command_ledger, development


def command_owner():
    session = os.getenv("CODEX_THREAD_ID")
    return str(uuid.UUID(session)) if session else str(uuid.uuid4())


def outputs(paths):
    existing = []
    for path in paths:
        for parent in (path, *path.parents):
            try:
                if redirected(parent.lstat()):
                    raise ValueError(f"Redirected development output: {parent}")
                if parent != path and not parent.is_dir():
                    raise ValueError(f"Expected development directory: {parent}")
            except FileNotFoundError:
                continue
        if path.exists():
            existing.append(path)
    return existing


def usage(paths):
    observed = inventory(outputs(paths))
    if observed["skippedLinks"]:
        raise ValueError(f"Redirected development outputs: {observed['skippedLinks']}")
    return observed["uniqueBytes"]


def owner_moves(owners):
    # build.lock is held by the parent until settlement. Windows rename
    # refuses replacement, preserving prior generation records on collision.
    moves = []
    for location, expected in owners:
        relative = Path(location).relative_to(Path.cwd()).as_posix()
        if (os.name != "nt" or not re.fullmatch(r"bin/avalonia|\.tools/(nuget-http|obj-(Desktop|Windows|Core))",
                                               relative)
                or not re.fullmatch(r"[a-f0-9]{32} [A-F0-9]{64}( [A-F0-9]{64})?", expected)):
            raise ValueError("Invalid build ownership")
        source = Path(location + ".owner")
        outputs([source])
        if source.read_bytes() != expected.encode("ascii"):
            raise ValueError("Build ownership changed during admission")
        target = Path(location + "." + expected[:32] + ".owner")
        if os.path.lexists(target) or (source, target) in moves:
            raise ValueError(f"Build archive collision: {target}")
        moves.append((source, target))
    return moves


class LaunchCancelled(Exception):
    """Command creation failed before a child was available."""


def monitor(command, check):
    try:
        process = subprocess.Popen(command)
    except OSError as error:
        raise LaunchCancelled(str(error)) from error
    while True:
        try:
            return process.wait(timeout=2)
        except subprocess.TimeoutExpired:
            try:
                check()
            except BaseException:
                # Only this writer. Descendant shutdown is uncertain, so retain
                # its reservation and receipt for explicit reconciliation.
                process.terminate()
                process.wait()
                raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--plan", type=Path, required=True)
    parser.add_argument("--remaining", type=Path, action="append", required=True)
    parser.add_argument("--build-owner", nargs=2, action="append", default=[])
    parser.add_argument("--scratch", type=Path, help="Dedicated SDK temporary directory")
    parser.add_argument("--package", type=Path, action="append", help="Locked package version directory")
    parser.add_argument("--release", type=Path, help="One authorized assignment release on shortage")
    parser.add_argument("--digest", help="Reviewed release SHA-256")
    parser.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    if bool(args.release) != bool(args.digest):
        parser.error("Provide --release and --digest together")
    if len(args.command) < 2 or args.command[0] != "--":
        parser.error("Expected -- executable arguments")
    owner = command_owner()
    run = "dev-" + uuid.uuid4().hex
    plan = json.loads(args.plan.read_bytes(), object_pairs_hook=unique_fields)
    groups = [args.remaining]
    if args.scratch:
        groups.append([args.scratch])
    if args.package:
        groups.append(args.package)
    if len(plan) != len(groups):
        parser.error("Provide monitored roots for each planned destination")
    for item, roots in zip(plan, groups):
        parent = Path(item["parent"]).absolute()
        if any(".." in root.parts or not root.absolute().is_relative_to(parent) for root in roots):
            parser.error("Monitored output outside planned destination")
    remaining = [root for group in groups for root in group]
    path = command_ledger()
    folder = path.parent / "development"
    folder.mkdir(exist_ok=True)
    if redirected(folder.lstat()):
        raise ValueError("Redirected development receipts")
    before = list(map(usage, groups))
    receipt = development(path, run, owner, plan, plan_path=args.plan)
    if (args.release and not receipt["estimateFits"]
            and all(row["margin"] >= 0 for row in receipt["destinations"])):
        from artifact_assignment import close

        protected = [args.plan, *remaining, *(item["parent"] for item in plan)]
        protected.extend(output["directory"] for item in plan for output in item["outputs"].values()
                         if "directory" in output)
        try:
            close(args.release, args.digest, path, protected)
        except (OSError, ValueError, TypeError, KeyError, sqlite3.Error) as error:
            print(f"Review blocked assignment closeout: {error}", file=sys.stderr)
        before = list(map(usage, groups))
        receipt = development(path, run, owner, plan, plan_path=args.plan)
        if not receipt["estimateFits"]:
            parser.exit(1, f"Insufficient development space after reassessment: {json.dumps(receipt)}\n")
    if not receipt["estimateFits"]:
        parser.exit(1, f"Insufficient development space: {json.dumps(receipt)}\n")
    with (folder / f"{run}.jsonl").open("x", encoding="utf-8", buffering=1) as log:
        print(json.dumps(dict(receipt, cwd=str(Path.cwd()), plan=plan, roots=groups, beforeBytes=before),
                         default=str), file=log)
        limits = [size + item["budget"] - item["shutdown"] for size, item in zip(before, plan)]
        if args.scratch:
            args.scratch.mkdir(exist_ok=True)
            for name in ("TEMP", "TMP", "TMPDIR"):
                os.environ[name] = str(args.scratch.absolute())

        def check(*, writing=True):
            space = development(path, run, owner, plan, check=True)
            if not space["estimateFits"]:
                raise ValueError(f"Insufficient development space: {space}")
            try:
                used = list(map(usage, groups))
            except FileNotFoundError:
                # Atomic SDK replacements and retiring fixtures can change
                # directory membership during enumeration. Recheck at exit.
                if writing:
                    return
                raise
            if any(size > limit for size, limit in zip(used, limits)):
                raise ValueError(f"Development output budget exceeded: {run}")

        cancelled = False
        archived = []
        try:
            try:
                for source, target in owner_moves(args.build_owner):
                    source.rename(target)
                    archived.append((source, target))
            except (ValueError, OSError) as error:
                raise LaunchCancelled(str(error)) from error
            code = monitor(args.command[1:], check)
        except LaunchCancelled as error:
            for source, target in reversed(archived):
                target.rename(source)
            print(error, file=sys.stderr)
            cancelled = True
            code = 1
        try:
            check(writing=False)
        except ValueError as error:
            print(error, file=sys.stderr)
            code = 1
        sizes = list(map(usage, groups))
        result = development(path, run, owner, plan, stopped=True, remaining=outputs(remaining))
        print(json.dumps(dict(result, exitCode=code, cancelled=cancelled, outputBytes=sizes)), file=log)
        return code


if __name__ == "__main__":
    sys.exit(main())
