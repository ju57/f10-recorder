"""Synthetic clocks and coded audio. No recorder, playback or external process."""
from fractions import Fraction
import json
from math import pi, sin
from pathlib import Path
import tempfile
import unittest

from window_measurement import allocation, check_audio_tail, check_freshness, check_picture_clock, check_playback, marker


class WindowMeasurementTests(unittest.TestCase):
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
