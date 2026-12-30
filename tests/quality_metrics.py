"""Offline advisory report. Run from the checkout root."""
from collections import Counter
import hashlib
import json
from pathlib import Path
from sdk_host import sdk_host
import re
import subprocess

from lint_csharp import new_files


def inventory():
    tracked = set(subprocess.check_output(
        ["git", "ls-files", "-z", "--", "projects", "src"]).decode().split("\0"))
    projects = {}
    packages = {}
    for project in sorted(p for p in tracked if p.endswith(".csproj")):
        items = json.loads(subprocess.check_output([
            sdk_host(), "msbuild", project, "-p:Configuration=Release",
            "-getItem:Compile,PackageReference"]))["Items"]
        name = Path(project).stem.removeprefix("F10Recorder.")
        paths = {Path(item["FullPath"]).relative_to(Path.cwd()).as_posix()
                 for item in items["Compile"]}
        projects[name] = paths & tracked
        packages[name] = sorted(item["Identity"] + "@" + item.get("Version", "?")
                                for item in items["PackageReference"]
                                if item.get("IsImplicitlyDefined") != "true")
    return projects, packages


def analyze(paths):
    data = subprocess.check_output(
        [sdk_host(), "tests/Metrics/bin/Release/net10.0/Metrics.dll"],
        input="".join(path + "\n" for path in sorted(paths)), encoding="utf-8")
    rows = {row["path"]: row for row in map(json.loads, data.splitlines())}
    if rows.keys() != paths:
        raise ValueError("Incomplete source metrics")
    for path, row in rows.items():
        source = Path(path).read_text(encoding="utf-8-sig")
        row["nullable"] = source.startswith("#nullable enable\n") and not re.search(
            r"^\s*#\s*nullable\b", source.partition("\n")[2], re.MULTILINE)
    return rows


def baseline(path):
    if not path.exists():
        return None
    return [line.split()[:2] for line in path.read_text().splitlines() if line.strip()]


def report(projects, packages, rows, formatted, findings):
    output = ["Advisory C# metrics | tracked Release inputs",
              "Project | files | nullable | format scope | suppressions | baseline | methods | obsolete/direct | test coverage"]
    examples = []
    for name, paths in [*projects.items(), ("Unique", set(rows))]:
        counts = "unavailable"
        if findings is not None:
            rules = Counter(rule for rule, path in findings if path in paths)
            counts = ", ".join(f"{key}={rules[key]}" for key in sorted(rules)) or "0"
        methods = [(path, method) for path in sorted(paths) for method in rows[path]["methods"]]
        nullable = sum(rows[p]["nullable"] for p in paths)
        suppressions = sum(rows[p]["suppressions"] for p in paths)
        deps = packages.get(name, sorted(set().union(*packages.values())))
        obsolete = f"unavailable/{len(deps)}" if deps else "0/0"
        output.append(f"{name} | {len(paths)} | {nullable} | {len(paths & formatted)} | "
                      f"{suppressions} | {counts} | {len(methods)} | {obsolete} | unavailable")
        if name == "Unique":
            continue
        if deps:
            examples.append(f"{name} direct packages: {', '.join(deps)}")
        for metric in ("complexity", "nesting", "lines", "parameters"):
            if methods:
                path, method = max(methods, key=lambda pair: pair[1][metric])
                examples.append(f"{name} {metric}={method[metric]} "
                                f"{path}:{method['line']} {method['name']}")
            else:
                examples.append(f"{name} {metric} unavailable")
    return "\n".join(output + ["", "Advisory maxima"] + examples)


if __name__ == "__main__":
    projects, packages = inventory()
    rows = analyze(set().union(*projects.values()))
    formatted = {p.as_posix() for p in new_files()}
    findings = baseline(Path("tests/Guards/baseline.txt"))
    result = report(projects, packages, rows, formatted, findings) + "\n"
    print(result, end="")
    print("Report SHA-256", hashlib.sha256(result.encode()).hexdigest())
