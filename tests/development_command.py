"""Run one synchronous development writer within the checkout's shared disk budget."""
import argparse
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import uuid

from artifact_preflight import unique_fields
from artifact_inventory import inventory, redirected
from artifact_reservations import development, ledger


def command_ledger():
    # Disposable clones under artifacts use the enclosing project's budget.
    cwd = Path.cwd()
    try:
        for parent in cwd.parents:
            if parent.name == "artifacts" and (parent.parent / ".git").exists() and (
                    parent.parent / "tests/artifact_reservations.py").is_file():
                os.chdir(parent.parent)
                break
        return ledger()
    finally:
        os.chdir(cwd)


def outputs(paths):
    existing = []
    for path in paths:
        for parent in (path, *path.parents):
            try:
                if redirected(parent.lstat()):
                    raise ValueError(f"Redirected development output: {parent}")
            except FileNotFoundError:
                continue
        if path.exists():
            existing.append(path)
    return existing


def usage(paths):
    observed = inventory(outputs(paths))
    if observed["skippedLinks"]:
        raise ValueError(f"Redirected development outputs: {observed['skippedLinks']}")
    return {device: totals["uniqueBytes"] for device, totals in observed["volumes"].items()}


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
    parser.add_argument("--release", type=Path, help="One authorized assignment release on shortage")
    parser.add_argument("--digest", help="Reviewed release SHA-256")
    parser.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    if bool(args.release) != bool(args.digest):
        parser.error("Provide --release and --digest together")
    if len(args.command) < 2 or args.command[0] != "--":
        parser.error("Expected -- executable arguments")
    owner = str(uuid.UUID(os.environ["CODEX_THREAD_ID"])) if os.getenv("CODEX_THREAD_ID") else str(uuid.uuid4())
    run = "dev-" + uuid.uuid4().hex
    plan = json.loads(args.plan.read_bytes(), object_pairs_hook=unique_fields)
    path = command_ledger()
    folder = path.parent / "development"
    folder.mkdir(exist_ok=True)
    if redirected(folder.lstat()):
        raise ValueError("Redirected development receipts")
    before = usage(args.remaining)
    receipt = development(path, run, owner, plan, plan_path=args.plan)
    if (args.release and not receipt["estimateFits"]
            and all(row["margin"] >= 0 for row in receipt["destinations"])):
        from artifact_assignment import close

        protected = [args.plan, *args.remaining, *(item["parent"] for item in plan)]
        protected.extend(output["directory"] for item in plan for output in item["outputs"].values()
                         if "directory" in output)
        try:
            close(args.release, args.digest, path, protected)
        except (OSError, ValueError, TypeError, KeyError, sqlite3.Error) as error:
            print(f"Review blocked assignment closeout: {error}", file=sys.stderr)
        before = usage(args.remaining)
        receipt = development(path, run, owner, plan, plan_path=args.plan)
        if not receipt["estimateFits"]:
            parser.exit(1, f"Insufficient development space after reassessment: {json.dumps(receipt)}\n")
    if not receipt["estimateFits"]:
        parser.exit(1, f"Insufficient development space: {json.dumps(receipt)}\n")
    with (folder / f"{run}.jsonl").open("x", encoding="utf-8", buffering=1) as log:
        print(json.dumps(dict(receipt, cwd=str(Path.cwd()), plan=plan)), file=log)
        limits = before.copy()
        for row, item in zip(receipt["destinations"], plan):
            device = row["volume"]
            limits[device] = limits.get(device, 0) + row["budget"] - item["shutdown"]

        def check(*, writing=True):
            space = development(path, run, owner, plan, check=True)
            if not space["estimateFits"]:
                raise ValueError(f"Insufficient development space: {space}")
            try:
                used = usage(args.remaining)
            except FileNotFoundError:
                # Atomic SDK replacements and retiring fixtures can change
                # directory membership during enumeration. Recheck at exit.
                if writing:
                    return
                raise
            if any(size > limits.get(volume, 0) for volume, size in used.items()):
                raise ValueError(f"Development output budget exceeded: {run}")

        cancelled = False
        try:
            code = monitor(args.command[1:], check)
        except LaunchCancelled as error:
            print(error, file=sys.stderr)
            cancelled = True
            code = 1
        try:
            check(writing=False)
        except ValueError as error:
            print(error, file=sys.stderr)
            code = 1
        result = development(path, run, owner, plan, stopped=True, remaining=outputs(args.remaining))
        print(json.dumps(dict(result, exitCode=code, cancelled=cancelled)), file=log)
        return code


if __name__ == "__main__":
    sys.exit(main())
