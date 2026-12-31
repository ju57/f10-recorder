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

    @unittest.skipUnless(sys.platform == "win32", "Windows ownership pointers")
    def test_second_owner_locked_rolls_back_first_before_launch(self):
        names = [self.root / ".tools/obj-Core", self.root / ".tools/obj-Windows"]
        names[0].parent.mkdir()
        owner = "a" * 32 + " " + "B" * 64
        args = []
        for path in names:
            path.with_suffix(".owner").write_text(owner)
            args.extend(["--build-owner", str(path.resolve()), owner])
        plan = [dict(parent=".", budget=100, reserve=1, shutdown=50, outputs=dict(build=dict(bytes=10)))]
        (self.root / "plan.json").write_text(json.dumps(plan))
        with names[1].with_suffix(".owner").open("rb"):
            result = subprocess.run([sys.executable, "-B", Path(__file__).with_name("development_command.py"),
                                     "--plan", "plan.json", "--remaining", "out", *args, "--", sys.executable,
                                     "-c", "from pathlib import Path; Path('out').mkdir()"],
                                    cwd=self.root, capture_output=True, text=True)
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse((self.root / "out").exists())
        for path in names:
            self.assertEqual(path.with_suffix(".owner").read_text(), owner)
        receipt, = (self.root / "artifacts/development").glob("*.jsonl")
        self.assertTrue(json.loads(receipt.read_text().splitlines()[-1])["cancelled"])

    def test_missing_writer_reconciles_confirmed_cancellation(self):
        result = self.invoke(100, executable=str(self.root / "missing-writer"))
        self.assertNotEqual(result.returncode, 0)
        receipt, = (self.root / "artifacts/development").glob("*.jsonl")
        cancellation = json.loads(receipt.read_text().splitlines()[-1])
        self.assertTrue(cancellation["cancelled"])
        self.assertFalse(active(self.ledger))
