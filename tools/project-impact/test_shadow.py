"""Exercise the advisory map with complete, disposable Git ranges."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

import impact
import shadow

AUDIO = "src/LoopbackAudio.cs"
MP4 = "projects/F10Recorder.CoreChecks/ReplayMp4Checks.cs"
UI = "projects/F10Recorder.Desktop/App.cs"
ALL = set(shadow.SUITES)


class ShadowCLI(unittest.TestCase):
    def test_incomplete_range_reports_failure_and_keeps_all(self):
        result = subprocess.run([sys.executable, "-I", "-B", shadow.__file__],
                                capture_output=True, text=True)
        self.assertEqual(result.returncode, 2)
        for suite in ALL:
            self.assertIn(f"{suite} - keep", result.stdout)


class Shadow(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        root = Path.cwd()
        temp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(temp.cleanup)
        subprocess.check_call([impact.git_executable(), "clone", "-qs", "--no-checkout",
                               str(root), temp.name])
        os.chdir(temp.name)
        cls.addClassCleanup(os.chdir, root)
        impact.git("read-tree", "HEAD")
        cls.base = impact.git("rev-parse", "HEAD").decode().strip()

    def commit(self, paths, parent=None):
        parent = parent or self.base
        impact.git("read-tree", parent)
        for path, data in paths.items():
            if data is None:
                impact.git("update-index", "--force-remove", "--", path)
            else:
                oid = subprocess.check_output([impact.git_executable(), "hash-object", "-w", "--stdin"],
                                              input=data).decode().strip()
                impact.git("update-index", "--add", "--cacheinfo", "100644", oid, path)
        tree = impact.git("write-tree").decode().strip()
        return impact.git("-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                          "commit-tree", tree, "-p", parent, "-m", "fixture").decode().strip()

    def test_known_compile_failures_and_complete_union(self):
        # A compiler error in a linked source must reach every building suite.
        broken = b"#error shadow sensitivity\n"
        ui = self.commit({UI: broken})
        audio = self.commit({AUDIO: broken})
        mp4 = self.commit({MP4: broken})
        self.assertEqual(set(shadow.decide([self.base, ui])), ALL - {shadow.WORKER})
        summary = subprocess.check_output([sys.executable, "-I", "-B", shadow.__file__,
                                           self.base, ui], text=True)
        self.assertIn("worker-storage-audio - propose exclusion", summary)
        self.assertIn("F10Recorder.LoopbackChecks", shadow.decide([self.base, audio])[shadow.WORKER])
        result = shadow.decide([self.base, mp4])
        self.assertIn("F10Recorder.CoreChecks", result[shadow.PORTABLE])
        self.assertIn("F10Recorder.MigrationTests", result[shadow.DESKTOP])
        self.assertIn("F10Recorder.WorkerChecks", result[shadow.WORKER])
        mixed = self.commit({UI: broken}, audio)
        self.assertEqual(set(shadow.decide([self.base, mixed])), ALL)
        self.assertEqual(set(shadow.decide([self.base, ui, self.base, audio])), ALL)

    def test_fail_closed(self):
        for changes in ({UI: None}, {UI: None, UI + ".cs": b"moved"},
                        {UI: b"edit", "README.md": b"unknown"},
                        {"projects/Directory.Build.props": b"drift"},
                        {shadow.WORKFLOW: b"changed commands"}):
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                shadow.decide([self.base, self.commit(changes)])
        for endpoints in ([], [self.base], [self.base, self.base], ["HEAD", self.base]):
            with self.assertRaises(ValueError):
                shadow.decide(endpoints)

    def test_unrelated_graph_and_command_drift(self):
        files = impact.snapshot()
        for path in (shadow.WORKFLOW, "projects/Directory.Build.props"):
            with self.assertRaises(ValueError):
                shadow.projects(files | {path: "0" * 40}, [UI])
