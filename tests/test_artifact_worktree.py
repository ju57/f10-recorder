import json
import subprocess
import tempfile
import unittest
from pathlib import Path

from artifact_evidence import capture
from artifact_worktree import retire


class WorktreeTests(unittest.TestCase):
    def git(self, *args):
        return subprocess.check_output([
            "git", "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
            "-c", "commit.gpgsign=false", *args], cwd=self.repo, text=True).strip()

    def setUp(self):
        artifacts = Path(__file__).resolve().parents[1] / "artifacts"
        artifacts.mkdir(exist_ok=True)
        temporary = tempfile.TemporaryDirectory(dir=artifacts)
        self.addCleanup(temporary.cleanup)
        self.repo = Path(temporary.name)
        self.git("init", "--quiet", "-b", "main")
        (self.repo / ".gitignore").write_bytes(b"artifacts/\n")
        self.git("add", ".gitignore")
        self.git("commit", "-qm", "base")
        self.tip = self.git("rev-parse", "HEAD")
        self.target = self.repo / "artifacts/linked"
        self.store = self.repo / "artifacts" / "evidence"
        self.state = dict(owner="writer", released=True, idle=True, consumers=[], unresolved=[])

    def checkout(self, branch):
        self.git("worktree", "add", "-qb", branch, str(self.target))
        source = self.repo / "artifacts" / branch
        source.mkdir(parents=True)
        record = source / "result.txt"
        record.write_text("passed")
        self.receipt = capture(self.store, 289, branch, "passed", self.tip, [source], [record])
        self.options = dict(repository=self.repo, target=self.target, branch=branch, tip=self.tip,
                            owner="writer", read_state=self.state.copy, store=self.store, issue=289,
                            execution=branch, sha256=self.receipt["sha256"], main="refs/heads/main")

    def test_sibling_checkout(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.target = Path(temporary.name).resolve() / "linked"
        self.checkout("trial")
        retire(**self.options)
        self.assertFalse(self.target.exists())

    def test_nested_linked_child_and_parent_both_protected(self):
        self.checkout("trial")
        nested = self.target / "artifacts/child"
        self.git("worktree", "add", "-qb", "child", str(nested))
        with self.assertRaisesRegex(ValueError, "Nested"):
            retire(**self.options)
        with self.assertRaisesRegex(ValueError, "Nested"):
            retire(**dict(self.options, target=nested, branch="child"))
        self.assertTrue(nested.exists())

    def test_unsafe_placement(self):
        self.target = self.repo / "linked"
        self.checkout("trial")
        with self.assertRaisesRegex(ValueError, "placement"):
            retire(**self.options)
        self.assertTrue(self.target.exists())

    def test_blockers(self):
        self.checkout("trial")
        for field, value in (("owner", "other"), ("released", False), ("idle", False),
                             ("unresolved", ["build"]), ("consumers", ["reader"])):
            with self.assertRaisesRegex(ValueError, field):
                retire(**(self.options | {"read_state": lambda: self.state | {field: value}}))
        self.git("worktree", "lock", str(self.target))
        with self.assertRaisesRegex(ValueError, "Locked"):
            retire(**self.options)
        self.git("worktree", "unlock", str(self.target))
        ignored = self.target / "artifacts"
        ignored.mkdir()
        (ignored / "payload").write_text("keep")
        with self.assertRaisesRegex(ValueError, "ignored"):
            retire(**self.options)
        self.assertEqual((ignored / "payload").read_text(), "keep")

    def test_drift(self):
        self.checkout("trial")
        calls = 0

        def read_state():
            nonlocal calls
            calls += 1
            if calls == 2:
                self.git("-C", str(self.target), "update-index", "--assume-unchanged", ".gitignore")
                (self.target / ".gitignore").write_text("keep")
            return self.state

        with self.assertRaisesRegex(ValueError, "hidden"):
            retire(**(self.options | {"read_state": read_state}))
        self.assertEqual((self.target / ".gitignore").read_text(), "keep")

    def test_contributor_in_reviewed_squash(self):
        self.checkout("trial")
        (self.target / "file").write_text("contribution")
        self.git("-C", str(self.target), "add", "file")
        self.git("-C", str(self.target), "commit", "-qm", "task")
        task = self.git("rev-parse", "trial")
        self.options["tip"] = task
        self.git("switch", "-qc", "integration", "trial")
        (self.repo / "file").write_text("reviewed")
        self.git("commit", "-qam", "review")
        head = self.git("rev-parse", "HEAD")
        self.git("switch", "-q", "main")
        self.git("merge", "--squash", "integration")
        self.git("commit", "-qm", "landed")
        landed = self.git("rev-parse", "HEAD")
        self.options["integration"] = (self.tip, landed)
        for wrong in (task, head[:8], landed):
            with self.assertRaises(ValueError):
                retire(**self.options, reviewed_head=wrong)
        retire(**self.options, reviewed_head=head)
        self.assertEqual(self.git("rev-parse", "trial"), task)
        self.assertFalse(self.target.exists())

    def test_squash(self):
        self.checkout("trial")
        for value in ("first", "second"):
            (self.target / "file").write_text(value)
            self.git("-C", str(self.target), "add", "file")
            self.git("-C", str(self.target), "commit", "-qm", value)
        tip = self.git("rev-parse", "trial")
        self.options["tip"] = tip
        with self.assertRaises(ValueError):
            retire(**self.options)
        self.git("merge", "--squash", "trial")
        self.git("commit", "-qm", "landed")
        landed = self.git("rev-parse", "HEAD")
        with self.assertRaises(ValueError):
            retire(**self.options, integration=(self.tip, self.tip))
        retire(**self.options, integration=(self.tip, landed))
        self.assertEqual(self.git("rev-parse", "trial"), tip)
        self.assertFalse(self.target.exists())

    def test_rebase(self):
        self.checkout("trial")
        (self.repo / "other").write_text("unrelated main edit")
        self.git("add", "other")
        self.git("commit", "-qm", "advance main")
        before = self.git("rev-parse", "HEAD")
        for value in ("one", "two"):
            (self.target / "file").write_text(value)
            self.git("-C", str(self.target), "add", "file")
            self.git("-C", str(self.target), "commit", "-qm", value)
            self.git("cherry-pick", "trial")
        self.options["tip"] = self.git("rev-parse", "trial")
        with self.assertRaisesRegex(ValueError, "Unverified"):
            retire(**self.options, integration=(before, self.git("rev-parse", "HEAD~1")))
        retire(**self.options, integration=(before, self.git("rev-parse", "HEAD")))
        self.assertFalse(self.target.exists())
        log = self.store / "289" / "trial.worktree.jsonl"
        self.assertIn(self.options["tip"], log.read_text())
        self.assertIn("verified", log.read_text())
        pending, verified = map(json.loads, log.read_text().splitlines())
        for row in (pending, verified):
            self.assertGreater(row["freeBytes"], 0)

    def test_incomplete_operation(self):
        self.checkout("trial")
        admin = Path(self.git("-C", str(self.target), "rev-parse", "--absolute-git-dir"))
        (admin / "MERGE_HEAD").write_text(self.tip)
        with self.assertRaisesRegex(ValueError, "operation"):
            retire(**self.options)
        self.assertTrue(self.target.exists())

    def test_empty_ignored_directory(self):
        self.checkout("trial")
        (self.target / "artifacts").mkdir()
        with self.assertRaisesRegex(ValueError, "ignored"):
            retire(**self.options)
        self.assertTrue(self.target.exists())

    def test_primary_current_and_damaged_evidence(self):
        self.checkout("trial")
        with self.assertRaisesRegex(ValueError, "separate"):
            retire(**(self.options | {"target": self.repo}))
        with self.assertRaisesRegex(ValueError, "separate"):
            retire(**(self.options | {"repository": self.target}))
        Path(self.receipt["path"]).write_text("damaged")
        with self.assertRaisesRegex(ValueError, "digest"):
            retire(**self.options)
        self.assertTrue(self.target.exists())

    def test_ten_integrated_releases_keep_branch_and_evidence(self):
        for index in range(10):
            branch = f"trial-{index}"
            self.checkout(branch)
            retire(**self.options)
            self.assertFalse(self.target.exists())
            self.assertNotIn(branch, self.git("worktree", "list", "--porcelain"))
            self.assertEqual(self.git("rev-parse", branch), self.tip)
            self.assertIn("passed", Path(self.receipt["path"]).read_text())


if __name__ == "__main__":
    unittest.main()
