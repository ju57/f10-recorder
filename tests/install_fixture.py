"""Run a private Windows installation or publication check under shared admission."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import uuid

from artifact_evidence import capture, checked_path, verify
from artifact_inventory import inventory
from artifact_reservations import development
from development_command import command_ledger, monitor


MIB = 1024 ** 2
ISSUE = 287
RUNNER = Path(__file__).with_name("install-fixture.ps1")


def write(path, data):
    with path.open("x", encoding="utf-8") as file:
        json.dump(data, file)


def destination(parent, name, size):
    return dict(parent=str(parent), budget=size + 64 * MIB, reserve=3 * 1024 * MIB,
                shutdown=64 * MIB, outputs={name: dict(bytes=size)})


def retire(generation, expected, log):
    fixture = Path.cwd() / "artifacts" / ("fixture-" + generation)
    retirement = fixture.with_suffix(".retirement.log")
    if retirement.exists() or not re.fullmatch("[A-F0-9]{64}", expected):
        raise ValueError("Reconcile partial retirement or missing inventory before retrying")
    code = subprocess.call(["pwsh", "-NoProfile", "-File", RUNNER,
                            "-Generation", generation, "-Expected", expected])
    if retirement.exists():
        print(json.dumps(dict(retirement=checked_path(retirement).read_text(encoding="utf-8"))), file=log)
    if code == 0 and (fixture.exists() or not retirement.exists()):
        raise ValueError("Missing retirement confirmation")
    return code


def resolve(execution, digest, reason):
    """Reassess only the originating owner's explicitly released, intact evidence."""
    match = re.fullmatch(r"(?:install|install-recovery|uninstall|publication)-([0-9a-f]{32})", execution)
    if not match or not reason.strip():
        raise ValueError("Expected a fixture execution and explicit resolution")
    generation = match[1]
    primary = command_ledger().parent
    audit = checked_path(primary / "development" / execution)
    records = audit / "records"
    fixture = checked_path(Path.cwd() / "artifacts" / ("fixture-" + generation))
    sources = [fixture, records]
    issue = 288 if execution.startswith("publication-") else ISSUE
    original = verify(primary / "evidence", issue, execution, sha256=digest, sources=sources)
    receipt = json.loads(Path(original["path"]).read_bytes())
    owner = json.loads(receipt["records"][str(records / "owner.json")])["owner"]
    if owner != os.environ.get("CODEX_THREAD_ID") or not (audit / "finish.json").is_file():
        raise ValueError("Only the original owner may release a reconciled fixture")
    data = json.loads(receipt["records"][str(records / "result.json")])
    with (audit / ("resolution-" + uuid.uuid4().hex + ".jsonl")).open("x", encoding="utf-8", buffering=1) as log:
        print(json.dumps(dict(execution=execution, sha256=digest, owner=owner, reason=reason)), file=log)
        code = retire(generation, data["Digest"], log)
        print(json.dumps(dict(exitCode=code, retained=fixture.exists())), file=log)
        return code


def run(test, options):
    generation = uuid.uuid4().hex
    run_id = test + "-" + generation
    owner = str(uuid.UUID(os.environ["CODEX_THREAD_ID"])) if os.getenv("CODEX_THREAD_ID") else str(uuid.uuid4())
    artifacts = checked_path("artifacts")
    fixture = artifacts / ("fixture-" + generation)
    ledger = command_ledger()
    store = ledger.parent / "evidence"
    audit = checked_path(ledger.parent / "development" / run_id)
    records = audit / "records"
    records.mkdir(parents=True)
    capacity = {"install": 3 if options.get("DirtyCheckout") else 2, "install-recovery": 3, "uninstall": 1,
                "publication": 2}
    issue = 288 if test == "publication" else ISSUE
    limit = capacity[test] * 1024 * MIB if test != "uninstall" or options.get("Installed") else 4 * MIB
    plan = [destination(artifacts, "test copies, staging and replacements", limit),
            destination(audit, "fixture receipts and evidence", 16 * MIB)]
    write(audit / "plan.json", plan)
    journal = audit / "journal.jsonl"
    substantial = sum(item["budget"] for item in plan) >= 500_000_000

    def reservation(**kwargs):
        return development(ledger, run_id, owner, plan, **kwargs)

    def check():
        report = reservation(check=True)
        if not report["estimateFits"]:
            raise ValueError(f"Insufficient shutdown capacity: {report}")
        try:
            used = inventory([fixture])
        except FileNotFoundError:
            return  # Atomic moves during staging. Reconcile again at shutdown.
        if used["skippedLinks"] or used["uniqueBytes"] > limit:
            raise ValueError(f"Fixture exceeded budget or redirected: {fixture}")

    admitted = reservation(plan_path=audit / "plan.json", journal=journal if substantial else None)
    if not admitted["estimateFits"]:
        raise ValueError(f"Insufficient fixture space: {admitted}")
    command = ["pwsh", "-NoProfile", "-File", RUNNER, "-Generation", generation]
    result = records / "result.json"
    with journal.open("x", encoding="utf-8", buffering=1) as log:
        print(json.dumps(dict(admitted, fixture=str(fixture))), file=log)
        write(records / "owner.json", dict(owner=owner, test=test))
        fixture.mkdir()
        identity = fixture.stat()
        code = monitor([*command, "-Test", test, "-Options", json.dumps(options), "-Result", result], check)
        check()
        data = json.loads(checked_path(result).read_bytes())
        if not os.path.samestat(identity, fixture.lstat()):
            raise ValueError("Test fixture root changed")
        passed = code == 0 and data["Passed"] is True
        evidence = capture(store, issue, run_id, "passed" if passed else "failed",
                           data["Build"], [fixture, records], [result, records / "owner.json"])
        print(json.dumps(evidence), file=log)
        if evidence["warnings"]:
            print(f"Review evidence thresholds: {evidence}", file=sys.stderr)
        if passed:
            code = retire(generation, data["Digest"], log)
        elif not code:
            code = 1
        print(json.dumps(dict(exitCode=code, retained=fixture.exists())), file=log)

    remaining = [audit, Path(evidence["path"]).parent]
    if fixture.exists():
        remaining.append(fixture)
    verify(store, issue, run_id, sha256=evidence["sha256"], check_sources=fixture.exists())
    if not fixture.exists() and code:
        raise ValueError("Reconcile missing fixture before releasing capacity")
    if substantial:
        review = reservation(stopped=True, remaining=remaining, review=True)
        entries = [json.loads(line) for line in journal.read_text(encoding="utf-8").splitlines()]
        if (entries[0]["run"] != run_id or entries[1] != evidence or
                entries[-1] != dict(exitCode=code, retained=fixture.exists()) or
                review["remaining"]["files"] != inventory(remaining, hash_files=True)["files"]):
            raise ValueError("Changed outputs during fixture reconciliation")
        digest = review["reviewDigest"]
    else:
        digest = None
    finished = reservation(stopped=True, remaining=remaining, reviewed_journal=digest)
    write(audit / "finish.json", dict(released=finished["released"], bytes=finished["remaining"]["uniqueBytes"]))
    if code:
        print(f"Preserved fixture evidence: {audit}", file=sys.stderr)
    return code


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    if sys.argv[1:2] == ["resolve"]:
        parser.add_argument("execution")
        parser.add_argument("sha256")
        parser.add_argument("resolution")
        args = parser.parse_args(sys.argv[2:])
        sys.exit(resolve(args.execution, args.sha256, args.resolution))
    parser.add_argument("test", choices=["install", "install-recovery", "uninstall", "publication"])
    parser.add_argument("options", type=json.loads)
    args = parser.parse_args()
    sys.exit(run(args.test, args.options))
