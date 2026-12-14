"""Read-only reconciliation of managed trial copies, including interrupted cleanup."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat


def plain(path):
    if path.is_symlink() or getattr(os.path, "isjunction", lambda _: False)(path):
        raise ValueError(f"Redirected path: {path}")
    if path.exists() and getattr(path.lstat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
        raise ValueError(f"Reparse point: {path}")


def receipt(path):
    plain(path)
    if not path.is_file() or path.stat().st_size > 1_048_576:
        raise ValueError(f"Missing or oversized receipt: {path}")
    return json.loads(path.read_bytes())


def review(root):
    root = Path(os.path.abspath(root))
    for entry in [*reversed(root.parents), root]:
        plain(entry)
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
            info = path.stat()
            if not path.is_file() or info.st_nlink != 1:
                observed = "shared or unexpected"
            elif info.st_size != item["Bytes"] or not 0 < info.st_size <= 1_000_000_000:
                observed = "unexpected size"
            elif os.name == "nt" and info.st_ino != int(item["Identity"].split(":")[1], 16):
                observed = "replaced"
            else:
                h = hashlib.sha256()
                with path.open("rb") as stream:
                    for block in iter(lambda: stream.read(131072), b""):
                        h.update(block)
                observed = "present" if h.hexdigest().upper() == item["Sha256"] else "changed"
        rows.append(dict(path=str(path), observed=observed, recorded=recorded,
                         recoverySource=item["Source"], offset=item["Offset"],
                         bytes=item["Bytes"], sha256=item["Sha256"]))
    consistent = bool(summary and manifest["passedAndClosed"] is True and summary["removed"] == removed
                      and summary["retained"] == len(rows) - len(removed)
                      and summary["bytesRemoved"] == sum(row["bytes"] for row in rows if row["recorded"] == "removed")
                      and all((row["recorded"] == "removed" or row["recorded"].startswith("protected: ")) and
                              (row["observed"] == "absent" if row["recorded"] == "removed"
                               else row["observed"] == "present") for row in rows))
    return dict(build=manifest["build"], reason=manifest["reason"], reconciled=consistent,
                action="keep remaining evidence" if consistent else "preserve entire run for review", files=rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    try:
        result = review(parser.parse_args().root)
    except (OSError, ValueError, KeyError, TypeError, IndexError, AttributeError) as error:
        parser.exit(2, f"Preserve run. Cannot reconcile: {error}\n")
    print(json.dumps(result, indent=2))
    raise SystemExit(0 if result["reconciled"] else 1)
