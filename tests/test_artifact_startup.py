"""Exercise the shared assignment check without touching a real reservation ledger."""
from pathlib import Path
import sqlite3
import tempfile
import unittest

from artifact_reservations import development, initialize, reserve, startup
from test_artifact_development import plan


def capacity(parent):
    return "shared", 25_000_000_000


class AssignmentStartup(unittest.TestCase):
    def setUp(self):
        root = tempfile.TemporaryDirectory()
        self.addCleanup(root.cleanup)
        self.db = Path(root.name) / "reservations.sqlite3"
        initialize(self.db)

    def test_only_unfinished_substantial_development_needs_follow_up(self):
        reserve(self.db, "recording", "other", plan(), capacity)
        development(self.db, "small", "owner", plan(1), capacity, "system")
        self.assertEqual(startup(self.db), {"pending": []})
        development(self.db, "cancel", "owner", plan(), capacity, "system")
        pending, = startup(self.db)["pending"]
        self.assertEqual((pending["run"], pending["owner"], pending["cwd"]),
                         ("cancel", "owner", str(Path.cwd())))
        self.assertEqual(pending["volumes"]["shared"]["budget"], 500_000_000)
        self.assertIn("explicit recovery", pending["followUp"])
        for owner, stopped in [("owner", False), ("other", True)]:
            with self.assertRaises(ValueError):
                development(self.db, "cancel", owner, plan(), capacity, "system",
                            remaining=[], stopped=stopped)
            self.assertEqual(startup(self.db)["pending"], [pending])
        development(self.db, "cancel", "owner", plan(), capacity, "system",
                    remaining=[], stopped=True)
        for _ in range(2):
            self.assertEqual(startup(self.db), {"pending": []})

    def test_partial_retirement_rechecks_journal_and_output_without_replaying(self):
        journal = self.db.parent / "deletion.log"
        output = self.db.parent / "partial"
        output.mkdir()
        survivor = output / "survivor"
        survivor.write_bytes(b"untouched")
        args = (self.db, "partial", "owner", plan(), capacity, "system")
        development(*args, journal=journal)
        pending, = startup(self.db)["pending"]
        self.assertEqual(pending["journal"], str(journal))
        stopped = dict(remaining=[output], stopped=True)
        with self.assertRaises((ValueError, FileNotFoundError)):
            development(*args, **stopped, review=True)
        journal.write_text("removed one\nintent survivor\n")
        receipt = development(*args, **stopped, review=True)
        self.assertFalse(receipt["released"])
        self.assertEqual(receipt["remaining"]["files"][0]["path"], str(survivor))
        with self.assertRaises(ValueError):
            development(*args, **stopped)
        journal.write_text("removed one\nintent survivor\nfailed survivor\n")
        with self.assertRaises(ValueError):
            development(*args, **stopped, reviewed_journal=receipt["reviewDigest"])
        receipt = development(*args, **stopped, review=True)
        (output / "new").write_bytes(b"late")
        with self.assertRaises(ValueError):
            development(*args, **stopped, reviewed_journal=receipt["reviewDigest"])
        self.assertEqual(startup(self.db)["pending"], [pending])
        reviewed = development(*args, **stopped, review=True)["reviewDigest"]
        self.assertTrue(development(*args, **stopped, reviewed_journal=reviewed)["released"])
        self.assertEqual(startup(self.db), {"pending": []})
        self.assertEqual(survivor.read_bytes(), b"untouched")
        self.assertTrue(journal.exists())

    def test_incomplete_ledger_cannot_report_healthy_startup(self):
        db = sqlite3.connect(self.db)
        try:
            db.execute("DROP TABLE allocations")
        finally:
            db.close()
        with self.assertRaises((ValueError, sqlite3.Error)):
            startup(self.db)
