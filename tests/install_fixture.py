"""Run a private Windows development check under shared admission."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import uuid

from artifact_evidence import capture, check_inventory, checked_path, verify
from artifact_inventory import inventory, stable_hash
from artifact_reservations import command_ledger, development
from development_command import command_owner, monitor


MIB = 1024 ** 2
ISSUE = 287
# Maximum private payload in MiB. Real builds also admit each SDK invocation.
SCENARIOS = {"run": 64, "build": 4096, "sdk": 256, "development-check": 64,
             "development-engine": 64, "clean": 64, "publication-rotation": 4096}
TESTS = ("install", "install-recovery", "uninstall", "publication", *SCENARIOS)
RUNNER = Path(__file__).with_name("install-fixture.ps1")


def issue_for(test):
    return 280 if test in SCENARIOS else 288 if test == "publication" else ISSUE


def write(path, data):
    with path.open("x", encoding="utf-8") as file:
        json.dump(data, file)


def destination(parent, name, size):
    return dict(parent=str(parent), budget=size + 64 * MIB, reserve=3 * 1024 * MIB,
                shutdown=64 * MIB, outputs={name: dict(bytes=size)})


def retire(generation, expected, log, created_root):
    fixture = Path.cwd() / "artifacts" / ("fixture-" + generation)
    retirement = fixture.with_suffix(".retirement.log")
    if retirement.exists() or not re.fullmatch("[A-F0-9]{64}", expected):
        raise ValueError("Reconcile partial retirement or missing inventory before retrying")
    code = subprocess.call(["pwsh", "-NoProfile", "-File", RUNNER,
                            "-Generation", generation, "-Expected", expected])
    if retirement.exists():
        text = checked_path(retirement).read_text(encoding="utf-8")
        print(json.dumps(dict(retirement=str(retirement), sha256=stable_hash(retirement, retirement.lstat()))), file=log)
        os.fsync(log.fileno())
    if code == 0 and (fixture.exists() or not retirement.exists()):
        raise ValueError("Missing retirement confirmation")
    if code == 0 and (Path.cwd() / ".git").is_file():
        root = checked_path(fixture.parent)
        audit = checked_path(Path(log.name).parent)
        info = retirement.lstat()
        if (info.st_nlink != 1 or not text.startswith(f"Retiring {fixture} verified test fixture {generation}. ")
                or not re.search(r"(?m)^Complete\. Free [0-9]+\s*\Z", text)):
            raise ValueError("Unverified fixture journal")
        digest = stable_hash(retirement, info)
        archived = audit / retirement.name
        print(json.dumps(dict(source=str(retirement), archive=str(archived), sha256=digest)), file=log)
        os.fsync(log.fileno())
        retirement.rename(archived)  # Windows refuses replacement or a cross-volume move.
        if (not os.path.samestat(info, archived.lstat()) or stable_hash(archived, archived.lstat()) != digest
                or archived.read_text(encoding="utf-8") != text):
            raise ValueError("Fixture journal changed during transfer")
        # Preserve the directory itself, including any named streams. Never
        # transfer a pre-existing, replaced, or shared artifacts directory.
        if created_root == root_identity(root) and not any(root.iterdir()):
            saved = audit / "fixture-root"
            root.rename(saved)
            if created_root != root_identity(saved) or any(saved.iterdir()):
                raise ValueError("Fixture directory changed during transfer")
    return code


def root_identity(path):
    info = checked_path(path).lstat()
    return [info.st_dev, info.st_ino]


def resolve(execution, digest, reason):
    """Reassess only the originating owner's explicitly released, intact evidence."""
    test, _, generation = execution.rpartition("-")
    if (test not in TESTS or not re.fullmatch("[0-9a-f]{32}", generation) or not reason.strip()):
        raise ValueError("Expected a fixture execution and explicit resolution")
    primary = command_ledger().parent
    audit = checked_path(primary / "development" / execution)
    records = audit / "records"
    fixture = checked_path(Path.cwd() / "artifacts" / ("fixture-" + generation))
    issue = issue_for(test)
    original = verify(primary / "evidence", issue, execution, sha256=digest)
    content = Path(original["path"]).read_bytes()
    if hashlib.sha256(content).hexdigest() != digest:
        raise ValueError("Changed evidence")
    receipt = json.loads(content)
    # The sealed result binds the tree to the same handle digest on retry.
    compact = test in SCENARIOS and receipt["outcome"] == "passed"
    check_inventory(receipt, [str(records)] if compact else [str(fixture), str(records)])
    ownership = json.loads(receipt["records"][str(records / "owner.json")])
    owner = ownership["owner"]
    if (owner != os.environ.get("CODEX_THREAD_ID") or ownership["test"] != test
            or not checked_path(audit / "finish.json").is_file()):
        raise ValueError("Only the original owner may release a reconciled fixture")
    data = json.loads(receipt["records"][str(records / "result.json")])
    with (audit / ("resolution-" + uuid.uuid4().hex + ".jsonl")).open("x", encoding="utf-8", buffering=1) as log:
        print(json.dumps(dict(execution=execution, sha256=digest, owner=owner, reason=reason)), file=log)
        code = retire(generation, data["Digest"], log, ownership.get("createdRoot"))
        print(json.dumps(dict(exitCode=code, retained=fixture.exists())), file=log)
        return code


def run(test, options):
    generation = uuid.uuid4().hex
    run_id = test + "-" + generation
    owner = command_owner()
    artifacts = checked_path("artifacts")
    fixture = artifacts / ("fixture-" + generation)
    ledger = command_ledger()
    store = ledger.parent / "evidence"
    audit = checked_path(ledger.parent / "development" / run_id)
    records = audit / "records"
    records.mkdir(parents=True)
    capacity = {"install": 3 if options.get("DirtyCheckout") else 2, "install-recovery": 3, "uninstall": 1,
                "publication": 2 if options.get("Offline") else 4}
    issue = issue_for(test)
    limit = capacity.get(test, 0) * 1024 * MIB if test != "uninstall" or options.get("Installed") else 4 * MIB
    if test in SCENARIOS:
        limit = (4096 if test == "run" and options.get("Visible") else SCENARIOS[test]) * MIB
    plan = [destination(artifacts.parent, "test copies, staging and replacements", limit),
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
        if used["uniqueBytes"] > limit or any(
                Path(link).relative_to(fixture).as_posix() not in {
                    "clean": {"alias", "bin/avalonia"},
                    "sdk": {"third checkout/.tools/dotnet"},
                    "development-engine": {"engine fixture/artifacts/development/engines"},
                }.get(test, ()) for link in used["skippedLinks"]):
            raise ValueError(f"Fixture exceeded budget or redirected: {fixture}")

    admitted = reservation(plan_path=audit / "plan.json", journal=journal if substantial else None)
    if not admitted["estimateFits"]:
        raise ValueError(f"Insufficient fixture space: {admitted}")
    command = ["pwsh", "-NoProfile", "-File", RUNNER, "-Generation", generation]
    result = records / "result.json"
    with journal.open("x", encoding="utf-8", buffering=1) as log:
        print(json.dumps(dict(admitted, fixture=str(fixture))), file=log)
        try:
            artifacts.mkdir()
            created_root = root_identity(artifacts)
        except FileExistsError:
            created_root = None
        checked_path(artifacts)
        write(records / "owner.json", dict(owner=owner, test=test, createdRoot=created_root))
        fixture.mkdir()
        identity = fixture.stat()
        code = monitor([*command, "-Test", test, "-Options", json.dumps(options), "-Result", result], check)
        check()
        data = json.loads(checked_path(result).read_bytes())
        if not os.path.samestat(identity, fixture.lstat()):
            raise ValueError("Test fixture root changed")
        passed = code == 0 and data["Passed"] is True
        # These fresh scenarios already bind the whole tree to a held digest.
        # Keep their result and owner, without archiving a second file list.
        sources = [records] if passed and test in SCENARIOS else [fixture, records]
        evidence = capture(store, issue, run_id, "passed" if passed else "failed",
                           data["Build"], sources, [result, records / "owner.json"])
        print(json.dumps(evidence), file=log)
        if evidence["warnings"]:
            print(f"Review evidence thresholds: {evidence}", file=sys.stderr)
        if passed:
            code = retire(generation, data["Digest"], log, created_root)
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
    parser.add_argument("test", choices=TESTS)
    parser.add_argument("options", type=json.loads)
    args = parser.parse_args()
    sys.exit(run(args.test, args.options))
