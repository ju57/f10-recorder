import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from artifact_inventory import inventory, stable_hash


class InventoryTests(unittest.TestCase):
    def test_duplicate_candidates_exclude_aliases_of_the_same_file(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "one").write_bytes(b"fixture")
            (root / "two").write_bytes(b"fixture")
            (root / "different").write_bytes(b"another")
            result = inventory([root, root], duplicates=True)
            group, = result["duplicateCandidates"]
            self.assertEqual(group["paths"], [str(root / name) for name in ("one", "two")])
            self.assertEqual(result["uniqueBytes"], 21)
            self.assertEqual(group["bytes"], 7)

    @unittest.skipUnless(os.name == "nt", "Windows directory move semantics")
    def test_monitor_does_not_hold_enumeration_during_file_checks(self):
        with tempfile.TemporaryDirectory() as temporary:
            stage = Path(temporary, "stage")
            application = stage / "application"
            application.mkdir(parents=True)
            (application / "file").write_bytes(b"fixture")
            pending = stage.with_name("pending")
            original = Path.lstat
            moved = False

            def check(path):
                nonlocal moved
                if path.parent == application:
                    stage.rename(pending)
                    pending.rename(stage)
                    moved = True
                return original(path)

            with patch.object(Path, "lstat", check):
                result = inventory([temporary])
            self.assertTrue(moved)
            self.assertEqual(result["uniqueBytes"], 7)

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
            result = inventory([a, b], hash_files=True, duplicates=True)
            self.assertEqual(result["uniqueBytes"], 14)
            self.assertEqual(len(result["files"]), 3)
            self.assertEqual(len({f["sha256"] for f in result["files"]}), 1)
            self.assertEqual(len({f["fileId"] for f in result["files"]}), 2)
            duplicates, = result["duplicateCandidates"]
            self.assertEqual(duplicates["paths"], [str(source), str(b / "other")])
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
