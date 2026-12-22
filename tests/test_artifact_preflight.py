"""Synthetic estimates only. No capture, device changes or large files."""
import json
from pathlib import Path
import tempfile
import unittest

from artifact_preflight import estimate, unique_fields


def destination(parent="a", **changes):
    return dict(dict(parent=parent, budget=40, reserve=20, shutdown=5,
                     outputs={"capture": {"bytes": 35}}), **changes)


class PreflightTests(unittest.TestCase):
    def test_outstanding_work_on_the_same_volume_consumes_capacity(self):
        first = estimate([destination(reserve=21)], lambda p: ("shared", 100))
        second = [destination("b")]
        self.assertTrue(estimate(second, lambda p: ("shared", 100))["estimateFits"])
        result = estimate(second, lambda p: ("shared", 100), outstanding=first["volumes"])
        self.assertFalse(result["estimateFits"])
        self.assertEqual(result["volumes"]["shared"]["headroom"], -1)
        self.assertEqual(first["volumes"]["shared"]["committed"], 40)

    def test_shared_volume_combines_budgets_and_strictest_reserve(self):
        plan = [destination(), destination("b", reserve=21)]
        self.assertTrue(estimate(plan, lambda p: (p, 100))["estimateFits"])
        result = estimate(plan, lambda p: ("shared", 101 if p == "a" else 100))
        self.assertFalse(result["estimateFits"])
        self.assertEqual(result["volumes"]["shared"]["headroom"], -1)
        self.assertTrue(estimate(plan, lambda p: ("shared", 101))["estimateFits"])

    def test_spare_capacity_cannot_mask_budget_or_other_volume_failure(self):
        for plan in ([destination(budget=39)], [destination(), destination("b")]):
            with self.subTest(plan=plan):
                self.assertFalse(estimate(plan, lambda p: (p, 1000 if p == "a" else 59))["estimateFits"])

    def test_measures_symbols_and_private_copies(self):
        with tempfile.TemporaryDirectory() as root:
            Path(root, "app").write_bytes(b"abc")
            Path(root, "app.pdb").write_bytes(b"x" * 15)
            plan = [destination(root, outputs={"build": {"directory": root, "copies": 2}})]
            result = estimate(plan)
            self.assertEqual(result["destinations"][0]["margin"], -1)
            self.assertFalse(result["estimateFits"])

    def test_invalid_or_incomplete_plans(self):
        for item in ({}, {"bytes": True}, {"bytes": 0}, {"bytes": 1, "copies": -1},
                     {"bytes": 1, "directory": "."}, {"bytes": 1, "copys": 4}):
            with self.subTest(item=item), self.assertRaises(ValueError):
                estimate([destination(outputs={"scratch": item})], lambda p: ("a", 100))
        with self.assertRaises(ValueError):
            json.loads('{"build":1,"build":2}', object_pairs_hook=unique_fields)
        with self.assertRaises(ValueError):
            estimate([])

    def test_rejects_parent_traversal_before_measuring(self):
        with tempfile.TemporaryDirectory() as root:
            Path(root, "build").mkdir()
            Path(root, "app").write_bytes(b"abc")
            source = str(Path(root, "build", ".."))
            with self.assertRaisesRegex(ValueError, "traversal"):
                estimate([destination(root, outputs={"build": {"directory": source}})])

    def test_missing_destination_is_not_created(self):
        with tempfile.TemporaryDirectory() as root:
            missing = Path(root, "new")
            with self.assertRaises(ValueError):
                estimate([destination(str(missing))])
            self.assertFalse(missing.exists())
