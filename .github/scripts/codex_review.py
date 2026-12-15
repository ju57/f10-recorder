"""Publish the Codex GitHub app's review result on the exact PR head."""

import json
import os
import re
from urllib.request import Request, urlopen

CONTEXT = "Codex PR review"
SUMMARY = "<!-- codex-pull-request-review-summary -->"
STATE = "<!-- codex-review-state:v1 "
BOT_ID = 199175422
APP_ID = 1144995


def github(path, payload=None):
    request = Request(
        f"https://api.github.com/repos/{os.environ['GITHUB_REPOSITORY']}/{path}",
        data=None if payload is None else json.dumps(payload).encode(),
        headers={
            "Authorization": f"Bearer {os.environ['GH_TOKEN']}",
            "Accept": "application/vnd.github+json",
            "Content-Type": "application/json",
        },
    )
    with urlopen(request, timeout=20) as response:
        return json.load(response)


def pages(path):
    page = 1
    while True:
        separator = "&" if "?" in path else "?"
        batch = github(f"{path}{separator}per_page=100&page={page}")
        yield from batch
        if len(batch) < 100:
            break
        page += 1


def verdict(head, items):
    # A quoted summary, emoji, CI pass or security-only review is not evidence.
    summaries = [
        item["body"] for item in items
        if (item.get("user") or {}).get("id") == BOT_ID and item["user"].get("type") == "Bot"
        and (item.get("performed_via_github_app") or {}).get("id") == APP_ID
        and (item.get("body") or "").startswith(SUMMARY)
    ]
    if not summaries:
        return "pending", "Awaiting Codex review. Request @codex review if needed."
    if len(summaries) != 1:
        return "failure", "Multiple Codex summaries. Check the review on this PR."
    try:
        line = summaries[0].splitlines()[1]
        if not (line.startswith(STATE) and line.endswith(" -->")):
            raise ValueError
        review = json.loads(line[len(STATE):-4])["code_review"]
        if not isinstance(review, dict):
            raise ValueError
    except (ValueError, KeyError, TypeError, IndexError):
        return "failure", "Cannot verify the Codex review summary."
    if review.get("commit_sha") != head:
        return "pending", "This commit needs a fresh @codex review."
    if review.get("status") != "completed":
        return "pending", "Codex review has not completed for this commit."
    if review.get("has_unresolved_findings") is not False:
        return "failure", "Resolve Codex findings and request a fresh review."
    return "success", "Codex reviewed this commit with no unresolved findings."


def publish(number):
    if not re.fullmatch(r"[1-9][0-9]*", number):
        raise ValueError("Invalid pull request number")
    pr = github(f"pulls/{number}")
    if pr["state"] != "open" or pr["base"]["ref"] != "main":
        return
    head = pr["head"]["sha"]

    def report(state, description):
        print(f"PR {number} {head} {state} - {description}")
        github(f"statuses/{head}", {
            "context": CONTEXT,
            "state": state,
            "description": description,
            "target_url": pr["html_url"],
        })

    if pr["draft"]:
        report("pending", "Mark the draft ready for Codex review.")
        return
    # Clear previous success before any potentially failing review lookup.
    report("pending", "Verifying the latest Codex review.")
    state, description = verdict(head, pages(f"issues/{number}/comments"))
    if state == "success":
        # GitHub attaches a status to a commit, not a PR. Never reuse a
        # different PR's verdict, even when two branches point at one SHA.
        for other in pages("pulls?state=open&base=main"):
            if other["head"]["sha"] == head and str(other["number"]) != number:
                report("failure", "Multiple open PRs share this commit. Separate their heads and recheck.")
                return
    report(state, description)


if __name__ == "__main__":
    publish(os.environ["PR_NUMBER"])
