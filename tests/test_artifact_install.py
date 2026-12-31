"""Exercise the same Windows admission, evidence and retirement as the installation commands."""
import json
import os
import shutil
import uuid
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from artifact_evidence import capture, verify
from artifact_reservations import active, initialize


@unittest.skipUnless(sys.platform == "win32", "Windows fixture handles")
class Installation(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        # Windows runners can supply an 8.3 alias for TEMP. Use one canonical checkout identity.
        self.root = Path(directory.name).resolve(strict=True)
        self.artifacts = self.root / "artifacts"
        self.artifacts.mkdir()
        self.environment = dict(os.environ, CODEX_THREAD_ID=str(uuid.uuid4()))
        self.ledger = self.artifacts / "f10-reservations.sqlite3"
        initialize(self.ledger)
        subprocess.run(["git", "init", "--quiet"], cwd=self.root, check=True)

    def commit_source(self):
        (self.root / "source.txt").write_text("committed")
        subprocess.run(["git", "add", "source.txt"], cwd=self.root, check=True)
        subprocess.run(["git", "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
                        "commit", "-qm", "base"], cwd=self.root, check=True)

    def test_repeated_disposable_checkouts_leave_only_compact_evidence(self):
        self.commit_source()
        for _ in range(2):
            result = self.invoke("run", """
                $tree = Join-Path $fixtureRoot 'a'
                New-TestCheckout $tree
                if ((Get-Content "$tree/source.txt") -cne 'committed') { throw 'Wrong checkout' }
                if (!(Test-Path "$tree/.git/objects/info/alternates")) { throw 'Copied Git history' }
                Set-Content "$tree/broken.cs" '#error intentional'
                $checkouts[$tree].Changes['broken.cs'] = (Get-FileHash "$tree/broken.cs").Hash
            """)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertFalse(any(p.is_dir() for p in self.artifacts.glob("fixture-*")))
            self.assertFalse(active(self.ledger))
            retained = sum(p.stat().st_size for p in self.artifacts.rglob("*") if p.is_file())
            self.assertLess(retained, 1_000_000, "Unexpected growth including journals and ledger")
        executions = list((self.artifacts / "evidence/280").iterdir())
        self.assertEqual(len(executions), 2)
        for execution in executions:
            receipt = verify(self.artifacts / "evidence", 280, execution.name)
            record = json.loads(Path(receipt["path"]).read_bytes())
            self.assertEqual({Path(row["path"]).name for row in record["files"]}, {"owner.json", "result.json"})

    def test_nested_cleanup_journal_outlives_success(self):
        result = self.invoke("clean", """
            Set-Content "$fixtureRoot/example.retirement.log" 'complete'
        """)
        self.assertEqual(result.returncode, 0, result.stderr)
        journal, = self.artifacts.glob("development/clean-*/records/journals/example.retirement.log")
        self.assertEqual(journal.read_text().strip(), "complete")
        self.assertFalse(any(p.is_dir() for p in self.artifacts.glob("fixture-*")))

    def test_unexpected_source_blocks_successful_fixture_retirement(self):
        self.commit_source()
        result = self.invoke("run", """
            $tree = Join-Path $fixtureRoot 'a'
            New-TestCheckout $tree
            Set-Content "$tree/source.txt" 'unique change'
        """)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Unexpected source change", result.stderr)
        target, = self.artifacts.glob("fixture-*/a/source.txt")
        self.assertEqual(target.read_text().strip(), "unique change")
        self.assertFalse(active(self.ledger))

    def test_unknown_ignored_file_or_sibling_blocks_retirement(self):
        self.commit_source()
        for name in ("a/artifacts/unique.txt", "a/bin/avalonia.pending", "sibling"):
            result = self.invoke("run", """
                New-TestCheckout (Join-Path $fixtureRoot 'a')
                $path = Join-Path $fixtureRoot 'NAME'
                [void][IO.Directory]::CreateDirectory((Split-Path $path))
                Set-Content $path 'unknown'
            """.replace("NAME", name))
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("Unexpected", result.stderr)
            self.assertTrue(any(self.artifacts.glob("fixture-*/" + name)))

    def test_synthetic_git_state_and_uncreated_launcher_sibling_are_protected(self):
        for scenario, body in (
            ("sdk", "New-EmptyTestRepository $fixtureRoot; Set-Content $fixtureRoot/.git/index unique"),
            ("run", "mkdir $fixtureRoot/a; Save-TestInputs $fixtureRoot/a; Set-Content $fixtureRoot/b unique"),
        ):
            result = self.invoke(scenario, body)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("Unexpected", result.stderr)

    def test_unexpected_git_state_blocks_retirement(self):
        self.commit_source()
        result = self.invoke("run", """
            $tree = Join-Path $fixtureRoot 'a'
            New-TestCheckout $tree
            git -C $tree branch unique
            if ($LASTEXITCODE) { throw 'Cannot prepare extra ref.' }
        """)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Unexpected source change", result.stderr)
        self.assertTrue(any(self.artifacts.glob("fixture-*/a/.git/refs/heads/unique")))

    def test_only_exact_generated_fixture_is_removable(self):
        generation = "a" * 32
        script = """
        $ErrorActionPreference = 'Stop'
        Add-Type -Path './HeldPublication.cs'
        $held = [HeldPublication]::new($env:TARGET, $true)
        try { $held.RetireFixture($env:CHECKOUT, 'GENERATION') }
        finally { $held.Dispose() }
        """.replace("GENERATION", generation)
        for name in ("application", "fixture-" + generation):
            target = self.artifacts / name
            target.mkdir()
            (target / "test").write_text("ok")
            result = subprocess.run(["pwsh", "-NoProfile", "-Command", script],
                                    cwd=Path(__file__).resolve().parents[1],
                                    env=dict(os.environ, TARGET=str(target), CHECKOUT=str(self.root)),
                                    capture_output=True, text=True)
            if name == "application":
                self.assertNotEqual(result.returncode, 0)
                self.assertTrue(target.exists())
            else:
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertFalse(target.exists())
                self.assertIn("Complete.", target.with_suffix(".retirement.log").read_text())

    def invoke(self, scenario, body):
        tests = self.root / "tests"
        tests.mkdir(exist_ok=True)
        script = tests / f"{scenario}.ps1"
        script.write_text(body)
        return subprocess.run([sys.executable, "-B", Path(__file__).with_name("install_fixture.py"),
                               scenario, "{}"], cwd=self.root, env=self.environment, capture_output=True, text=True)

    def test_fresh_linked_checkout_uses_shared_ledger_without_local_artifacts(self):
        from artifact_worktree import retire

        primary = self.root
        body = "$fixtureResult.Build = 'fresh'"
        (primary / ".gitignore").write_bytes(b"artifacts/\n")
        (primary / "tests").mkdir()
        (primary / "tests/publication.ps1").write_text(body)
        subprocess.run(["git", "add", "tests", ".gitignore"], cwd=primary, check=True)
        subprocess.run(["git", "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
                        "commit", "--allow-empty", "-qm", "base"], cwd=self.root, check=True)
        subprocess.run(["git", "branch", "-M", "main"], cwd=primary, check=True)
        subprocess.run(["git", "worktree", "add", "-qb", "trial", "artifacts/linked"], cwd=primary, check=True)
        self.root /= "artifacts/linked"
        result = self.invoke("publication", body)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse((self.root / "artifacts").exists())
        execution, = (self.artifacts / "evidence/288").iterdir()
        journal, = (self.artifacts / "development" / execution.name).rglob("*.retirement.log")
        self.assertIn("Complete. Free", journal.read_text())
        self.assertFalse(active(self.ledger))
        store = self.artifacts / "evidence"
        receipt = verify(store, 288, execution.name)
        tip = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=primary, text=True).strip()
        owner = self.environment["CODEX_THREAD_ID"]
        state = dict(owner=owner, released=True, idle=True, consumers=[], unresolved=[])
        retire(primary, self.root, "trial", tip, owner, state.copy, store, 288, execution.name,
               receipt["sha256"], main="refs/heads/main")
        self.assertFalse(self.root.exists())
        self.assertTrue(journal.exists())

    def test_linked_fixture_leaves_unrelated_arrival_in_place(self):
        subprocess.run(["git", "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
                        "commit", "--allow-empty", "-qm", "base"], cwd=self.root, check=True)
        subprocess.run(["git", "worktree", "add", "-q", "--detach", "linked"], cwd=self.root, check=True)
        self.root /= "linked"
        result = self.invoke("uninstall", """
        $fixtureResult.Build = 'fresh'
        [IO.File]::WriteAllText("$PWD/artifacts/keep", 'unrelated')
        """)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((self.root / "artifacts/keep").read_text(), "unrelated")
        self.assertFalse(any((self.root / "artifacts").glob("fixture-*")))

    def assert_compact_retirement(self, record, relative):
        self.assertEqual({Path(row["path"]).name for row in record["files"]}, {"owner.json", "result.json"})
        self.assertEqual({Path(path).name for path in record["records"]}, {"owner.json", "result.json"})
        result = next(data for path, data in record["records"].items() if Path(path).name == "result.json")
        self.assertRegex(json.loads(result)["Digest"], r"^[A-F0-9]{64}$")
        fixture = self.artifacts / ("fixture-" + record["execution"].rsplit("-", 1)[1])
        journal = fixture.with_suffix(".retirement.log").read_text()
        self.assertIn(f"Removed {fixture / relative}\n", journal)
        self.assertIn("Complete. Free ", journal)

    def test_publication_copy_has_compact_evidence_after_retirement(self):
        result = self.invoke("publication", """
        $fixtureResult.Build = 'comparison'
        Set-Content -LiteralPath "$fixtureRoot/app.exe" -Value fixture
        """)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse(any(p.is_dir() for p in self.artifacts.glob("fixture-*")))
        self.assertFalse(active(self.ledger))
        execution, = (self.artifacts / "evidence/288").iterdir()
        verified = verify(self.artifacts / "evidence", 288, execution.name)
        record = json.loads(Path(verified["path"]).read_bytes())
        self.assertEqual(record["build"], "comparison")
        self.assertEqual(record["outcome"], "passed")
        self.assert_compact_retirement(record, "app.exe")

    def test_simulated_interruption_is_verified_before_retirement(self):
        result = self.invoke("install-recovery", """
        $fixtureResult.Build = 'test-publication'
        $pending = New-Item -ItemType Directory -Path "$fixtureRoot/pending-install"
        Set-Content -LiteralPath "$pending/app.exe" -Value fixture
        [IO.Directory]::Move($pending.FullName, "$fixtureRoot/application")
        """)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse(any(p.is_dir() for p in self.artifacts.glob("fixture-*")))
        self.assertFalse(active(self.ledger))
        execution, = (self.artifacts / "evidence/287").iterdir()
        verified = verify(self.artifacts / "evidence", 287, execution.name)
        record = json.loads(Path(verified["path"]).read_bytes())
        self.assertEqual(record["build"], "test-publication")
        self.assertEqual(record["outcome"], "passed")
        self.assert_compact_retirement(record, "application/app.exe")

    def test_public_command_preserves_failed_attempt(self):
        scripts = Path(__file__).parent
        tests = self.root / "tests"
        tests.mkdir()
        for name in ("install.ps1", "install_fixture.py", "install-fixture.ps1"):
            shutil.copy(scripts / name, tests)
        shutil.copy(scripts.parent / "HeldPublication.cs", self.root)
        (self.root / "install.ps1").write_text("[CmdletBinding(SupportsShouldProcess)]param()")
        (self.root / "verify-publication.ps1").write_text("throw 'Missing test publication'")
        environment = dict(os.environ, PYTHONPATH=os.pathsep.join([str(scripts.resolve()), os.getenv("PYTHONPATH", "")]))
        result = subprocess.run(["pwsh", "-NoProfile", "-File", tests / "install.ps1"], cwd=self.root,
                                env=environment, capture_output=True, text=True)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Missing test publication", result.stderr)
        fixture, = self.artifacts.glob("fixture-*")
        self.assertTrue(fixture.is_dir())
        execution, = (self.artifacts / "evidence/287").iterdir()
        verified = verify(self.artifacts / "evidence", 287, execution.name, check_sources=True)
        self.assertFalse(verified["retirementReady"])
        self.assertIn(str(fixture), json.loads(Path(verified["path"]).read_bytes())["sources"])
        self.assertFalse(active(self.ledger))

    def test_reassess_compact_pass(self):
        self.check_retained_pass(legacy=False)

    def test_reassess_previous_full_pass(self):
        self.check_retained_pass(legacy=True)

    def check_retained_pass(self, legacy):
        from contextlib import chdir
        from unittest.mock import patch
        import install_fixture

        (self.root / "tests").mkdir()
        (self.root / "tests/install.ps1").write_text(
            "$fixtureResult.Build = 'review'\nSet-Content \"$fixtureRoot/app.exe\" 'original'")

        def archive(store, issue, execution, outcome, build, sources, records):
            if legacy:
                fixture, = self.artifacts.glob("fixture-*")
                sources = [fixture, *sources]
            return capture(store, issue, execution, outcome, build, sources, records)

        key = "CODEX_THREAD_ID"
        if key in os.environ:
            self.addCleanup(os.environ.__setitem__, key, os.environ[key])
        else:
            self.addCleanup(os.environ.pop, key)
        os.environ[key] = self.environment[key]
        with chdir(self.root):
            # Interrupt before opening a deletion journal, after producing real evidence.
            with patch.object(install_fixture, "retire", return_value=1), patch.object(install_fixture, "capture", archive):
                self.assertEqual(install_fixture.run("install", {}), 1)
            execution, = (self.artifacts / "evidence/287").iterdir()
            fixture, = self.artifacts.glob("fixture-*")
            digest = verify(self.artifacts / "evidence", 287, execution.name)["sha256"]
            target = fixture / "app.exe"
            original = target.read_bytes()
            target.write_bytes(b"modified")
            args = execution.name, digest, "Reviewed and released"
            if legacy:
                with self.assertRaisesRegex(ValueError, "Source inventory changed"):
                    install_fixture.resolve(*args)
            else:
                self.assertNotEqual(install_fixture.resolve(*args), 0)
            self.assertEqual(target.read_bytes(), b"modified")
            target.write_bytes(original)
            self.assertEqual(install_fixture.resolve(*args), 0)
            self.assertFalse(fixture.exists())
            self.assertFalse(active(self.ledger))

    def test_owner_reassessment_requires_original_bytes_and_closed_readers(self):
        result = self.invoke("install", """
        $fixtureResult.Build = 'test-publication'
        Set-Content -LiteralPath "$fixtureRoot/app.exe" -Value fixture
        throw 'verification failed'
        """)
        self.assertNotEqual(result.returncode, 0)
        execution, = (self.artifacts / "evidence/287").iterdir()
        fixture, = self.artifacts.glob("fixture-*")
        target = fixture / "app.exe"
        digest = verify(self.artifacts / "evidence", 287, execution.name)["sha256"]

        def resolve():
            return subprocess.run([sys.executable, "-B", Path(__file__).with_name("install_fixture.py"),
                                   "resolve", execution.name, digest, "Investigation closed; no dependencies"],
                                  cwd=self.root, env=self.environment, capture_output=True, text=True)
        other = fixture / "arrival"
        other.write_text("unowned")
        self.assertNotEqual(resolve().returncode, 0)
        self.assertTrue(target.exists())
        other.unlink()
        with target.open("rb"):
            self.assertNotEqual(resolve().returncode, 0)
        self.assertTrue(target.exists())
        resumed = resolve()
        self.assertEqual(resumed.returncode, 0, resumed.stderr)
        self.assertFalse(fixture.exists())
        self.assertFalse(active(self.ledger))
        self.assertEqual(verify(self.artifacts / "evidence", 287, execution.name)["sha256"], digest)
