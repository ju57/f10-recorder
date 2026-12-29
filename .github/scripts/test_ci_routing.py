"""Exercise the actual required CI gate without GitHub access."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

WORKFLOW = (Path(__file__).resolve().parents[1] / "workflows/ci.yml").read_text(encoding="utf-8")
GATE = WORKFLOW.split("  required:\n", 1)[1].split("        run: |\n", 1)[1].split("\n      - name:", 1)[0]


class DocumentationPaths(unittest.TestCase):
    def test_complete_ranges(self):
        script = Path(__file__).with_name("ci_docs.py").resolve()
        with tempfile.TemporaryDirectory() as root:
            def git(*args):
                return subprocess.check_output(["git", *args], cwd=root, text=True).strip()

            def commit(path):
                file = Path(root, path)
                file.parent.mkdir(parents=True, exist_ok=True)
                file.write_text("test", encoding="utf-8")
                git("add", "--", path)
                git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
                    "-c", "commit.gpgsign=false", "commit", "-qm", "fixture")
                return git("rev-parse", "HEAD")

            def check(base, tip, expected, head=""):
                output = Path(root, "output")
                output.write_text("", encoding="utf-8")
                env = dict(os.environ, BASE=base, GITHUB_SHA=tip, PR_HEAD=head, GITHUB_OUTPUT=str(output))
                subprocess.check_call([sys.executable, "-I", "-B", script], cwd=root, env=env)
                self.assertEqual(output.read_text().strip(), "docs_only=" + expected)

            git("init", "-q")
            start = commit("old.cs")
            docs = commit("docs/deep/guide.md")
            check(start, docs, "true", docs)
            check(start, docs, "true")
            check(start, start, "false")
            workflow = commit(".github/workflows/ci.yml")
            latest = commit("README.md")
            check(start, latest, "false", latest)
            check(workflow, latest, "true")
            git("mv", "old.cs", "docs/new.md")
            renamed = commit("GLOSSARY.md")
            check(latest, renamed, "false")
            check(start, renamed, "false", docs)
            check(start, docs, "false", latest)
            check(renamed, commit("AGENTS.md"), "false")


class RequiredGate(unittest.TestCase):
    def test_docs_require_markdown_and_skipped_suites(self):
        bash = "C:/Program Files/Git/bin/bash.exe" if os.name == "nt" else "bash"
        for route, markdown, result, force, expected in [
            ("success", "success", "skipped", "false", True),
            ("success", "success", "skipped", "true", False),
            ("failure", "success", "skipped", "false", False),
            ("success", "failure", "skipped", "false", False),
            ("success", "success", "failure", "false", False),
            ("success", "success", "cancelled", "false", False),
        ]:
            env = dict(os.environ, ROUTE=route, MARKDOWN=markdown, RESULT=result,
                       LIGHTWEIGHT="false", DOCS_ONLY="true", FORCE_FULL=force)
            code = subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env)
            self.assertEqual(code == 0, expected)

    def test_required_outcomes(self):
        bash = "C:/Program Files/Git/bin/bash.exe" if os.name == "nt" else "bash"
        states = ("success", "failure", "cancelled", "skipped")
        with tempfile.TemporaryDirectory() as root:
            for markdown in states:
                for result in states:
                    for lightweight in ("true", "false"):
                        env = dict(os.environ, MARKDOWN=markdown, RESULT=result, LIGHTWEIGHT=lightweight,
                                   ROUTE="success", DOCS_ONLY="false", FORCE_FULL="false")
                        code = subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env, cwd=root)
                        expected = "skipped" if lightweight == "true" else "success"
                        self.assertEqual(code == 0, markdown == "success" and result == expected,
                                         (markdown, result, lightweight))


if __name__ == "__main__":
    unittest.main()
