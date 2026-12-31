import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from artifact_evidence import capture, verify


class EvidenceTests(unittest.TestCase):
    def setUp(self):
        artifacts = Path(__file__).resolve().parents[1] / "artifacts"
        artifacts.mkdir(exist_ok=True)
        temporary = tempfile.TemporaryDirectory(dir=artifacts)
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        (self.root / ".git").mkdir()
        self.store = self.root / "artifacts" / "evidence"
        self.checkout = self.root / "checkout"
        self.source = self.checkout / "artifacts"

    def test_inventory_review_survives_checkout_removal(self):
        def git(*args):
            return subprocess.check_output(["git", *args], cwd=self.root, text=True).strip()

        git("init", "--quiet", "-b", "main")
        (self.root / ".gitignore").write_text("artifacts/\n")
        git("add", ".gitignore")
        git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
            "commit", "-qm", "fixture")
        git("worktree", "add", "-qb", "trial", str(self.checkout))
        self.source.mkdir()
        payload = self.source / "package.exe"
        payload.write_bytes(b"compiled fixture")
        manifest = self.source / "manifest.json"
        inventory = subprocess.check_output([
            sys.executable, "-B", str(Path(__file__).with_name("artifact_inventory.py").resolve()),
            "--hash-files", str(self.source)], cwd=self.checkout)
        manifest.write_bytes(inventory)
        with self.assertRaises(ValueError):
            capture(self.checkout / "other", 284, "local", "passed", "test", [self.source])
        result = capture(self.store, 284, "trial", "passed", git("rev-parse", "HEAD"),
                         [self.source], [manifest])
        self.assertTrue(result["retirementReady"])
        git("worktree", "remove", str(self.checkout))
        self.assertFalse(self.checkout.exists())
        self.assertEqual(git("rev-parse", "trial"), git("rev-parse", "HEAD"))
        review = verify(self.store, 284, "trial", sha256=result["sha256"])
        self.assertTrue(review["verified"])
        self.assertFalse(review["retirementReady"])
        data = Path(review["path"]).read_bytes()
        self.assertNotIn(b"compiled fixture", data)
        receipt = json.loads(data)
        self.assertEqual(receipt["build"], git("rev-parse", "HEAD"))
        self.assertEqual(json.loads(receipt["records"][str(manifest)]), json.loads(inventory))
        row, = [f for f in receipt["files"] if f["path"] == str(payload)]
        self.assertEqual(row, json.loads(inventory)["files"][0])
        self.assertEqual(row["sha256"], hashlib.sha256(b"compiled fixture").hexdigest())

    def test_only_verified_success_for_the_same_closed_target_is_ready(self):
        self.source.mkdir(parents=True)
        log = self.source / "result.log"
        log.write_text("finished")
        for outcome in ("failed", "partial", "inconclusive", "passed"):
            result = capture(self.store, 284, outcome, outcome, "build", [self.source], [log])
            self.assertEqual(result["retirementReady"], outcome == "passed")
            self.assertEqual(json.loads(Path(result["path"]).read_bytes())["outcome"], outcome)
        with self.assertRaises(ValueError):
            verify(self.store, 284, "passed", sources=[self.checkout])
        with self.assertRaises(ValueError):
            verify(self.store, 284, "passed", sha256="0" * 64)
        log.write_text("modified")
        with self.assertRaises(ValueError):
            verify(self.store, 284, "passed", sources=[self.source])
        self.assertEqual(log.read_text(), "modified")
        Path(result["path"]).write_text("{}")
        with self.assertRaises(ValueError):
            verify(self.store, 284, "passed")

    def test_explicit_records_only_and_store_outside_source(self):
        self.source.mkdir(parents=True)
        for name in ("sample.mp4", "dump.dmp", "package.zip", "worker.dll", "install.msi",
                     "oversized.log", "binary.txt"):
            file = self.source / name
            file.write_bytes(b"x" * 1_100_000 if name == "oversized.log" else b"a\0b")
            with self.assertRaises(ValueError):
                capture(self.store, 284, "trial", "passed", "build", [self.source], [file])
        with self.assertRaises(ValueError):
            capture(self.source / "archive", 284, "trial", "passed", "build", [self.source])
        with self.assertRaises(ValueError):
            capture(self.store, 284, "../escape", "passed", "build", [self.source])
        self.assertFalse(self.store.exists())

    def test_logical_review_thresholds_keep_records_and_originals(self):
        self.source.mkdir(parents=True)
        log = self.source / "result.log"
        log.write_bytes(b"x" * 1_000_000)
        result = capture(self.store, 284, "first", "passed", "test", [self.source], [log])
        self.assertEqual(result["warnings"], ["execution"])
        # Logical byte fixture. Share 5 MB across names instead of writing 1 GB.
        previous = self.store / "284" / "previous"
        previous.mkdir()
        original = previous / "record"
        original.write_bytes(b"x" * 5_000_000)
        for i in range(4):
            (previous / str(i)).hardlink_to(original)
        self.assertEqual(verify(self.store, 284, "first")["warnings"], ["execution", "issue"])
        other = self.store / "283" / "previous"
        other.mkdir(parents=True)
        for i in range(195):
            (other / str(i)).hardlink_to(original)
        review = verify(self.store, 284, "first", sources=[self.source])
        self.assertEqual(review["warnings"], ["execution", "issue", "overall"])
        self.assertEqual(review["sha256"], result["sha256"])
        self.assertEqual(log.stat().st_size, 1_000_000)
        self.assertEqual(original.stat().st_nlink, 200)

    def test_interrupted_transfer_is_unverified_and_retry_is_independent(self):
        self.source.mkdir(parents=True)
        journal = self.source / "retirement.jsonl"
        journal.write_bytes(b'{"removed":true}\n')
        command = [sys.executable, "-B", str(Path(__file__).with_name("artifact_evidence.py").resolve())]
        common = ["--store", str(self.store), "--issue", "284"]
        inputs = ["--source", str(self.source), "--record", str(journal),
                  "--build", "fixture", "--outcome", "passed"]
        # End the real CLI at the publication syscall with its transfer still on disk.
        interrupt = """
import os, runpy, sys
def stop(event, args):
    if event == 'os.rename':
        os._exit(42)
sys.addaudithook(stop)
sys.argv = sys.argv[1:]
sys.path.insert(0, os.path.dirname(sys.argv[0]))
runpy.run_path(sys.argv[0], run_name="__main__")
"""
        interrupted = subprocess.run([*command[:2], "-c", interrupt, command[2], "capture",
                                      *common, "--execution", "stopped", *inputs], timeout=15)
        self.assertEqual(interrupted.returncode, 42)
        with self.assertRaises(ValueError):
            verify(self.store, 284, "stopped")
        retry = json.loads(subprocess.check_output([*command, "capture", *common, "--execution",
                                                    "retry", *inputs], timeout=15))
        self.assertTrue(retry["retirementReady"])
        review = json.loads(subprocess.check_output([*command, "verify", *common, "--execution",
                                                     "retry", "--sha256", retry["sha256"]], timeout=15))
        self.assertEqual(journal.read_text(), json.loads(Path(review["path"]).read_bytes())["records"][str(journal)])
        self.assertTrue(any((self.store / "284" / "stopped").iterdir()))

    def test_existing_closed_inventory_must_match_the_actual_target(self):
        self.source.mkdir(parents=True)
        file = self.source / "fixture"
        file.write_bytes(b"fixture")
        seal = json.loads(subprocess.check_output([
            sys.executable, "-B", str(Path(__file__).with_name("artifact_inventory.py").resolve()),
            "--hash-files", str(self.source)]))
        result = capture(self.store, 284, "sealed", "passed", "test", [self.source], sealed=seal)
        self.assertTrue(result["retirementReady"])
        file.write_bytes(b"changed")
        with self.assertRaises(ValueError):
            capture(self.store, 284, "stale", "passed", "test", [self.source], sealed=seal)
        self.assertFalse(any((self.store / "284" / "stale").glob("*.json")))
        self.assertEqual(file.read_bytes(), b"changed")

    def test_new_empty_subdirectory_blocks_removal(self):
        self.source.mkdir(parents=True)
        capture(self.store, 284, "extra", "passed", "test", [self.source])
        (self.source / "unknown").mkdir()
        with self.assertRaises(ValueError):
            verify(self.store, 284, "extra", sources=[self.source])

    def test_empty_root_replacement_is_drift(self):
        self.source.mkdir(parents=True)
        capture(self.store, 284, "empty", "passed", "test", [self.source])
        self.source.rename(self.checkout / "old")
        self.source.mkdir()
        with self.assertRaises(ValueError):
            verify(self.store, 284, "empty", sources=[self.source])
