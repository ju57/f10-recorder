import contextlib
import hashlib
import io
import json
import unittest
from pathlib import Path
from unittest.mock import patch

import impact

AUDIO = "src/LoopbackAudio.cs"
MP4 = "projects/F10Recorder.CoreChecks/ReplayMp4Checks.cs"
WORKER = "projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj"
PACKET = "tests/PacketMeasurement/PacketMeasurement.csproj"


class ImpactTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.files = impact.snapshot()
        cls.current = cls.files.copy()
        if PACKET not in cls.files:
            cls.current[PACKET] = impact.reviewed_inputs()[PACKET]
            cls.current["tests/PacketMeasurement/Program.cs"] = "0" * 40
            cls.current[impact.METRICS] = cls.files["tests/Guards/Guards.csproj"]
            cls.current["tests/Metrics/Program.cs"] = "0" * 40
            for path in ("projects/Directory.Build.targets", "projects/ReplayStorageGenerator.cs"):
                cls.current[path] = impact.reviewed_inputs()[path]

    def test_identical_project_blobs_have_separate_source_roots(self):
        guards = "tests/Guards/Guards.csproj"
        paths = ["tests/Guards/Program.cs", "tests/Metrics/Program.cs"]
        result = self.analyze_current(paths)
        self.assertFalse(result["uncertainty"])
        self.assertEqual(result["affected"], {
            guards: ["default Compile: " + paths[0]],
            impact.METRICS: ["default Compile: " + paths[1]],
        })

    def test_missing_packet_outside_reviewed_snapshot(self):
        incomplete = {p: oid for p, oid in self.current.items()
                      if not p.startswith("tests/PacketMeasurement/")}
        incomplete[AUDIO] = "1" * 40
        self.assert_drift(incomplete, PACKET)

    def check_paths(self, paths, expected):
        result = impact.analyze(self.files, paths)
        self.assertFalse(result["uncertainty"])
        self.assertEqual(set(result["affected"]), {
            f"projects/F10Recorder.{name}/F10Recorder.{name}.csproj" for name in expected
        })
        return result["affected"]

    def test_links_defaults_and_transitive_union(self):
        audio = {"Windows", "LoopbackChecks", "Desktop", "WorkerChecks", "MigrationTests"}
        mp4 = {"CoreChecks", "WorkerChecks", "MigrationTests"}
        self.check_paths([AUDIO], audio)
        self.check_paths([MP4], mp4)
        reasons = self.check_paths([AUDIO, MP4], audio | mp4)
        self.assertEqual(len(reasons[WORKER]), 2)
        self.assertIn("linked Compile: " + MP4, reasons[WORKER])

    def fixture_pins(self, files):
        # Only the synthetic 14-project fixture combines current tools with
        # the historical project XML in a shallow checkout of 6cfb5a5.
        if PACKET in self.files or not ({PACKET, impact.METRICS} & files.keys()):
            return contextlib.nullcontext()
        self.assertEqual(impact.snapshot_digest(self.files), impact.PRE_PACKET)
        pins = impact.reviewed_inputs() | impact.PRE_PACKET_BUILD
        return patch.object(impact, "reviewed_inputs", return_value=pins)

    def analyze_current(self, paths):
        # Exercise the newer layout even on a shallow pre-PacketMeasurement checkout.
        xml = Path(__file__).with_name("PacketMeasurement.xml").read_text("ascii").encode()
        oid = hashlib.sha1(b"blob %d\0" % len(xml) + xml).hexdigest()
        self.assertEqual(self.current[PACKET], oid)
        git = impact.git

        def read_blob(*args):
            if PACKET not in self.files and args == ("cat-file", "blob", oid):
                return xml
            return git(*args)

        with self.fixture_pins(self.current), patch.object(impact, "git", side_effect=read_blob):
            return impact.analyze(self.current, paths)

    def test_packet_measurement_default_and_shared_audio(self):
        source = "tests/PacketMeasurement/Program.cs"
        audio = ["src/AudioPacketBuffer.cs", "src/AudioPacketClock.cs", "src/TimestampedAudio.cs"]
        result = self.analyze_current([source, *audio])
        self.assertFalse(result["uncertainty"])
        self.assertEqual(result["affected"][PACKET],
                         ["default Compile: " + source] + ["linked Compile: " + p for p in audio])
        self.assertEqual(len(result["affected"][WORKER]), 3)

    def test_uncertain_inputs_keep_every_project(self):
        for paths in ([], [""], [AUDIO, "unknown"], [MP4, "new/name.cs"],
                      ["src/deleted.cs"], ["../outside"], ["src/loopbackaudio.cs"],
                      [WORKER], ["global.json"], ["projects/Directory.Build.props"]):
            with self.subTest(paths=paths):
                result = impact.analyze(self.files, paths)
                self.assertTrue(result["uncertainty"])
                self.assertEqual(set(result["affected"]),
                                 {p for p in self.files if p.endswith(".csproj")})

    def assert_drift(self, files, expected):
        output = io.StringIO()
        with (self.fixture_pins(files), patch.object(impact, "snapshot", return_value=files),
              contextlib.redirect_stdout(output)):
            self.assertEqual(impact.main([AUDIO]), 2)
        result = json.loads(output.getvalue())
        self.assertEqual(result["affected"], "all projects")
        self.assertIn(expected, result["uncertainty"][0])

    def test_storage_build_inputs_require_review_and_keep_every_project(self):
        projects = {p for p in self.current if p.endswith(".csproj")}
        for path in ("projects/Directory.Build.targets", "projects/ReplayStorageGenerator.cs"):
            with self.subTest(path=path):
                result = self.analyze_current([path])
                self.assertEqual(result["uncertainty"], ["shared or project build input: " + path])
                self.assertEqual(set(result["affected"]), projects)
                self.assert_drift(self.current | {path: "0" * 40}, path)
                self.assert_drift({p: oid for p, oid in self.current.items() if p != path}, path)

    def test_build_pins_remain_specific_to_the_reviewed_snapshot(self):
        projects = {p for p in self.files if p.endswith(".csproj")}
        pins = impact.reviewed_inputs()
        for path, old in impact.PRE_PACKET_BUILD.items():
            with self.subTest(path=path):
                self.assertNotEqual(pins[path], old)
                result = impact.analyze(self.files, [path])
                self.assertEqual(result["uncertainty"], ["shared or project build input: " + path])
                self.assertEqual(set(result["affected"]), projects)
                self.assert_drift(self.files | {path: "0" * 40}, path)
                if PACKET in self.files:
                    self.assert_drift(self.files | {path: old}, path)

    def test_removed_reference_or_link_rejected_before_parsing(self):
        original = impact.git("cat-file", "blob", self.files[WORKER])
        for item in (b"<ProjectReference ", b"<Compile "):
            lines = original.splitlines(keepends=True)
            changed = b"".join(line for line in lines if item not in line)
            self.assertNotEqual(changed, original)
            oid = hashlib.sha1(b"blob %d\0" % len(changed) + changed).hexdigest()
            with patch.object(impact, "git", side_effect=AssertionError):
                self.assert_drift(self.files | {WORKER: oid}, WORKER)

    def test_incomplete_or_expanded_tree(self):
        for path in (AUDIO, MP4, WORKER, PACKET, impact.METRICS, "projects/Directory.Build.props"):
            files = self.current.copy()
            del files[path]
            self.assert_drift(files, path)
        for path in ("Directory.Build.targets", "extra.csproj", "tests/Guards/obj/X.cs"):
            self.assert_drift(self.current | {path: "0" * 40}, path)

    def test_non_regular_or_ambiguous_tree(self):
        for data in (b"120000 blob abc\tlink\0", b"100644 blob a\tx\000100644 blob b\tX\0",
                     b"100644 blob a\tA/a\000100644 blob b\ta/b\0",
                     b"100644 blob a\tA\000100644 blob b\ta/b\0",
                     b"100644 blob abc\ttruncated"):
            with patch.object(impact, "git", return_value=data), self.assertRaises(ValueError):
                impact.snapshot()

    def test_git_ignores_relative_search_paths(self):
        with patch.object(impact.os, "get_exec_path", return_value=[".", ""]):
            with self.assertRaises(OSError):
                impact.git_executable()
