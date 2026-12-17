import contextlib
import io
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

from lint_csharp import check, new_files


class CSharpLintTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        shutil.copy(".editorconfig", directory.name)
        shutil.copy("global.json", directory.name)
        self.addCleanup(os.chdir, Path.cwd())
        os.chdir(directory.name)
        subprocess.run(["git", "init", "-q"], check=True)
        self.legacy = Path("src/Legacy.cs")
        self.legacy.parent.mkdir()
        self.legacy.write_text("class Legacy{}")
        subprocess.run(["git", "add", str(self.legacy)], check=True)
        self.base = subprocess.check_output(["git", "write-tree"], text=True).strip()
        self.path = Path("projects/Core/New file.cs")
        self.path.parent.mkdir(parents=True)
        self.good = "#nullable enable\ninternal class Sample\n{\n}\n"

    def test_only_new_paths_including_untracked_and_linked_sources(self):
        self.legacy.write_text("class Legacy{ }")
        self.path.write_text(self.good, newline="\n")
        linked = Path("src/Linked.cs")
        linked.write_text(self.good, newline="\n")
        subprocess.run(["git", "add", str(linked)], check=True)
        self.assertEqual(new_files(self.base), [self.path, linked])
        self.assertTrue(check(new_files(self.base)))

    def test_rejects_bad_formatting_without_rewriting(self):
        source = b"#nullable enable\ninternal class Sample{}\n"
        self.path.write_bytes(source)
        with contextlib.redirect_stdout(io.StringIO()) as output:
            self.assertFalse(check([self.path]))
        self.assertIn(str(self.path), output.getvalue())
        self.assertEqual(self.path.read_bytes(), source)

    def test_rejects_disabled_nullable(self):
        self.path.write_text(self.good + "#nullable disable\n", newline="\n")
        with contextlib.redirect_stdout(io.StringIO()) as output:
            self.assertFalse(check([self.path]))
        self.assertIn(str(self.path), output.getvalue())
