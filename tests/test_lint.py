"""Exercise the lint command on source text without running its inputs."""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


class LintTests(unittest.TestCase):
    def lint(self, source, suffix=".ps1", status=1):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory, "sample file" + suffix)
            path.write_text(source, encoding="utf-8")
            result = subprocess.run(
                ["pwsh", "-NoProfile", "-File", "tests/lint.ps1", str(path)],
                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
            )
            self.assertEqual(status, result.returncode, result.stdout)
            self.assertEqual(source, path.read_text(encoding="utf-8"))
            return result.stdout

    def test_ignored_native_failure(self):
        output = self.lint("dotnet build\nWrite-Host 'Success'\n")
        self.assertIn("sample file.ps1:1: F10PS001", output)

    def test_overwritten_before_check_in_function(self):
        output = self.lint("function Build {\n$x = git status\ndotnet build\nexit $LASTEXITCODE\n}")
        self.assertIn("sample file.ps1:2: F10PS001", output)

    def test_valid_results_and_uncertain_calls(self):
        self.lint("""
git status
$code = $LASTEXITCODE
python test.py
if ($LASTEXITCODE -ne 1 -or $code) { throw 'Unexpected result' }
& $tool
$p = Start-Process app -Wait -PassThru
if ($p.ExitCode) { throw 'Failed' }
pwsh -File script.ps1
exit $LASTEXITCODE
""", status=0)

    def test_native_error_policy_and_shadowed_commands(self):
        self.lint("$ErrorActionPreference = 'Stop'\n$PSNativeCommandUseErrorActionPreference = $true\ngit status\n", status=0)
        self.lint("function git { 'mock' }\ngit status\n", status=0)

    def test_comments_do_not_consume_exit_status(self):
        self.assertIn("F10PS001", self.lint("git status # $LASTEXITCODE\nexit 0"))

    def test_braces(self):
        output = self.lint("class C { void M() { if (true) return; } }", ".cs")
        self.assertIn("sample file.cs:1: F10CS001", output)
        self.lint("class C { void M() { if (true) { } else if (false) { } } }", ".cs", 0)

    def test_fields(self):
        output = self.lint("class C { private int wrong; static int _wrong; }", ".cs")
        self.assertEqual(2, output.count("F10CS002"), output)
        self.lint("""class C {
    int _value;
    static readonly int s_count;
    private const int Limit = 1;
    public int Contract;
    [DataMember] private int Serialized;
}
[StructLayout(LayoutKind.Sequential)] struct Native { private int Offset; }
""", ".cs", 0)

    def test_pipeline_result_and_explicit_failure(self):
        output = self.lint("$text = git status | Out-String\nWrite-Output $text")
        self.assertIn("F10PS001", output)
        self.lint("git status | Out-String\nif (!$?) { throw 'failed' }", status=0)
        self.lint("dotnet build || exit 1", status=0)

    def test_nested_failure_overridden_by_success(self):
        self.assertIn("F10PS001", self.lint("function Build { dotnet build; exit 0 }"))
        self.lint("if ($build) { dotnet build } else { dotnet publish }\nexit $LASTEXITCODE", status=0)

    def test_bad_powershell_input_cannot_pass_silently(self):
        self.assertIn("F10PS000", self.lint("if ("))

    def test_writes_and_stale_success_do_not_preserve_a_result(self):
        for source in ("git status; Write-Host done; if (!$?) { throw }",
                       "git status; $LASTEXITCODE = 0; exit 0"):
            with self.subTest(source=source):
                self.assertIn("F10PS001", self.lint(source))

    def test_inactive_native_error_policy(self):
        for setup in ("$PSNativeCommandUseErrorActionPreference = $false",
                      "function Other { $PSNativeCommandUseErrorActionPreference = $true }"):
            with self.subTest(setup=setup):
                self.assertIn("F10PS001", self.lint(setup + "\ngit status; exit 0"))


class MigrationTests(unittest.TestCase):
    source = "class C { int wrong; }"

    def git(self, *args):
        return subprocess.check_output(
            ["git", "-c", "user.name=Lint", "-c", "user.email=lint@example.org", *args],
            cwd=self.root, text=True,
        ).strip()

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.git("clone", "--quiet", "--shared", "--no-checkout", str(Path.cwd()), ".")
        self.clean = self.root / "projects/F10Recorder.AcceptanceUi/DesktopSave.cs"
        self.legacy = self.root / "tests/ReplayAcceptanceNative.cs"
        self.clean.parent.mkdir(parents=True)
        self.legacy.parent.mkdir()
        self.clean.write_text("class C { int _value; }")
        self.legacy.write_text(self.source)
        self.git("add", ".")
        self.git("commit", "-qm", "Trusted tree")
        self.git("update-ref", "refs/remotes/origin/main", "HEAD")

    def lint(self, status, event="", args=(), **payload):
        path = self.root / "event.json"
        path.write_text(json.dumps(payload))
        before = self.git("status", "--porcelain")
        result = subprocess.run(
            ["pwsh", "-NoProfile", "-File", Path("tests/lint.ps1").resolve(), *args], cwd=self.root,
            env={**os.environ, "GITHUB_EVENT_NAME": event, "GITHUB_EVENT_PATH": str(path),
                 "GITHUB_REF": "refs/heads/main"},
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
        )
        self.assertEqual(status, result.returncode, result.stdout)
        self.assertEqual(before, self.git("status", "--porcelain"))
        return result.stdout

    def test_default_scope_includes_tracked_and_untracked_sources(self):
        self.clean.write_text(self.source)
        self.legacy.write_text(self.source + "// unrelated edit")
        (self.root / "projects/Tracked.cs").write_text(self.source)
        self.git("add", "projects")
        (self.root / "projects/Local.CS").write_text(self.source)
        (self.root / "script.ps1").write_text("git status")
        output = self.lint(1)
        base = self.git("rev-parse", "HEAD")
        self.assertEqual(output, self.lint(1, "pull_request", pull_request={"base": {"sha": base}}))
        self.assertNotIn(self.legacy.name, output)
        for name in (self.clean.name, "Tracked.cs", "Local.CS", "script.ps1"):
            self.assertIn(name + ":1: F10", output)

    def test_migration_then_regression_on_pr_merge_and_main_push(self):
        self.legacy.write_text("class C { int _value; }")
        self.git("commit", "-qam", "Land migration")
        base = self.git("rev-parse", "HEAD")
        self.legacy.write_text(self.source)
        self.git("commit", "-qam", "Regress")
        feature = self.git("rev-parse", "HEAD")
        self.git("checkout", "-q", "--detach", base)
        self.git("merge", "-q", "--no-ff", "-m", "Test merge", feature)
        expected = self.legacy.name + ":1: F10CS002"
        self.assertIn(expected, self.lint(1, args=("-MigrationBase", base)))
        self.git("update-ref", "refs/remotes/origin/main", "HEAD")
        self.assertIn(expected, self.lint(1, "pull_request", pull_request={"base": {"sha": base}}))
        self.assertIn(expected, self.lint(1, "push", before=base))
        self.assertEqual(self.source, self.legacy.read_text())

    def test_move_to_vacated_path_and_deletion(self):
        self.clean.unlink()
        self.legacy.write_text(self.source + "// unrelated edit")
        self.lint(0)
        self.git("commit", "-qam", "Remove clean file")
        self.git("update-ref", "refs/remotes/origin/main", "HEAD")
        self.lint(0)
        self.git("mv", str(self.legacy), str(self.clean))
        output = self.lint(1)
        self.assertIn(self.clean.name + ":1: F10CS002", output)
        self.assertEqual(output, self.lint(1, "push", before=self.git("rev-parse", "HEAD")))

    def test_missing_history_fails_closed(self):
        self.assertIn("migration base", self.lint(1, "push", before="0" * 40))
        self.assertIn("migration base", self.lint(1, "pull_request"))
        self.git("update-ref", "-d", "refs/remotes/origin/main")
        self.assertIn("Fetch origin/main", self.lint(1))

    def test_paths_added_after_adoption_remain_protected(self):
        added = self.root / "projects/new file.cS"
        added.write_text(self.source)
        self.git("add", ".")
        self.git("commit", "-qm", "Post adoption path")
        self.git("update-ref", "refs/remotes/origin/main", "HEAD")
        self.assertIn(added.name + ":1: F10CS002", self.lint(1))

    def test_additional_base_cannot_exempt_a_clean_main_path(self):
        self.clean.write_text(self.source)
        self.git("commit", "-qam", "Regress")
        tip = self.git("rev-parse", "HEAD")
        output = self.lint(1, args=("-MigrationBase", tip))
        self.assertIn(self.clean.name + ":1: F10CS002", output)
