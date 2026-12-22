"""Read-only F10 backlog snapshot. An open blocker is a review signal, never a write decision."""
from datetime import datetime, timezone
import json
import sys

from status import ERRORS, REPO, SHA, checked, number, run


QUERY = """
query($cursor: String) {
  repository(owner: "ju57", name: "f10-recorder") {
    main: ref(qualifiedName: "refs/heads/main") { target { oid } }
    issues(first: 100, states: OPEN, after: $cursor, orderBy: {field: CREATED_AT, direction: ASC}) {
      totalCount
      pageInfo { hasNextPage endCursor }
      nodes {
        number
        assignees(first: 1) { totalCount }
        subIssues(first: 1) { totalCount }
        labels(first: 100) { totalCount nodes { name } }
        blockedBy(first: 100) { totalCount nodes { number state repository { nameWithOwner } } }
      }
    }
  }
}
"""


def fetch(cursor):
    args = ["gh", "api", "--hostname", "github.com", "graphql", "-f", "query=" + QUERY]
    if cursor:
        args.extend(["-f", "cursor=" + cursor])
    return json.loads(run(*args))


def count(connection):
    value = connection["totalCount"]
    if type(value) is not int or value < 0:
        raise ValueError
    return value


def complete(connection):
    nodes = connection["nodes"]
    if not isinstance(nodes, list) or len(nodes) != count(connection):
        raise ValueError
    return nodes


def observation(node):
    labels = [item["name"] for item in complete(node["labels"])]
    if not all(isinstance(name, str) and name for name in labels) or len(set(labels)) != len(labels):
        raise ValueError
    blockers = {}
    for item in complete(node["blockedBy"]):
        n = number(item["number"])
        if (item["repository"]["nameWithOwner"] != REPO or item["state"] not in ("OPEN", "CLOSED")
                or n in blockers or n == node["number"]):
            raise ValueError
        blockers[n] = item["state"]
    return dict(issue=number(node["number"]), ready_label="ready-for-agent" in labels,
                assignees=count(node["assignees"]), children=count(node["subIssues"]),
                open_blockers=sorted(n for n, state in blockers.items() if state == "OPEN"),
                closed_blockers=sorted(n for n, state in blockers.items() if state == "CLOSED"))


def report():
    rows = {}
    seen = set()
    cursor = None
    while True:
        response = fetch(cursor)
        if response.get("errors"):
            raise ValueError
        repo = response["data"]["repository"]
        connection = repo["issues"]
        revision = checked(SHA, repo["main"]["target"]["oid"])
        if not cursor:
            main, total = revision, count(connection)
        if revision != main or count(connection) != total or not isinstance(connection["nodes"], list):
            raise ValueError
        for node in connection["nodes"]:
            row = observation(node)
            if row["issue"] in rows:
                raise ValueError
            rows[row["issue"]] = row
        page = connection["pageInfo"]
        if page["hasNextPage"] is False:
            break
        cursor = page["endCursor"]
        if (page["hasNextPage"] is not True or not isinstance(cursor, str) or not cursor
                or cursor in seen or not connection["nodes"] or len(rows) >= total):
            raise ValueError
        seen.add(cursor)
    if len(rows) != total:
        raise ValueError
    for row in rows.values():
        if any(n not in rows for n in row["open_blockers"]) or any(n in rows for n in row["closed_blockers"]):
            raise ValueError
    conflicts = {n for n, row in rows.items() if row["ready_label"] and row["open_blockers"]}
    return dict(observed=datetime.now(timezone.utc).isoformat(), github_main=main, open_issues=total,
                ready_labels=sum(row["ready_label"] for row in rows.values()), conflicts=len(conflicts),
                issues=[rows[n] for n in sorted(rows, key=lambda n: (n not in conflicts, n))])


if __name__ == "__main__":
    try:
        print(json.dumps(report(), indent=2))
    except ERRORS:
        sys.exit("Incomplete backlog. Recheck GitHub access, page counts, main and dependency states.")
