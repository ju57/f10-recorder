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
    WORKFLOW.split("  required:\n", 1)[1].split("        run: |\n", 1)[1].split("\n      - name:", 1)[0])


class CandidateImpact(unittest.TestCase):
    def test_project_and_suite_regressions(self):
        # The route runs trusted base code. Exercise candidate code only here,
        # in the existing credential-free portable suite.
        subprocess.run([sys.executable, "-I", "-B", "-m", "unittest", "discover",
                        "-s", "tools/project-impact", "-v"], cwd=ROOT, check=True)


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

    def check(self, head, expected, event="pull_request", ref="refs/heads/main", force=False, merge=None,
              draft=False, action="opened", lightweight=False):
        output = self.root / "output"
        summary = self.root / "summary"
        output.write_bytes(b"")
        summary.write_bytes(b"")
        env = dict(os.environ, GITHUB_EVENT_NAME=event, GITHUB_REF=ref, BASE=self.base,
                   ACTION=action, DRAFT=str(draft).lower(), HEAD_SHA=head, GITHUB_SHA=merge or head, FORCE_FULL=str(force).lower(),
                   GITHUB_OUTPUT=str(output), GITHUB_STEP_SUMMARY=str(summary), RUNNER_TEMP=str(self.root))
        started = time.monotonic()
        result = subprocess.run([sys.executable, "-I", "-B", "-c", SELECT], env=env,
                                cwd=self.repo, capture_output=True)
        if expected == "docs-only":
            print(f"{event} docs-only fixture verification {time.monotonic()-started:.2f}s")
        self.assertEqual(result.returncode == 0, expected not in ("", "invalid-docs"), result.stderr)
        lines = ["lightweight=true"] if lightweight else []
        if expected:
            lines.append("selection=" + expected)
        self.assertEqual(output.read_text().splitlines(), lines)
        return summary.read_text(encoding="utf-8")

    def test_same_head_transitions(self):
        head = self.commit({"app.cs": "code"})
        for action, draft, force, lightweight in [
            ("opened", True, False, True),
            ("ready_for_review", False, False, False),
            ("reopened", False, False, False),
            ("converted_to_draft", True, False, True),
            ("labeled", True, True, False),
            ("unlabeled", True, False, True),
        ]:
            self.assertIn(action, self.check(head, "full", draft=draft, force=force,
                                             action=action, lightweight=lightweight))
        updated = self.commit({"README.md": "ok\n"})
        for draft in (True, False):
            for force in (False, True):
                self.assertIn("passed", self.check(updated, "full", draft=draft, force=force,
                                                   action="synchronize", lightweight=draft and not force))

    def test_docs_label_transition(self):
        head = self.commit({"README.md": "ok\n"})
        self.check(head, "docs-only", draft=True, lightweight=True)
        self.check(head, "full", draft=True, action="labeled", force=True)
        self.check(head, "full", action="ready_for_review", force=True)
        self.check(head, "docs-only", action="unlabeled")
        self.check(self.commit({"README.md": "[bad](missing)\n"}), "invalid-docs", draft=True)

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

    def test_code_and_scripts_need_full_checks_without_reports(self):
        desktop = "projects/F10Recorder.Desktop/App.cs"
        audio = "src/LoopbackAudio.cs"
        mp4 = "projects/F10Recorder.CoreChecks/ReplayMp4Checks.cs"
        wrapper = "tests/pilot-storage.ps1"
        for path in (desktop, audio, mp4, "tests/new.ps1", "tests/test_artifact_new.py",
                     "unittest.py", "projects/Directory.Build.props", ".github/workflows/ci.yml", wrapper):
            with self.subTest(path=path):
                self.base = self.git("rev-parse", "HEAD")
                summary = self.check(self.commit({path: "changed"}), "full")
                self.assertNotIn("Shadow", summary)
        self.base = self.git("rev-parse", "HEAD")
        self.check(self.commit({desktop: "later edit"}), "full")
        self.base = self.git("rev-parse", "HEAD")
        mixed = self.commit({desktop: "mixed", audio: "mixed", mp4: "mixed",
                             wrapper: "mixed", "README.md": "ok\n"})
        self.assertIn("Markdown on", self.check(mixed, "full"))
        self.base = mixed
        moved = self.commit({wrapper: None, "tests/moved.ps1": "mixed"})
        self.check(moved, "full")
        self.base = moved
        self.check(self.commit({"tests/moved.ps1": None}), "full")

    def test_candidate_reports_cannot_select_or_execute(self):
        poison = ("from pathlib import Path\nPath('executed').touch()\n"
                  "print('selection=docs-only')\n")
        start = self.base
        head = self.commit({"tools/project-impact/shadow.py": poison,
                            "tools/project-impact/impact.py": poison,
                            "tools/project-impact/inputs.txt": "selection=docs-only",
                            "report.txt": "selection=docs-only", "app.cs": "code"})
        expected = f"Compared `{start}` to `{head}`. Classified **full**"
        self.assertIn(expected, self.check(head, "full", "push"))
        self.assertIn("full-ci override requested", self.check(head, "full", force=True))
        self.git("checkout", "-q", "--detach", start)
        self.base = self.commit({"other.cs": "other"})
        self.git("-c", "user.name=CI", "-c", "user.email=ci@example.invalid",
                 "merge", "--no-gpg-sign", "-qm", "merge", head)
        merge = self.git("rev-parse", "HEAD")
        summary = self.check(head, "full", merge=merge)
        self.assertIn(expected, summary)
        self.assertIn(f"Compared `{self.base}` to `{merge}`. Classified **full**", summary)
        self.assertNotIn("selection=docs-only", summary)
        self.assertFalse((self.repo / "executed").exists())

    def test_invalid_classification_blocks_success(self):
        self.base = self.commit({"tools/ci-classifier/classify.py": "print('{}')"})
        self.check(self.commit({"app.cs": "code"}), "")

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
            ("success", "full", "failure", False),
            ("cancelled", "docs-only", "skipped", False), ("success", "full", "cancelled", False),
        ]:
            env = dict(os.environ, ROUTE=route, SELECTION=selection, RESULT=result,
                       SUITE="fixture", GITHUB_STEP_SUMMARY="summary")
            code = subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env, cwd=self.root)
            self.assertEqual(code == 0, ok, (route, selection, result))

    def test_superseded_ready_docs_cannot_clear_labeled_run(self):
        # The old docs gate can have successful inputs even after cancellation.
        # Its final step must fail independently of those inputs.
        gate = WORKFLOW.split("  required:\n", 1)[1].split("  core-ubuntu:", 1)[0]
        self.assertTrue(gate.rstrip().endswith("if: cancelled()\n        run: exit 1"))
        self.assertIn("github.event_name == 'pull_request' && github.run_attempt == '1'\n"
                      "      && toJSON(github.event.pull_request.draft) == 'false' && matrix.context\n"
                      "      || format('Diagnostic / {0}', matrix.context)", gate)

    def test_draft_result_cannot_clear_ready_or_override(self):
        bash = "C:/Program Files/Git/bin/bash.exe" if os.name == "nt" else "bash"
        for draft, force, selection, light, ok in [
            ("true", "false", "full", "true", True),
            ("false", "false", "full", "true", False),
            ("true", "true", "full", "true", False),
            ("false", "true", "docs-only", "", False),
        ]:
            env = dict(os.environ, ROUTE="success", SELECTION=selection, RESULT="skipped",
                       SUITE="fixture", GITHUB_STEP_SUMMARY="summary", DRAFT=draft,
                       FORCE_FULL=force, LIGHTWEIGHT=light)
            code = subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env, cwd=self.root)
            self.assertEqual(code == 0, ok)


if __name__ == "__main__":
    unittest.main()
