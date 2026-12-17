"""Exercise the actual CI scripts with disposable histories, no GitHub token."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import textwrap
import time
import unittest

ROOT = Path(__file__).resolve().parents[2]
WORKFLOW = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")


SELECT = textwrap.dedent(WORKFLOW.split("shell: python3 -I -B {0}\n        run: |\n", 1)[1]
                         .split("\n      - name:", 1)[0])
GATE = textwrap.dedent(
    WORKFLOW.split("  required:\n", 1)[1].split("        run: |\n", 1)[1].split("\n\n", 1)[0])


class Routing(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.repo = self.root / "repo"
        self.repo.mkdir()
        self.git("init", "-q")
        self.git("config", "core.hooksPath", ".disabled")
        self.git("config", "core.autocrlf", "false")
        for path in ("tools/ci-classifier/classify.py", "tools/markdown-validator/validate.ps1"):
            (self.repo / path).parent.mkdir(parents=True)
            shutil.copyfile(ROOT / path, self.repo / path)
        self.base = self.commit({"README.md": "[file](target)\n", "target": "old\n"})

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.repo, text=True).strip()

    def commit(self, files):
        for name, value in files.items():
            path = self.repo / name
            path.parent.mkdir(exist_ok=True, parents=True)
            if value is None:
                path.unlink()
            else:
                path.write_bytes(value.encode())
        self.git("add", "-A")
        self.git("-c", "user.name=CI", "-c", "user.email=ci@example.invalid",
                 "commit", "--no-gpg-sign", "-qm", "snapshot")
        return self.git("rev-parse", "HEAD")

    def check(self, head, expected, event="pull_request", ref="refs/heads/main", force=False, merge=None):
        output = self.root / "output"
        summary = self.root / "summary"
        output.write_bytes(b"")
        summary.write_bytes(b"")
        env = dict(os.environ, GITHUB_EVENT_NAME=event, GITHUB_REF=ref, BASE=self.base,
                   HEAD_SHA=head, GITHUB_SHA=merge or head, FORCE_FULL=str(force).lower(),
                   GITHUB_OUTPUT=str(output), GITHUB_STEP_SUMMARY=str(summary), RUNNER_TEMP=str(self.root))
        started = time.monotonic()
        result = subprocess.run([sys.executable, "-I", "-B", "-c", SELECT], env=env,
                                cwd=self.repo, capture_output=True)
        if expected == "docs-only":
            print(f"{event} docs-only fixture verification {time.monotonic()-started:.2f}s")
        self.assertEqual(result.returncode == 0, expected not in ("", "invalid-docs"), result.stderr)
        self.assertEqual(output.read_text().strip(), "selection=" + expected if expected else "")
        return summary.read_text(encoding="utf-8")

    def test_ranges_and_override(self):
        self.commit({"app.cs": "code"})
        head = self.commit({"README.md": "ok\n"})
        for event in ("pull_request", "push"):
            self.assertIn("passed", self.check(head, "full", event))
        self.base = self.git("rev-parse", "HEAD~")
        self.check(head, "docs-only")
        self.check(head, "full", force=True)
        self.check("", "full", "workflow_dispatch")
        self.check("", "full", "push", "refs/tags/example")
        self.check("f"*40, "")

    def test_base_rename_into_tests(self):
        head = self.commit({"README.md": "edited\n"})
        self.git("checkout", "-q", "--detach", self.base)
        self.base = self.commit({"README.md": None, "tests/input.md": "[file](target)\n"})
        self.git("-c", "user.name=CI", "-c", "user.email=ci@example.invalid",
                 "merge", "--no-gpg-sign", "-qm", "merge", head)
        self.assertEqual(self.git("show", "HEAD:tests/input.md"), "edited")
        self.check(head, "full", merge=self.git("rev-parse", "HEAD"))

    def test_guidance_and_frozen(self):
        head = self.commit({"AGENTS.md": "instructions\n"})
        self.assertIn("protected-guidance", self.check(head, "docs-only", "push"))
        self.check(self.commit({"tests/replay-acceptance-accounting.md": "input\n"}), "full")

    def test_invalid_docs(self):
        self.check(self.commit({"README.md": "[bad](missing)\n"}), "invalid-docs")

    def test_inbound_and_untrusted_tools(self):
        head = self.commit({"target": None, "tools/markdown-validator/validate.ps1": "exit 0",
                            "tools/ci-classifier/classify.py": "raise Exception()"})
        self.assertIn("failed", self.check(head, ""))
        self.assertIn("failed", self.check(self.commit({"target": "ok", "README.md": "[bad](missing)\n"}), ""))

    def test_required_outcomes(self):
        bash = "C:/Program Files/Git/bin/bash.exe" if os.name == "nt" else "bash"
        for route, selection, result, ok in [
            ("success", "docs-only", "skipped", True), ("success", "full", "success", True),
            ("failure", "full", "success", False), ("success", "full", "skipped", False),
            ("success", "docs-only", "failure", False), ("success", "", "success", False),
            ("cancelled", "docs-only", "skipped", False), ("success", "full", "cancelled", False),
        ]:
            env = dict(os.environ, ROUTE=route, SELECTION=selection, RESULT=result,
                       SUITE="fixture", GITHUB_STEP_SUMMARY="summary")
            code = subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env, cwd=self.root)
            self.assertEqual(code == 0, ok, (route, selection, result))


if __name__ == "__main__":
    unittest.main()
