"""Run with python -I -B tools/ci-classifier/test_classifier.py."""

import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


CLI = Path(__file__).with_name("classify.py").resolve()
FROZEN = "tests/replay-acceptance-accounting.md"


class ClassifierTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.repo = Path(directory.name)
        self.git("init", "--quiet")
        self.git("config", "user.name", "Fixture")
        self.git("config", "user.email", "fixture@example.invalid")
        self.git("config", "core.hooksPath", "unused")
        self.base = self.commit("README.md", "docs/architecture.md", FROZEN)

    def git(self, *args, data=None):
        return subprocess.run(["git", *args], cwd=self.repo, input=data, check=True,
                              stdout=subprocess.PIPE).stdout.decode().strip()

    def commit(self, *paths, content=b"one", mode="100644", parents=None):
        blob = self.git("hash-object", "-w", "--stdin", data=content)
        entries = "".join(f"{mode} {blob}\t{path}\0" for path in paths)
        self.git("update-index", "-z", "--index-info", data=entries.encode())
        if parents is None:
            parents = [self.base] if hasattr(self, "base") else []
        args = [value for parent in parents for value in ("-p", parent)]
        return self.git("commit-tree", self.git("write-tree"), *args, "-m", "fixture")

    def compare(self, *args, expected="full", validate=True, failure=False):
        result = subprocess.run([sys.executable, "-I", "-B", CLI, *args],
                                cwd=self.repo, capture_output=True)
        self.assertEqual(result.returncode, int(failure), result)
        output = json.loads(result.stdout)
        self.assertEqual(output["classification"], expected, output)
        self.assertIs(output["validate_docs"], validate)
        self.assertTrue(output["reasons"])
        return output

    def test_complete_ranges(self):
        code = self.commit("src/App.cs")
        tip = self.commit("README.md", content=b"two", parents=[code])
        self.compare("push", self.base, code, validate=False)
        self.compare("push", code, tip, expected="docs-only")
        for event in ("pr", "push"):
            self.compare(event, self.base, tip)

    def test_divergence(self):
        docs = self.commit("GLOSSARY.md")
        self.git("read-tree", self.base)
        main = self.commit("src/App.cs")
        result = self.compare("pr", main, docs, expected="docs-only")
        self.assertEqual(result["base"], self.base)
        self.compare("push", main, docs)

    def test_protected(self):
        head = self.commit("AGENTS.md", "docs/agents/issue-tracker.md", "docs/coding-standards.md")
        result = self.compare("pr", self.base, head, expected="docs-only")
        self.assertIn("protected-guidance", result["reasons"])

    def test_rename_both_directions(self):
        self.git("update-index", "--force-remove", FROZEN)
        moved = self.commit("GLOSSARY.md")
        self.compare("push", self.base, moved)
        self.compare("push", moved, self.base)

    def test_deletions(self):
        self.git("update-index", "--force-remove", "docs/architecture.md")
        self.compare("pr", self.base, self.commit(), expected="docs-only")
        self.git("update-index", "--force-remove", FROZEN)
        self.compare("pr", self.base, self.commit())

    def test_unknowns(self):
        for path in (FROZEN, "docs/new.md", "readme.md", ".github/workflows/ci.yml",
                     "docs/image.png"):
            with self.subTest(path=path):
                self.git("read-tree", self.base)
                head = self.commit(path, content=b"two")
                self.compare("pr", self.base, head, validate=path.endswith(".md"))

    def test_validator_suffixes(self):
        for path in ("docs/new.markdown", "page.MARKDOWN", "tests/Mixed.MarkDown",
                     "notes.Md", "docs/page.marKdown"):
            with self.subTest(path=path):
                self.git("read-tree", self.base)
                added = self.commit(path)
                edited = self.commit(path, content=b"two", parents=[added])
                mixed = self.commit("src/App.cs", parents=[added])
                self.compare("pr", self.base, added)
                self.compare("push", added, edited)
                self.compare("pr", added, mixed)

    def test_unusual_bytes(self):
        # Windows rejects control characters in the index. Build trees directly.
        blob = self.git("hash-object", "-w", "--stdin", data=b"one")
        empty = self.git("mktree", data=b"")
        base = self.git("commit-tree", empty, "-m", "empty")
        for path, validate in ((b"other\nREADME.md", True), (b"-odd\t\xff", False),
                               (b"page.MarkDown\n", True), (b"page.md\n", True)):
            tree = self.git("mktree", "-z", data=b"100644 blob " + blob.encode() + b"\t" + path + b"\0")
            head = self.git("commit-tree", tree, "-p", base, "-m", "odd")
            self.compare("push", base, head, validate=validate)

    def test_symlink_and_executable(self):
        for mode in ("120000", "100755"):
            head = self.commit("README.md", mode=mode)
            self.compare("push", self.base, head)

    def test_no_checkout_or_import(self):
        head = self.commit("json.py", content=b"raise RuntimeError")
        self.git("read-tree", "--reset", "-u", head)
        before = self.git("write-tree")
        self.compare("push", self.base, head, validate=False)
        self.assertEqual(self.git("write-tree"), before)

    def test_incomplete(self):
        for args in [(), ("tag", self.base, self.base), ("pr", self.base, self.base),
                     ("push", self.base, "0" * 40), ("pr", "1" * 40, self.base),
                     ("pr", "--help", self.base), ("push", self.base, self.git("write-tree"))]:
            self.compare(*args, failure=True)
        head = self.commit("GLOSSARY.md")
        (self.repo / ".git/shallow").write_text(self.base + "\n", encoding="ascii", newline="\n")
        self.compare("pr", self.base, head, failure=True)

    def test_ambiguous_merge_base(self):
        left = self.commit("AGENTS.md")
        right = self.commit("GLOSSARY.md")
        a = self.commit(parents=[left, right])
        b = self.commit("README.md", content=b"two", parents=[right, left])
        self.compare("pr", a, b, failure=True)


if __name__ == "__main__":
    unittest.main()
