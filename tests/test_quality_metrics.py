import tempfile
import unittest
from pathlib import Path

from quality_metrics import analyze, baseline, report


class MetricsTests(unittest.TestCase):
    def test_change_and_repeat(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "Example.cs"
            paths = {str(path)}
            path.write_text('class C { void M() { /* if */ } }')
            first = analyze(paths)
            self.assertEqual(first, analyze(paths))
            self.assertEqual(first[str(path)]["methods"][0]["complexity"], 1)
            path.write_text("""#nullable enable
#pragma warning disable CS0168
class C {
    void M(bool a, bool b) {
        if (a && b) while (b) break;
    }
}""")
            row = analyze(paths)[str(path)]
            self.assertTrue(row["nullable"])
            self.assertEqual(row["suppressions"], 1)
            self.assertEqual(row["methods"], [dict(name="M", line=4, complexity=4,
                                                   nesting=2, lines=3, parameters=2)])

    def test_shared_source_and_missing_evidence(self):
        projects = {"A": {"x.cs"}, "B": {"x.cs"}}
        packages = {"A": ["Library@1"], "B": []}
        rows = {"x.cs": dict(nullable=True, methods=[], suppressions=1)}
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "baseline.txt"
            missing = report(projects, packages, rows, set(rows), baseline(path))
            self.assertIn("Unique | 1 | 1 | 1 | 1 | unavailable | 0 | unavailable/1 | unavailable", missing)
            path.write_text("Suppression x.cs key\n")
            current = report(projects, packages, rows, set(rows), baseline(path))
            self.assertIn("Unique | 1 | 1 | 1 | 1 | Suppression=1", current)
            self.assertIn("B complexity unavailable", current)
