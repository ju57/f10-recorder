import csv
import unittest
from pathlib import Path

from baseline import analyze


def pair():
    common = dict(run="1", attempt="1", branch="topic", head="abc", event="pull_request",
                  created="2026-12-16T12:00:00Z", category="code", stage="ready",
                  ordinary="0", result="success", start="2026-12-16T12:00:03Z")
    return [dict(common, job="1", os="ubuntu-latest", end="2026-12-16T12:00:13Z"),
            dict(common, job="2", os="windows-latest", end="2026-12-16T12:00:23Z")]


class BaselineTests(unittest.TestCase):
    def test_overlap(self):
        counts, samples = analyze(pair())
        self.assertEqual(counts["seconds", "success"], 30)
        self.assertEqual(samples["all"], [20])
        self.assertEqual(samples["queue"], [3])

    def test_cancelled(self):
        rows = pair()
        rows[1]["result"] = "cancelled"
        counts, samples = analyze(rows)
        self.assertEqual(counts["seconds", "cancelled"], 30)
        self.assertFalse(samples)

    def test_unknown_conclusion(self):
        rows = pair()
        rows[1]["result"] = "timed_out"
        with self.assertRaisesRegex(ValueError, "unsupported job conclusion"):
            analyze(rows)

    def test_missing_end(self):
        rows = pair()
        rows[1]["end"] = ""
        counts, samples = analyze(rows)
        self.assertEqual(counts["missing"], 1)
        self.assertEqual(counts["seconds", "success"], 10)
        self.assertFalse(samples)

    def test_branch_matters(self):
        push = [dict(j, event="push", run="2", job="p"+j["job"]) for j in pair()]
        self.assertEqual(analyze(pair()+push)[0]["pairs"], 1)
        self.assertEqual(analyze(pair()+[dict(j, branch="other") for j in push])[0]["pairs"], 0)

    def test_snapshot(self):
        with Path(__file__).with_name("jobs.csv").open(newline="", encoding="utf-8") as file:
            rows = list(csv.DictReader(file))
        self.assertEqual(len(rows), 100)
        self.assertEqual(len({j["run"] for j in rows}), 48)
        counts, samples = analyze(rows)
        self.assertEqual(counts["carried"], 2)
        self.assertEqual(counts["retry", "windows-latest"], 687)
        self.assertEqual(counts["pairs"], 18)
        self.assertEqual(len(samples["all"]), 17)
        self.assertEqual(sum(v for k, v in counts.items() if k[0] == "seconds"), 17863)
