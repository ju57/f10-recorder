"""Offline contract for CI event routing. Requires PyYAML, no GitHub access."""

import unittest
from fnmatch import fnmatchcase
from pathlib import Path

import yaml


CI = yaml.load(
    (Path(__file__).resolve().parents[1] / "workflows/ci.yml").read_text(encoding="utf-8"),
    Loader=yaml.BaseLoader,  # Keep the key "on" as a string.
)


class CiEvents(unittest.TestCase):
    def test_routes(self):
        events = CI["on"]
        self.assertEqual(set(events), {"push", "pull_request", "workflow_dispatch"})
        self.assertEqual(events["pull_request"], {"types": [
            "opened", "synchronize", "reopened", "ready_for_review",
            "converted_to_draft", "labeled", "unlabeled",
        ]})
        self.assertEqual(events["workflow_dispatch"], "")
        self.assertEqual(events["push"], {"branches": ["main"], "tags": ["**"]})
        # Only the literal and double-star patterns above are modelled.
        for kind, ref, expected in [
            ("branches", "main", True),
            ("branches", "main/topic", False),
            ("branches", "codex/138-ci-bc1c", False),
            ("tags", "v1.0", True),
            ("tags", "release/nightly/1", True),
            ("tags", "main", True),
        ]:
            with self.subTest(kind=kind, ref=ref):
                patterns = events["push"][kind]
                self.assertEqual(any(fnmatchcase(ref, p) for p in patterns), expected)

    def test_required_routes(self):
        jobs = CI["jobs"]
        gate = jobs["required"]
        self.assertEqual(gate["if"], "always()")
        self.assertEqual(gate["needs"], ["route", "core-ubuntu", "windows-build"])
        self.assertEqual(gate["strategy"]["fail-fast"], "false")
        self.assertEqual(gate["name"], "${{ github.event_name == 'pull_request' && github.run_attempt == '1' "
                         "&& toJSON(github.event.pull_request.draft) == 'false' && matrix.context "
                         "|| format('Diagnostic / {0}', matrix.context) }}")
        route = jobs["route"]
        self.assertEqual(route["outputs"]["lightweight"], "${{ steps.select.outputs.lightweight }}")
        self.assertEqual(jobs["draft-quality"]["if"], "needs.route.outputs.lightweight == 'true'")
        for step in (route["steps"][1], gate["steps"][0]):
            self.assertEqual(step["env"]["DRAFT"], "${{ toJSON(github.event.pull_request.draft) }}")
            self.assertEqual(step["env"]["FORCE_FULL"],
                             "${{ contains(github.event.pull_request.labels.*.name, 'full-ci') }}")
        self.assertEqual(gate["strategy"]["matrix"]["include"], [
            {"context": "Core checks (Ubuntu)", "suite": "core-ubuntu"},
            {"context": "Windows build", "suite": "windows-build"},
        ])
        self.assertEqual(gate["steps"][-1]["if"], "cancelled()")
        self.assertEqual(gate["steps"][-1]["run"], "exit 1")
        self.assertEqual(gate["steps"][0]["env"]["RESULT"], "${{ needs[matrix.suite].result }}")
        for job in ("route", "required"):
            self.assertEqual(jobs[job]["runs-on"], "ubuntu-latest")
            self.assertNotIn("dotnet", str(jobs[job]))
        for suite in ("core-ubuntu", "windows-build"):
            self.assertEqual(jobs[suite]["needs"], "route")
            self.assertEqual(jobs[suite]["if"], "always() && !cancelled() && "
                             "needs.route.outputs.selection != 'invalid-docs' && "
                             "(needs.route.result != 'success' || (needs.route.outputs.lightweight != 'true' "
                             "&& needs.route.outputs.selection != 'docs-only'))")

    def test_concurrency(self):
        # Pin the expression, then exercise its truth table without evaluating YAML as code.
        automatic = "github.event_name == 'pull_request' && github.run_attempt == '1'"
        self.assertEqual(CI["concurrency"], {
            "group": "ci-${{ " + automatic + " && format('pr-{0}', github.event.number) "
                     "|| format('run-{0}', github.run_id) }}",
            "cancel-in-progress": "${{ " + automatic + " }}",
        })

        def group(event, run, number=None, attempt=1):
            if event == "pull_request" and attempt == 1:
                return f"ci-pr-{number}"
            return f"ci-run-{run}"

        current = group("pull_request", 2, 1)
        self.assertEqual(current, group("pull_request", 1, 1))
        independent = [
            current, group("pull_request", 3, 2), group("pull_request", 1, 1, 2),
            group("push", 4), group("push", 5), group("push", 6),
            group("workflow_dispatch", 7), group("workflow_dispatch", 8),
        ]
        self.assertEqual(len(set(independent)), len(independent))


if __name__ == "__main__":
    unittest.main()
