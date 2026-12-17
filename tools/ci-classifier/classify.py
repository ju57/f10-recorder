"""Classify two immutable Git commits without checking out either tree."""

import json
import os
import re
import subprocess
import sys


# Exact paths reviewed as documentation. New inputs default to full CI.
REVIEWED = frozenset(b"""
README.md
GLOSSARY.md
AGENTS.md
docs/adr/0001-windows-account-security-boundary.md
docs/adr/0002-managed-recording-engine.md
docs/adr/0003-protected-profile-ownership.md
docs/adr/0004-maintain-only-the-modern-application.md
docs/adr/0005-replay-save-and-session-ownership.md
docs/adr/0006-match-displayed-presentation.md
docs/agents/issue-83-checkpoint.md
docs/agents/issue-tracker.md
docs/agents/triage-labels.md
docs/architecture.md
docs/beta-implementation-tickets.md
docs/beta-spec.md
docs/brand-guidelines.md
docs/coding-standards.md
docs/exception-handler-audit.md
docs/m0-review/README.md
docs/m0-review/assets/ASSETS.md
docs/m0-review/attended-capture-20261025.md
docs/m0-review/capture-recovery-20261025.md
docs/m0-review/component-reference-review.md
docs/m0-review/engineering-capture.md
docs/m0-review/engineering-closeout.md
docs/m0-review/engineering-engine.md
docs/m0-review/engineering-release.md
docs/m0-review/exclusive-fullscreen-followup-20261025.md
docs/m0-review/fullscreen-coexistence-api-research.md
docs/m0-review/fullscreen-coexistence-feasibility.md
docs/m0-review/overlay-exclusion-followup-20261025.md
docs/m0-review/precision-command-review.md
docs/m0-review/shadowplay-save-investigation.md
docs/m0-review/taste-audit.md
docs/m0-review/wgc-monitor-api-20261025.md
docs/m0-review/wgc-monitor-comparison-20261025.md
docs/prototype-status.md
docs/release-plan.md
docs/replay-save-validation.md
docs/research/ci-baseline/README.md
docs/research/core-test-pilot.md
docs/research/replay-output-demand.md
docs/security-remediation.md
docs/signing/dossier.md
docs/signing/official-sources.md
docs/signing/policy-drafts.md
docs/signing/provenance-plan.md
docs/storage-admission.md
""".split())
GUIDANCE = {b"AGENTS.md", b"docs/coding-standards.md", b"docs/agents/issue-tracker.md"}
OID = re.compile(rb"[0-9a-f]{40}")


def git(*args):
    result = subprocess.run(
        ["git", "--no-replace-objects", "--no-lazy-fetch", *args],
        env=dict(os.environ, GIT_OPTIONAL_LOCKS="0"),
        capture_output=True, check=True, timeout=60,
    )
    if result.stderr:
        raise ValueError("git-warning")
    return result.stdout


def comparison_base(event, base, head):
    if event not in ("pr", "push"):
        raise ValueError("invalid-event")
    for revision in (base, head):
        if not OID.fullmatch(revision.encode()) or revision == "0" * 40:
            raise ValueError("invalid-commit-id")
        if git("cat-file", "-t", revision) != b"commit\n":
            raise ValueError("expected-commit")
    if git("rev-parse", "--is-shallow-repository") != b"false\n":
        raise ValueError("incomplete-history")
    if event == "push":
        return base
    ancestors = git("merge-base", "--all", base, head).splitlines()
    if len(ancestors) != 1 or not OID.fullmatch(ancestors[0]):
        raise ValueError("ambiguous-merge-base")
    return ancestors[0].decode("ascii")


def classify(raw):
    # With rename detection disabled each move contributes a deletion and addition.
    fields = raw.split(b"\0")
    if fields.pop() or not fields or len(fields) % 2:
        raise ValueError("empty-or-incomplete-diff")
    reasons = set()
    docs_only = True
    validate = False
    for index in range(0, len(fields), 2):
        header, path = fields[index:index + 2]
        match = re.fullmatch(
            rb":([0-7]{6}) ([0-7]{6}) [0-9a-f]{40} [0-9a-f]{40} ([ADMT])", header
        )
        if not match or not path:
            raise ValueError("unexpected-diff-record")
        old, new, status = match.groups()
        # Deleting any target can break inbound links from unchanged pages.
        # Match the validator's case-insensitive \.(md|markdown)$, including
        # the position before a final LF. Eligibility still uses exact bytes.
        name = path.decode("utf-8", errors="replace").lower().removesuffix("\n")
        validate |= name.endswith((".md", ".markdown")) or status in (b"D", b"T")
        if path in GUIDANCE:
            reasons.add("protected-guidance")
        if path not in REVIEWED:
            docs_only = False
            reasons.add("outside-reviewed-docs")
        else:
            reasons.add("reviewed-markdown")
        if {old, new} - {b"000000", b"100644"}:
            docs_only = False
            reasons.add("nonstandard-mode")
    return {"classification": "docs-only" if docs_only else "full",
            "validate_docs": validate, "reasons": sorted(reasons)}


def main(args):
    try:
        if len(args) != 3:
            raise ValueError("expected-event-base-head")
        event, base, head = args
        start = comparison_base(event, base, head)
        raw = git("diff-tree", "-r", "--raw", "--no-abbrev", "--no-commit-id",
                  "--no-relative", "--no-renames", "--no-ext-diff", "--no-textconv",
                  "--ignore-submodules=none", "-z", start, head, "--")
        result = classify(raw)
        print(json.dumps(dict(result, base=start, head=head)))
        return 0
    except (OSError, subprocess.SubprocessError, ValueError) as error:
        reason = str(error) if type(error) is ValueError else "git-error"
        print(json.dumps({"classification": "full", "validate_docs": True, "reasons": [reason]}))
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
