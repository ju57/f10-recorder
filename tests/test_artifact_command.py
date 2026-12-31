"""Exercise the guarded command with a disposable checkout, ledger and writer."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from artifact_reservations import active, initialize


class Command(unittest.TestCase):
    def setUp(self):
        fixture = tempfile.TemporaryDirectory()
        self.addCleanup(fixture.cleanup)
        self.root = Path(fixture.name)
        subprocess.run(["git", "init", "--quiet"], cwd=self.root, check=True)
        self.ledger = self.root / "artifacts/f10-reservations.sqlite3"
        self.ledger.parent.mkdir()
        initialize(self.ledger)

    def invoke(self, budget, *, size=25, executable=sys.executable):
        plan = [dict(parent=".", budget=budget, reserve=1, shutdown=50,
                     outputs={"result": {"bytes": size}})]
        (self.root / "plan.json").write_text(json.dumps(plan))
        return subprocess.run([sys.executable, "-B", Path(__file__).with_name("development_command.py"),
                               "--plan", "plan.json", "--remaining", "out", "--", executable,
                               "-c", "from pathlib import Path; Path('out').mkdir(); Path('out/result').write_text('ok')"],
                              cwd=self.root, capture_output=True, text=True)

    def test_denies_shortfall_before_writer_starts(self):
        result = self.invoke(10**18)
        self.assertIn("headroom", result.stderr)
        self.assertFalse((self.root / "out").exists())
        self.assertFalse(active(self.ledger))

    def test_writer_settles_and_records_remaining_files(self):
        result = self.invoke(100)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((self.root / "out/result").read_text(), "ok")
        self.assertFalse(active(self.ledger))
        receipt, = (self.root / "artifacts/development").glob("*.jsonl")
        admitted, finished = map(json.loads, receipt.read_text().splitlines())
        self.assertTrue(admitted["estimateFits"])
        self.assertEqual(finished["remaining"]["uniqueBytes"], 2)

    def test_separate_destination_limits_even_on_one_volume(self):
        for root in ("checkout", "scratch", "package"):
            (self.root / root).mkdir()
        plan = [dict(parent=root, budget=size+10, shutdown=10, reserve=1,
                     outputs={root: dict(bytes=size)})
                for root, size in (("checkout", 1), ("scratch", 8), ("package", 8))]
        (self.root / "plan.json").write_text(json.dumps(plan))
        result = subprocess.run([sys.executable, "-B", Path(__file__).with_name("development_command.py"),
                                 "--plan", "plan.json", "--remaining", "checkout",
                                 "--scratch", "scratch/tmp", "--package", "package/locked",
                                 "--", sys.executable, "-c",
                                 "from pathlib import Path; import os; Path('checkout/app').write_bytes(b'12'); "
                                 "Path(os.environ['TEMP'], 'tmp').write_bytes(b't'); "
                                 "Path('package/locked').mkdir(); Path('package/locked/lib').write_bytes(b'lib')"],
                                cwd=self.root, capture_output=True, text=True)
        self.assertIn("budget exceeded", result.stderr)
        receipt, = (self.root / "artifacts/development").glob("*.jsonl")
        finished = json.loads(receipt.read_text().splitlines()[-1])
        self.assertEqual(finished["remaining"]["uniqueBytes"], 6)
        self.assertEqual(finished["outputBytes"], [2, 1, 3])

    def test_refuses_result_exceeding_output_budget(self):
        result = self.invoke(51, size=1)
        self.assertIn("budget exceeded", result.stderr)
        self.assertFalse(active(self.ledger))

    def test_missing_writer_reconciles_confirmed_cancellation(self):
        result = self.invoke(100, executable=str(self.root / "missing-writer"))
        self.assertNotEqual(result.returncode, 0)
        receipt, = (self.root / "artifacts/development").glob("*.jsonl")
        cancellation = json.loads(receipt.read_text().splitlines()[-1])
        self.assertTrue(cancellation["cancelled"])
        self.assertFalse(active(self.ledger))
