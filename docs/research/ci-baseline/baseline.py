"""Offline analysis of this two-job CI snapshot. All times are seconds."""
import csv
from collections import Counter, defaultdict
from datetime import datetime
from pathlib import Path
from statistics import mean, median


def elapsed(start, end):
    if not start or not end:
        return None
    seconds = (datetime.fromisoformat(end) - datetime.fromisoformat(start)).total_seconds()
    return int(seconds) if seconds >= 0 else None


def analyze(rows):
    groups = defaultdict(list)
    ids = set()
    for row in rows:
        if row["job"] in ids:
            raise ValueError("duplicate job ID")
        if row["result"] not in {"success", "failure", "cancelled"}:
            raise ValueError("unsupported job conclusion")
        ids.add(row["job"])
        groups[row["run"], int(row["attempt"])].append(row)

    totals = Counter()
    samples = defaultdict(list)
    keys = defaultdict(Counter)
    intervals = set()
    for (run, attempt), jobs in sorted(groups.items()):
        r = jobs[0]
        if {j["os"] for j in jobs} != {"windows-latest", "ubuntu-latest"} or len(jobs) != 2:
            raise ValueError(f"incomplete attempt {run}/{attempt}")
        kind = "main" if r["branch"] == "main" else r["event"]
        if attempt > 1:
            kind = "retry"
        elif kind != "main":
            # The input is scoped to one head repository.
            keys[r["branch"], r["head"]][kind] += 1
        status = next((s for s in ("cancelled", "failure")
                       if any(j["result"] == s for j in jobs)), "success")
        totals[kind, status] += 1
        totals[kind, r["category"]] += 1
        if kind == "pull_request":
            totals["stage", r["stage"]] += 1
        complete = True
        for j in jobs:
            duration = elapsed(j["start"], j["end"])
            if duration is None:
                totals["missing"] += 1
                complete = False
                continue
            interval = run, j["os"], j["start"], j["end"]
            if interval in intervals:
                totals["carried"] += 1
                continue
            intervals.add(interval)
            totals[kind, j["os"]] += duration
            totals["seconds", status] += duration
            if j["os"] == "windows-latest" and j["ordinary"] == "1":
                totals["ordinary Windows", kind] += 1
        if kind == "pull_request" and complete and status == "success":
            first = min(j["start"] for j in jobs)
            wait = elapsed(r["created"], first)
            span = elapsed(first, max(j["end"] for j in jobs))
            if wait is None:
                totals["missing queue"] += 1
            else:
                samples["queue"].append(wait)
            for label in ("all", r["category"], r["stage"]):
                samples[label].append(span)
    totals["pairs"] = sum(min(c["push"], c["pull_request"]) for c in keys.values())
    return totals, samples


if __name__ == "__main__":
    with Path(__file__).with_name("jobs.csv").open(newline="", encoding="utf-8") as file:
        counts, timings = analyze(csv.DictReader(file))
    for key, value in counts.items():
        print(key, value)
    for label, values in timings.items():
        print(label, len(values), round(mean(values), 2), median(values))
