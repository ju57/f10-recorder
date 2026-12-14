"""Read-only reconciliation of managed trial copies, including interrupted cleanup."""
import argparse
import json
import os
from pathlib import Path
import re
import stat

from artifact_inventory import redirected, stable_hash


def plain(path):
    try:
        info = path.lstat()
    except FileNotFoundError:
        if path.name == "..":
            raise ValueError(f"Unresolved parent: {path}")
        return
    if redirected(info):
        raise ValueError(f"Redirected path: {path}")


def checked_path(path):
    # Check the supplied components before abspath can erase a link followed by "..".
    supplied = Path(path).absolute()
    if os.name == "nt" and any(":" in part for part in supplied.parts[1:]):
        raise ValueError("Unexpected stream")
    for entry in [*reversed(supplied.parents), supplied]:
        plain(entry)
    return Path(os.path.abspath(supplied))


def receipt(path):
    plain(path)
    if not path.is_file() or path.stat().st_size > 1_048_576:
        raise ValueError(f"Missing or oversized receipt: {path}")
    return json.loads(path.read_bytes())


def verify_ranges(rows, sources):
    # Only open paths supplied by the operator. A receipt can name a file
    # outside the trial (e.g. the shared engine) but cannot authorize a read.
    approved = {checked_path(source) for source in sources}
    if approved != {Path(row["recoverySource"]) for row in rows}:
        raise ValueError("Supply --verify-source for exactly the distinct recorded sources")
    for source in approved:
        matches = [row for row in rows if Path(row["recoverySource"]) == source]
        try:
            info = source.lstat()
        except FileNotFoundError:
            for row in matches:
                row["recovery"] = "missing"
            continue
        if not stat.S_ISREG(info.st_mode):
            raise ValueError(f"Expected a regular source: {source}")
        for row in matches:
            if row["offset"] + row["bytes"] > info.st_size:
                row["recovery"] = "truncated"
                continue
            digest = stable_hash(source, info, offset=row["offset"], length=row["bytes"])
            row["recovery"] = "verified" if digest.upper() == row["sha256"] else "changed"
    return all(row["recovery"] == "verified" for row in rows)


def review(root, sources=()):
    root = checked_path(root)
    manifest = receipt(root / "trial-copies.json")
    if not isinstance(manifest["copies"], list) or len(manifest["copies"]) > 14:
        raise ValueError("Invalid copy count")
    if not isinstance(manifest["passedAndClosed"], bool):
        raise ValueError("Invalid producer disposition")
    closed = root / "trial-copies-closed.json"
    summary = receipt(closed) if closed.exists() else None
    rows = []
    removed = []
    seen = set()
    for index, item in enumerate(manifest["copies"]):
        path = Path(item["Path"])
        if (path in seen or not re.fullmatch(r"[A-F0-9]{8}:[A-F0-9]{16}", item["Identity"])
                or not re.fullmatch(r"[A-F0-9]{64}", item["Sha256"])
                or type(item["Bytes"]) is not int or not 0 < item["Bytes"] <= 1_000_000_000
                or type(item["Offset"]) is not int or item["Offset"] < 0
                or not Path(item["Source"]).is_absolute()):
            raise ValueError("Invalid or duplicate recovery record")
        seen.add(path)
        if ".." in path.parts or not path.is_absolute() or not path.is_relative_to(root) or path == root:
            raise ValueError("Copy outside trial directory")
        current = root
        for component in path.relative_to(root).parts:
            if ":" in component:
                raise ValueError("Unexpected stream")
            current = current / component
            plain(current)
        event = root / f"copy-{index:02}.json"
        decision = receipt(event) if event.exists() else None
        if decision and decision["Path"] != str(path):
            raise ValueError("Disposition belongs to a different file")
        recorded = decision["status"] if decision else "no disposition"
        if recorded == "removed":
            removed.append(str(path))
        observed = "absent"
        if path.exists():
            info = path.lstat()
            if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
                observed = "shared or unexpected"
            elif info.st_size != item["Bytes"] or not 0 < info.st_size <= 1_000_000_000:
                observed = "unexpected size"
            elif os.name == "nt" and info.st_ino != int(item["Identity"].split(":")[1], 16):
                observed = "replaced"
            else:
                observed = "present" if stable_hash(path, info).upper() == item["Sha256"] else "changed"
        rows.append(dict(path=str(path), observed=observed, recorded=recorded,
                         recoverySource=item["Source"], offset=item["Offset"],
                         bytes=item["Bytes"], sha256=item["Sha256"]))
    consistent = bool(summary and manifest["passedAndClosed"] is True and summary["removed"] == removed
                      and summary["retained"] == len(rows) - len(removed)
                      and summary["bytesRemoved"] == sum(row["bytes"] for row in rows if row["recorded"] == "removed")
                      and all((row["recorded"] == "removed" or row["recorded"].startswith("protected: ")) and
                              (row["observed"] == "absent" if row["recorded"] == "removed"
                               else row["observed"] == "present") for row in rows))
    verified = verify_ranges(rows, sources) if sources else None
    return dict(build=manifest["build"], reason=manifest["reason"], reconciled=consistent,
                recoveryVerified=verified, files=rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--verify-source", action="append", type=Path,
                        help="Check retained byte ranges. Repeat for each distinct source file.")
    try:
        args = parser.parse_args()
        result = review(args.root, args.verify_source)
    except (OSError, ValueError, KeyError, TypeError, IndexError, AttributeError) as error:
        parser.exit(2, f"Preserve run. Cannot reconcile: {error}\n")
    ok = result["reconciled"] and result["recoveryVerified"] is not False
    result["action"] = "keep remaining evidence" if ok else "preserve entire run for review"
    print(json.dumps(result, indent=2))
    raise SystemExit(0 if ok else 1)
