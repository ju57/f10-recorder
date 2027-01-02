"""Exercise the lint command on source text without running its inputs."""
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


class DiscoveryTests(unittest.TestCase):
    def git(self, *args):
        subprocess.run(
            ["git", "-c", "user.name=Lint", "-c", "user.email=lint@example.org",
             "-c", "commit.gpgsign=false", *args],
            cwd=self.root, check=True,
        )

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.git("init", "-q")

    def write(self, name, source):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(source)
        return path

    def lint(self, status, *paths):
        result = subprocess.run(
            ["pwsh", "-NoProfile", "-File", Path("tests/lint.ps1").resolve(), *paths],
            cwd=self.root, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
        )
        self.assertEqual(status, result.returncode, result.stdout)
        return result.stdout.splitlines()

    def test_global_scope_without_adoption_history(self):
        source = "class C { int wrong; void M() { if (true) return; } }"
        files = [self.write(name, source) for name in (
            "tests/IndexedReaderPrototype/Program.cs",
            "tests/MfDecoderPrototype/Program.cs",
            "tests/NativeReplayPrototype/Program.cs",
            "tests/ReplayAcceptanceNative.cs",
        )]
        edited = self.write("src/Edited.cs", "class C { int _value; }")
        self.write("src/Old.cs", source)
        self.git("add", ".")
        self.git("commit", "-qm", "Existing sources")
        edited.write_text(source)
        files.append(edited)
        self.git("mv", "src/Old.cs", "src/Moved.cS")
        files.append(self.root / "src/Moved.cS")
        files.append(self.write("projects/New file.cs", source))
        self.git("add", "projects")
        files.append(self.write("src/Local.CS", source))
        scripts = [self.write(name, "git status") for name in ("script.PS1", "module.psm1")]
        self.write(".gitignore", "output/")
        self.write("output/Generated.cs", source)
        self.write("output/Generated.ps1", "git status")

        explicit = self.lint(1, *files, *scripts)
        for path in files:
            for rule in ("F10CS001", "F10CS002"):
                self.assertTrue(any(line.startswith(f"{path}:1: {rule}") for line in explicit), path)
        for path in scripts:
            self.assertTrue(any(line.startswith(f"{path}:1: F10PS001") for line in explicit), path)
        self.assertCountEqual(explicit, self.lint(1))
        for path in files:
            self.assertEqual(source, path.read_text())
        for path in scripts:
            self.assertEqual("git status", path.read_text())

    def test_existing_contracts_and_unstaged_deletion(self):
        contract = self.write("src/Contract.cs", "[DataContract] class C { int Name; }")
        obsolete = self.write("src/Old.cs", "class C { int wrong; }")
        self.git("add", ".")
        self.git("commit", "-qm", "Existing contract")
        obsolete.unlink()
        self.assertEqual([], self.lint(0))
        self.assertEqual([], self.lint(0, contract))
        self.assertFalse(obsolete.exists())
        self.assertEqual("[DataContract] class C { int Name; }", contract.read_text())
