"""Read-only inventory of ordinary files in explicitly named test roots."""
import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import stat


def redirected(info):
    return stat.S_ISLNK(info.st_mode) or bool(getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def fingerprint(info):
    return (info.st_dev, info.st_ino, info.st_nlink, info.st_size, info.st_mtime_ns)


def stable_hash(path, info, *, offset=0, length=None):
    """Hash a whole, quiescent file or an exact byte range within it."""
    remaining = info.st_size - offset if length is None else length
    if offset < 0 or remaining < 0 or offset + remaining > info.st_size:
        raise ValueError(f"Invalid byte range: {path}")
    digest = hashlib.sha256()
    expected = fingerprint(info)
    with path.open("rb") as stream:
        opened = os.fstat(stream.fileno())
        if fingerprint(opened) != expected:
            raise ValueError(f"Changed before hashing: {path}")
        stream.seek(offset)
        while remaining:
            block = stream.read(min(remaining, 1024 * 1024))
            if not block:
                raise ValueError(f"Truncated while hashing: {path}")
            digest.update(block)
            remaining -= len(block)
        # Windows path and handle APIs can expose different ctime semantics.
        end, latest = os.fstat(stream.fileno()), path.lstat()
        if (fingerprint(end) != expected or fingerprint(latest) != expected
                or opened.st_ctime_ns != end.st_ctime_ns or info.st_ctime_ns != latest.st_ctime_ns):
            raise ValueError(f"Changed while hashing: {path}")
    return digest.hexdigest()


def duplicate_candidates(files):
    groups = {}
    for row in files:
        identity = row["volume"], row["fileId"]
        copies = groups.setdefault((row["bytes"], row["sha256"]), {})
        copies.setdefault(identity, row["path"])
    return [dict(bytes=size, sha256=digest, paths=list(copies.values()))
            for (size, digest), copies in groups.items() if len(copies) > 1]


def inventory(roots, *, hash_files=False, duplicates=False):
    hash_files = hash_files or duplicates
    seen = set()
    evidence = []
    directories = []
    groups = Counter()
    volumes = {}
    skipped = []
    for requested in roots:
        root = Path(os.path.abspath(requested))
        if not root.is_dir() or any(redirected(p.lstat()) for p in (root, *root.parents)):
            raise ValueError(f"Expected an unlinked directory: {root}")
        pending = [root]
        while pending:
            directory = pending.pop()
            if hash_files:
                info = directory.lstat()
                if redirected(info) or not stat.S_ISDIR(info.st_mode) or not info.st_ino:
                    raise ValueError(f"Unverified directory: {directory}")
                directories.append(dict(path=str(directory), volume=str(info.st_dev), fileId=str(info.st_ino)))
            with os.scandir(directory) as entries:
                for entry in entries:
                    path = Path(entry.path)
                    info = entry.stat(follow_symlinks=False)
                    if redirected(info):
                        skipped.append(str(path))
                    elif stat.S_ISDIR(info.st_mode):
                        pending.append(path)
                    elif stat.S_ISREG(info.st_mode):
                        # Windows DirEntry.stat can omit the NTFS identity.
                        if os.name == "nt":
                            info = path.lstat()
                        if not info.st_ino or redirected(info) or not stat.S_ISREG(info.st_mode):
                            raise ValueError(f"Unverified identity: {path}")
                        volume = volumes.setdefault(str(info.st_dev), Counter())
                        volume["paths"] += 1
                        identity = (info.st_dev, info.st_ino)
                        if hash_files:
                            evidence.append(dict(path=str(path), volume=str(info.st_dev), fileId=str(info.st_ino),
                                                 links=info.st_nlink, bytes=info.st_size, sha256=stable_hash(path, info)))
                        if identity in seen:
                            volume["repeatedPaths"] += 1
                            continue
                        seen.add(identity)
                        volume["uniqueBytes"] += info.st_size
                        if info.st_nlink > 1:
                            volume["sharedBytes"] += info.st_size
                        group = root / path.relative_to(root).parts[0] if directory != root else root
                        groups[str(group)] += info.st_size
                    elif hash_files:
                        raise ValueError(f"Unsupported evidence entry: {path}")
    result = {"volumes": volumes, "groupsByFirstObservation": dict(groups.most_common()),
              "skippedLinks": skipped, "uniqueBytes": sum(groups.values())}
    if hash_files:
        if skipped:
            raise ValueError(f"Linked evidence cannot be sealed: {skipped[0]}")
        result["files"] = sorted(evidence, key=lambda row: row["path"])
        result["directories"] = sorted(directories, key=lambda row: row["path"])
        if duplicates:
            result["duplicateCandidates"] = duplicate_candidates(result["files"])
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--hash-files", action="store_true", help="Include stable SHA-256 per path after shutdown")
    parser.add_argument("--duplicates", action="store_true",
                        help="Hash closed files and group identical content across distinct file identities")
    parser.add_argument("roots", nargs="+", type=Path)
    try:
        args = parser.parse_args()
        print(json.dumps(inventory(args.roots, hash_files=args.hash_files, duplicates=args.duplicates), indent=2))
    except (OSError, ValueError) as error:
        parser.exit(2, f"Incomplete inventory: {error}\n")
