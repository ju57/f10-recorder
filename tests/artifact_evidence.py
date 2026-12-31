"""Archive explicit compact records and verify a closed development run."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat

from artifact_inventory import inventory, redirected, stable_hash


def checked_path(value):
    path = Path(value).absolute()
    if ".." in path.parts or path.resolve() != path:
        raise ValueError(f"Ambiguous path: {path}")
    for parent in (*reversed(path.parents), path):
        try:
            if redirected(parent.lstat()):
                raise ValueError(f"Redirected path: {parent}")
        except FileNotFoundError:
            break
    return path


def destination(store, issue, execution):
    if type(issue) is not int or issue <= 0 or not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_-]{0,119}", execution):
        raise ValueError("Expected a positive issue and a simple execution ID")
    store = checked_path(store)
    for parent in (store, *store.parents):
        marker = parent / ".git"
        if marker.is_dir():
            break
        if marker.exists():
            raise ValueError(f"Evidence store inside linked checkout: {parent}")
    return checked_path(store / str(issue) / execution)


def roots(store, sources):
    store = checked_path(store)
    paths = [checked_path(p) for p in sources]
    if not paths or any(store.is_relative_to(p) or p.is_relative_to(store) for p in paths):
        raise ValueError("Expected source directories separate from evidence storage")
    return [str(p) for p in paths]


def identities(sources):
    result = []
    for source in sources:
        info = checked_path(source).lstat()
        if not stat.S_ISDIR(info.st_mode) or not info.st_ino:
            raise ValueError(f"Unverified source directory: {source}")
        result.append(dict(volume=str(info.st_dev), fileId=str(info.st_ino)))
    return result


def check_inventory(receipt, sources):
    current = inventory(sources, hash_files=True)
    if (sources != receipt["sources"] or current["files"] != receipt["files"]
            or current["directories"] != receipt.get("directories")
            or identities(sources) != receipt["sourceIds"]):
        raise ValueError("Source inventory changed")


def capture(store, issue, execution, outcome, build, sources, records=(), *, sealed=None):
    directory = destination(store, issue, execution)
    sources = roots(store, sources)
    source_ids = identities(sources)
    if outcome not in ("passed", "failed", "partial", "inconclusive") or not build.strip():
        raise ValueError("Expected outcome and build identity")
    if sealed is None:
        sealed = inventory(sources, hash_files=True)
    if sealed["skippedLinks"]:
        raise ValueError("Incomplete source inventory")
    files = sealed["files"]
    by_path = {row["path"]: row for row in files}
    texts = {}
    for record in records:
        path = checked_path(record)
        row = by_path.get(str(path))
        if (not row or not any(path.is_relative_to(p) for p in sources)
                or path.suffix.lower() not in {".json", ".jsonl", ".log", ".txt"}):
            raise ValueError(f"Expected explicit text record in source inventory: {path}")
        limit = 1_000_000 if path.suffix.lower() in {".log", ".txt"} else 8_000_000
        if row["bytes"] > limit:
            raise ValueError(f"Compact the record first: {path}")
        with path.open("rb") as stream:
            data = stream.read(limit + 1)
        if b"\0" in data or hashlib.sha256(data).hexdigest() != row["sha256"]:
            raise ValueError(f"Record changed: {path}")
        texts[str(path)] = data.decode("utf-8")
    receipt = dict(issue=issue, execution=execution, outcome=outcome, build=build,
                   sources=sources, sourceIds=source_ids, files=files, directories=sealed["directories"], records=texts)
    encoded = json.dumps(receipt, separators=(",", ":")).encode()
    digest = hashlib.sha256(encoded).hexdigest()
    directory.mkdir(parents=True)
    pending = directory / "transfer.partial"
    with pending.open("xb") as stream:
        stream.write(encoded)
        stream.flush()
        os.fsync(stream.fileno())
    if stable_hash(pending, pending.lstat()) != digest:
        raise ValueError("Incomplete transfer")
    check_inventory(receipt, sources)
    pending.rename(directory / f"{digest}.json")
    result = verify(store, issue, execution, sha256=digest)
    result["retirementReady"] = outcome == "passed"
    return result


REVIEW_LIMITS = {"execution": 1_000_000, "issue": 25_000_000, "overall": 1_000_000_000}


def review_limits(directory, size):
    """Include pending transfers in logical totals, without reading other runs."""
    totals = {"execution": size, "issue": 0, "overall": 0}
    pending = [directory.parent.parent]
    while pending:
        parent = pending.pop()
        for path in parent.iterdir():
            info = path.lstat()
            if redirected(info):
                raise ValueError(f"Redirected evidence: {path}")
            if stat.S_ISDIR(info.st_mode):
                pending.append(path)
            elif stat.S_ISREG(info.st_mode):
                totals["overall"] += info.st_size
                if path.is_relative_to(directory.parent):
                    totals["issue"] += info.st_size
    return totals, [scope for scope, limit in REVIEW_LIMITS.items() if totals[scope] >= limit]


def verify(store, issue, execution, *, sha256=None, check_sources=False, sources=None):
    directory = destination(store, issue, execution)
    path, = directory.iterdir()
    info = path.lstat()
    if not stat.S_ISREG(info.st_mode) or redirected(info) or info.st_nlink != 1:
        raise ValueError("Expected a private evidence file")
    content = path.read_bytes()
    digest = hashlib.sha256(content).hexdigest()
    if path.name != f"{digest}.json" or (sha256 is not None and digest != sha256):
        raise ValueError("Evidence digest mismatch")
    receipt = json.loads(content)
    if receipt["issue"] != issue or receipt["execution"] != execution:
        raise ValueError("Evidence identity mismatch")
    if sources is not None or check_sources:
        targets = roots(store, sources if sources is not None else receipt["sources"])
        check_inventory(receipt, targets)
        check_sources = True
    totals, warnings = review_limits(directory, len(content))
    return dict(path=str(path), sha256=digest, verified=True, bytes=totals, warnings=warnings,
                retirementReady=check_sources and receipt["outcome"] == "passed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True)
    save = commands.add_parser("capture")
    review = commands.add_parser("verify")
    for command, action in ((save, capture), (review, verify)):
        command.set_defaults(action=action)
        command.add_argument("--store", required=True, type=Path)
        command.add_argument("--issue", required=True, type=int)
        command.add_argument("--execution", required=True)
        command.add_argument("--source", dest="sources", action="append", required=command is save)
    save.add_argument("--record", dest="records", action="append", default=[])
    save.add_argument("--build", required=True)
    save.add_argument("--outcome", required=True)
    save.add_argument("--sealed", type=Path, help="Closed artifact_inventory.py --hash-files JSON")
    review.add_argument("--sha256")
    review.add_argument("--check-sources", action="store_true")
    options = vars(parser.parse_args())
    run = options.pop("action")
    try:
        if options.get("sealed") is not None:
            options["sealed"] = json.loads(checked_path(options["sealed"]).read_bytes())
        print(json.dumps(run(**options)))
    except (OSError, ValueError, TypeError, KeyError) as error:
        parser.exit(2, f"Unverified evidence: {error}\n")
