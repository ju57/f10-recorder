import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import status


MAIN = "a" * 40
HEAD = "b" * 40


def issue(n):
    return dict(number=n, url=f"https://api.github.com/{status.BASE}issues/{n}",
                state="open", body="- [x] reported", assignees=[dict(login="dev")])


def link(n):
    return dict(event="cross-referenced", source=dict(issue=dict(
        number=n, repository_url="https://api.github.com/repos/" + status.REPO,
        pull_request={"url": "unused"})))


class Observations(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.file = self.root / "artifacts/i1/STATUS.md"
        self.file.parent.mkdir(parents=True)
        self.file.write_text("| Criterion | State | Evidence |\n| x | Verified | secret |")
        self.comment = dict(id=45, user=dict(login="dev"), body="Claiming run one")
        self.data = {
            "commits/main": dict(sha=MAIN),
            "issues/1": issue(1),
            "issues/1/comments": [self.comment],
            "issues/1/timeline": [link(5)],
            "pulls/5": dict(head=dict(sha=HEAD, ref="codex/1-secret"),
                            changed_files=1, state="open", merged=False, draft=False),
            "pulls/5/files": [dict(filename="secret")],
            f"commits/{HEAD}/check-runs": dict(total_count=1, check_runs=[dict(conclusion="success")]),
            f"commits/{HEAD}/statuses": [dict(context="secret", state="success")],
        }
        self.behind = "0"
        self.enterContext(patch.object(status, "get", self.get))
        self.enterContext(patch.object(status, "git", self.git))

    def git(self, command, *args):
        return {"remote": status.URL, "for-each-ref": HEAD + " codex/1-secret",
                "worktree": f"worktree {self.root}\0HEAD {HEAD}\0branch refs/heads/codex/1-secret\0\0",
                "diff": "secret\0", "rev-list": self.behind}[command]

    def get(self, route):
        key = route.split("?")[0]
        if "page=2" in route:
            key += ":2"
        value = self.data.get(key, [])
        if isinstance(value, Exception):
            raise value
        return value

    def snapshot(self):
        result = status.report(1)
        self.assertNotIn("secret", json.dumps(result))
        self.assertNotIn(self.root.name, json.dumps(result))
        return result["issues"]

    def test_control(self):
        row, = self.snapshot()
        self.assertEqual(row["pending"], [])
        self.assertEqual(row["prs"][0]["checks"], {"success": 2})
        self.assertEqual(row["checkpoints"][0]["reported"], {"verified": 1})
        self.assertEqual(row["branches"][0]["trees"], [0])

    def test_nested_second_pages_and_overlap(self):
        self.data["issues/1/sub_issues"] = [issue(2)]
        self.data["issues/2/sub_issues"] = [issue(n) for n in range(3, 103)]
        self.data["issues/2/sub_issues:2"] = [issue(103)]
        self.data["issues/103/timeline"] = [link(5)]
        self.data["issues/103/dependencies/blocked_by"] = [issue(7)]
        rows = self.snapshot()
        self.assertEqual(len(rows), 103)
        self.assertEqual(rows[0]["possible_overlap"], [103])
        self.assertIn("open blocker 7", rows[-1]["pending"])

    def test_claim_collision_same_account(self):
        self.data["issues/1/comments"].append(dict(self.comment, id=46, body="Claimed $(secret)"))
        row, = self.snapshot()
        self.assertIn("possible ownership conflict", row["pending"])
        self.assertEqual([x["comment"] for x in row["claims"]], [45, 46])

    def test_missing_local_state(self):
        with patch.object(status, "git", side_effect=OSError("secret")):
            row, = self.snapshot()
        self.assertIn("missing local branch or checkpoint", row["pending"])
        self.assertEqual(row["assigned"], ["dev"])

    def test_stale(self):
        self.behind = "2"
        self.assertIn("possibly stale local branch", self.snapshot()[0]["pending"])

    def test_partial(self):
        self.data["issues/1/comments"] = [self.comment] * 100
        self.data["issues/1/comments:2"] = OSError("secret")
        row, = self.snapshot()
        self.assertEqual(len(row["claims"]), 100)
        self.assertIn("unknown or incomplete issues/1/comments page 2", row["pending"])

    def test_ambiguous(self):
        self.data["issues/1/timeline"].append(link(6))
        row, = self.snapshot()
        self.assertIn("ambiguous PR references", row["pending"])
        self.assertIn("unknown PR 6", row["pending"])
        self.assertEqual(row["prs"][0]["pr"], 5)

    def test_pending_status_and_legacy_checkpoint(self):
        self.file.write_text("secret")
        self.data[f"commits/{HEAD}/statuses"][0]["state"] = "pending"
        row, = self.snapshot()
        self.assertEqual(row["prs"][0]["checks"]["pending"], 1)
        self.assertIn("checkpoint needs inspection", row["pending"])

    def test_deleted_claim_author(self):
        self.comment["user"] = None
        row, = self.snapshot()
        self.assertIn("unknown comment", row["pending"])
        self.assertIn("incomplete ownership evidence", row["pending"])
        self.assertEqual(row["claims"], [])

    def test_base_mention_is_not_a_claimed_branch(self):
        self.comment["body"] = "Claiming #1 on codex/topic from main"
        self.data["issues/1/timeline"] = []
        refs = MAIN + " main\n" + HEAD + " codex/topic"
        with patch.object(status, "git", side_effect=lambda cmd, *args:
                          refs if cmd == "for-each-ref" else self.git(cmd, *args)):
            row, = self.snapshot()
        self.assertEqual([x["head"] for x in row["branches"]], [HEAD])

    def test_blank_checkpoint_state(self):
        self.file.write_text("| Criterion | State | Evidence | Dependency |\n"
                             "| --- | :---: | --- | --- |\n"
                             "| x | Verified | secret | |\n"
                             "| y | | | |\n")
        row, = self.snapshot()
        self.assertEqual(row["checkpoints"][0]["reported"], {"verified": 1, "unknown": 1})
        self.assertIn("checkpoint needs inspection", row["pending"])
