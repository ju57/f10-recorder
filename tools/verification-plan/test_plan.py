import json
import re
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import plan

SCRIPT = Path(plan.__file__).resolve()


class Preview(unittest.TestCase):
    def test_recording_scope(self):
        manual = " ".join(plan.plan(["tests/worker.ps1"], None, None)["manual"])
        self.assertIn("docs/agents/issue-tracker.md#recording-permission", manual)
        self.assertNotRegex(manual.lower(), r"fresh (owner )?(consent|permission)")

    def test_required_skills_and_local_invocations(self):
        root = SCRIPT.parents[2]
        skills = {path.parent.name: path for path in root.glob(".agents/skills/f10-*/SKILL.md")}
        required = {"f10-issue", "f10-implement", "f10-orchestrator", "f10-pr", "f10-design"}
        self.assertFalse(required - skills.keys())
        for name, path in skills.items():
            header = path.read_text(encoding="utf-8").split("---", 2)[1]
            self.assertIn(f"name: {name}", header.splitlines(), path)
        for path in [root / "AGENTS.md", root / plan.STANDARDS, root / "docs/agents/issue-tracker.md", *skills.values()]:
            for name in re.findall(r"\$(f10-[\w-]+)", path.read_text(encoding="utf-8")):
                self.assertIn(name, skills, path)

    def test_examples_and_source_parity(self):
        for path, hint in [("README.md", "anchors"), ("src/LoopbackAudio.cs", "git grep"),
                           ("tests/window-capture.ps1", "NVENC")]:
            result = plan.plan([path], None, None)
            self.assertIn(hint, str(result["first_review"]))
            self.assertIn("No permission granted", result["scope"])
            self.assertIn("Microphone requires explicit opt-in", str(result["manual"]))
            self.assertIn("FULL", result["fallback"])
        local = result["local_commands"]
        self.assertIn("python tests/lint_csharp.py", local[plan.STANDARDS])
        self.assertIn("dotnet run --project tests/Guards -c Release", local[plan.STANDARDS])
        self.assertIn("pwsh -NoProfile", local[plan.MARKDOWN][0])
        self.assertIn("NvidiaReplayMayStop", str(local[plan.LAUNCH]))
        effects = Path(plan.EFFECTS).read_text(encoding="utf-8").splitlines()
        for line in effects:
            if line.startswith(("./tests/worker.ps1 -", "./tests/window-capture.ps1 -")):
                self.assertIn(line, local[plan.EFFECTS])
        self.assertIn("worker.ps1 -LiveDesktop -Plan", str(local[plan.EFFECTS]))
        routes = result["route_checklist"][plan.EFFECTS]
        self.assertEqual(routes, effects[effects.index("## Route index")+2:
                                         effects.index("## UI and capture preview")-1])
        self.assertEqual(result["workflow_reference_only"][plan.CI],
                         Path(plan.CI).read_text(encoding="utf-8").splitlines())

    def test_missing_history(self):
        result = plan.plan([], ["--help", "HEAD"], None)
        self.assertTrue(result["gaps"])
        self.assertTrue(result["route_checklist"][plan.EFFECTS])

    def test_only_git_reads(self):
        # Observe real subprocesses and file/device opens in a disposable interpreter.
        probe = """
import sys
sys.path.insert(0, sys.argv[1])
import plan
events = []
def observe(event, args):
    if event == 'subprocess.Popen':
        events.append(args[1])
    elif event in ('open', 'os.system', 'ctypes.dlopen', 'socket.connect'):
        if event != 'open' or not isinstance(args[0], int):
            events.append(event)
sys.addaudithook(observe)
plan.plan([], ['HEAD~1', 'HEAD'], 'missing.json')
print(plan.json.dumps(events))
"""
        events = json.loads(subprocess.check_output(
            [sys.executable, "-I", "-B", "-c", probe, str(SCRIPT.parent)]))
        self.assertTrue(events)
        for args in events:
            if isinstance(args, str):  # Windows reports the CreateProcess command line.
                args = args.split()
            self.assertEqual(args[:4], ["git", "--no-pager", "--no-lazy-fetch", "--no-replace-objects"])
            self.assertIn(args[4], ("rev-parse", "diff-tree", "cat-file"))

    def test_inventory_and_uncertain_impact_never_filter(self):
        original = plan.git
        def read(*args):
            if args[-1].endswith(plan.INVENTORIES):
                return b"inventory fixture"
            if args[-1].endswith(":impact.json"):
                return payload
            return original(*args)

        paths = ["README.md", "src/LoopbackAudio.cs", "unknown"]
        expected = plan.plan(paths, None, None)
        with patch.object(plan, "git", read):
            for payload in [b'{"affected":{"Core":["link"]},"uncertainty":[]}',
                            b'{"affected":{"Core":[]},"uncertainty":["stale"]}', b'bad']:
                result = plan.plan(paths, None, "impact.json")
                refs = result["unverified_references_only"]
                self.assertEqual(["inventory fixture"], refs[plan.INVENTORIES[0]])
                self.assertEqual("impact" in refs, b"link" in payload)
                for key in ("fallback", "route_checklist", "workflow_reference_only", "manual"):
                    self.assertEqual(result[key], expected[key])

    def test_piped_impact(self):
        for value in ('1e999', '[]', '[""]', '["linked source"]'):
            data = '{"affected":{"Core":' + value + '},"uncertainty":[]}'
            raw = subprocess.check_output(
                [sys.executable, "-I", "-B", SCRIPT, "--impact", "-", "src/LoopbackAudio.cs"],
                input=data.encode())
            result = json.loads(raw, parse_constant=self.fail)
            self.assertEqual("impact" in result["unverified_references_only"], "linked" in value)
            self.assertTrue(result["route_checklist"][plan.EFFECTS])

    def test_rename_and_missing_sources(self):
        with tempfile.TemporaryDirectory() as root:
            def git(*args):
                subprocess.run(["git", "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
                                "-c", "commit.gpgsign=false", "-c", "core.hooksPath=disabled",
                                *args], cwd=root, check=True, stdout=subprocess.PIPE)
            git("init", "-q")
            Path(root, "old name.md").write_text("fixture")
            git("add", ".")
            git("commit", "-m", "base")
            git("mv", "old name.md", "capture.cs")
            git("commit", "-m", "rename")
            result = json.loads(subprocess.check_output(
                [sys.executable, "-I", "-B", SCRIPT, "--range", "HEAD~1", "HEAD"], cwd=root))
            self.assertCountEqual(result["paths"], ["old name.md", "capture.cs"])
            self.assertIn(plan.EFFECTS, str(result["gaps"]))
            self.assertIn("FULL", result["fallback"])
            self.assertIn("NVENC", str(result["first_review"]))
