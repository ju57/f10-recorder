"""Exercise assignment closeout from a separate disposable primary checkout."""
import hashlib
from contextlib import chdir
import json
import os
import uuid
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from artifact_evidence import capture
from artifact_inventory import inventory
from artifact_reservations import development, initialize
from test_artifact_development import plan as development_plan


class Assignment(unittest.TestCase):
    def git(self, *args):
        return subprocess.check_output(["git", "-c", "user.name=Fixture", "-c",
                                        "user.email=test@example.invalid", "-c",
                                        "commit.gpgsign=false", *args], cwd=self.repo, text=True).strip()

    def setUp(self):
        # Isolate command_ledger from the surrounding workspace's artifacts tree.
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.repo = Path(temporary.name).resolve()
        self.git("init", "--quiet", "-b", "main")
        (self.repo / ".gitignore").write_bytes(b"artifacts/\n.tools/\nbin/\n")
        self.git("add", ".gitignore")
        self.git("commit", "-qm", "base")
        self.tip = self.git("rev-parse", "HEAD")
        self.git("update-ref", "refs/remotes/origin/main", self.tip)
        self.target = self.repo / "artifacts/linked"
        self.git("worktree", "add", "-qb", "trial", str(self.target))
        self.base = self.repo / "artifacts"
        source = self.base / "run"
        source.mkdir(parents=True)
        initialize(self.base / "f10-reservations.sqlite3")
        record = source / "result.txt"
        record.write_text("checks passed")
        self.receipt = capture(self.base / "evidence", 291, "trial", "passed", self.tip, [source], [record])
        self.release = self.base / "release.json"
        self.request = dict(owner="writer", idle=True, released=True, consumers=[], unresolved=[],
                            target=str(self.target), branch="trial", tip=self.tip, issue=291,
                            execution="trial", sha256=self.receipt["sha256"], outcome="completed")

    def invoke(self, script="artifact_assignment.py", extra=()):
        self.release.write_text(json.dumps(self.request))
        digest = hashlib.sha256(self.release.read_bytes()).hexdigest()
        return subprocess.run([sys.executable, "-B", Path(__file__).with_name(script),
                               "--release", self.release, "--digest", digest, *extra],
                              cwd=self.repo, text=True, capture_output=True)

    def roster(self, *args):
        path = self.base / "roster.json"
        path.write_text(json.dumps(dict(expected=self.expected, releases=self.releases)))
        result = subprocess.run([sys.executable, "-B", Path(__file__).with_name("artifact_roster.py"),
                                 "--roster", path, "--digest", hashlib.sha256(path.read_bytes()).hexdigest(),
                                 *args], cwd=self.repo, text=True, capture_output=True)
        self.assertTrue(result.stdout, result.stderr)
        return result.returncode, json.loads(result.stdout)["items"]

    def add_release(self, path, request):
        path.write_text(json.dumps(request))
        self.releases.append(dict(release=str(path), digest=hashlib.sha256(path.read_bytes()).hexdigest(),
                                  target=request["target"]))

    def prepare_roster(self):
        self.request.update(reviewedHead=self.tip)
        self.expected = [self.identity(self.request)]
        self.releases = []
        self.add_release(self.release, self.request)

    def identity(self, request):
        return {key: request.get(key) for key in ("owner", "tip", "branch", "target", "reviewedHead", "integration")}

    def test_preflight_new_sibling_only(self):
        area = self.repo.parent / (self.repo.name + "-worktrees")
        area.mkdir()
        self.addCleanup(area.rmdir)

        def preflight(path):
            return subprocess.run([sys.executable, "-B", Path(__file__).with_name("artifact_roster.py"),
                                   "--preflight", path], cwd=self.repo, text=True, capture_output=True)

        target = area / "task"
        result = preflight(target)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse(target.exists())
        for unsafe in (self.base / "new", self.target / "nested", area, self.repo.parent / "task"):
            self.assertNotEqual(preflight(unsafe).returncode, 0)

    def test_independent_landing_pins(self):
        self.prepare_roster()
        for field, value in (("reviewedHead", "a" * 40), ("integration", [self.tip, "b" * 40])):
            self.expected = [dict(self.identity(self.request), **{field: value})]
            code, items = self.roster("--execute")
            self.assertNotEqual(code, 0)
            self.assertIn("identity", items[0]["reason"])
            self.assertTrue(self.target.exists())

    def test_reviewed_roster_cannot_duplicate_a_branch(self):
        self.prepare_roster()
        self.expected.append(dict(self.expected[0], target=str(self.base / "other")))
        code, items = self.roster("--execute")
        self.assertNotEqual(code, 0)
        self.assertEqual(items[0]["status"], "blocked")
        self.assertIn("branch", items[0]["reason"])
        self.assertTrue(self.target.exists())

    def test_shared_evidence_blocks_both_before_execution(self):
        self.prepare_roster()
        second = self.base / "other"
        self.git("worktree", "add", "-qb", "other", str(second))
        other = dict(self.request, target=str(second), branch="other")
        self.expected.append(self.identity(other))
        self.add_release(self.base / "other.json", other)
        code, items = self.roster("--execute", "--target", self.target)
        self.assertNotEqual(code, 0)
        for item in items:
            self.assertEqual(item["status"], "blocked")
            self.assertIn("evidence", item["reason"])
            self.assertTrue(Path(item["target"]).exists())

    def test_multi_writer_squash(self):
        second = self.repo / "artifacts/integration"
        self.git("worktree", "add", "-qb", "integration", str(second))
        (second / "feature").write_text("feature")
        self.git("-C", str(second), "add", "feature")
        self.git("-C", str(second), "commit", "-qm", "integrate")
        head = self.git("rev-parse", "integration")
        self.git("merge", "--squash", "integration")
        self.git("commit", "-qm", "land")
        landed = self.git("rev-parse", "HEAD")
        self.git("update-ref", "refs/remotes/origin/main", landed)
        self.request.update(reviewedHead=head, integration=[self.tip, landed])
        source = self.base / "run"
        receipt = capture(self.base / "evidence", 291, "second", "passed", head, [source], [source / "result.txt"])
        other = dict(self.request, target=str(second), branch="integration", tip=head, execution="second",
                     sha256=receipt["sha256"], owner="coordinator")
        self.expected = [self.identity(req) for req in (self.request, other)]
        self.releases = []
        self.add_release(self.release, self.request)
        code, items = self.roster()
        self.assertNotEqual(code, 0)
        self.assertEqual([row["status"] for row in items], ["eligible", "missing"], items)
        self.assertEqual(items[1]["owner"], "coordinator")
        self.assertTrue(items[1]["followUp"])
        self.assertTrue(items[1]["reason"])
        self.assertFalse(Path(str(self.release) + ".jsonl").exists())
        self.add_release(self.base / "second.json", other)
        code, items = self.roster("--execute", "--target", self.target)
        self.assertEqual(code, 0, items)
        self.assertEqual([row["status"] for row in items], ["retired", "eligible"])
        self.assertFalse(self.target.exists())
        self.assertTrue(second.exists())
        self.git("worktree", "lock", str(second))
        code, items = self.roster("--execute")
        self.assertNotEqual(code, 0)
        self.assertEqual([row["status"] for row in items], ["retired", "blocked"])
        self.assertIn("Locked", items[1]["reason"])
        self.git("worktree", "unlock", str(second))
        code, items = self.roster("--execute")
        self.assertEqual(code, 0, items)
        self.assertEqual([row["status"] for row in items], ["retired", "retired"])
        self.assertEqual(self.git("rev-parse", "integration"), head)
        self.assertTrue(Path(receipt["path"]).is_file())

    def test_owner_recovery_after_verified_removal(self):
        from artifact_reservations import track_retirement

        self.request.update(owner=str(uuid.uuid4()))
        self.prepare_roster()
        self.assertEqual(self.roster("--execute")[0], 0)
        journal = Path(str(self.release) + ".jsonl")
        proof = self.base / "evidence/291/trial.worktree.jsonl"
        verified = proof.read_bytes()
        pending, retired = journal.read_bytes().splitlines(keepends=True)
        for prefix in (pending, pending + retired):
            journal.write_bytes(prefix)
            track_retirement(self.base / "f10-reservations.sqlite3", journal, self.target, self.request["owner"])
            self.assertNotEqual(self.roster("--execute")[0], 0)
            result = subprocess.run([sys.executable, "-B", Path(__file__).with_name("artifact_assignment.py"),
                                     "--release", self.release, "--digest", self.releases[0]["digest"],
                                     "--reconcile", hashlib.sha256(prefix).hexdigest(), "--stopped"],
                                    cwd=self.repo, capture_output=True, text=True,
                                    env=dict(os.environ, CODEX_THREAD_ID=self.request["owner"]))
            self.assertEqual(result.returncode, 0, result.stderr)
            code, items = self.roster("--execute")
            self.assertEqual(code, 0, items)
            self.assertEqual(items[0]["status"], "retired")
            self.assertEqual(proof.read_bytes(), verified)
            journal.write_bytes(prefix.replace(b"pending", b"blocked"))
            self.assertNotEqual(self.roster()[0], 0)

    def test_interrupted_assignment_is_visible_at_startup(self):
        from artifact_startup import startup

        self.request.update(owner=str(uuid.uuid4()), reviewedHead=self.tip)
        self.release.write_text(json.dumps(self.request))
        digest = hashlib.sha256(self.release.read_bytes()).hexdigest()
        script = """
import sys
from pathlib import Path
sys.path.insert(0, sys.argv[1])
from artifact_assignment import close
def interrupt(event, args):
    if event == 'subprocess.Popen':
        raise KeyboardInterrupt
sys.addaudithook(interrupt)
close(Path(sys.argv[2]), sys.argv[3], Path(sys.argv[4]))
"""
        db = self.base / "f10-reservations.sqlite3"
        result = subprocess.run([sys.executable, "-B", "-c", script, Path(__file__).parent.resolve(),
                                 self.release, digest, db], cwd=self.repo, capture_output=True, text=True)
        self.assertIn("KeyboardInterrupt", result.stderr)
        entry, = startup(db)["pending"]
        self.assertEqual(entry["cwd"], str(self.target))
        self.assertEqual(entry["journal"], str(self.release) + ".jsonl")
        self.prepare_roster()
        code, items = self.roster("--execute")
        self.assertNotEqual(code, 0)
        self.assertIn("interrupted", items[0]["reason"])
        self.assertTrue(self.target.exists())
        journal = Path(entry["journal"])
        reviewed = hashlib.sha256(journal.read_bytes()).hexdigest()

        def reconcile(owner, proof, release_digest=digest):
            return subprocess.run([sys.executable, "-B", Path(__file__).with_name("artifact_assignment.py"),
                                   "--release", self.release, "--digest", release_digest, "--reconcile", proof,
                                   "--stopped"],
                                  cwd=self.repo, capture_output=True, text=True,
                                  env=dict(os.environ, CODEX_THREAD_ID=owner))

        self.assertNotEqual(reconcile(str(uuid.uuid4()), reviewed).returncode, 0)
        self.assertNotEqual(reconcile(self.request["owner"], "0"*64).returncode, 0)
        original = self.release.read_bytes()
        self.release.write_text(json.dumps(dict(self.request, branch="changed")))
        changed = hashlib.sha256(self.release.read_bytes()).hexdigest()
        self.assertNotEqual(reconcile(self.request["owner"], reviewed, changed).returncode, 0)
        self.release.write_bytes(original)
        self.assertEqual(startup(db)["pending"], [entry])
        recovery = reconcile(self.request["owner"], reviewed)
        self.assertEqual(recovery.returncode, 0, recovery.stderr)
        self.assertEqual(startup(db)["pending"], [])
        self.assertTrue(self.target.exists())
        self.assertIn("reconciled", journal.read_text())
        self.assertNotEqual(self.invoke().returncode, 0)
        self.release = self.base / "fresh.json"
        self.releases = []
        self.add_release(self.release, self.request)
        self.assertEqual(self.roster("--execute")[0], 0)
        self.assertFalse(self.target.exists())

    def test_completed_investigation_without_pr(self):
        result = self.invoke()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout + result.stderr, "")
        self.assertFalse(self.target.exists(), result.stderr)
        self.assertEqual(self.git("rev-parse", "trial"), self.tip)
        self.assertTrue(Path(self.receipt["path"]).is_file())
        self.assertIn("retired", (self.base / "release.json.jsonl").read_text())

    def test_cancelled_unique_work_is_actionable_without_losing_results(self):
        self.request.update(outcome="cancelled")
        (self.target / "notes").write_text("unique")
        result = self.invoke()
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual((self.target / "notes").read_text(), "unique")
        audit = json.loads((self.base / "release.json.jsonl").read_text().splitlines()[-1])
        self.assertEqual(audit["stage"], "blocked")
        self.assertEqual(audit["assignment"]["owner"], "writer")
        self.assertIn("untracked", audit["reason"])
        self.assertTrue(audit["followUp"])
        self.assertIn("checks passed", Path(self.receipt["path"]).read_text())

    def test_interrupted_writer_blocks_removal_even_after_reported_release(self):
        database = self.base / "f10-reservations.sqlite3"
        with chdir(self.target):
            development(database, "unfinished", "prior", development_plan(),
                        lambda p: ("shared", 25_000_000_000), "shared")
        self.request.update(outcome="abandoned")
        result = self.invoke()
        self.assertIn("unfinished", result.stderr)
        self.assertTrue(self.target.exists())

    def test_shortage_retries_after_only_the_designated_closeout(self):
        plan = [dict(parent=".", budget=10**18, reserve=1, shutdown=50,
                     outputs={"result": {"bytes": 25}})]
        (self.repo / "plan.json").write_text(json.dumps(plan))
        result = self.invoke("development_command.py", [
            "--plan", "plan.json", "--remaining", "out", "--", sys.executable,
            "-c", "from pathlib import Path; Path('out').mkdir()"])
        self.assertIn("headroom", result.stderr)
        self.assertIn("after", result.stderr)
        self.assertFalse(self.target.exists(), result.stderr)
        self.assertFalse((self.repo / "out").exists())
        self.assertTrue(Path(self.receipt["path"]).is_file())


    def seal_metadata(self):
        tools = self.target / ".tools"
        tools.mkdir()
        (tools / "build.lock").touch()
        (tools / ("build-close.pending." + "a" * 32 + ".complete")).write_text(json.dumps(
            dict(Issue=291, Store=str(self.base / "evidence"))))
        (tools / "restore.json").write_text('{"target":"desktop"}')
        sealed = self.base / "release.metadata.json"
        sealed.write_text(json.dumps(inventory([tools], hash_files=True)))
        self.request.update(metadata=hashlib.sha256(sealed.read_bytes()).hexdigest())
        return tools

    def test_roster_assesses_sealed_metadata_without_moving_it(self):
        tools = self.seal_metadata()
        self.prepare_roster()
        code, items = self.roster()
        self.assertEqual(code, 0, items)
        self.assertTrue(tools.is_dir())
        self.assertFalse((self.base / "evidence/291/trial.metadata").exists())
        (self.target / ".gitignore").write_text("dirty")
        self.assertNotEqual(self.roster("--execute")[0], 0)
        self.assertTrue(tools.is_dir())

    def test_rerun_checks_full_transfer_and_archive(self):
        self.seal_metadata()
        self.prepare_roster()
        self.assertEqual(self.roster("--execute")[0], 0)
        self.assertEqual(self.roster()[0], 0)
        journal = Path(str(self.release) + ".jsonl")
        original = journal.read_bytes()
        lines = original.splitlines(keepends=True)
        journal.write_bytes(lines[0] + lines[-1])
        self.assertNotEqual(self.roster()[0], 0)
        journal.write_bytes(original.replace(b"restore.json", b"changed.json"))
        self.assertNotEqual(self.roster()[0], 0)
        journal.write_bytes(original)
        archived = self.base / "evidence/291/trial.metadata/.tools/restore.json"
        archived.write_text("changed")
        self.assertNotEqual(self.roster("--execute")[0], 0)
        self.assertEqual(archived.read_text(), "changed")

    def test_move_reviewed_build_metadata_before_normal_removal(self):
        self.seal_metadata()
        result = self.invoke()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse(self.target.exists(), result.stderr)
        moved = self.base / "evidence/291/trial.metadata/.tools"
        self.assertEqual((moved / "restore.json").read_text(), '{"target":"desktop"}')
        self.assertTrue((moved / "build.lock").exists())

    def test_incomplete_retirement_log_is_retained_even_if_sealed(self):
        tools = self.seal_metadata()
        generation = "c" * 32
        (tools / "obj-Core.owner").write_text(generation + " " + "A" * 64 + " " + "B" * 64)
        log = tools / f"obj-Core.{generation}.retirement.log"
        log.write_text("Removing interrupted")
        sealed = self.base / "release.metadata.json"
        sealed.write_text(json.dumps(inventory([tools], hash_files=True)))
        self.request.update(metadata=hashlib.sha256(sealed.read_bytes()).hexdigest())
        result = self.invoke()
        self.assertNotEqual(result.returncode, 0)
        self.assertTrue(log.is_file())

    def test_release_after_producer_exit_reassesses_consumer_blocker(self):
        self.request.update(consumers=["other checkout"])
        self.assertIn("consumers", self.invoke().stderr)
        self.assertTrue(self.target.exists())
        self.release = self.base / "final.json"
        self.request.update(consumers=[])
        result = self.invoke()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse(self.target.exists())

    def test_unreviewed_empty_directory_blocks_metadata_transfer(self):
        tools = self.seal_metadata()
        (tools / "unknown").mkdir()
        self.assertIn("metadata changed", self.invoke().stderr)
        self.assertTrue((tools / "unknown").is_dir())
        self.assertFalse((self.base / "evidence/291/trial.metadata").exists())

    def test_metadata_drift_leaves_originals_untouched(self):
        tools = self.seal_metadata()
        (tools / "restore.json").write_text("replacement")
        self.assertIn("metadata changed", self.invoke().stderr)
        self.assertEqual((tools / "restore.json").read_text(), "replacement")
        self.assertFalse((self.base / "evidence/291/trial.metadata").exists())

    def test_release_cannot_retarget_by_changing_working_directory(self):
        self.request.update(target="linked")
        result = self.invoke()
        self.assertIn("absolute", result.stderr)
        self.assertTrue(self.target.exists())
