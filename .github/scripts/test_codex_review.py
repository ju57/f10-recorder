import hashlib
import json
import unittest
from pathlib import Path
from unittest.mock import patch

import codex_review as gate

HEAD = "a" * 40


def comment(**changes):
    code = dict(commit_sha=HEAD, status="completed", has_any_findings=False,
                has_unresolved_findings=False)
    code.update(changes)
    data = json.dumps({"code_review": code, "security_review": None})
    return {
        "user": {"id": 199175422, "type": "Bot"},
        "performed_via_github_app": {"id": 1144995},
        "body": "<!-- codex-pull-request-review-summary -->\n"
                f"<!-- codex-review-state:v1 {data} -->\n\n<details>...</details>",
    }


class WorkflowTrustTests(unittest.TestCase):
    def test_privileged_review_files_match_audited_versions(self):
        # The Actions event exception trusts this exact workflow path. Pin both
        # files so added jobs, checkout inputs and indirect execution in Python
        # all require explicit review, even if the existing steps stay intact.
        # Before updating either digest, verify main-only execution, no PR code
        # or artifacts, pinned actions and only statuses: write. Normalize EOLs.
        root = Path(__file__).resolve().parents[1]
        for relative, expected in {
            "workflows/codex-review.yml": "da310c940c7a14721f270b1895f2a798e623653651360f0412b7ecc18b996094",
            "scripts/codex_review.py": "171868f8f75f0212cb09ab512ac7a92a2e2e19cb96c2b1a4268cca2a9f00c46d",
        }.items():
            with self.subTest(path=relative):
                source = (root / relative).read_text(encoding="utf-8")
                self.assertEqual(expected, hashlib.sha256(source.encode()).hexdigest(),
                                 "Review privileged execution before updating the digest.")


class ReviewTests(unittest.TestCase):
    def test_completed_review_on_this_head(self):
        for findings in (False, True):
            with self.subTest(findings=findings):
                self.assertEqual("success", gate.verdict(HEAD, [comment(has_any_findings=findings)])[0])

    def test_missing_stale_or_incomplete_cannot_pass(self):
        for items in ([], [comment(commit_sha="b" * 40)], [comment(status="running")],
                      [comment(status="failed")], [comment(has_unresolved_findings=True)],
                      [comment(has_unresolved_findings=None)], [comment(has_unresolved_findings=0)],
                      [comment(), comment()], [dict(comment(), body=gate.SUMMARY + "\n{}")],
                      [dict(comment(), body=gate.SUMMARY + "\n" + gate.STATE + '{"security_review":{}} -->')]):
            with self.subTest(items=items):
                self.assertNotEqual("success", gate.verdict(HEAD, items)[0])

    def test_impostor_and_quoted_summary(self):
        for item in (dict(comment(), user=None),
                     dict(comment(), user={"id": 1, "type": "Bot"}),
                     dict(comment(), user={"id": gate.BOT_ID, "type": "User"}),
                     dict(comment(), performed_via_github_app=None),
                     dict(comment(), performed_via_github_app={"id": 2}),
                     dict(comment(), body="Quote\n" + comment()["body"])):
            self.assertEqual("pending", gate.verdict(HEAD, [item])[0])

    @patch.object(gate, "github")
    def test_current_head_and_paginated_comments(self, api):
        api.side_effect = [self.pr(), {}, [{"user": {"id": 1}}] * 100, [comment()],
                           [dict(self.pr(), number=101)], {}]
        gate.publish("101")
        self.assertEqual("issues/101/comments?per_page=100&page=2", api.call_args_list[3].args[0])
        path, result = api.call_args.args
        self.assertEqual(f"statuses/{HEAD}", path)
        self.assertEqual("Codex PR review", result["context"])
        self.assertEqual("success", result["state"])

    @patch.object(gate, "github")
    def test_api_error_cannot_keep_a_previous_success(self, api):
        api.side_effect = [self.pr(), {}, TimeoutError()]
        with self.assertRaises(TimeoutError):
            gate.publish("101")
        self.assertEqual("pending", api.call_args_list[1].args[1]["state"])

    @patch.object(gate, "github")
    def test_shared_commit_cannot_approve_another_pr(self, api):
        api.side_effect = [self.pr(), {}, [comment()], [dict(self.pr(), number=102)], {}]
        gate.publish("101")
        self.assertEqual("failure", api.call_args.args[1]["state"])

    @staticmethod
    def pr():
        return {"draft": False, "state": "open", "base": {"ref": "main"},
                "html_url": "https://github.com/example/repo/pull/101", "head": {"sha": HEAD}}

    @patch.object(gate, "github")
    def test_draft_waits_and_unrelated_pr_is_ignored(self, api):
        api.side_effect = [dict(self.pr(), draft=True), {}, dict(self.pr(), state="closed"),
                           dict(self.pr(), base={"ref": "another"})]
        gate.publish("101")
        self.assertEqual("pending", api.call_args.args[1]["state"])
        gate.publish("101")
        gate.publish("101")
        self.assertEqual(4, api.call_count)
        with self.assertRaises(ValueError):
            gate.publish("../101")
