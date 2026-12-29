"""Allow skipping builds only for regular documentation files in complete Git diffs."""
import os
import re
import subprocess


def docs_only(base, tip):
    changes = subprocess.check_output([
        "git", "diff", "--raw", "-z", "--no-renames", base, tip, "--",
    ]).split(b"\0")
    if changes.pop() or not changes or len(changes) % 2:
        return False
    for header, path in zip(changes[::2], changes[1::2]):
        old, new, _, _, status = header[1:].split()
        if status not in (b"A", b"M", b"D") or {old, new} - {b"100644", b"000000"}:
            return False
        if path not in (b"README.md", b"GLOSSARY.md") and not re.fullmatch(
                rb"docs/(?:[\w.-]+/)*[\w.-]+\.(?:md|markdown)", path):
            return False
    return True


def eligible(base, tip, head):
    if head:
        # Check both the author's entire change and the effective merge.
        # A rename on main can move a documentation edit outside the allowlist.
        bases = subprocess.check_output(["git", "merge-base", "--all", base, head]).splitlines()
        if len(bases) != 1 or not docs_only(bases[0].decode(), head):
            return False
    return docs_only(base, tip)


if __name__ == "__main__":
    skip = eligible(os.environ["BASE"], os.environ["GITHUB_SHA"], os.environ["PR_HEAD"])
    print("Documentation only" if skip else "Full suites required")
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        print(f"docs_only={str(skip).lower()}", file=output)
