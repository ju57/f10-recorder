"""Compare committed CI inputs offline. Run from the repository root."""
import argparse
from collections import Counter
from fnmatch import fnmatchcase
from pathlib import Path
import re
import subprocess

BASE = "9259dc2aa20fc48dd85e11c94d0c8b7027df0669"
WORKFLOW = ".github/workflows/ci.yml"
MAP = Path(__file__).with_name("commands.md")


def git(*args):
    return subprocess.check_output(["git", *args], encoding="utf-8")


def entries(source):
    # Fixed syntax of the pinned workflow only. Whole-blob comparison below
    # also rejects changes outside this deliberately narrow command grammar.
    step = 0
    for number, line in enumerate(source.splitlines(), 1):
        if line.startswith(("      - name:", "      - uses:")):
            step += 1
        command = line.strip().removeprefix("run: ").removeprefix("- uses: ")
        if command.startswith(("actions/", "python ", "python3 ", "dotnet ", "./tests/")):
            yield step, number, command


def compare(expected, actual):
    # An inserted step renumbers later commands without removing them.
    old = Counter(command for _, command in expected)
    new = Counter(command for _, command in actual)
    for label, delta in (("missing", old - new), ("extra", new - old)):
        print(label, delta.total())
        for item, count in delta.items():
            print(count, item)
    print("duplicate commands within steps", len(actual) - len(set(actual)))
    if expected != actual:
        print("Ordered step/command sequence differs")
    return expected == actual


def check_inputs(rows):
    files = set(git("ls-tree", "-r", "--name-only", BASE).splitlines())
    selectors = {"WorkerChecks": set(), "MigrationTests": set()}
    scripts = set()
    discovery = []
    for _, _, command in rows:
        scripts.update(re.findall(r"tests/[\w-]+\.(?:py|ps1)", command))
        pattern = re.search(r"discover -s (\S+) -p '?([^' ]+)", command)
        if pattern:
            folder, name = pattern.groups()
            matches = [f for f in files if fnmatchcase(f, folder + "/" + name)]
            if not matches:
                raise SystemExit("Empty discovery pattern " + name)
            discovery.extend(matches)
        for project in selectors:
            if project in command and " -- " in command:
                selectors[project].update(re.findall(r"--[\w-]+", command.split(" -- ")[1]))
    if scripts - files:
        raise SystemExit(f"Missing scripts {scripts - files}")
    print(len(scripts), "direct scripts,", len(discovery), "discovery matches including repeats")
    for name in ("test_confirmation_package.py", "replay-confirmation-pure-checks.ps1", "pilot-storage.ps1"):
        source = git("show", BASE + ":tests/" + name)
        selectors["WorkerChecks"].update(re.findall(
            r"--(?:replay-[\w-]+|pilot-[\w-]+)-checks", source))
    for project, names in selectors.items():
        sources = ["Program"]
        if project == "WorkerChecks":
            sources += ["PlaybackRecoveryChecks", "ReplayPlaybackSwitch",
                        "PilotStageRunner", "PilotStorageObservation"]
        code = "\n".join(git("show", f"{BASE}:projects/F10Recorder.{project}/{s}.cs")
                         for s in sources)
        missing = sorted(name for name in names if f'"{name}"' not in code)
        print(project, len(names), "distinct switches, missing literals", missing)
        if missing:
            raise SystemExit(1)


def controls(source, expected):
    print("renumber only")
    if compare(expected, [(step + 1, entry) for step, entry in expected]):
        raise SystemExit("Undetected step movement")
    command = next(line for line in source.splitlines(True) if "--playback-packets " in line)
    for label, replacement in (("omission", ""), ("duplicate", command * 2),
                               ("selector", command.replace("--playback-packets", "--wrong"))):
        print(label)
        altered = source.replace(command, replacement, 1)
        if compare(expected, [(s, c) for s, _, c in entries(altered)]):
            raise SystemExit("Undetected " + label)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("revision", nargs="?", default="HEAD")
    parser.add_argument("--controls", action="store_true")
    args = parser.parse_args()
    target = git("rev-parse", "--verify", "--end-of-options", args.revision + "^{commit}").strip()
    print("candidate", target)
    original = git("show", BASE + ":" + WORKFLOW)
    current = git("show", target + ":" + WORKFLOW)
    rows = list(entries(original))
    lines = MAP.read_text(encoding="utf-8").splitlines()[4:]
    mapped = []
    groups = Counter()
    for line in lines:
        step, group, location, command = line.strip("| ").split(" | ")
        groups[group] += 1
        mapped.append((int(step), int(location), command[1:-1]))
    print(len(rows), "entries", len({s for s, _, _ in rows}), "steps", groups)
    if mapped != rows or {s for s, _, _ in rows} != set(range(1, 72)):
        raise SystemExit("Map differs from pinned entries or misses steps")
    expected = [(s, c) for s, _, c in rows]
    check_inputs(rows)
    if args.controls:
        controls(original, expected)
    print("candidate comparison")
    actual = [(s, c) for s, _, c in entries(current)]
    match = compare(expected, actual)
    # Include nested launchers, discovery additions, linked sources and locks.
    changes = git("diff", "--no-renames", "--name-status", BASE, target, "--",
                  WORKFLOW, ".github/scripts", "tests", "projects", "src", "global.json")
    print("changed paths", len(changes.splitlines()))
    if changes:
        print(changes)
    if not match or changes or current != original:
        raise SystemExit("Drift requires review")


if __name__ == "__main__":
    main()
