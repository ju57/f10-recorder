"""On-demand F10 dispatch observations. No mutations or ownership decisions."""
import argparse
from collections import Counter, defaultdict
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import subprocess
import sys

REPO = "ju57/f10-recorder"
BASE = f"repos/{REPO}/"
URL = f"https://github.com/{REPO}"
SHA = re.compile("[0-9a-f]{40}")
LOGIN = re.compile(r"[A-Za-z0-9-]+(?:\[bot\])?")


def run(*args):
    return subprocess.run(args, check=True, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL,
                          env=dict(os.environ, GH_PROMPT_DISABLED="1",
                                   GIT_NO_LAZY_FETCH="1"), timeout=45).stdout


def git(*args):
    return run("git", "--no-optional-locks", *args).decode("utf8", "surrogateescape")


def get(route):
    return json.loads(run("gh", "api", "--hostname", "github.com", "--method", "GET",
                          BASE + route))


def number(value):
    if type(value) is not int or value <= 0:
        raise ValueError
    return value


def checked(pattern, value):
    if not pattern.fullmatch(value):
        raise ValueError
    return value


ERRORS = (OSError, subprocess.SubprocessError, ValueError, TypeError, KeyError, AttributeError)


def pages(route, gaps, field=None):
    rows = []
    for page in range(1, 1001):
        try:
            separator = "&" if "?" in route else "?"
            data = get(f"{route}{separator}per_page=100&page={page}")
            batch = data[field] if field else data
            if not isinstance(batch, list) or not all(isinstance(x, dict) for x in batch):
                raise ValueError
            rows.extend(batch)
            if len(batch) < 100:
                if field and len(rows) != data["total_count"]:
                    raise ValueError
                return rows
        except ERRORS:
            gaps.append(f"unknown or incomplete {route} page {page}")
            return rows
    gaps.append(f"incomplete {route} page limit")
    return rows


def checkpoint(root, issue):
    path = root
    try:
        for part in ("artifacts", f"i{issue}", "STATUS.md"):
            path = path / part
            if root.is_symlink() or root.is_junction() or path.is_symlink() or path.is_junction():
                return "unsafe link"
        if not path.is_file():
            return None
        with path.open("rb") as stream:
            raw = stream.read(262145)
        if len(raw) > 262144:
            return "oversized"
        states = Counter()
        for line in raw.decode("utf-8-sig").splitlines():
            content = line.strip().removeprefix("|").removesuffix("|")
            cells = [x.strip().lower() for x in content.split("|")]
            if len(cells) < 2 or all(re.fullmatch(r":?-+:?", x) for x in cells):
                continue
            if cells[1] not in ("state", "status"):
                state = cells[1] or "unknown"
                states[state if state in ("unknown", "passed", "verified", "pending", "blocked",
                                          "unverified", "failed", "simulated only",
                                          "complete", "met") else "other"] += 1
        return dict(states) or "unparsed"
    except ERRORS:
        return "unreadable"


def local(gaps):
    branches = {}
    trees = []
    try:
        origin = git("remote", "get-url", "origin").strip()
        if origin.removesuffix(".git") not in (URL, f"git@github.com:{REPO}",
                                               f"ssh://git@github.com/{REPO}"):
            raise ValueError
        refs = git("for-each-ref", "--format=%(objectname) %(refname:short)", "refs/heads")
        for line in refs.splitlines():
            sha, name = line.split(" ", 1)
            branches[name] = sha
        for record in git("worktree", "list", "--porcelain", "-z").split("\0\0"):
            if not record:
                continue
            fields = dict(item.partition(" ")[::2] for item in record.split("\0"))
            if "bare" not in fields:
                trees.append((Path(fields["worktree"]), fields.get("branch", "")[11:],
                              fields.get("HEAD")))
    except ERRORS:
        gaps.append("unknown Git inventory or unexpected origin")
    return branches, trees


def changed(main, head, gaps):
    if not main or not head:
        gaps.append("unknown comparison revision")
        return set(), None
    try:
        behind = int(git("rev-list", "--count", f"{head}..{main}"))
        paths = git("diff", "--no-ext-diff", "--no-textconv", "--no-renames",
                    "--name-only", "-z", f"{main}...{head}")
        return set(paths.split("\0")) - {""}, behind
    except ERRORS:
        gaps.append("unknown Git comparison (missing commits or merge base)")
        return set(), None


def pr_mentions(body):
    return {int(x) for x in re.findall(re.escape(URL) + r"/pull/([1-9][0-9]{0,8})\b", body)}


def associations(events, gaps):
    result = set()
    for event in events:
        if event.get("event") not in ("cross-referenced", "connected", "disconnected"):
            continue
        source = event.get("source", {}).get("issue", {})
        if not source:
            gaps.append("unresolved timeline link")
        elif source.get("pull_request"):
            n = number(source["number"])
            if source.get("repository_url") == "https://api.github.com/" + BASE[:-1]:
                result.add(n)
            else:
                gaps.append("external or unknown PR source")
    return result


def pull(n, gaps):
    route = f"pulls/{n}"
    data = get(route)
    sha = checked(SHA, data["head"]["sha"])
    files = pages(route + "/files", gaps)
    if len(files) != data["changed_files"]:
        gaps.append(f"incomplete PR {n} paths")
    paths = {f[key] for f in files for key in ("filename", "previous_filename") if key in f}
    runs = pages(f"commits/{sha}/check-runs", gaps, "check_runs")
    statuses = pages(f"commits/{sha}/statuses", gaps)
    counts = Counter()
    for item in runs:
        state = item["conclusion"] or item["status"]
        counts[state if state in ("success", "failure", "neutral", "skipped", "cancelled",
                                  "timed_out", "action_required") else "pending/unknown"] += 1
    seen = set()
    for item in statuses:
        if item["context"] not in seen:
            seen.add(item["context"])
            counts[checked(re.compile("success|error|failure|pending"), item["state"])] += 1
    if not counts or set(counts) - {"success", "neutral", "skipped"}:
        gaps.append(f"PR {n} checks missing, pending or unsuccessful")
    return (dict(pr=n, head=sha, state="merged" if data["merged"] else
                 checked(re.compile("open|closed"), data["state"]), draft=data["draft"],
                 checks=dict(counts)), paths, data["head"]["ref"])


def inspect_issue(n, main, inventory):
    gaps = []
    row = dict(issue=n, github=f"{URL}/issues/{n}", pending=gaps, claims=[], prs=[],
               branches=[], checkpoints=[], children=[], blockers=[])
    route = f"issues/{n}"
    paths = set()
    mentions = set()
    try:
        info = get(route)
        if "pull_request" in info or info["number"] != n:
            raise ValueError
        row["state"] = checked(re.compile("open|closed"), info["state"])
        row["assigned"] = [checked(LOGIN, x["login"]) for x in info["assignees"]]
        mentions.update(pr_mentions(info.get("body") or ""))
        boxes = re.findall(r"^\s*[-*] \[([ xX])\]", info.get("body") or "", re.M)
        row["reported_tasks"] = dict(checked=len(boxes)-boxes.count(" "), unchecked=boxes.count(" "))
        if " " in boxes:
            gaps.append("unchecked issue tasks")
    except ERRORS:
        gaps.append("unknown issue metadata")
    for item in pages(route + "/sub_issues", gaps):
        try:
            child = number(item["number"])
            if item["url"] != f"https://api.github.com/{BASE}issues/{child}":
                raise ValueError
            row["children"].append(child)
        except ERRORS:
            gaps.append("external or unknown child")
    for item in pages(route + "/dependencies/blocked_by", gaps):
        try:
            blocker = number(item["number"])
            if item["url"] != f"https://api.github.com/{BASE}issues/{blocker}":
                raise ValueError
            state = checked(re.compile("open|closed"), item["state"])
            row["blockers"].append([blocker, state])
            if state == "open":
                gaps.append(f"open blocker {blocker}")
        except ERRORS:
            gaps.append("external or unknown blocker")
    claims = []
    for comment in pages(route + "/comments", gaps):
        try:
            mentions.update(pr_mentions(comment["body"]))
            if re.search(r"\b(claim(?:ing|ed|s)?|reserv(?:e|ed|ing)|handoff|yield(?:ed|ing)?)\b",
                         comment["body"], re.I):
                row["claims"].append(dict(author=checked(LOGIN, comment["user"]["login"]),
                                          comment=number(comment["id"])))
                claims.append(comment["body"])
        except ERRORS:
            gaps.append("unknown comment")
    if len(claims) > 1 or len(row.get("assigned", [])) > 1:
        gaps.append("possible ownership conflict")
    if not claims or not row.get("assigned"):
        gaps.append("incomplete ownership evidence")
    elif row["claims"][0]["author"] not in row["assigned"]:
        gaps.append("claim and assignment disagree")
    refs = set()
    heads = set()
    try:
        links = mentions | associations(pages(route + "/timeline", gaps), gaps)
        if len(links) > 1:
            gaps.append("ambiguous PR references")
        for pr in sorted(links):
            try:
                summary, files, ref = pull(pr, gaps)
                row["prs"].append(summary)
                refs.add(ref)
                heads.add(summary["head"])
                paths.update(files)
            except ERRORS:
                gaps.append(f"unknown PR {pr}")
    except ERRORS:
        gaps.append("incomplete PR links")
    branches, trees = inventory
    for index, (root, name, head) in enumerate(trees):
        report = checkpoint(root, n)
        if report is not None:
            row["checkpoints"].append(dict(tree=index, head=head, reported=report))
            if isinstance(report, str) or set(report) - {"passed", "verified", "complete", "met"}:
                gaps.append("checkpoint needs inspection")
    for index, (name, head) in enumerate(branches.items()):
        if not (re.search(rf"^(?:codex/)?(?:issue-?|i)?{n}(?:[-_/]|$)", name) or
                name in refs or name != "main" and any(re.search(r"(?<![\w/-])" + re.escape(name) + r"(?![\w/-])",
                                            body) for body in claims)):
            continue
        files, behind = changed(main, head, gaps)
        paths.update(files)
        attached = [i for i, t in enumerate(trees) if t[1] == name]
        row["branches"].append(dict(branch=index, head=head, trees=attached, behind=behind))
        if behind or (heads and head not in heads):
            gaps.append("possibly stale local branch")
        if not attached:
            gaps.append("no matching worktree")
    if not row["branches"] or not row["checkpoints"]:
        gaps.append("missing local branch or checkpoint")
    if len(row["branches"]) > 1 or len(row["checkpoints"]) > 1:
        gaps.append("ambiguous local state")
    attached_ids = {i for branch in row["branches"] for i in branch["trees"]}
    if any(item["tree"] not in attached_ids for item in row["checkpoints"]):
        gaps.append("checkpoint outside matching worktree")
    return row, paths


def report(root):
    gaps = []
    try:
        main = checked(SHA, get("commits/main")["sha"])
    except ERRORS:
        main = None
        gaps.append("unknown GitHub main")
    inventory = local(gaps)
    issues = {}
    owners = defaultdict(set)
    queue = [root]
    for n in queue:
        if n in issues:
            gaps.append(f"repeated child {n}")
            continue
        row, paths = inspect_issue(n, main, inventory)
        issues[n] = row
        queue.extend(row["children"])
        for path in paths:
            owners[path.casefold()].add(n)
    # Compare committed work in other checkouts even for a single-issue query.
    outside = defaultdict(set)
    if owners and main:
        for index, (_, _, head) in enumerate(inventory[1]):
            if head and head != main:
                files, _ = changed(main, head, gaps)
                for path in files:
                    outside[path.casefold()].add(index)
    for n, row in issues.items():
        own = {i for branch in row["branches"] for i in branch["trees"]}
        row["overlapping_trees"] = sorted({i for path in outside if n in owners[path]
                                           for i in outside[path] if i not in own})
        row["possible_overlap"] = sorted({other for group in owners.values()
                                          if n in group for other in group if other != n})
        if row["possible_overlap"] or row["overlapping_trees"]:
            row["pending"].append("possible path overlap")
    return dict(observed=datetime.now(timezone.utc).isoformat(), github_main=main,
                sources="GitHub REST, local Git refs/worktrees, reported STATUS.md tables",
                limits="Claims and PR references are candidates. Reports are unverified. "
                       "No consent, availability, abandonment or acceptance decision.",
                incomplete=gaps, issues=list(issues.values()))


def cli():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("issue", type=int)
    args = parser.parse_args()
    if not 0 < args.issue <= 2147483647:
        parser.error("expected a positive issue number")
    try:
        result = report(args.issue)
        print(json.dumps(result, indent=2))
        return int(bool(result["incomplete"] or any(x["pending"] for x in result["issues"])))
    except ERRORS:
        print("Incomplete status. Check Git, gh and repository access.", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(cli())
