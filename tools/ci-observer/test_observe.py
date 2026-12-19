from dataclasses import replace
from pathlib import Path
import subprocess
import unittest
from contextlib import chdir
from tempfile import TemporaryDirectory
from unittest.mock import patch

import observe as ci

PR = ci.Revision(12, 1, "a"*40, "b"*40, "c"*40, "pr", "opened", "refs/pull/42/merge", ci.WORKFLOW)
OK = (True, True)


def rows(rev=PR, docs=False):
    light = rev.draft and not rev.force
    skip = light or docs
    values = {"Classify changes and validate Markdown": "success",
              "Draft quality checks": "success" if light else "skipped",
              "Portable suite": "skipped" if skip else "success"}
    if skip:
        values["Windows suite (${{ matrix.group }})"] = "skipped"
    else:
        for group in ("desktop-calibration", "worker-storage-audio"):
            values[f"Windows suite ({group})"] = "success"
    prefix = "Diagnostic / " if rev.draft or rev.attempt > 1 or rev.event != "pr" else ""
    for gate in ("Core checks (Ubuntu)", "Windows build"):
        values[prefix + gate] = "success"
    return [dict(id=i, name=k, conclusion=v, status="completed", run_id=rev.run,
                 run_attempt=rev.attempt, head_sha=rev.head)
            for i, (k, v) in enumerate(values.items(), 1)]


def check(rev=PR, data=None, policy="full", **overrides):
    data = rows(rev) if data is None else data

    def page(run, attempt, n):
        if (run, attempt) != (rev.run, rev.attempt):
            raise AssertionError("wrong endpoint")
        return dict(total_count=len(data), jobs=data[n-1:n])

    args = dict(current=lambda: rev, page=page, classify=lambda k, b, h: (b, policy),
                status="completed", conclusion="success", reported=policy)
    return ci.observe(rev, **{**args, **overrides})


class Observer(unittest.TestCase):
    def test_workflow(self):
        path = ".github/workflows/ci.yml"
        self.assertEqual(subprocess.check_output(["git", "hash-object", path], text=True).strip(),
                         ci.WORKFLOW)
        workflow = Path(path).read_text(encoding="utf-8")
        for job in rows(docs=True):
            self.assertIn(job["name"], workflow)
        for group in ("desktop-calibration", "worker-storage-audio"):
            self.assertIn(group, workflow)

    def test_local_policy(self):
        path = Path("tools/ci-classifier/classify.py")
        trusted = path.read_bytes()

        def git(*args):
            return subprocess.check_output(["git", "-c", "user.name=Fixture", "-c",
                                            "user.email=fixture@example.invalid", *args], text=True).strip()

        def commit():
            git("add", ".")
            git("commit", "-qm", "fixture")
            return git("rev-parse", "HEAD")

        with TemporaryDirectory() as temp, chdir(temp):
            git("init", "-q")
            path.parent.mkdir(parents=True)
            path.write_bytes(trusted)
            base = commit()
            Path("README.md").write_text("docs")
            docs = replace(PR, base=base, head=commit())
            Path("code.cs").write_text("code")
            mixed = replace(docs, head=commit())
            Path("code.cs").unlink()
            path.write_text("# candidate policy")
            changed = replace(docs, head=commit())
            path.write_bytes(trusted)
            for rev, allowed in ((docs, True), (mixed, False), (changed, False)):
                self.assertEqual(check(rev, rows(rev, docs=True), policy="docs-only",
                                       classify=ci.local_classifier)[1], allowed)
            drift = replace(docs, base=changed.head)
            self.assertEqual(check(drift, classify=ci.local_classifier)[0], "unclassified")

    def test_classifier_error(self):
        failure = subprocess.CalledProcessError(1, "classifier")
        with patch.object(subprocess, "check_output", side_effect=[b"same", b"same", failure]):
            self.assertEqual(check(classify=ci.local_classifier), ("unclassified", False, OK))

    def test_routes(self):
        self.assertEqual(check(), ("ready", True, OK))
        docs = rows(docs=True)
        self.assertEqual(check(data=docs, policy="docs-only"), ("ready", True, OK))
        self.assertFalse(check(data=docs, reported="docs-only")[1])
        self.assertFalse(check(data=docs, policy="docs-only", classify=lambda k, b, h:
                               ("d"*40, "docs-only") if k == "pr" else (b, "full"))[1])
        self.assertEqual(check(policy=None), ("unclassified", False, OK))
        for rev in (replace(PR, draft=True), replace(PR, attempt=2),
                    replace(PR, draft=True, force=True, action="labeled")):
            self.assertEqual(check(rev), ("diagnostic", True, OK))
        self.assertTrue(check(replace(PR, force=True), policy="docs-only", reported="full")[1])
        self.assertFalse(check(replace(PR, force=True), docs, policy="docs-only")[1])
        ready = replace(PR, action="ready_for_review")
        self.assertFalse(check(ready, rows(replace(PR, draft=True)))[1])
        for kind, ref in (("main", "refs/heads/main"), ("manual", "refs/heads/x"), ("tag", "refs/tags/v1")):
            rev = replace(PR, action="", event=kind, ref=ref, merge=PR.head)
            if kind != "main":
                self.assertEqual(check(rev)[0], "invalid")
                rev = replace(rev, base=rev.head)
            self.assertEqual(check(rev), ("diagnostic", True, OK))

    def test_divergence(self):
        for i, job in enumerate(rows()):
            name = job["name"]
            passed = name in ci.GATES
            for outcome in ("failure", "cancelled", "skipped", "success", None):
                if outcome == job["conclusion"]:
                    continue
                data = rows()
                data[i]["conclusion"] = outcome
                self.assertEqual(check(data=data, conclusion="failure"),
                                 ("ready", passed, tuple(name != gate for gate in ci.GATES)))
            data = rows()
            data.pop(i)
            missing = tuple(None if name == gate else True for gate in ci.GATES)
            self.assertEqual(check(data=data), ("ready", passed, missing))

    def test_identity(self):
        for changes in (dict(attempt=True), dict(run=12.0), dict(draft=0), dict(action="edited"),
                        dict(ref="refs/heads/main"), dict(workflow="d"*40)):
            self.assertEqual(check(replace(PR, **changes))[0], "invalid")
        for key, value in dict(base="e"*40, head="e"*40, merge="e"*40, run=13, attempt=2,
                               force=True, draft=True, action="synchronize", ref="refs/pull/1/merge").items():
            self.assertEqual(check(current=lambda: replace(PR, **{key: value}))[0], "stale")
        for key, value in dict(run_id=13, run_attempt=True, id=2, name=ci.DRAFT,
                               head_sha="e"*40, status="queued").items():
            data = rows()
            data[0][key] = value
            self.assertEqual(check(data=data)[0], "incomplete")

    def test_finality(self):
        self.assertEqual(check(status="in_progress", conclusion=None)[0], "pending")
        self.assertEqual(check(conclusion="cancelled"), ("cancelled", False, OK))
        self.assertEqual(check(data=[], conclusion="cancelled")[:2], ("cancelled", False))
        for count in (True, 6, 8):
            self.assertEqual(check(page=lambda r, a, n: dict(total_count=7 if n == 1 else count,
                                                          jobs=rows()[n-1:n]))[0], "incomplete")
        self.assertEqual(check(page=lambda r, a, n: dict(total_count=7, jobs=rows()[:-1] if n == 1 else []))[0],
                         "incomplete")
