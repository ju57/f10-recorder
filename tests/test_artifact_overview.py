import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


class OverviewTests(unittest.TestCase):
    def git(self, *args):
        return subprocess.check_output([
            "git", "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
            "-c", "commit.gpgsign=false", *args], cwd=self.repo)

    def setUp(self):
        artifacts = Path(__file__).resolve().parents[1] / "artifacts"
        artifacts.mkdir(exist_ok=True)
        temporary = tempfile.TemporaryDirectory(dir=artifacts)
        self.addCleanup(temporary.cleanup)
        self.repo = Path(temporary.name)
        self.git("init", "--quiet", "-b", "main")
        self.git("commit", "--allow-empty", "-qm", "base")
        self.linked = self.repo / "artifacts" / "linked checkout"
        self.git("worktree", "add", "-qb", "trial", str(self.linked))
        self.sdk = self.repo / "shared sdk"

    def report(self, *, details=True):
        script = Path(__file__).with_name("artifact_overview.py").absolute()
        env = dict(os.environ, F10_SDK_CACHE=str(self.sdk), F10_NUGET_CACHE=str(self.repo / "packages"))
        command = [sys.executable, "-B", script]
        if details:
            command.append("--details")
        return json.loads(subprocess.check_output(command, cwd=self.linked, env=env))

    def put(self, path, data):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        return path

    def test_assignment_and_worktree_journals_follow_the_target_checkout(self):
        release = self.repo / "artifacts/release.json.jsonl"
        worktree = self.repo / "artifacts/evidence/289/trial.worktree.jsonl"
        self.put(release, json.dumps(dict(stage="blocked", reason="owner changed",
                                         assignment=dict(target=str(self.linked), owner="writer"))).encode())
        self.put(worktree, json.dumps(dict(stage="pending", path=str(self.linked), owner="writer")).encode())
        summary = self.report(details=False)
        self.assertEqual(summary["retirements"], 2)
        self.assertEqual(summary["blockedCheckouts"], 1)
        self.assertIsNone(summary["pending"])
        self.assertIsNone(summary["reservations"])
        self.assertGreater(summary["exclusions"], 0)
        primary, linked = self.report()["checkouts"]
        self.assertIn(str(release), linked["blockers"])
        self.assertIn(str(worktree), linked["blockers"])
        self.assertNotIn(str(release), primary["blockers"])
        self.assertEqual({row["stage"] for row in linked["retirements"]}, {"blocked", "pending"})
        self.put(worktree, json.dumps(dict(stage="verified", path=str(self.linked), owner="writer")).encode())
        self.assertNotIn(str(worktree), self.report()["checkouts"][1]["blockers"])

    def test_nested_checkouts_and_shared_files(self):
        build = self.put(self.repo / "bin/avalonia/app", b"x" * 8192)
        self.sdk.mkdir()
        os.link(build, self.sdk / "app")
        publication = self.linked / "bin/publications/pkg"
        publication.mkdir(parents=True)
        os.link(build, publication / "app")
        self.put(self.linked / "projects/X/obj/input", b"asset")
        self.put(self.repo / "artifacts/test/result", b"done")
        report = self.report()
        primary, linked = report["checkouts"]
        self.assertEqual(primary["path"], str(self.repo))
        self.assertEqual(linked["path"], str(self.linked))
        self.assertEqual({g["category"] for g in primary["groups"]}, {"build", "test"})
        self.assertEqual({g["category"] for g in linked["groups"]}, {"publication", "intermediate"})
        volume = report["volumes"][str(build.stat().st_dev)]
        self.assertEqual(volume["logicalBytes"], 24585)
        self.assertEqual(volume["distinctBytes"], 8201)
        self.assertEqual(volume["sharedBytes"], 8192)
        self.assertGreater(volume["freeBytes"], 0)
        self.assertEqual(volume["distinctAllocatedBytes"], sum(
            group["distinctAllocatedBytes"] for row in [primary, linked, report["shared"]]
            for group in row["groups"]))

    def test_consumers_evidence_and_unfinished_operations_are_read_only(self):
        from artifact_reservations import development, initialize
        from artifact_startup import ledger

        db = ledger(self.repo / ".git")
        initialize(db)
        device = str(self.repo.stat().st_dev)
        plan = [dict(parent=str(self.repo), budget=500_000_000, reserve=10, shutdown=10,
                     outputs=dict(build=dict(bytes=100)))]
        previous = Path.cwd()
        try:
            os.chdir(self.linked)
            development(db, "build", "builder", plan, probe=lambda _: (device, 40_000_000_000))
        finally:
            os.chdir(previous)
        self.put(self.repo / ".tools/build-consumer-1.json",
                 json.dumps(dict(Consumer=str(self.linked), Purpose="offline checks")).encode())
        self.put(self.repo / "artifacts/evidence/283/run/log", b"x" * 1_000_000)
        self.put(self.repo / "bin/avalonia/app", b"x" * 8192)

        def snapshot():
            return {p: (p.stat().st_mtime_ns, p.read_bytes() if p.is_file() else None)
                    for p in self.repo.rglob("*")}

        before = snapshot()
        report = self.report()
        summary = self.report(details=False)
        self.assertEqual(before, snapshot())
        self.assertEqual(summary["checkouts"], 2)
        self.assertEqual(summary["logicalBytes"]["evidence"], 1_000_000)
        self.assertEqual(summary["pending"], 1)
        self.assertEqual(summary["reservations"], 1)
        self.assertEqual(summary["evidenceReview"], len(report["evidenceReview"]))
        self.assertNotIn(str(self.repo), json.dumps(summary))
        primary, linked = report["checkouts"]
        self.assertEqual(primary["consumers"][0]["purpose"], "offline checks")
        self.assertEqual(primary["owner"], "unknown")
        self.assertEqual(linked["pending"][0]["owner"], "builder")
        self.assertEqual(report["volumes"][device]["reservations"][0]["budget"], 500_000_000)
        self.assertEqual(report["volumes"][device]["potentiallyReclaimableBytes"], 0)
        self.assertIn("evidence", {g["category"] for g in primary["groups"]})
        self.assertIn("execution", report["evidenceReview"][0]["scope"])

    def test_unavailable_checkout_and_redirected_dependency_are_excluded(self):
        lost = self.repo / "lost"
        self.git("worktree", "add", "-qb", "lost", str(lost))
        lost.rename(self.repo / "elsewhere")
        outside = self.repo / "outside"
        self.put(outside / "unrelated", b"secret")
        if os.name == "nt":
            import _winapi
            _winapi.CreateJunction(str(outside), str(self.sdk))
        else:
            self.sdk.symlink_to(outside, target_is_directory=True)
        report = self.report()
        paths = {item["path"] for item in report["exclusions"]}
        self.assertIn(str(lost), paths)
        self.assertIn(str(self.sdk), paths)
        self.assertFalse(report["shared"]["groups"])
        self.assertEqual(report["volumes"][str(outside.stat().st_dev)]["logicalBytes"], 0)

    def test_only_unshared_build_allocations_are_potential_candidates_until_held(self):
        from artifact_reservations import initialize
        from artifact_startup import ledger

        initialize(ledger(self.repo / ".git"))
        root = self.repo / "bin/avalonia"
        build = self.put(root / "F10Recorder.Desktop.dll", b"x" * 8192)
        self.put(self.repo / "bin/avalonia.owner", b"a" * 32 + b" " + b"B" * 64)
        self.put(self.repo / ("bin/avalonia." + "a" * 32 + ".inventory.json"), b"{}")
        self.put(self.repo / "bin/publications/rc/file", b"x" * 8192)
        device = str(build.stat().st_dev)
        first = self.report()
        build_group = next(g for g in first["checkouts"][0]["groups"] if g["root"] == str(root))
        estimate = first["volumes"][device]["potentiallyReclaimableBytes"]
        self.assertGreater(estimate, 0)
        self.assertEqual(estimate, build_group["distinctAllocatedBytes"])
        self.put(self.repo / ".tools/build-close.pending", b"{}")
        self.put(self.repo / "bin/avalonia.retain", b"")
        held = self.report()
        self.assertEqual(held["volumes"][device]["potentiallyReclaimableBytes"], 0)
        self.assertIn("build-close.pending", str(held["checkouts"][0]["blockers"]))

    def test_shared_cache_inside_artifacts_is_only_counted_once_and_stays_protected(self):
        self.sdk = self.repo / "artifacts/shared"
        self.put(self.sdk / "sdk", b"sdk")
        report = self.report()
        self.assertEqual(report["volumes"][str(self.repo.stat().st_dev)]["logicalBytes"], 3)
        self.assertEqual(report["shared"]["groups"][0]["category"], "dependency")
        self.assertIn("hard links", report["limitations"])

    def test_empty_retention_marker_and_partial_transfer_remain_visible(self):
        marker = self.linked / "bin/publications/pkg.retain"
        marker.mkdir(parents=True)
        transfer = self.put(self.repo / "artifacts/evidence/283/run/transfer.partial", b"interrupted")
        primary, linked = self.report()["checkouts"]
        self.assertIn(str(marker), linked["blockers"])
        self.assertIn(str(transfer), primary["blockers"])
