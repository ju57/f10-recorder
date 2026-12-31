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

    def test_event_contract_is_unconditional(self):
        job = CI["jobs"]["events"]
        self.assertEqual(job["name"], "CI event contract")
        for key in ("needs", "if", "strategy", "continue-on-error"):
            self.assertNotIn(key, job)
        for step in job["steps"]:
            self.assertNotIn("if", step)
            self.assertNotIn("continue-on-error", step)
        self.assertEqual(job["steps"][-1]["run"],
                         '"$RUNNER_TEMP/ci-events/bin/python" -I -B .github/scripts/test_ci_events.py')

    def test_required_routes(self):
        jobs = CI["jobs"]
        gate = jobs["required"]
        self.assertEqual(gate["if"], "always()")
        self.assertEqual(gate["needs"], ["route", "markdown", "events", "core-ubuntu", "windows-build", "development"])
        self.assertEqual(gate["steps"][0]["env"]["CONTRACT"], "${{ needs.events.result }}")
        self.assertNotIn("if", gate["steps"][0])
        self.assertNotIn("continue-on-error", gate)
        self.assertNotIn("continue-on-error", gate["steps"][0])
        self.assertEqual(gate["strategy"]["fail-fast"], "false")
        self.assertEqual(gate["name"], "${{ github.event_name == 'pull_request' && github.run_attempt == '1' "
                         "&& toJSON(github.event.pull_request.draft) == 'false' && matrix.context "
                         "|| format('Diagnostic / {0}', matrix.context) }}")
        draft = "github.event.pull_request.draft == true && !contains(github.event.pull_request.labels.*.name, 'full-ci')"
        self.assertEqual(jobs["draft-quality"]["if"], draft)
        self.assertEqual(gate["steps"][0]["env"]["LIGHTWEIGHT"], "${{ " + draft + " }}")
        self.assertEqual(gate["steps"][0]["env"]["MARKDOWN"], "${{ needs.markdown.result }}")
        self.assertNotIn("if", jobs["markdown"])
        self.assertEqual(gate["strategy"]["matrix"]["include"], [
            {"context": "Core checks (Ubuntu)", "suite": "core-ubuntu"},
            {"context": "Windows build", "suite": "windows-build"},
        ])
        self.assertEqual(gate["steps"][-1]["if"], "cancelled()")
        self.assertEqual(gate["steps"][-1]["run"], "exit 1")
        self.assertEqual(gate["steps"][0]["env"]["RESULT"], "${{ needs[matrix.suite].result }}")
        self.assertEqual(gate["steps"][0]["env"]["SUITE"], "${{ matrix.suite }}")
        self.assertEqual(gate["steps"][0]["env"]["DEVELOPMENT"], "${{ needs.development.result }}")
        self.assertEqual(jobs["development"]["runs-on"], "windows-latest")
        self.assertEqual(jobs["development"]["strategy"]["fail-fast"], "false")
        for job in ("markdown", "required", "events"):
            self.assertEqual(jobs[job]["runs-on"], "ubuntu-latest")
            self.assertNotIn("dotnet", str(jobs[job]))
        # tests/lint_csharp.py compares against a fixed historical tree.
        self.assertEqual(jobs["core-ubuntu"]["steps"][0]["with"]["fetch-depth"], "0")
        route = jobs["route"]
        self.assertEqual(route["steps"][0]["with"]["fetch-depth"], "0")
        self.assertEqual(route["steps"][1]["if"],
                         "(github.event_name == 'pull_request' && github.event.pull_request.draft == false "
                         "&& !contains(github.event.pull_request.labels.*.name, 'full-ci')) || "
                         "(github.event_name == 'push' && github.ref == 'refs/heads/main')")
        self.assertEqual(gate["steps"][0]["env"]["DOCS_ONLY"], "${{ needs.route.outputs.docs_only }}")
        for suite in ("core-ubuntu", "windows-build", "development"):
            self.assertEqual(jobs[suite]["needs"], "route")
            self.assertEqual(jobs[suite]["if"], "always() && !cancelled() && (needs.route.result != 'success' || "
                             "(needs.route.outputs.docs_only != 'true' && !(" + draft + ")))")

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
