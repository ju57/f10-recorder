"""Report hypothetical suite exclusions. Never write workflow outputs."""
import re
import sys
from pathlib import Path, PurePosixPath

if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parent))
import impact

# Reviewed #201 allocation before and after the advisory route addition.
WORKFLOW = ".github/workflows/ci.yml"
REVIEWED = {"c755505b59125a09cb14e51ce9acc6198d1fbb6b",
            "47b45dd73aa5688b02f6af1fd62939b8f2da2527"}
PORTABLE = "core-ubuntu"
DESKTOP = "desktop-calibration"
WORKER = "worker-storage-audio"
SUITES = {
    PORTABLE: {"F10Recorder.CoreChecks", "Metrics"},
    DESKTOP: {"F10Recorder.Desktop", "F10Recorder.MigrationTests", "Guards",
              "F10Recorder.WorkerChecks"},
    WORKER: {"F10Recorder.WorkerChecks", "F10Recorder.LoopbackChecks"},
}

# CI copies shadow.py from the trusted base. Keep this pin here so the
# advisory route needs no extra checkout or workflow input.
WORKER_SCRIPT_DIGEST = "f5bd26e72c4a151bd4991802255788e179e4575f1479aae60206e1d173489829"


def worker_scripts(files):
    inputs = {}
    for path, oid in files.items():
        name = PurePosixPath(path.lower())
        # Step 16 reads every tests/**/*.ps1, including the wrappers in
        # steps 70 and 71. Python discovery and imports can also load new
        # modules from tests/ or from the checkout root (python -m).
        under_tests = name.parts[0] == "tests"
        root_module = len(name.parts) == 1 or (
            len(name.parts) == 2 and name.name.startswith("__init__.")
        )
        python_input = name.suffix in {".py", ".pyc", ".pyd"}
        # rglob("*.ps1") also matches a bare .ps1 and directories.
        powershell_input = under_tests and any(part.endswith(".ps1") for part in name.parts[1:])
        if powershell_input or (python_input and (under_tests or root_module)):
            inputs[path] = oid
    return inputs


def changed(start, end):
    raw = impact.git("diff-tree", "-r", "--raw", "--no-abbrev", "--no-commit-id",
                     "--no-relative", "--no-renames", "--no-ext-diff", "--no-textconv",
                     "--ignore-submodules=none", "-z", start, end, "--")
    fields = raw.split(b"\0")
    if fields.pop() or not fields or len(fields) % 2:
        raise ValueError("empty or incomplete range")
    paths = []
    for header, path in zip(fields[::2], fields[1::2]):
        # A move includes a deletion. Never infer safety from its destination.
        if not re.fullmatch(rb":100644 100644 [0-9a-f]{40} [0-9a-f]{40} M", header):
            raise ValueError("addition, removal, move or mode change")
        paths.append(path.decode("ascii"))
    return paths


def projects(files, paths):
    if files.get(WORKFLOW) not in REVIEWED:
        raise ValueError("workflow drift")
    if impact.snapshot_digest(worker_scripts(files)) != WORKER_SCRIPT_DIGEST:
        raise ValueError("worker script drift")
    result = impact.analyze(files, paths)
    if result["uncertainty"]:
        raise ValueError("unmapped or shared input")
    names = {Path(p).stem for p in result["affected"]}
    covered = set.union(*SUITES.values())
    if not names or names - covered - {"F10Recorder.Windows", "F10Recorder.Core"}:
        raise ValueError("unreviewed project")
    return names


def decide(revisions):
    # The trusted router supplies merge-base..head and, for diverged PRs,
    # base..merge. Push uses before..after. Validate both trees of every pair.
    if len(revisions) not in (2, 4) or impact.git("rev-parse", "--is-shallow-repository") != b"false\n":
        raise ValueError("incomplete history")
    for sha in revisions:
        if not re.fullmatch("[0-9a-f]{40}", sha) or impact.git("cat-file", "-t", sha) != b"commit\n":
            raise ValueError("invalid endpoint")
    affected = set()
    for start, end in zip(revisions[::2], revisions[1::2]):
        paths = changed(start, end)
        for sha in (start, end):
            affected.update(projects(impact.snapshot(sha), paths))
    return decisions(affected)


def decisions(affected):
    keep = {PORTABLE: "repository lint and metrics", DESKTOP: "repository Guards"}
    for suite, roots in SUITES.items():
        matches = sorted(roots & affected)
        if matches:
            keep[suite] = ", ".join(matches)
    return keep


def report(revisions):
    try:
        keep = decide(revisions)
        status = 0
    except ValueError:
        status = 2
        # Never echo candidate-controlled paths in a workflow summary.
        keep = dict.fromkeys(SUITES, "uncertain range, graph or coverage")
    print("Shadow v1 (all checks still required)\n")
    for suite in SUITES:
        reason = "keep for " + keep[suite] if suite in keep else "propose exclusion, no affected root"
        print(f"- {suite} - {reason}")
    return status


if __name__ == "__main__":
    sys.exit(report(sys.argv[1:]))
