"""Exercise the read-only CLI with tiny receipts matching TrialCopies.Finish."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


class RecoveryTests(unittest.TestCase):
    def setUp(self):
        artifacts = Path(__file__).resolve().parents[1] / "artifacts"
        artifacts.mkdir(exist_ok=True)
        temp = tempfile.TemporaryDirectory(dir=artifacts)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name) / "trial"
        self.root.mkdir()
        self.source = self.root.parent / "fixture"
        self.source.write_bytes(b"0123456789")

    def journal(self, *ranges, closed=True):
        copies = []
        for i, (source, offset, expected) in enumerate(ranges):
            path = str(self.root / f"lane-{i}")
            copies.append(dict(Path=path, Identity=f"00000001:{i+1:016X}", Source=str(source),
                               Offset=offset, Bytes=len(expected), Sha256=hashlib.sha256(expected).hexdigest().upper()))
            (self.root / f"copy-{i:02}.json").write_text(json.dumps(dict(Path=path, status="removed")))
        (self.root / "trial-copies.json").write_text(json.dumps(
            dict(build="fixture", reason="test", passedAndClosed=True, copies=copies)))
        if closed:
            (self.root / "trial-copies-closed.json").write_text(json.dumps(
                dict(removed=[item["Path"] for item in copies], retained=0,
                     bytesRemoved=sum(item["Bytes"] for item in copies))))

    def review(self, expected, *sources):
        command = [sys.executable, "-B", Path(__file__).with_name("review-trial-copies.py"), self.root]
        for source in sources:
            command.extend(["--verify-source", source])
        result = subprocess.run(command, capture_output=True, text=True, timeout=15)
        self.assertEqual(result.returncode, expected, result.stderr or result.stdout)
        if expected == 2:
            self.assertIn("Preserve run", result.stderr)
            return
        return json.loads(result.stdout)

    def test_exact_ranges_across_shared_and_distinct_sources(self):
        def snapshot():
            return {p: p.read_bytes() for p in self.root.parent.rglob("*") if p.is_file()}

        other = self.root / "second"
        other.write_bytes(b"abcd")
        self.journal((self.source, 1, b"123"), (self.source, 3, b"345"), (other, 2, b"cd"))
        self.review(2, self.source)
        self.review(2, self.source, other, self.root / "unrelated")
        before = snapshot()
        result = self.review(0, other, self.source)
        self.assertTrue(result["recoveryVerified"])
        self.assertEqual([r["recovery"] for r in result["files"]], ["verified"] * 3)
        self.assertEqual(before, snapshot())

    def test_good_journal_does_not_imply_recoverable_content(self):
        missing = self.root.parent / "missing"
        self.journal((self.source, 1, b"12"), (self.source, 3, b"XX"),
                     (self.source, 9, b"90"), (missing, 0, b"1"))
        self.assertIsNone(self.review(0)["recoveryVerified"])
        result = self.review(1, self.source, missing)
        self.assertTrue(result["reconciled"])
        self.assertFalse(result["recoveryVerified"])
        self.assertIn("preserve", result["action"])
        self.assertEqual([r["recovery"] for r in result["files"]],
                         ["verified", "changed", "truncated", "missing"])

    def test_verified_ranges_cannot_clear_interrupted_retirement(self):
        self.journal((self.source, 0, b"01"), closed=False)
        result = self.review(1, self.source)
        self.assertFalse(result["reconciled"])
        self.assertTrue(result["recoveryVerified"])
        self.assertIn("preserve", result["action"])

    def test_ordinary_parent_reference_still_verifies(self):
        self.journal((self.source, 0, b"01"))
        result = self.review(0, self.root / ".." / self.source.name)
        self.assertTrue(result["recoveryVerified"])
        self.assertEqual(result["action"], "keep remaining evidence")

    def test_rejects_directory(self):
        self.journal((self.root, 0, b"0"))
        self.review(2, self.root)

    @unittest.skipUnless(os.name == "nt", "Windows alternate data stream syntax")
    def test_rejects_source_stream(self):
        stream = Path(str(self.source) + ":extra")
        self.journal((stream, 0, b"0"))
        self.review(2, stream)

    @unittest.skipIf(os.name == "nt", "Symlink creation requires optional Windows privileges")
    def test_parent_traversal_cannot_hide_a_redirected_source(self):
        nested = self.root / "subdir"
        nested.mkdir()
        (self.root / "fixture").write_bytes(b"other")
        link = self.root.parent / "link"
        link.symlink_to(nested, target_is_directory=True)
        supplied = link / ".." / "fixture"
        self.assertEqual(supplied.read_bytes(), b"other")
        self.journal((self.source, 0, b"01"))
        self.review(2, supplied)
        self.review(2, self.source, supplied)
        self.review(2, self.root.parent / "missing" / ".." / "fixture")

    @unittest.skipIf(os.name == "nt", "A colon is not an ordinary Windows filename character")
    def test_colon_in_posix_trial_root_remains_valid(self):
        self.root = self.root.parent / "run:01"
        self.root.mkdir()
        source = self.root / "source:01"
        source.write_bytes(b"01")
        self.journal((source, 0, b"01"))
        self.assertTrue(self.review(0)["reconciled"])
        self.assertTrue(self.review(0, source)["recoveryVerified"])

    @unittest.skipIf(os.name == "nt", "Symlink creation requires optional Windows privileges")
    def test_linked_source_or_parent_is_rejected(self):
        link = self.root / "link"
        link.symlink_to(self.source)
        parent = self.root / "parent"
        parent.symlink_to(self.root.parent, target_is_directory=True)
        for path in (link, parent / self.source.name):
            self.journal((path, 0, b"0"))
            self.review(2, path)
