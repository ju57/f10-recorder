"""Exercise the actual required CI gate without GitHub access."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

WORKFLOW = (Path(__file__).resolve().parents[1] / "workflows/ci.yml").read_text(encoding="utf-8")
GATE = WORKFLOW.split("  required:\n", 1)[1].split("        run: |\n", 1)[1].split("\n      - name:", 1)[0]


class RequiredGate(unittest.TestCase):
    def test_required_outcomes(self):
        bash = "C:/Program Files/Git/bin/bash.exe" if os.name == "nt" else "bash"
        states = ("success", "failure", "cancelled", "skipped")
        with tempfile.TemporaryDirectory() as root:
            for markdown in states:
                for result in states:
                    for lightweight in ("true", "false"):
                        env = dict(os.environ, MARKDOWN=markdown, RESULT=result, LIGHTWEIGHT=lightweight)
                        code = subprocess.call([bash, "-eo", "pipefail", "-c", GATE], env=env, cwd=root)
                        expected = "skipped" if lightweight == "true" else "success"
                        self.assertEqual(code == 0, markdown == "success" and result == expected,
                                         (markdown, result, lightweight))


if __name__ == "__main__":
    unittest.main()
