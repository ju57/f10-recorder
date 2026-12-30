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
            "scripts/codex_review.py": "cc61da900f6c4fd680da318fc22b9b50b37dc307d79568d4944f0dbc185698bb",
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
                           [dict(self.pr(), number=101)], [{"filename": "README.md"}], self.pr(), {}]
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

    @patch.object(gate, "github")
    def test_protected_review_needs_only_codex_and_never_treats_chat_as_verified(self, api):
        human = {"user": {"id": 42, "type": "User"}, "body": "Approved"}
        for comments in ([comment()], [human, comment()]):
            api.side_effect = [self.pr(), {}, comments, [dict(self.pr(), number=101)],
                               [{"filename": ".editorconfig"}], self.pr(), {}]
            gate.publish("101")
            result = api.call_args.args[1]
            self.assertEqual("success", result["state"])
            self.assertIn("chat", result["description"])

    @patch.object(gate, "github")
    def test_human_comment_cannot_replace_review(self, api):
        human = {"user": {"id": 42, "type": "User"}, "body": "Approved"}
        for comments in ([human], [human, comment(commit_sha="b" * 40)],
                         [human, comment(has_unresolved_findings=True)]):
            api.side_effect = [self.pr(), {}, comments, {}]
            gate.publish("101")
            self.assertNotEqual("success", api.call_args.args[1]["state"])

    def test_build_command_stays_protected_across_rename(self):
        old, new = "build-avalonia.ps1", "build.ps1"
        self.assertTrue(gate.protected_change(dict(filename=new, previous_filename=old, status="renamed")))
        self.assertTrue(gate.protected_change(dict(filename="other.ps1", previous_filename=old, status="renamed")))
        self.assertTrue(gate.protected_change(dict(filename=new, status="modified", patch="+Write-Host 'build'")))

    def test_notice_host_build_is_separate_from_the_root_command(self):
        self.assertFalse(gate.protected_change(dict(filename="projects/F10Recorder.NoticeHost/build.ps1",
                                                    status="modified", patch="+Write-Host 'build'")))

    def test_protected_paths_and_suppressions(self):
        for name in ("tests/Guards/Program.cs", ".github/workflows/ci.yml", "docs/agents/issue-tracker.md",
                     "projects/Directory.Build.props", "nested/.editorconfig"):
            self.assertTrue(gate.protected_change({"filename": "other", "previous_filename": name}))
        for patch in (None, "-#nullable enable", "+#pragma warning disable CA2016", "+[SuppressMessage(...)]",
                      "+#nullable disable"):
            self.assertTrue(gate.protected_change(dict(filename="src/X.cs", status="added", patch=patch)))
        self.assertFalse(gate.protected_change(dict(filename="src/X.cs", status="modified",
                                                    patch="-#pragma warning disable\n+int a;")))

    def test_suite_removal_rename_or_rewrite_needs_consent(self):
        for name in ("tests/test_sample.py", "projects/F10Recorder.WorkerChecks/Check.cs"):
            self.assertTrue(gate.protected_change(dict(filename=name, status="removed")))
            self.assertTrue(gate.protected_change(dict(filename="other.txt", previous_filename=name,
                                                       status="renamed", patch="+x")))
            self.assertTrue(gate.protected_change(dict(filename=name, status="modified", deletions=1,
                                                       patch="-Check();\n+return;")))
            self.assertFalse(gate.protected_change(dict(filename=name, status="added",
                                                        deletions=0, patch="+Check();")))

    def test_only_confirmed_baseline_reductions_skip_extra_consent(self):
        reduction = dict(filename="tests/Guards/baseline.txt", status="modified",
                         additions=0, deletions=2, changes=2, patch="@@ -1,3 +1 @@\n-old\n keep\n-older")
        self.assertFalse(gate.protected_change(reduction))
        for change in (dict(status="removed"), dict(status="renamed"),
                       dict(previous_filename=".github/workflows/ci.yml"),
                       dict(filename="tests/Guards/Rules.cs"), dict(filename="tests/guards/baseline.txt"),
                       dict(additions=1, changes=3), dict(deletions=0, changes=0),
                       dict(additions=False), dict(changes=2.0), dict(changes=1), dict(patch=None),
                       dict(patch="@@ -1,2 +1 @@\n-old"),
                       dict(patch=reduction["patch"] + "\n+new")):
            with self.subTest(change=change):
                self.assertTrue(gate.protected_change(reduction | change))
        for key in ("additions", "deletions", "changes", "patch"):
            self.assertTrue(gate.protected_change({k: v for k, v in reduction.items() if k != key}))

    @patch.object(gate, "github")
    def test_baseline_cleanup_preserves_other_policy_advisories(self, api):
        cleanup = dict(filename="tests/Guards/baseline.txt", status="modified",
                       additions=0, deletions=1, changes=1, patch="@@ -1,2 +1 @@\n-old\n keep")
        for path, protected in (("README.md", False), (".editorconfig", True)):
            pr = dict(self.pr(), changed_files=2)
            api.side_effect = [pr, {}, [comment()], [], [cleanup, dict(filename=path)], pr, {}]
            gate.publish("101")
            self.assertEqual("success", api.call_args.args[1]["state"])
            self.assertEqual(protected, "chat" in api.call_args.args[1]["description"])

    @patch.object(gate, "github")
    def test_incomplete_files_and_changed_head_fail_closed(self, api):
        for files, current in (([], self.pr()), ([{"filename": "README.md"}],
                                                  dict(self.pr(), head={"sha": "b" * 40}))):
            api.side_effect = [self.pr(), {}, [comment()], [], files, current, {}]
            gate.publish("101")
            self.assertEqual("failure", api.call_args.args[1]["state"])

    @staticmethod
    def pr():
        return {"draft": False, "state": "open", "base": {"ref": "main", "sha": "base"}, "changed_files": 1,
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
