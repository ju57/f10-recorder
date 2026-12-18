"""Audit the Windows migration against the reviewed pre-split workflow (PyYAML)."""
import hashlib
from pathlib import Path
import subprocess
import unittest

import yaml


WORKFLOW = ".github/workflows/ci.yml"
BASE = "7ab0d587e38601966391739323ae85fe9034dfcb"
BASELINE = yaml.load(subprocess.check_output(["git", "show", f"{BASE}:{WORKFLOW}"]),
                     Loader=yaml.BaseLoader)
CANDIDATE = yaml.load(Path(WORKFLOW).read_text(encoding="utf-8"), Loader=yaml.BaseLoader)

OLD = BASELINE["jobs"]
NEW = CANDIDATE["jobs"]

# Global step numbers in commands.md, before the #188 additions on Ubuntu.
COMMON = {9, 10, 14, 15}
GROUPS = {
    "desktop-calibration": {11, 12, 13, *range(17, 28), *range(31, 36),
                            38, 39, *range(41, 48), 67, 68, 69},
    "worker-storage-audio": {16, 28, 29, 30, 36, 37, 40, *range(48, 67), 70, 71},
}


class Migration(unittest.TestCase):
    def test_windows(self):
        old = OLD["windows-build"]
        current = NEW["windows-build"]
        self.assertEqual(len(old["steps"]), 63)
        self.assertEqual(current["strategy"], {
            "fail-fast": "false", "matrix": {"group": list(GROUPS)}
        })
        self.assertEqual(current["name"], "Windows suite (${{ matrix.group }})")
        for group, numbers in GROUPS.items():
            expected = [step for i, step in enumerate(old["steps"], 9) if i in COMMON | numbers]
            actual = []
            for step in current["steps"]:
                step = step.copy()
                condition = step.pop("if", None)
                if condition is None or condition == f"matrix.group == '{group}'":
                    actual.append(step)
            self.assertEqual(actual, expected)
        self.assertEqual(len(current["steps"]), 63)
        self.assertEqual(current["if"], NEW["core-ubuntu"]["if"])
        self.assertEqual(current["needs"], "route")
        self.assertEqual(current["runs-on"], "windows-latest")
        self.assertEqual(current["timeout-minutes"], "15")
        self.assertNotIn("continue-on-error", current)

    def test_only_windows_allocation_changes(self):
        def unchanged(workflow):
            jobs = workflow["jobs"].copy()
            windows = jobs.pop("windows-build")
            settings = {k: v for k, v in windows.items() if k not in ("name", "steps", "strategy")}
            return {**workflow, "jobs": jobs}, settings

        # Permit exactly the reviewed additive shadow report. Still compare
        # every original byte of the routing script and all other job fields.
        candidate = yaml.load(Path(WORKFLOW).read_text(encoding="utf-8"), Loader=yaml.BaseLoader)
        select = candidate["jobs"]["route"]["steps"][1]
        script = select["run"]
        start = script.index("    # Advisory only.")
        end = script.index('    if any(c["validate_docs"]', start)
        self.assertEqual(hashlib.sha256(script[start:end].encode()).hexdigest(),
                         "3c39a341a1c1ba7c4e1f71314f1a7193a3303558343a2f4f154d8d23fdaee05e")
        select["run"] = script[:start] + script[end:]
        self.assertEqual(unchanged(candidate), unchanged(BASELINE))

    def test_portable_and_gate_inputs(self):
        self.assertEqual(NEW["core-ubuntu"]["steps"], OLD["core-ubuntu"]["steps"])
        gate = NEW["required"]
        for key in ("needs", "strategy", "if"):
            self.assertEqual(gate[key], OLD["required"][key])
        self.assertEqual(gate["steps"][0]["env"]["RESULT"], "${{ needs[matrix.suite].result }}")


if __name__ == "__main__":
    unittest.main()
