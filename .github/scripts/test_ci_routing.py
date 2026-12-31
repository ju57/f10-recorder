"""Exercise the actual required CI gate without GitHub access."""
import os
import re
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

            for path in ("setup-development.ps1", "build.ps1", "run.ps1", "verify-publication.ps1",
                         "install.ps1", "uninstall.ps1", "clean.ps1", "resolve-sdk.ps1",
                         "private-storage.ps1", "tests/sdk.ps1", "src/MediaDependency.cs"):
                with self.subTest(path=path):
                    base = git("rev-parse", "HEAD")
                    tip = commit(path)
                    check(base, tip, "false", tip)
                    check(base, tip, "false")


class RequiredGate(unittest.TestCase):
    def test_contract_cannot_silently_stop_running(self):
        # This portable check must still run if the event test itself is removed.
        jobs = re.split(r"(?m)^  (?=[\w-]+:$)", WORKFLOW)
        job = next(block for block in jobs if block.startswith("events:\n"))
        self.assertNotRegex(job, r"(?m)^ +(?:- )?(?:if|needs|strategy|continue-on-error):")
        self.assertIn("      - name: Run CI event contract\n"
                      "        run: '\"$RUNNER_TEMP/ci-events/bin/python\" -I -B .github/scripts/test_ci_events.py'\n",
                      job + "\n")
        gate = next(block for block in jobs if block.startswith("required:\n"))
        self.assertRegex(gate, r"(?m)^    needs: \[route, markdown, events, core-ubuntu, windows-build, development\]$")
        self.assertIn('          CONTRACT: ${{ needs.events.result }}\n', gate)
        self.assertNotRegex(gate, r"(?m)^ +continue-on-error:")

    def test_both_gates_require_event_contract_on_every_route(self):
        bash = "C:/Program Files/Git/bin/bash.exe" if os.name == "nt" else "bash"
        with tempfile.TemporaryDirectory() as root:
            for suite in ("core-ubuntu", "windows-build"):
                for docs, draft, force in [("false", "false", "false"), ("true", "false", "false"),
                                           ("false", "true", "false"), ("false", "false", "true")]:
                    result = "skipped" if "true" in (docs, draft) else "success"
                    for contract in ("success", "failure", "cancelled", "skipped", ""):
                        env = dict(os.environ, ROUTE="success", MARKDOWN="success", CONTRACT=contract,
                                   SUITE=suite, RESULT=result, DEVELOPMENT=result, LIGHTWEIGHT=draft,
                                   DOCS_ONLY=docs, FORCE_FULL=force)
                        code = subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env, cwd=root)
                        self.assertEqual(code == 0, contract == "success", (suite, docs, draft, force, contract))

    def test_windows_requires_development_suite(self):
        bash = "C:/Program Files/Git/bin/bash.exe" if os.name == "nt" else "bash"
        for docs, draft, suite in [("false", "false", "success"), ("true", "false", "skipped"),
                                   ("false", "true", "skipped")]:
            for result in ("success", "failure", "cancelled", "skipped", ""):
                env = dict(os.environ, CONTRACT="success", ROUTE="success", MARKDOWN="success", RESULT=suite,
                           LIGHTWEIGHT=draft, DOCS_ONLY=docs, FORCE_FULL="false",
                           SUITE="windows-build", DEVELOPMENT=result)
                code = subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env)
                self.assertEqual(code == 0, result == suite, (docs, draft, result))

    def test_missing_suite_cannot_bypass_development(self):
        bash = "C:/Program Files/Git/bin/bash.exe" if os.name == "nt" else "bash"
        env = dict(os.environ, CONTRACT="success", ROUTE="success", MARKDOWN="success", RESULT="success",
                   LIGHTWEIGHT="false", DOCS_ONLY="false", FORCE_FULL="false",
                   SUITE="", DEVELOPMENT="failure")
        self.assertNotEqual(subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env), 0)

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
            env = dict(os.environ, CONTRACT="success", SUITE="core-ubuntu", ROUTE=route, MARKDOWN=markdown, RESULT=result,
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
                        env = dict(os.environ, CONTRACT="success", SUITE="core-ubuntu", MARKDOWN=markdown, RESULT=result,
                                   LIGHTWEIGHT=lightweight,
                                   ROUTE="success", DOCS_ONLY="false", FORCE_FULL="false")
                        code = subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env, cwd=root)
                        expected = "skipped" if lightweight == "true" else "success"
                        self.assertEqual(code == 0, markdown == "success" and result == expected,
                                         (markdown, result, lightweight))


if __name__ == "__main__":
    unittest.main()
