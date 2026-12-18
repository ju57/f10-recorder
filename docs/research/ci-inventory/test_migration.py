"""Audit the Windows migration against the reviewed pre-split workflow (PyYAML)."""
from pathlib import Path
import subprocess
import unittest

import yaml


WORKFLOW = ".github/workflows/ci.yml"
BASE = "fd92457b3aa75f236c7ea2e83ec01bf5c6d9d54d"
OLD = yaml.load(subprocess.check_output(["git", "show", f"{BASE}:{WORKFLOW}"]),
                Loader=yaml.BaseLoader)["jobs"]
NEW = yaml.load(Path(WORKFLOW).read_text(encoding="utf-8"), Loader=yaml.BaseLoader)["jobs"]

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

    def test_portable_and_gate_inputs(self):
        self.assertEqual(NEW["core-ubuntu"]["steps"], OLD["core-ubuntu"]["steps"])
        gate = NEW["required"]
        for key in ("needs", "strategy", "if"):
            self.assertEqual(gate[key], OLD["required"][key])
        self.assertEqual(gate["steps"][0]["env"]["RESULT"], "${{ needs[matrix.suite].result }}")


if __name__ == "__main__":
    unittest.main()
