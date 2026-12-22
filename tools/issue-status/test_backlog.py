import unittest
from unittest.mock import patch

import backlog


def connection(*nodes, more=False):
    return dict(totalCount=len(nodes), nodes=list(nodes),
                pageInfo=dict(hasNextPage=more, endCursor="next" if more else None))


def issue(n, labels=(), blockers=()):
    return dict(number=n, labels=connection(*(dict(name=x) for x in labels)),
                blockedBy=connection(*(dict(number=i, state=s, repository=dict(nameWithOwner=backlog.REPO))
                                       for i, s in blockers)),
                assignees=dict(totalCount=0), subIssues=dict(totalCount=0))


def page(*issues, more=False, total=None, head="a"):
    items = connection(*issues, more=more)
    if total is not None:
        items["totalCount"] = total
    return dict(data=dict(repository=dict(main=dict(target=dict(oid=head * 40)), issues=items)))


class Backlog(unittest.TestCase):
    def test_conflicts_first_across_pages_without_granting_readiness(self):
        ready = ["ready-for-agent"]
        rows = [page(issue(1), issue(2, ready, [(4, "CLOSED")]), more=True, total=3),
                page(issue(3, ready, [(1, "OPEN"), (4, "CLOSED")]), total=3)]
        with patch.object(backlog, "fetch", side_effect=rows) as fetch:
            data = backlog.report()
        self.assertEqual(fetch.call_args.args, ("next",))
        self.assertEqual([x["issue"] for x in data["issues"]], [3, 1, 2])
        self.assertEqual(data["issues"][0]["open_blockers"], [1])
        self.assertEqual(data["issues"][2]["closed_blockers"], [4])
        self.assertEqual(data["ready_labels"], 2)
        self.assertEqual(data["conflicts"], 1)

    def test_incomplete_or_inconsistent_snapshots_are_rejected(self):
        partial = issue(1)
        partial["blockedBy"]["totalCount"] = 1
        external = issue(1, blockers=[(2, "OPEN")])
        external["blockedBy"]["nodes"][0]["repository"]["nameWithOwner"] = "elsewhere/other"
        first = page(issue(1), more=True, total=2)
        invalid = page()
        invalid["data"]["repository"]["issues"]["nodes"] = {}
        for responses in ([invalid], [dict(page(), errors=[{}])], [page(partial)], [page(external)],
                          [page(issue(1), total=2)], [first, page(issue(1), total=2)],
                          [first, page(issue(2), total=2, head="b")],
                          [page(issue(1, blockers=[(2, "OPEN")]))]):
            with self.subTest(responses=responses), patch.object(backlog, "fetch", side_effect=responses):
                with self.assertRaises(ValueError):
                    backlog.report()
