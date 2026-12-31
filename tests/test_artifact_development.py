"""Exercise ordinary development admission with synthetic free space and tiny real files."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import uuid
from concurrent.futures import ThreadPoolExecutor
import tempfile
import unittest

from artifact_reservations import active, development, initialize, release, reserve


def plan(shutdown=20_000_000):
    return [dict(parent="scratch", budget=240_000_000 + shutdown, reserve=1,
                 shutdown=shutdown, outputs={"temporary": {"bytes": 120_000_000, "copies": 2}}),
            dict(parent="build", budget=240_000_000, reserve=1,
                 shutdown=10_000_000, outputs={"build": {"bytes": 230_000_000}})]


class Development(unittest.TestCase):
    def setUp(self):
        root = tempfile.TemporaryDirectory()
        self.addCleanup(root.cleanup)
        self.db = Path(root.name) / "reservations.sqlite3"
        initialize(self.db)

    def test_related_budgets_include_copies_and_shutdown_at_threshold(self):
        def probe(name):
            return ("system", 20_500_000_000)

        small = development(self.db, "small", "a", plan(19_999_999), probe, "system")
        self.assertTrue(small["estimateFits"])
        self.assertFalse(small["reserved"])
        self.assertEqual(active(self.db), [])
        exact = development(self.db, "exact", "b", plan(), probe, "system")
        self.assertTrue(exact["reserved"])
        row, = active(self.db)
        self.assertEqual((row["budget"], row["reserve"]), (500_000_000, 20_000_000_000))

    def test_competing_worktrees_have_one_winner_and_recheck_actual_headroom(self):
        def probe(name):
            return ("system", free)

        def claim(run):
            return development(self.db, run, run, plan(), probe, "system")["reserved"]

        free = 20_500_000_000
        with ThreadPoolExecutor(max_workers=2) as pool:
            wins = list(pool.map(claim, ("a", "b")))
        self.assertCountEqual(wins, [True, False])
        owner = "a" if wins[0] else "b"
        self.assertFalse(development(self.db, "small", "other", plan(1), probe, "system")["estimateFits"])
        free = 20_030_000_000
        self.assertTrue(development(self.db, owner, owner, plan(), probe, "system", check=True)["estimateFits"])
        free -= 1
        self.assertFalse(development(self.db, owner, owner, plan(), probe, "system", check=True)["estimateFits"])
        self.assertEqual(len(active(self.db)), 1)
        with self.assertRaises(ValueError):
            development(self.db, owner, "other", plan(), probe, "system", check=True)

    def test_stricter_floor_and_other_development_drive_apply_atomically(self):
        def probe(name):
            return name, free[name]

        request = plan()
        request[0]["reserve"] = 25_000_000_000
        free = dict(scratch=25_259_999_999, build=10_240_000_000)
        self.assertFalse(development(self.db, "first", "a", request, probe, "scratch")["estimateFits"])
        self.assertEqual(active(self.db), [])
        free["scratch"] += 1
        free["build"] -= 1
        self.assertFalse(development(self.db, "second", "a", request, probe, "scratch")["estimateFits"])
        self.assertEqual(active(self.db), [])
        free["build"] += 1
        self.assertTrue(development(self.db, "third", "a", request, probe, "scratch")["reserved"])
        request[0]["outputs"]["temporary"] = {}
        with self.assertRaises(ValueError):
            development(self.db, "unknown", "a", request, probe, "scratch")

    def test_finish_only_after_stopped_and_remaining_files_reconciled(self):
        def probe(name):
            return "shared", 25_000_000_000

        development(self.db, "run", "a", plan(), probe, "system")
        output = self.db.parent / "out"
        for remaining, stopped, owner in (([], False, "a"), ([output], True, "a"), ([], True, "other")):
            with self.assertRaises(ValueError):
                development(self.db, "run", owner, plan(), probe, "system",
                            remaining=remaining, stopped=stopped)
            self.assertEqual(len(active(self.db)), 1)
        output.mkdir()
        (output / "file").write_bytes(b"partial")
        result = development(self.db, "run", "a", plan(), probe, "system", remaining=[output], stopped=True)
        self.assertTrue(result["released"])
        self.assertEqual(result["remaining"]["uniqueBytes"], 7)
        self.assertEqual(active(self.db), [])


    def test_old_release_cannot_bypass_development_reconciliation(self):
        def probe(name):
            return "shared", 25_000_000_000

        reserve(self.db, "legacy", "b", plan(), probe)
        development(self.db, "live", "a", plan(), probe, "system")
        release(self.db, "legacy", "b")
        with self.assertRaises(ValueError):
            release(self.db, "live", "a")
        changed = plan()
        changed[0]["outputs"]["temporary"]["bytes"] -= 1
        with self.assertRaises(ValueError):
            development(self.db, "live", "a", changed, probe, "system", remaining=[], stopped=True)
        self.assertEqual(len(active(self.db)), 1)
        receipt = development(self.db, "live", "a", plan(), probe, "system", remaining=[], stopped=True)
        self.assertTrue(receipt["released"])

    def test_development_command_across_disposable_worktrees(self):
        primary = self.db.parent.resolve()
        linked = primary / "linked"
        (primary / "artifacts").mkdir()
        script = Path(__file__).with_name("artifact_reservations.py").resolve()
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        env["CODEX_THREAD_ID"] = str(uuid.uuid4())

        def git(*args):
            subprocess.run(["git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                            "-c", "commit.gpgsign=false", "-c", "core.hooksPath=disabled", *args],
                           cwd=primary, env=env, capture_output=True, check=True)

        def run(*args, expected=0, root=linked):
            result = subprocess.run([sys.executable, "-B", script, *args], cwd=root,
                                    env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, expected, result.stderr)
            return json.loads(result.stdout) if result.stdout else None

        git("init", "-q")
        git("commit", "-qm", "fixture", "--allow-empty")
        git("worktree", "add", "-q", "--detach", str(linked))
        run("init")

        def assignment_check():
            check = subprocess.run([sys.executable, "-SB", script.with_name("artifact_startup.py"), primary / ".git"],
                                   cwd=linked, env=env, capture_output=True, text=True)
            self.assertEqual(check.returncode, 0, check.stderr)
            return json.loads(check.stdout)["pending"]

        self.assertEqual(assignment_check(), [])
        (linked / "build").mkdir()
        (linked / "scratch").mkdir()
        request = linked / "plan.json"
        request.write_text(json.dumps(plan()), encoding="utf-8")
        system = Path(os.environ["SystemRoot"] if os.name == "nt" else "/")
        floor = 20_000_000_000 if linked.stat().st_dev == system.stat().st_dev else 10_000_000_000
        if shutil.disk_usage(linked).free < floor + 500_000_000:
            self.assertFalse(run("development", "demo", request, expected=1)["estimateFits"])
            self.assertEqual(run("status", root=primary)["active"], [])
            return
        self.assertTrue(run("development", "demo", request)["reserved"])
        self.assertEqual(run("status", root=primary)["active"][0]["run"], "demo")
        pending, = assignment_check()
        self.assertEqual((pending["run"], pending["owner"], pending["plan"]),
                         ("demo", env["CODEX_THREAD_ID"], str(request)))
        self.assertEqual(run("startup", root=primary)["pending"], [pending])
        # Losing the original session cannot turn an old commitment into free capacity.
        original = env.pop("CODEX_THREAD_ID")
        run("finish", "demo", request, "--stopped", "--empty", expected=2)
        env["CODEX_THREAD_ID"] = str(uuid.uuid4())
        os.utime(primary / "artifacts" / "f10-reservations.sqlite3", (1_000_000_000, 1_000_000_000))
        run("finish", "demo", request, "--stopped", "--empty", expected=2)
        self.assertEqual(assignment_check(), [pending])
        env["CODEX_THREAD_ID"] = original
        (linked / "build" / "result").write_bytes(b"fixture")
        self.assertTrue(run("check", "demo", request)["estimateFits"])
        run("finish", "demo", request, "--remaining", "build", expected=2)
        self.assertTrue(run("status", root=primary)["active"])
        receipt = run("finish", "demo", request, "--stopped", "--remaining", "build", "scratch")
        self.assertEqual(receipt["remaining"]["uniqueBytes"], 7)
        self.assertEqual(run("status", root=primary)["active"], [])
        self.assertEqual(assignment_check(), [])
