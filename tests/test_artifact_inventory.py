import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from artifact_inventory import inventory, stable_hash


class InventoryTests(unittest.TestCase):
    def test_shared_fixture_is_counted_once_across_runs(self):
        artifacts = Path(__file__).resolve().parents[1] / "artifacts"
        artifacts.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=artifacts) as temporary:
            a = Path(temporary, "a")
            b = Path(temporary, "b")
            a.mkdir()
            b.mkdir()
            source = a / "source"
            source.write_bytes(b"fixture")
            os.link(source, b / "input")
            (b / "other").write_bytes(b"fixture")
            result = inventory([a, b], hash_files=True)
            self.assertEqual(result["uniqueBytes"], 14)
            self.assertEqual(len(result["files"]), 3)
            self.assertEqual(len({f["sha256"] for f in result["files"]}), 1)
            self.assertEqual(len({f["fileId"] for f in result["files"]}), 2)
            volume, = result["volumes"].values()
            self.assertEqual(volume["sharedBytes"], 7)
            self.assertEqual(volume["repeatedPaths"], 1)
            with self.assertRaises(ValueError):
                inventory([source])
            self.assertEqual(source.read_bytes(), b"fixture")

    def test_hash_refuses_changes_and_streams_without_whole_file_reads(self):
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary, "fixture")
            source.write_bytes(b"fixture")
            original = source.lstat()
            source.write_bytes(b"tampered")
            with self.assertRaisesRegex(ValueError, "Changed"):
                stable_hash(source, original)
            with patch.object(Path, "read_bytes", side_effect=AssertionError("Whole file read")):
                data = inventory([temporary], hash_files=True)
            self.assertEqual(data["files"][0]["bytes"], 8)

    @unittest.skipIf(os.name == "nt", "Symlink creation requires optional Windows privileges")
    def test_redirected_data_cannot_be_sealed(self):
        with tempfile.TemporaryDirectory() as temporary:
            link = Path(temporary, "cycle")
            link.symlink_to(temporary)
            self.assertEqual(inventory([temporary])["skippedLinks"], [str(link)])
            with self.assertRaisesRegex(ValueError, "Linked evidence"):
                inventory([temporary], hash_files=True)
