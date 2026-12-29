"""Advisory C# project reachability for one committed F10 tree."""
import hashlib
import json
import os
import posixpath
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict, deque
from pathlib import Path

# Reviewed 6cfb5a5 predates PacketMeasurement, Metrics and the storage generator.
# A missing project alone could also indicate incomplete input.
PRE_PACKET = "07fca72a9fd736f47625f715ef84207a81a1ae976321bab9e5402273ab65fb64"
PRE_PACKET_BUILD = {
    "build-avalonia.ps1": "112ca8f1280c0cc207e121890ad6aa0a0f350f7a",
    "projects/F10Recorder.Desktop/F10Recorder.Desktop.csproj": "fc2cc65927e4459a9c15898775204c219eabb352",
    "projects/F10Recorder.Windows/F10Recorder.Windows.csproj": "9d585643681f60abb968e5bc3dd21e7c4472b33e",
}
PACKET = "tests/PacketMeasurement/PacketMeasurement.csproj"
METRICS = "tests/Metrics/Metrics.csproj"
STORAGE_BUILD = ("projects/Directory.Build.targets", "projects/ReplayStorageGenerator.cs")


def snapshot_digest(files):
    rows = (f"{oid}\t{path}\n" for path, oid in sorted(files.items())
            if not path.startswith("tools/project-impact/"))
    return hashlib.sha256("".join(rows).encode()).hexdigest()


def git_executable():
    # Windows can search the current checkout before PATH for bare executables.
    name = "git.exe" if os.name == "nt" else "git"
    for folder in os.get_exec_path():
        candidate = Path(folder) / name
        if candidate.is_absolute() and candidate.is_file() and os.access(candidate, os.X_OK):
            return str(candidate)
    raise OSError("Git missing from absolute PATH entries")


def git(*args):
    return subprocess.check_output(
        [git_executable(), "--no-lazy-fetch", "--no-replace-objects", *args],
        stderr=subprocess.DEVNULL, timeout=30,
    )


def snapshot(revision="HEAD"):
    entries = git("ls-tree", "-rz", "--full-tree", revision).split(b"\0")
    if entries.pop() or not entries:
        raise ValueError("incomplete Git tree")
    files = {}
    seen = {}
    for entry in entries:
        header, name = entry.split(b"\t", 1)
        mode, kind, oid = header.split()
        path = name.decode("utf-8")
        if mode not in (b"100644", b"100755") or kind != b"blob":
            raise ValueError(f"non-regular entry: {path}")
        if path in files or not re.fullmatch(r"[A-Za-z0-9_./-]+", path):
            raise ValueError(f"ambiguous entry: {path}")
        prefix = ""
        for part in path.split("/"):
            prefix = f"{prefix}/{part}" if prefix else part
            entry_type = (prefix, prefix == path)
            if (not part or part.endswith(".") or
                    seen.setdefault(prefix.lower(), entry_type) != entry_type):
                raise ValueError(f"ambiguous tree prefix: {prefix}")
        files[path] = oid.decode("ascii")
    return files


def reviewed_inputs():
    pins = {}
    for line in Path(__file__).with_name("inputs.txt").read_text("ascii").splitlines():
        oid, path = line.split("\t")
        if not re.fullmatch("[0-9a-f]{40}", oid) or path in pins:
            raise ValueError("invalid input inventory")
        pins[path] = oid
    return pins


def build_input(path):
    # The shared target compiles the generator directly, outside a project.
    if path in STORAGE_BUILD:
        return True
    name = posixpath.basename(path).lower()
    return name.endswith(("proj", ".props", ".targets", ".rsp", ".globalconfig",
                          ".ruleset", ".sln", ".slnx")) or name in {
        "global.json", ".editorconfig", "nuget.config", "build-avalonia.ps1"
    }


def graph(files):
    pins = reviewed_inputs()
    if PACKET not in files and snapshot_digest(files) == PRE_PACKET:
        pins.update(PRE_PACKET_BUILD)
        del pins[PACKET]
        del pins[METRICS]
        for path in STORAGE_BUILD:
            del pins[path]
    actual = {p: oid for p, oid in files.items() if build_input(p)}
    drift = sorted(p for p in pins.keys() | actual.keys() if pins.get(p) != actual.get(p))
    if drift or not pins:
        raise ValueError("review build input drift: " + ", ".join(drift))

    # Only parse reviewed blobs. Never evaluate MSBuild or open Include paths.
    projects = sorted(p for p in pins if p.endswith(".csproj"))
    owners = defaultdict(list)
    consumers = defaultdict(list)
    for project in projects:
        folder = posixpath.dirname(project)
        root = ET.fromstring(git("cat-file", "blob", pins[project]))
        for tag in ("Compile", "ProjectReference"):
            for item in root.iter(tag):
                target = posixpath.normpath(posixpath.join(folder, item.attrib["Include"]))
                if tag == "ProjectReference":
                    if target not in projects:
                        raise ValueError(f"missing reference: {target}")
                    consumers[target].append(project)
                else:
                    if target not in files:
                        raise ValueError(f"missing linked source: {target}")
                    owners[target].append((project, "linked Compile"))
        defaults = [p for p in files if p.startswith(folder + "/") and p.endswith(".cs")]
        if not defaults:
            raise ValueError(f"missing default sources: {folder}")
        for path in defaults:
            parts = path[len(folder) + 1:].split("/")
            if any(part.startswith(".") or part.lower() in {"bin", "obj"} for part in parts):
                raise ValueError(f"ambiguous default source: {path}")
            owners[path].append((project, "default Compile"))
    return projects, owners, consumers


def analyze(files, paths):
    projects, owners, consumers = graph(files)
    affected = {}
    unknown = []
    if not paths:
        unknown.append("no paths supplied")
    for path in paths:
        if build_input(path):
            unknown.append(f"shared or project build input: {path}")
        elif path not in owners:
            unknown.append(f"absent, ambiguous or unmapped: {path}")
        else:
            queue = deque((project, f"{reason}: {path}") for project, reason in owners[path])
            visited = set()
            while queue:
                project, reason = queue.popleft()
                if project in visited:
                    continue
                visited.add(project)
                affected.setdefault(project, []).append(reason)
                queue.extend((child, f"references {project} via change to {path}")
                             for child in consumers[project])
    if unknown:
        for project in projects:
            affected.setdefault(project, []).append("uncertain input")
    return {"affected": affected, "uncertainty": unknown}


def main(paths):
    try:
        report = analyze(snapshot(), paths)
    except (OSError, ValueError, KeyError, ET.ParseError, subprocess.SubprocessError) as error:
        report = {"affected": "all projects", "uncertainty": [str(error)]}
    print(json.dumps(report, indent=2, sort_keys=True))
    return 2 if report["uncertainty"] else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
