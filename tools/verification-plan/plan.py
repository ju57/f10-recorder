"""Print an advisory checklist from trusted local Git objects only."""
import argparse
import json
import re
import subprocess
import sys

EFFECTS = "tests/test-effects.md"
LAUNCH = "tests/verification-launch.ps1"
CI = ".github/workflows/ci.yml"
STANDARDS = "docs/coding-standards.md"
MARKDOWN = "tools/markdown-validator/README.md"
INVENTORIES = ("docs/research/profile-migration-coverage.md",
               "docs/research/ci-inventory/commands.md")

# A path can affect several claims. Only the reviewer knows which observation is missing.
CLAIMS = {
    "notice": ("offline", "--notice-fixture",
               "Use --plan then --check for policy and timing logic. Visibility remains open."),
    "retained-save": ("offline", "--window-retained-plan",
                      "Use verified closed window or display segments. Loss is simulated."),
    "capture-status": ("offline", "`capture-status.ps1`",
                       "Check freshness and status with controlled observations before recording."),
    "storage": ("offline", "Capacity, catalog, storage observation and admission",
                "Start with controlled catalog and capacity checks. Live storage qualification remains open."),
    "notice-exclusion": ("functional", "--notice-measure-plan",
                         "One attended close. Check saved pictures during the first card. Worker latency remains open."),
    "window-minimize": ("functional", "--window-minimize-plan",
                        "One silent sample to observe the controller stopping. Restore and worker recovery remain open."),
    "window-close": ("functional", "--window-measure-plan",
                     "Use close for one controlled loss and closed Save. No live worker Save."),
    "window-restore": ("functional", "--window-measure-plan",
                       "Use restore for two sessions on the same window. Worker recovery remains open."),
    "worker": ("qualification", "`worker.ps1`",
               "Check the actual worker and target profile. Verify the launch path for the requested source."),
    "window-worker": ("qualification", "`window-capture.ps1`",
                      "Check the live Window mode. Monitor measurements cannot cover a window."),
    "benchmark": ("qualification", "Game benchmark / lineage",
                  "Review the prospective plan. Storage reuse cannot transfer performance results."),
}
CALIBRATION = {
    "offline": "No new acquisition or calibration for this check.",
    "functional": "Only the named private diagnostic can use its test budget here. No qualification credit.",
    "qualification": "Review docs/storage-admission.md#reuse-after-rebuilding-the-recorder for applicable exact "
                     "or compatible measurements. Keep normal runtime admission. A rebuild alone never justifies "
                     "recalibration. Diagnose missing proof and free-space failures separately.",
}


def verification(claims, routes, gaps):
    results = []
    for claim in dict.fromkeys(claims):
        level, key, observation = CLAIMS[claim]
        token = f"`{key}`" if key.startswith("--") else key
        rows = []
        for line in routes.splitlines():
            if line.startswith("| "):
                area = line.split("|")[1].strip()
                if area == token or (key.startswith("--") and token in area):
                    rows.append(line)
        if len(rows) != 1:
            gaps.append(f"Missing or ambiguous route for {claim}. Check {EFFECTS} before proceeding.")
            continue
        results.append(dict(claim=claim, level=level, route=rows[0], observation=observation,
                            calibration=CALIBRATION[level]))
    return results


def git(*args):
    return subprocess.check_output(
        ["git", "--no-pager", "--no-lazy-fetch", "--no-replace-objects", *args],
        stderr=subprocess.PIPE, input=b'', timeout=30)


def commit(ref):
    return git("rev-parse", "--verify", "--end-of-options", ref + "^{commit}").decode().strip()


def changes(base, tip):
    # Deletion + addition keeps both names even without rename detection.
    raw = git("diff-tree", "-r", "--no-commit-id", "--no-renames", "--no-ext-diff",
              "--no-textconv", "--ignore-submodules=none", "--name-only", "-z", base, tip, "--")
    return [p.decode("utf-8", "surrogateescape") for p in raw.split(b"\0") if p]


def section(source, heading):
    lines = source.splitlines()
    if lines.count(heading) != 1:
        return ""
    start = lines.index(heading) + 1
    end = next((i for i in range(start, len(lines)) if lines[i].startswith("## ")), len(lines))
    return "\n".join(lines[start:end]).strip()


def launch_effects(source):
    return [line.strip() for line in source.splitlines()
            if any(key in line for key in ("UiWindows=", "DesktopPixels=", "StartupWrites="))]


def impact_projects(report):
    if not isinstance(report, dict) or report.get("uncertainty") != []:
        raise ValueError
    projects = report.get("affected")
    if not isinstance(projects, dict) or not projects:
        raise ValueError
    for name, reasons in projects.items():
        if (not name.strip() or not isinstance(reasons, list) or not reasons
                or not all(isinstance(reason, str) and reason.strip() for reason in reasons)):
            raise ValueError
    return projects


def plan(paths, revisions, impact, claims=()):
    gaps = []
    compare = 'BASE and TIP'
    head = None
    try:
        head = commit("HEAD")
        if revisions:
            base, tip = map(commit, revisions)
            paths = changes(base, tip)
            compare = f"-Base {base} -Candidate {tip}"
            if tip != head:
                gaps.append("Range ends outside HEAD. Compare both snapshots manually.")
    except (OSError, subprocess.SubprocessError, UnicodeError):
        gaps.append("Cannot resolve local history or diff. Recover the full change list.")
    if not paths:
        gaps.append("Empty or missing change list.")

    def read(path):
        if head:
            try:
                return git("cat-file", "blob", head + ":" + path).decode("utf-8").removeprefix("\ufeff")
            except (OSError, subprocess.SubprocessError, UnicodeError):
                pass
        gaps.append("Missing or unreadable at HEAD: " + path)
        return ""

    effects = read(EFFECTS)
    launch = read(LAUNCH)
    ci = read(CI)
    standards = read(STANDARDS)
    markdown = read(MARKDOWN)
    routes = section(effects, "## Route index")
    preview = section(effects, "## UI and capture preview")
    if (not routes or "-Plan" not in preview or not launch_effects(launch)
            or "run:" not in ci or "dotnet run" not in standards or "pwsh " not in markdown):
        gaps.append("Check source layout and restore missing route, launch or workflow details.")
    hints = ["Start with retained evidence and offline checks. Choose --claim by the missing observation. "
             "Review tests/experiment-contract.md#before-new-recordings before proposing capture or calibration."]
    for path in paths:
        if path.lower().endswith(".md"):
            hints.append("Review content, anchors and links. Use PowerShell 7.4+ and Markdig for " + MARKDOWN +
                         ". Replace the example revision pair with " + compare)
        elif path.lower().endswith(".cs"):
            hints.append("Inspect owning and linked .csproj files and consumers. Run source and product checks.")
            if re.fullmatch(r"src/[\w.-]+\.cs", path):
                hints.append(f'git grep -n -F "../../{path}" HEAD -- "*.csproj"')
        else:
            hints.append("Unclassified path. Trace callers, tooling and fixtures manually.")
        if re.search("notice|notification", path, re.I):
            hints.append("Review --claim notice first. Use --claim notice-exclusion only for missing footage evidence.")
        if re.search("capture|worker|window|audio|loopback|replay", path, re.I):
            hints.append("Review --claim capture-status or retained-save before live checks. For worker evidence "
                         "preview worker.ps1 and window-capture.ps1. Check Windows/NVENC, bin/ and artifacts/ outputs.")
    references = {path: read(path).splitlines() for path in INVENTORIES}
    if impact:
        try:
            data = sys.stdin.buffer.read() if impact == "-" else read(impact)
            references["impact"] = impact_projects(json.loads(data))
        except (OSError, ValueError, RecursionError):
            gaps.append("Missing, malformed or uncertain project impact.")
    else:
        gaps.append("No project impact supplied.")

    return {
        "scope": "PLAN ONLY. No permission granted. No CI exclusions. Guidance from committed HEAD only.",
        "head": head, "range": revisions, "paths": paths,
        "first_review": list(dict.fromkeys(hints)),
        "verification": verification(claims, routes, gaps),
        "fallback": ("FULL applicable checklist. Effects unknown until checked. Optional evidence cannot "
                     "prove freshness or complete coverage. Treat mixed, stale and ambiguous inputs as unknown."),
        "gaps": gaps,
        "manual": [
            "Confirm all paths including old names and local edits. Compare both revisions and review missing sources.",
            "Review content and links. Match affected projects, tools and fixtures against every workflow step and route.",
            "Use pinned global.json SDK and ./build-avalonia.ps1 for app builds. Restore may need network. "
            "Allow CPU, RAM, package cache, bin/obj and temporary files. Review OS, shells and setup steps below.",
            "Use fresh isolated artifacts/ roots instead of CI paths. Budget disk, scratch, retention and time per "
            "tests/artifact-lifecycle.md. Review each owning procedure and supported preview before native/UI work.",
            "Check UI, focus, shortcuts, startup, NVIDIA Replay, GPU, devices and cleanup. Preserve settings and holds.",
            "Stop on unknown effects. Follow docs/agents/issue-tracker.md#recording-permission. "
            "Verify the execution assignment, holds and current authorization for each screen and system audio "
            "batch, including retries. Obtain any required approval before launch. "
            "Microphone requires explicit opt-in. Coordinate unavoidable interference and manual steps. "
            "Review tests/experiment-contract.md before each bounded batch.",
        ],
        "local_commands": {
            MARKDOWN: [line for line in markdown.splitlines() if line.startswith("pwsh ")],
            STANDARDS: [line for line in standards.splitlines() if line.startswith(("python ", "dotnet "))],
            EFFECTS: preview.splitlines(),
            LAUNCH: launch_effects(launch),
        },
        "route_checklist": {EFFECTS: routes.splitlines()},
        "workflow_reference_only": {CI: ci.splitlines()},
        "unverified_references_only": references,
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--range", nargs=2, metavar=("BASE", "TIP"))
    parser.add_argument("--impact", help="Impact JSON from stdin (-) or a committed path at HEAD")
    parser.add_argument("--claim", action="append", choices=CLAIMS, default=[],
                        help="Review a specific observation. Repeat for independent criteria.")
    parser.add_argument("paths", nargs="*")
    args = parser.parse_args()
    if args.range and args.paths:
        parser.error("Choose either --range or explicit paths")
    print(json.dumps(plan(args.paths, args.range, args.impact, args.claim), indent=2))
