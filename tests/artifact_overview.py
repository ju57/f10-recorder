"""Read-only, point-in-time development storage overview across registered F10 checkouts."""
import argparse
from collections import Counter
import json
import os
from pathlib import Path
import re
import shutil
import sqlite3
import stat

from artifact_reservations import active
from artifact_startup import ledger, startup
from artifact_evidence import checked_path, REVIEW_LIMITS
from artifact_inventory import redirected
from artifact_worktree import registrations


if os.name == "nt":
    import ctypes
    from ctypes import wintypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
                                   wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
    kernel.CreateFileW.restype = wintypes.HANDLE
    kernel.GetFileInformationByHandleEx.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD]
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]


def allocated(path, info):
    if os.name != "nt":
        return info.st_blocks * 512 if hasattr(info, "st_blocks") else None
    # Metadata only, share read/write/delete, OPEN_EXISTING, OPEN_REPARSE_POINT.
    handle = kernel.CreateFileW(str(path), 0, 7, None, 3, 0x00200000, None)
    if handle == wintypes.HANDLE(-1).value:
        return None
    try:
        # FILE_STANDARD_INFO starts with AllocationSize and EndOfFile.
        data = (ctypes.c_longlong * 3)()
        if kernel.GetFileInformationByHandleEx(handle, 1, data, ctypes.sizeof(data)) and data[1] == info.st_size:
            return data[0]
    finally:
        kernel.CloseHandle(handle)


def totals():
    return dict(logicalBytes=0, distinctBytes=0, distinctAllocatedBytes=0, sharedBytes=0)


class Overview:
    def __init__(self, *, details=True):
        self.details = details
        self.volumes = {}
        self.seen = set()
        self.exclusions = []
        self.retirements = []
        self.checkouts = [dict(path=str(Path(row["worktree"])), branch=row.get("branch"), owner="unknown",
                               pending=[], consumers=[], retirements=[],
                               blockers=[k for k in ("locked", "prunable") if k in row],
                               groups=[])
                          for row in registrations(Path.cwd())]
        self.primary = Path(self.checkouts[0]["path"])
        self.evidence = self.primary / "artifacts/evidence"
        self.sizes = Counter()
        self.candidates = Counter()
        self.variants = set()
        self.markers = []
        self.roots = {Path(row["path"]) for row in self.checkouts}

    def volume(self, path, info):
        device = str(info.st_dev)
        if device not in self.volumes:
            self.volumes[device] = dict(totals(), freeBytes=shutil.disk_usage(path).free, reservations=[],
                                        potentiallyReclaimableBytes=0)
        return device

    def count(self, groups, root, category, path, info):
        device = self.volume(path.parent, info)
        if category == "evidence":
            relative = path.relative_to(self.evidence)
            for level, scope in enumerate(("overall", "issue", "execution")):
                if len(relative.parts) > level:
                    self.sizes[scope, self.evidence.joinpath(*relative.parts[:level])] += info.st_size
        key = str(root), category, device
        if key not in groups:
            groups[key] = dict(totals(), root=str(root), category=category, volume=device)
        if not self.details:
            groups[key]["logicalBytes"] += info.st_size
            return
        identity = device, info.st_ino
        fresh = identity not in self.seen
        size = allocated(path, info) if fresh else None
        for row in groups[key], self.volumes[device]:
            row["logicalBytes"] += info.st_size
            if fresh:
                row["distinctBytes"] += info.st_size
                if info.st_nlink > 1:
                    row["sharedBytes"] += info.st_size
                if size is None:
                    row["distinctAllocatedBytes"] = None
                elif row["distinctAllocatedBytes"] is not None:
                    row["distinctAllocatedBytes"] += size
        if fresh and info.st_nlink == 1 and size is not None:
            self.candidates[root, device] += size
        if path.name.lower() == "ffmpeg-queue.exe":
            self.variants.add(root)
        self.seen.add(identity)

    def retirement(self, path, info):
        if info.st_nlink != 1:
            raise ValueError("Shared retirement journal")
        # A transfer can include a large inventory. Read only the identity
        # and terminal status. Truncation never counts as completed.
        with path.open("rb") as stream:
            first = json.loads(stream.readline(65536))
            stream.seek(max(0, info.st_size - 65536))
            try:
                last = json.loads(stream.read(65536).splitlines()[-1])
            except (IndexError, ValueError):
                last = {}
        if not isinstance(first, dict) or not isinstance(last, dict):
            raise ValueError("Invalid retirement record")
        assignment = path.name.endswith(".json.jsonl")
        source = first.get("assignment") if assignment else first
        if not isinstance(source, dict):
            raise ValueError("Missing assignment identity")
        target = source.get("target" if assignment else "path")
        if not isinstance(target, str) or not Path(target).is_absolute():
            raise ValueError("Missing retirement target")
        stage = last.get("stage", "interrupted")
        if stage in (("retired", "reconciled") if assignment else ("verified",)):
            return
        entry = dict(journal=str(path), cwd=target, owner=source.get("owner"),
                     stage=stage, reason=last.get("reason"), followUp=last.get("followUp"))
        self.retirements.append(entry)
        for row in self.checkouts:
            if Path(target) == Path(row["path"]):
                row["retirements"].append(entry)
                row["blockers"].append(str(path))

    def scan(self, groups, path, category=None, root=None, *, optional=False, cache=False):
        if path in self.roots or (path in self.caches and not cache):
            return
        try:
            info = path.lstat()
            if redirected(info):
                raise ValueError("redirected")
            if category and path.suffix.lower() in (".retain", ".pending", ".reference", ".partial"):
                self.markers.append(str(path))
            if stat.S_ISDIR(info.st_mode):
                for child in path.iterdir():
                    if child.name.lower() == ".git":
                        continue
                    if category is None:
                        name = child.name.lower()
                        if name in ("bin", "obj"):
                            self.scan(groups, child, "build" if name == "bin" else "intermediate", child)
                        else:
                            self.scan(groups, child)
                    elif child == self.evidence:
                        self.scan(groups, child, "evidence", child)
                    elif root is None and category == "build" and child.name.lower() == "publications":
                        self.scan(groups, child, "publication")
                    else:
                        self.scan(groups, child, category, root or child)
            elif category and stat.S_ISREG(info.st_mode) and info.st_ino:
                self.count(groups, root or path, category, path, info)
                if ((path.parent == self.primary / "artifacts" and path.name.endswith(".json.jsonl"))
                        or (path.parent.parent == self.evidence and path.name.endswith(".worktree.jsonl"))):
                    self.retirement(path, info)
            elif category:
                raise ValueError("unsupported entry or unknown identity")
        except (OSError, ValueError, RecursionError) as error:
            if not (optional and isinstance(error, FileNotFoundError)):
                self.exclusions.append(dict(path=str(path), reason=str(error)))

    def commitments(self):
        try:
            path = ledger(checked_path(self.primary / ".git"))
            # A WAL reader could create shared memory. Only read the ordinary rollback ledger.
            with path.open("rb") as stream:
                if stream.read(20)[18:] != bytes((1, 1)):
                    raise ValueError("Unsupported reservation ledger format")
            allocations = active(path)
            pending = startup(path)["pending"]
            for item in allocations:
                volume = self.volumes.setdefault(item["volume"], dict(totals(), freeBytes=None,
                                                                    reservations=[], potentiallyReclaimableBytes=0))
                volume["reservations"].append(item)
            for item in pending:
                if item["cwd"]:
                    matches = [row for row in self.checkouts if Path(item["cwd"]).is_relative_to(row["path"])]
                    if matches:
                        max(matches, key=lambda row: len(row["path"]))["pending"].append(item)
            return pending
        except (ValueError, sqlite3.Error, OSError, RuntimeError) as error:
            self.exclusions.append(dict(path=str(self.primary), reason=f"Unknown reservations: {error}"))
            return None

    def consumers(self, row, groups):
        tools = Path(row["path"]) / ".tools"
        for root, _, _ in groups:
            path = Path(root)
            if path.parent != tools or not path.match("build-consumer-*.json"):
                continue
            try:
                info = checked_path(path).lstat()
                if not stat.S_ISREG(info.st_mode) or info.st_size > 65536 or info.st_nlink != 1:
                    raise ValueError("Unsafe consumer record")
                record = json.loads(path.read_bytes())
                row["consumers"].append(dict(consumer=record["Consumer"], purpose=record["Purpose"]))
            except (OSError, ValueError, KeyError, TypeError, RuntimeError) as error:
                row["blockers"].append(f"Unknown consumer at {path}: {error}")
        if row["consumers"]:
            row["blockers"].append("Active build consumer")

    def estimate(self, row, pending):
        checkout = Path(row["path"])
        for group in row["groups"]:
            root = Path(group["root"])
            volume = self.volumes[group["volume"]]
            group["potentiallyReclaimableBytes"] = 0
            group["retention"] = {
                "test": "Test outputs and records require owner review",
                "publication": "Verify rotation, candidate, lease and retention status with clean.ps1",
                "dependency": "Shared or reusable cache and local records",
                "intermediate": "Reusable intermediate",
                "build": "Build or ownership record without verified release",
                "evidence": "Protected compact evidence",
            }[group["category"]]
            if root not in (checkout / "bin/avalonia", checkout / ".tools/nuget-http"):
                continue
            if any(cache.is_relative_to(root) or root.is_relative_to(cache) for cache in self.caches):
                group["retention"] = "Shared cache overlap"
                continue
            if root in self.variants:
                group["retention"] = "Protected engine variant"
                continue
            if row["blockers"] or pending is None or volume["reservations"]:
                group["retention"] = "Checkout blocked or reservation active or unknown"
                continue
            try:
                owner = checked_path(str(root) + ".owner")
                info = owner.lstat()
                if not stat.S_ISREG(info.st_mode) or info.st_size > 256 or info.st_nlink != 1:
                    raise ValueError("Unsafe ownership record")
                receipt = re.fullmatch(rb"([a-f0-9]{32}) [A-F0-9]{64}(?: [A-F0-9]{64})?", owner.read_bytes())
                if not receipt:
                    raise ValueError("Unknown ownership record")
                prefix = str(root) + "." + receipt[1].decode()
                if not checked_path(prefix + ".inventory.json").is_file():
                    raise ValueError("Missing build inventory")
                if checked_path(prefix + ".retirement.log").exists():
                    raise ValueError("Prior retirement journal")
            except (OSError, ValueError, RuntimeError) as error:
                group["retention"] = str(error)
                continue
            group["retention"] = "Potential only. Verify inventory, shutdown and authorization with clean.ps1"
            amount = self.candidates[root, group["volume"]]
            group["potentiallyReclaimableBytes"] = amount
            volume["potentiallyReclaimableBytes"] += amount

    def report(self):
        shared = {}
        self.caches = set()
        base = Path(os.environ.get("LOCALAPPDATA") or os.environ.get("XDG_DATA_HOME") or
                    Path.home() / ".local/share") / "F10Recorder"
        for key, suffix in (("F10_SDK_CACHE", "sdk"), ("F10_NUGET_CACHE", "nuget/packages")):
            path = Path(os.environ.get(key) or base / suffix)
            try:
                if not path.is_absolute() or path == Path(path.anchor):
                    raise ValueError("Expected absolute cache directory below the volume root")
                checked_path(path)
                if path in self.roots or path.is_relative_to(self.evidence) or self.evidence.is_relative_to(path):
                    raise ValueError("Cache overlaps checkout root or protected evidence")
                self.caches.add(path)
            except (OSError, ValueError, RuntimeError) as error:
                self.exclusions.append(dict(path=str(path), reason=str(error)))
        for path in sorted(self.caches):
            self.scan(shared, path, "dependency", path, optional=True, cache=True)
        for row in self.checkouts:
            checkout = Path(row["path"])
            groups = {}
            self.markers.clear()
            try:
                checked_path(checkout)
                if not checkout.is_dir():
                    raise ValueError("Missing or inaccessible checkout")
                self.volume(checkout, checkout.lstat())
            except (OSError, ValueError, RuntimeError) as error:
                self.exclusions.append(dict(path=str(checkout), reason=str(error)))
                row["blockers"].append("Unavailable checkout")
                continue
            for name, category in (("bin", "build"), ("obj", "intermediate"), (".tools", "dependency"),
                                   ("vendor", "dependency"), ("artifacts", "test"), ("projects", None), ("tests", None)):
                self.scan(groups, checkout / name, category, optional=True)
            self.consumers(row, groups)
            row["blockers"].extend(self.markers)
            if any(Path(item["path"]).is_relative_to(checkout) for item in self.exclusions):
                row["blockers"].append("Incomplete inventory")
            row["groups"] = list(groups.values())
        warnings = [dict(scope=scope, path=str(path), logicalBytes=size)
                    for (scope, path), size in self.sizes.items() if size >= REVIEW_LIMITS[scope]]
        pending = self.commitments()
        if not self.details:
            sizes = Counter()
            for row in self.checkouts:
                for group in row["groups"]:
                    sizes[group["category"]] += group["logicalBytes"]
            sizes["sharedCaches"] = sum(group["logicalBytes"] for group in shared.values())
            reserved = {item["run"] for volume in self.volumes.values() for item in volume["reservations"]}
            return dict(checkouts=len(self.checkouts), logicalBytes=sizes,
                        freeBytes={device: volume["freeBytes"] for device, volume in self.volumes.items()},
                        reservations=None if pending is None else len(reserved),
                        pending=None if pending is None else len(pending), retirements=len(self.retirements),
                        blockedCheckouts=sum(bool(row["blockers"]) for row in self.checkouts),
                        exclusions=len(self.exclusions), evidenceReview=len(warnings),
                        note="Sampled totals only. Use --details to inspect gaps and holds. No retirement authority.")
        for row in self.checkouts:
            self.estimate(row, pending)
        return dict(pending=pending, retirements=self.retirements, evidenceReview=warnings, checkouts=self.checkouts,
                    shared=dict(groups=list(shared.values()), retention="Shared SDK and package caches"),
                    volumes=self.volumes, exclusions=self.exclusions,
                    limitations="Values sampled separately. Distinct bytes charge hard links to the first group. "
                                "Null allocation means unavailable. Potential counts measured single-link "
                                "Desktop and HTTP cache allocations with receipt and inventory present, "
                                "subject to full verification. Excludes Git metadata and source files. "
                                "No retirement authority.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--details", action="store_true", help="Include paths, blockers and potential allocations")
    print(json.dumps(Overview(details=parser.parse_args().details).report(), indent=2))
