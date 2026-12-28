"""Use tiny synthetic plans and separate SQLite connections, without allocating media."""
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import uuid

from artifact_reservations import active, initialize, release, reserve


def plan(*paths):
    return [dict(parent=path, budget=40, reserve=21, shutdown=5,
                 outputs={"fixture": {"bytes": 35}}) for path in paths]


class Reservations(unittest.TestCase):
    def setUp(self):
        root = tempfile.TemporaryDirectory()
        self.addCleanup(root.cleanup)
        self.db = Path(root.name) / "reservations.sqlite3"
        initialize(self.db)

    def test_missing_or_damaged_ledger_cannot_silently_admit(self):
        for state in ("missing", "truncated", "unrelated"):
            path = self.db.with_name(state)
            initialize(path)
            reserve(path, "old", "owner", plan("x"), lambda p: ("shared", 100))
            path.unlink()
            if state == "truncated":
                path.touch()
            elif state == "unrelated":
                db = sqlite3.connect(path)
                db.execute("CREATE TABLE unrelated (id INTEGER)")
                db.close()
            with self.subTest(state=state), self.assertRaises((ValueError, sqlite3.Error)):
                reserve(path, "new", "a", plan("x"), lambda p: ("shared", 100))

    def test_comparable_directory_inventory_does_not_hold_the_writer_lock(self):
        def probe(name):
            return ("shared", 100)

        def scan(roots):
            release(self.db, "first", "a")
            return dict(uniqueBytes=35, skippedLinks=[], volumes={})

        reserve(self.db, "first", "a", plan("x"), probe)
        second = plan("y")
        second[0]["outputs"] = {"copy": {"directory": "prior"}}
        with patch("artifact_preflight.inventory", side_effect=scan):
            self.assertTrue(reserve(self.db, "second", "b", second, probe)["reserved"])

    def test_simultaneous_requests_admit_one_then_require_owner_release(self):
        def claim(run):
            return reserve(self.db, run, run, plan(run), lambda p: ("shared", 100))["estimateFits"]

        with ThreadPoolExecutor(max_workers=2) as pool:
            results = list(pool.map(claim, ("a", "b")))
        self.assertCountEqual(results, [True, False])
        winner = "a" if results[0] else "b"
        loser = "b" if results[0] else "a"
        with self.assertRaises(ValueError):
            release(self.db, winner, loser)
        self.assertEqual([row["run"] for row in active(self.db)], [winner])
        self.assertFalse(claim(loser))
        release(self.db, winner, winner)
        self.assertTrue(claim(loser))
        with self.assertRaises(ValueError):
            claim(winner)

    def test_all_volumes_or_none_and_no_expiry_on_reopen(self):
        def probe(name):
            return (name, 100)

        self.assertTrue(reserve(self.db, "first", "a", plan("x"), probe)["estimateFits"])
        self.assertFalse(reserve(self.db, "second", "b", plan("x", "y"), probe)["estimateFits"])
        self.assertTrue(reserve(self.db, "third", "b", plan("y"), probe)["estimateFits"])
        self.assertEqual({row["volume"] for row in active(self.db)}, {"x", "y"})
        release(self.db, "third", "b")
        release(self.db, "first", "a")
        self.assertTrue(reserve(self.db, "second", "b", plan("x", "y"), probe)["estimateFits"])
        release(self.db, "second", "b")
        self.assertEqual(active(self.db), [])

    def test_only_own_budget_and_floor_persist_after_another_release(self):
        def probe(name):
            return ("shared", 135)

        large = plan("a")
        large[0]["reserve"] = 55
        reserve(self.db, "one", "a", large, probe)
        reserve(self.db, "two", "b", plan("b"), probe)
        release(self.db, "one", "a")
        report = reserve(self.db, "three", "c", plan("c"), probe)
        self.assertEqual(report["volumes"]["shared"]["headroom"], 34)

    def test_invalid_budget_does_not_consume_space(self):
        bad = plan("a")
        bad[0]["shutdown"] = 6
        report = reserve(self.db, "bad", "a", bad, lambda p: ("disk", 100))
        self.assertFalse(report["estimateFits"])
        self.assertEqual(active(self.db), [])

    def test_cli_shares_one_ledger_across_worktrees(self):
        primary = self.db.parent.resolve()
        linked = primary / "linked"
        (primary / "artifacts").mkdir()
        script = Path(__file__).with_name("artifact_reservations.py").resolve()
        owner = str(uuid.uuid4())
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}

        def git(*args):
            subprocess.run(["git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                            "-c", "commit.gpgsign=false", "-c", "core.hooksPath=disabled", *args],
                           cwd=primary, env=env, capture_output=True, check=True)

        def run(root, *args, expected=0, identity=owner):
            session = dict(env)
            session.pop("CODEX_THREAD_ID", None)
            if identity is not None:
                session["CODEX_THREAD_ID"] = identity
            result = subprocess.run([sys.executable, "-B", script, *args], cwd=root,
                                    env=session, capture_output=True, text=True)
            self.assertEqual(result.returncode, expected, result.stderr)
            if identity != owner:
                self.assertIn("CODEX_THREAD_ID", result.stderr)
            return json.loads(result.stdout) if result.stdout else None

        git("init", "-q")
        git("commit", "-qm", "fixture", "--allow-empty")
        git("worktree", "add", "-q", "--detach", str(linked))
        run(linked, "status", expected=2)
        self.assertTrue(run(primary, "init")["initialized"])
        run(linked, "init", expected=2)
        request = primary / "plan.json"
        request.write_text(json.dumps(plan(str(primary))), encoding="utf-8")
        self.assertTrue(run(linked, "reserve", "first", request)["reserved"])
        for invalid in (None, "invalid"):
            run(linked, "reserve", "extra", request, identity=invalid, expected=2)
            run(linked, "release", "first", "--stopped", identity=invalid, expected=2)
        run(linked, "release", "first", expected=2)
        remaining, = run(primary, "status")["active"]
        self.assertEqual((remaining["run"], remaining["owner"]), ("first", owner))
        run(linked, "release", "first", "--stopped")
        self.assertEqual(run(primary, "status")["active"], [])
