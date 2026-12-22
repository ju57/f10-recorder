"""Synthetic clocks and coded audio. No recorder, playback or external process."""
from fractions import Fraction
import json
from math import pi, sin
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import window_privacy
from window_measurement import NOTICE_BYTES, check_notice_region, check_restore, loss_bounds, notice_overlap
from window_measurement import allocation, check_audio_tail, check_freshness, check_picture_clock, check_playback, marker


class WindowMeasurementTests(unittest.TestCase):
    def test_minimize_sample_is_distinct_from_full_privacy_verification(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve() / "minimize"
            root.mkdir()
            session = root / "session-test"
            session.mkdir()
            manifest = session / "segments.csv"
            segment = session / "chunk-000000000.ts"
            manifest.write_bytes(b"chunk-000000000.ts,0,1\n")
            segment.write_bytes(b"test")
            scope = dict(level="functional", mode="minimize", captures=1, closedSaves=0,
                         controllerSeconds=30, segmentWaitSeconds=8, captureHeartbeatSeconds=3, shutdownGraceSeconds=5,
                         productionAdmission=False, issuesCalibration=False)
            result = dict(Completed=True, live=True, screenshots=False, systemAudio=False)
            scratch = root.with_suffix(".scratch")
            scratch.mkdir()
            footprint = dict(Output=str(root), Scratch=str(scratch), OutputBudget=512 << 20, ScratchBudget=64 << 20,
                             MinimumFree=100 << 30, OutputShutdown=128 << 20, ScratchShutdown=32 << 20,
                             OutputRetention="protected", ScratchRetention="protected")
            (root / "verification.json").write_text(json.dumps(result))
            inventory = scratch / "retention-inventory.json"

            def write_pair(build="deeb1e91-12d3-4f62-b11a-12760e1d6716", profile=footprint, verification=scope):
                plan = dict(verification=verification, footprint=profile, build=build)
                (root / "functional-test.json").write_text(json.dumps(plan))
                files = [dict(path=str(path), bytes=path.stat().st_size, retention="protected", reason="fixture")
                         for path in (manifest, segment, root / "functional-test.json", root / "verification.json")]
                receipt = dict(profile=profile, build=build, completed=True, files=files, error=None,
                               outputBytes=sum(row["bytes"] for row in files))
                inventory.write_text(json.dumps(receipt))
                return receipt

            closed = write_pair()
            rows = closed["files"]
            with self.assertRaisesRegex(ValueError, "two authorized screenshots"):
                window_privacy.review(root, None, None)
            with patch.object(window_privacy, "decode_sessions") as decode:
                window_privacy.review_minimize(root, None, None)
                decode.assert_called_once_with([session], None, None)
                decode.reset_mock()
                for changed in (dict(build=None), dict(build="controlled"), dict(build="0" * 32),
                                dict(profile=dict(Output=str(root), Scratch=str(scratch))),
                                dict(profile=dict(footprint, MinimumFree=1)),
                                dict(verification=dict(scope, controllerSeconds=120)),
                                dict(verification=dict(scope, segmentWaitSeconds=9)),
                                dict(verification={k: v for k, v in scope.items() if k != "captureHeartbeatSeconds"})):
                    with self.subTest(changed=changed), self.assertRaises(ValueError):
                        write_pair(**changed)
                        window_privacy.review_minimize(root, None, None)
                write_pair()
                decode.assert_not_called()
                for changed in (dict(completed=False), dict(build="replaced"), dict(profile={}),
                                dict(error="Interrupted"), dict(outputBytes=1),
                                dict(files=None), dict(files=rows[:1] + rows[2:]), dict(files=rows[1:]),
                                dict(files=rows + [dict(rows[1], path=str(session / "missing.ts"))]),
                                dict(files=rows + [dict(rows[0], path=str(root / "session-extra" / "segments.csv"))]),
                                dict(files=rows + [dict(rows[1], path=str(root / "removed.png"))]),
                                dict(files=rows + [dict(rows[1], path=str(root / "removed.mp4"))]),
                                dict(files=[rows[0], dict(rows[1], bytes=3), *rows[2:]]),
                                dict(files=[rows[0], dict(rows[1], path=str(root / "elsewhere")), *rows[2:]])):
                    inventory.write_text(json.dumps({**closed, **changed}))
                    with self.assertRaises(ValueError):
                        window_privacy.review_minimize(root, None, None)
                inventory.write_text(json.dumps(closed))
                for changed in (dict(Completed=False), dict(systemAudio=True), dict(screenshots=True)):
                    (root / "verification.json").write_text(json.dumps({**result, **changed}))
                    with self.assertRaises(ValueError):
                        window_privacy.review_minimize(root, None, None)
                (root / "verification.json").write_text(json.dumps(result))
                (root / "session-extra").mkdir()
                with self.assertRaises(ValueError):
                    window_privacy.review_minimize(root, None, None)
                decode.assert_not_called()

    def test_restore_requires_same_fixture_new_session_and_fresh_picture(self):
        before = dict(Id=4, StartTime="birth", Generation=1, QpcFrequency=1000, QpcEpoch=100,
                      DirectoryPath="session-a", ReferenceScope="scope", mode="restore",
                      transitionTimingRequired=True, recoveryTimingRequired=True)
        after = dict(before, Generation=2, QpcEpoch=1500, DirectoryPath="session-b")
        minimized = dict(phase="TargetMinimized", fixtureExited=False, absent=800, lost=700, CaptureExitCode=0)
        closed = dict(phase="TargetClosed", fixtureExited=True, requested=13000,
                      firstHealthySegmentQpc=11000, CaptureExitCode=0)
        event = dict(start=1000, end=1020, frequency=1000)
        paints = {40: (600, 610), 41: (690, 695), 42: (1510, 1520)}

        def verify(second=after, closure=closed, transition=event, first=42):
            return check_restore(before, minimized, 900, second, closure, transition, 40, first, paints)

        self.assertEqual(verify()["healthy_segment_max_ms"], 10000)
        for change in (dict(Generation=1), dict(Id=3), dict(StartTime="other"), dict(DirectoryPath="session-a"),
                       dict(ReferenceScope="other"), dict(QpcFrequency=1), dict(mode="close")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                verify(second=dict(after, **change))
        for first in (40, 41):
            with self.assertRaises(ValueError):
                verify(first=first)
        for tick in (0, 1501, 11001, 13001):
            with self.assertRaises(ValueError):
                verify(closure=dict(closed, firstHealthySegmentQpc=tick))
        for transition in (None, dict(event, start=899), dict(event, end=1501), dict(event, frequency=0)):
            with self.assertRaises(ValueError):
                verify(transition=transition)
        del closed["firstHealthySegmentQpc"]
        with self.assertRaises(ValueError):
            verify()
        for source in (before, after):
            del source["recoveryTimingRequired"]
            del source["transitionTimingRequired"]
        self.assertIsNone(verify(transition=None)["healthy_segment_max_ms"])

    def test_saved_notice_overlap_requires_distinct_in_range_paints(self):
        report = dict(accepted=True, frequency=1000, first=1000, last=4500, presented=5045)
        close = dict(requested=5000, lost=5020)
        paints = {n: (20*n, 20*n+1) for n in range(300)}
        output = [(0, n) for n in paints]
        result = notice_overlap(report, close, 1000, output, paints)
        self.assertEqual(result["distinct_paints"], 175)
        self.assertEqual(result["poll_to_show_return_ms"], 25)
        for subset in (output[:50], output[225:], output[50:150]*2):
            with self.assertRaisesRegex(ValueError, "overlap"):
                notice_overlap(report, close, 1000, subset, paints)
        for bad in (dict(accepted=False), dict(frequency=1), dict(presented=5000), dict(last=5200)):
            with self.assertRaisesRegex(ValueError, "observation"):
                notice_overlap(dict(report, **bad), close, 1000, output, paints)

    def test_native_loss_bounds(self):
        close = dict(requested=100, lost=125, absent=160)
        event = dict(start=110, end=118, frequency=1000)
        self.assertEqual(loss_bounds(close, event, 1000),
                         dict(signal_to_call_ms=10, detection_min_ms=7, detection_max_ms=15))
        self.assertEqual(loss_bounds(close, dict(event, end=130), 1000)["detection_min_ms"], 0)
        for override in (dict(start=99), dict(end=109), dict(start=126, end=130), dict(frequency=0)):
            with self.assertRaisesRegex(ValueError, "transition clock"):
                loss_bounds(close, dict(event, **override), 1000)

    def test_notice_region_checks_every_frame_and_right_edge(self):
        clean = bytes((31, 70, 51)) * (NOTICE_BYTES // 3)
        check_notice_region(clean * 3, 3)
        for pixel in (bytes((23, 27, 25)), bytes((230, 187, 117)), bytes((237, 244, 239))):
            for start in (0, NOTICE_BYTES - 3):
                dirty = clean[:start] + pixel + clean[start + 3:]
                with self.assertRaisesRegex(ValueError, "content at video frame 1"):
                    check_notice_region(clean + dirty + clean, 3)

    def test_notice_region_requires_complete_coverage(self):
        for size in (0, NOTICE_BYTES - 1, NOTICE_BYTES + 1, 2 * NOTICE_BYTES):
            with self.assertRaisesRegex(ValueError, "frame count"):
                check_notice_region(bytes(size), 1)
        with self.assertRaisesRegex(ValueError, "frame count"):
            check_notice_region(b"", 0)

    def test_playback_continuity_across_shutdown(self):
        source = {"playbackContinuityRequired": True}
        close = {"playbackBeforeStop": True, "playbackAfterStop": True}
        self.assertEqual(check_playback(source, close), "continuous")
        self.assertEqual(check_playback({}, {}), "unobserved")
        for record in ({}, {"playbackBeforeStop": True}, dict(close, playbackBeforeStop=False),
                       dict(close, playbackAfterStop=False), dict(close, playbackAfterStop=1)):
            with self.assertRaisesRegex(ValueError, "playback"):
                check_playback(source, record)
        with self.assertRaisesRegex(ValueError, "playback"):
            check_playback({}, close)

    def test_stalled_picture_between_markers(self):
        paints = {i: (10000 + i * 10, 10005 + i * 10) for i in range(1, 302)}
        with self.assertRaisesRegex(ValueError, "stale"):
            check_freshness([(Fraction(i, 60), 1) for i in range(181)], paints, 10000, 1000, 1)

    def test_fresh_final_picture_cannot_hide_a_stall(self):
        paints = {1: (0, 1), 2: (2, 3)}
        for tick in (123, 124):
            pictures = [(Fraction(tick, 60), 1), (Fraction(tick + 1, 60), 2)]
            if tick == 123:
                self.assertLess(check_freshness(pictures, paints, 0, 60, 0), 2000)
            else:
                with self.assertRaisesRegex(ValueError, "stale"):
                    check_freshness(pictures, paints, 0, 60, 0)

    def test_static_source_and_uncertain_boundary(self):
        pictures = [(Fraction(0), 1), (Fraction(3), 1)]
        self.assertEqual(check_freshness(pictures, {1: (1, 5)}, 0, 1000, 0), 0)
        paints = {1: (1, 5), 2: (800, 980)}
        self.assertLess(check_freshness(pictures, paints, 0, 1000, 4), 2000)
        with self.assertRaisesRegex(ValueError, "stale"):
            check_freshness(pictures, paints, 0, 1000, 0)

    def test_missing_publication_evidence(self):
        with self.assertRaisesRegex(ValueError, "bracket"):
            check_freshness([(Fraction(0), 1)], {1: (0, 1), 3: (3, 5)}, 0, 60, 0)

    def test_audio_tail_after_last_marker(self):
        video = dict(start_pts=0, time_base="1/48000", duration_ts=2880000)
        check_audio_tail(video, video, 0, 60 + Fraction(512, 48000), 3600)
        early = 60 - Fraction(94, 1000)
        with self.assertRaisesRegex(ValueError, "duration"):
            check_audio_tail(video, dict(video, duration_ts=early*48000), 0, early, 3600)
        with self.assertRaisesRegex(ValueError, "coverage"):
            check_audio_tail(video, video, 0, early, 3600)

    def test_mp4_tick_is_not_per_picture(self):
        tick = Fraction(1, 48000)
        check_picture_clock(0, 60 - tick, 3600, True)
        with self.assertRaises(ValueError):
            check_picture_clock(0, 60 - 2*tick, 3600, True)
        with self.assertRaises(ValueError):
            check_picture_clock(0, 60 - tick, 3600, False)

    def test_marker_identity_and_offset(self):
        identity = 29
        signal = [0.] * 2100
        for n in range(1200):
            t = n/8000
            signal.append(.045*sin(2*pi*(600*t+4300*t*t)))
        for i in range(32):
            bit = ((identity >> (i//2)) ^ i) & 1
            frequency = 1500 if bit else 900
            signal.extend(.045*sin(2*pi*frequency*n/8000) for n in range(400))
        signal.extend([0.] * 2000)
        at, quality = marker(signal, .25, identity)
        self.assertEqual(at, .2625)
        self.assertGreater(quality, .99)
        with self.assertRaisesRegex(ValueError, "Expected audio ID"):
            marker(signal, .25, identity-1)

    def test_silence_is_not_timing_evidence(self):
        with self.assertRaisesRegex(ValueError, "absent or weak"):
            marker([0.] * 18000, .25, 1)

    def test_allocation_ignores_export_growth_and_reports_misses(self):
        rows = [dict(Volume="v", unit=4096, start=t-1, at=t, stage=stage, inputs=total,
                     growth=growth, total=total, combined=total+output, outputs=output)
                for t, stage, total, growth, output in (
                    (1, "prepare", 0, 0, 0), (10, "capture", 2, 2, 0),
                    (31, "capture", 7, 5, 0), (34, "closed", 8, 1, 0),
                    (37, "export", 8, 0, 12))]
        rows.insert(-1, {"missed": "disappearing private output"})
        with tempfile.TemporaryDirectory() as name:
            folder = Path(name)
            (folder/"allocation.jsonl").write_text("\n".join(map(json.dumps, rows)))
            stats = allocation(folder, {"lost": 31, "absent": 32}, 10)
            self.assertEqual(stats["max_positive_growth_2s"], 6)
            self.assertEqual(stats["stop_growth"], 1)
            self.assertEqual(stats["max_combined"], 20)
            self.assertEqual(stats["misses"], 1)
