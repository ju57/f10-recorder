"""Offline comparison of a completed CI attempt. No workflow outputs."""
from dataclasses import dataclass
import json
import re
import subprocess
import sys

WORKFLOW = "c755505b59125a09cb14e51ce9acc6198d1fbb6b"

ROUTE = "Classify changes and validate Markdown"
DRAFT = "Draft quality checks"
PORTABLE = "Portable suite"
DESKTOP = "Windows suite (desktop-calibration)"
WORKER = "Windows suite (worker-storage-audio)"
GATES = ("Core checks (Ubuntu)", "Windows build")


@dataclass(frozen=True)
class Revision:
    run: int
    attempt: int
    head: str
    base: str
    merge: str
    event: str
    action: str
    ref: str
    workflow: str
    draft: bool = False
    force: bool = False


def expected_jobs(revision, selection):
    light = revision.draft and not revision.force
    full = selection == "full" and not light
    ready = revision.event == "pr" and revision.attempt == 1 and not revision.draft
    jobs = {ROUTE: "success", DRAFT: "success" if light else "skipped",
            PORTABLE: "success" if full else "skipped"}
    if full:
        jobs.update({DESKTOP: "success", WORKER: "success"})
    else:
        # Observed in ready docs 50288159462 and draft 50287374009.
        jobs["Windows suite (${{ matrix.group }})"] = "skipped"

    return jobs, ready


def valid_revision(revision):
    if type(revision) is not Revision or revision.workflow != WORKFLOW:
        return False
    if any(type(n) is not int or n < 1 for n in (revision.run, revision.attempt)):
        return False
    if any(type(v) is not bool for v in (revision.draft, revision.force)):
        return False
    if any(not isinstance(sha, str) or not re.fullmatch("[0-9a-f]{40}", sha)
           or sha == "0" * 40 for sha in (revision.head, revision.base, revision.merge)):
        return False
    if revision.event not in ("pr", "main", "tag", "manual"):
        return False
    if revision.event != "pr" and (revision.draft or revision.force):
        return False
    if not isinstance(revision.ref, str):
        return False
    if revision.event == "pr":
        if not re.fullmatch(r"refs/pull/[1-9][0-9]*/merge", revision.ref):
            return False
        if revision.action not in ("opened", "synchronize", "reopened", "ready_for_review",
                                   "converted_to_draft", "labeled", "unlabeled"):
            return False
        if revision.action == "ready_for_review" and revision.draft:
            return False
        if revision.action == "converted_to_draft" and not revision.draft:
            return False
    elif (revision.action != "" or revision.head != revision.merge
          or (revision.event in ("tag", "manual") and revision.base != revision.head)
          or (revision.event == "main" and revision.ref != "refs/heads/main")
          or (revision.event == "tag" and not re.fullmatch("refs/tags/.+", revision.ref))
          or not re.fullmatch("refs/(heads|tags)/.+", revision.ref)):
        return False
    return True


def collect(revision, page):
    jobs = {}
    ids = set()
    total = None
    # Even at one job per page the pinned workflow has at most seven jobs.
    for number in range(1, 8):
        batch = page(revision.run, revision.attempt, number)
        if not isinstance(batch, dict) or type(batch.get("total_count")) is not int:
            raise ValueError("invalid page")
        if total is None:
            total = batch["total_count"]
        if not 1 <= total <= 7 or batch["total_count"] != total:
            raise ValueError("unexpected job count")
        if not isinstance(batch.get("jobs"), list) or not batch["jobs"]:
            raise ValueError("incomplete page")
        for job in batch["jobs"]:
            if (not isinstance(job, dict) or type(job.get("id")) is not int
                    or job["id"] < 1 or job["id"] in ids
                    or not isinstance(job.get("name"), str) or job["name"] in jobs
                    or type(job.get("run_id")) is not int or job["run_id"] != revision.run
                    or type(job.get("run_attempt")) is not int or job["run_attempt"] != revision.attempt
                    or job.get("head_sha") != revision.head or job.get("status") != "completed"):
                raise ValueError("ambiguous job")
            ids.add(job["id"])
            jobs[job["name"]] = job.get("conclusion")
        if len(jobs) == total:
            return jobs
        if len(jobs) > total:
            break
    raise ValueError("invalid pagination")


def local_classifier(kind, base, head):
    """Use the reviewed local checkout at repository root with complete history."""
    path = "tools/ci-classifier/classify.py"
    try:
        policy = subprocess.check_output(["git", "rev-parse", base + ":" + path])
        if policy != subprocess.check_output(["git", "hash-object", path]):
            raise ValueError("policy drift")
        result = json.loads(subprocess.check_output(
            [sys.executable, "-I", "-B", path, kind, base, head]))
    except subprocess.CalledProcessError as error:
        raise ValueError("classification unavailable") from error
    if not isinstance(result, dict) or result.get("head") != head:
        raise ValueError("unexpected classifier response")
    return result["base"], result["classification"]


def selection_for(revision, classify):
    """Trusted classifier must raise on missing history or policy drift."""
    if revision.event in ("manual", "tag"):
        return "full"
    kind = "pr" if revision.event == "pr" else "push"
    start, selection = classify(kind, revision.base, revision.head)
    if not isinstance(start, str) or not re.fullmatch("[0-9a-f]{40}", start) or start == "0"*40:
        raise ValueError("invalid start")
    if selection not in ("full", "docs-only"):
        raise ValueError("invalid classification")
    if start != revision.base:
        if kind != "pr":
            raise ValueError("invalid push range")
        base, merged = classify("push", revision.base, revision.merge)
        if base != revision.base or merged not in ("full", "docs-only"):
            raise ValueError("invalid merge range")
        if merged == "full":
            selection = "full"
    return "full" if revision.force else selection


def observe(revision, current, page, classify, status, conclusion, reported):
    """Return observation state, independent verdict and both legacy verdicts."""
    unknown = (None, None)
    if not valid_revision(revision):
        return "invalid", None, unknown
    if status in ("queued", "in_progress", "waiting", "pending", "requested") and conclusion is None:
        return "pending", None, unknown
    if status != "completed" or conclusion not in ("success", "failure", "cancelled"):
        return "invalid", None, unknown
    cancelled = conclusion == "cancelled"
    try:
        jobs = collect(revision, page)
    except (OSError, ValueError, LookupError):
        if cancelled:
            return "cancelled", False, unknown
        return "incomplete", None, unknown

    selection = None
    if not cancelled:
        try:
            selection = selection_for(revision, classify)
        except (OSError, ValueError, LookupError):
            pass  # Keep both observed gate outcomes on classification failure.
    try:
        latest = current()
    except (OSError, ValueError, LookupError):
        return "incomplete", None, unknown
    if not valid_revision(latest) or latest != revision:
        return "stale", None, unknown
    expected, ready = expected_jobs(revision, selection)
    prefix = "" if ready else "Diagnostic / "
    contexts = [prefix + gate for gate in GATES]
    gates = tuple(jobs.pop(name) == "success" if name in jobs else None for name in contexts)
    if cancelled:
        return "cancelled", False, gates
    if selection is None:
        return "unclassified", False, gates
    passed = reported == selection and jobs == expected
    return "ready" if ready else "diagnostic", passed, gates
