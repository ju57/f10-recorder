"""Decode the offscreen microphone fixture. No input device or recorder access."""
import argparse
import array
from fractions import Fraction
import hashlib
import json
import math
from pathlib import Path
import subprocess
import sys

RATE = 48000
# Independent of the status and level reports from the UI.
MIC = {0, 4, 7, 8}
SYSTEM = set(range(11)) - {8, 9}
STAGES = (("Enable", "enabled"), ("Mute", "muted"), ("Unmute", "enabled"),
          ("Disable", "disabled"), ("Enable", "enabled"))


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def run(tool, *args):
    return subprocess.run([tool, "-v", "error", *args], check=True,
                          stdout=subprocess.PIPE, timeout=30).stdout


def check_rehearsal(fixture, source):
    result = json.loads((fixture / "result.json").read_text(encoding="utf-8"))
    require(result["workerJoined"] and result["virtualInputs"] and result["privateAdmission"]
            and not result["capture"] and not result["activated"], "invalid rehearsal scope")
    require(result["mixHash"] == hashlib.sha256(source.read_bytes()).hexdigest().upper(), "changed mix")
    require(len(result["trace"]) == len(STAGES), "missing transition")
    revision = 0
    for i, ((action, mode), row) in enumerate(zip(STAGES, result["trace"])):
        require(row["start"] == i * 12 * RATE and row["end"] == (i + 1) * 12 * RATE
                and row["action"] == action and row["mode"] == row["persisted"] == mode
                and row["via"] == ("client" if action == "Disable" else "icon")
                and row["revision"] > revision and (row["level"] != "Inactive") == (mode == "enabled"),
                f"incorrect worker evidence for stage {i}")
        revision = row["revision"]


def pickup_contrast(rows):
    """Conservative diagnostic for a continuous independent 997 Hz stimulus.

    Compare each closed interval to both neighbours on each channel. These
    bounds flag weak excitation as inconclusive. The exact digital checks
    below still apply to generated media, including the edges.
    """
    require(len(rows) == 120, "missing witness intervals")
    levels = {(second, ch): values[997] for second, ch, values in rows}
    checks = []
    for ch in range(2):
        for start in (12, 36):
            def window(offset):
                return [levels[t, ch] for t in range(offset + 2, offset + 10)]
            reference = min(window(start - 12) + window(start + 12))
            closed = max(window(start))
            require(reference >= .005, "inconclusive microphone pickup")
            require(closed < min(.002, reference / 20), "insufficient microphone suppression")
            checks.append(dict(start=start, channel=ch, weakest_open=reference, strongest_closed=closed))
    return checks


def check_gain_controls(rows):
    def attenuate(factor):
        return [(s, ch, {997: values[997] * factor}) for s, ch, values in rows]

    quiet = attenuate(.04)
    pickup_contrast(quiet)
    for fault, changed, expected in (
            ("weak pickup", attenuate(.01), "inconclusive microphone pickup"),
            ("relative leak", quiet, "insufficient microphone suppression")):
        if fault == "relative leak":
            # Below the absolute digital threshold but too loud relative to this microphone.
            changed[2 * 18 + 1][2][997] = .001
        try:
            pickup_contrast(changed)
        except ValueError as exc:
            require(str(exc) == expected, f"unexpected rejection for {fault}")
        else:
            raise ValueError(f"accepted {fault}")


def verify(pcm, exact, seconds):
    samples = array.array("f", pcm)
    if sys.byteorder != "little":
        samples.byteswap()
    require(len(samples) == RATE * seconds * 2, "wrong decoded duration")
    require(all(math.isfinite(x) for x in samples), "invalid PCM")
    # Avoid AAC overlap at transitions. Raw PCM is checked at every sample.
    waves = {hz: [math.sin(math.tau * hz * i / RATE) for i in range(RATE)]
             for hz in (440, 660, 997)}
    quadrature = {hz: [math.cos(math.tau * hz * i / RATE) for i in range(RATE)]
                  for hz in waves}
    rows = []
    rehearsal = seconds == 60

    def channel(second, ch):
        return samples[second * RATE * 2 + ch:(second + 1) * RATE * 2:2]

    def score(block, second, ch):
        hz = (440, 660)[ch]
        system = .15 if rehearsal or second in SYSTEM else 0
        audible = STAGES[second // 12][1] == "enabled" if rehearsal else second in MIC
        mic = .25 if audible else 0
        if exact:
            error = max(abs(x - system * waves[hz][i] - mic * waves[997][i])
                        for i, x in enumerate(block))
            require(error < 1e-6, f"PCM mismatch at {second}s channel {ch}")
        start = RATE // 10 if not rehearsal or second % 12 == 0 else 0
        end = RATE * 9 // 10 if not rehearsal or second % 12 == 11 else RATE

        def projection(reference):
            return 2 * sum(x * y for x, y in zip(block[start:end], reference[start:end])) / (end - start)

        levels = {}
        for freq, target in ((hz, system), (1100 - hz, 0), (997, mic)):
            level = math.hypot(projection(waves[freq]), projection(quadrature[freq]))
            require(abs(level - target) < (.02 if target else .002),
                    f"wrong {freq} Hz amplitude {level} at {second}s channel {ch}")
            levels[freq] = level
        if not rehearsal and second == 9:
            require(max(map(abs, block[start:end])) < 1e-5, "unexpected signal in silent interval")
        return levels

    for second in range(seconds):
        for ch in range(2):
            rows.append([second, ch, score(channel(second, ch), second, ch)])

    rejected = []
    if rehearsal and not exact:
        # Substitute actual decoded blocks. Each fault must fail on its own channel and signal.
        for fault, block, second, ch, freq in (
                ("muted leak", channel(6, 0), 18, 0, 997),
                ("disabled leak", channel(30, 1), 42, 1, 997),
                ("missing pickup", channel(42, 0), 54, 0, 997),
                ("swapped channels", channel(30, 1), 30, 0, 440),
                ("missing playback", [0.] * RATE, 18, 1, 660)):
            try:
                score(block, second, ch)
            except ValueError as exc:
                require(str(exc).startswith(f"wrong {freq} Hz amplitude"), f"unexpected rejection for {fault}")
                rejected.append(fault)
            else:
                raise ValueError(f"accepted {fault}")
    return rows, rejected


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--rehearsal", action="store_true", help="Check the one-minute paused worker schedule")
    args = parser.parse_args()
    source = (args.fixture / "mix.mka").resolve(strict=True)
    seconds = 60 if args.rehearsal else 11
    require(source.is_file() and source.stat().st_size < (25_000_000 if args.rehearsal else 5_000_000),
            "unexpected source")
    if args.rehearsal:
        check_rehearsal(args.fixture, source)
    args.output.mkdir()
    target = args.output / "mixed.mp4"
    raw = run("ffmpeg", "-nostdin", "-xerror", "-i", source, "-f", "f32le", "-")
    verify(raw, True, seconds)
    filters = []
    pipeline = args.fixture / ("result.json" if args.rehearsal else "pipeline.json")
    if args.rehearsal or pipeline.exists():
        # Use the recorder's fixed correction settings for the acquisition
        # fixture. Do not pass an arbitrary filter graph from disk to FFmpeg.
        correction = "aresample=async=100:min_comp=0.001:min_hard_comp=0.1:comp_duration=1:flags=res"
        require(json.loads(pipeline.read_text())["ResamplerFilter"] == correction, "resampler changed")
        filters = ["-af", correction, "-ac", "2", "-ar", "48000"]
    run("ffmpeg", "-nostdin", "-n", "-xerror", "-f", "lavfi", "-i",
        f"testsrc2=size=320x180:rate=30:duration={seconds}", "-i", source,
        "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-preset", "veryfast",
        "-threads", "2", *filters, "-c:a", "aac", "-b:a", "192k", "-t", str(seconds), target)
    video, audio = json.loads(run("ffprobe", "-show_streams", "-of", "json", target))["streams"]
    require(video["codec_name"] == "h264" and audio["codec_name"] == "aac" and
            int(audio["sample_rate"]) == RATE and audio["channels"] == 2, "stream schema")
    require(all(float(s["duration"]) == seconds and float(s["start_time"]) == 0
                for s in (video, audio)), "stream timing")
    frames = json.loads(run("ffprobe", "-show_frames", "-show_entries",
                            "frame=media_type,pts", "-of", "json", target))["frames"]
    for stream, interval, count in ((video, Fraction(1, 30), seconds * 30),
                                    (audio, Fraction(1024, RATE), math.ceil(RATE * seconds / 1024))):
        step = interval / Fraction(stream["time_base"])
        pts = [f["pts"] for f in frames if f["media_type"] == stream["codec_type"]]
        require(pts == [i * step for i in range(count)], "non-contiguous timestamps")
    run("ffmpeg", "-nostdin", "-xerror", "-i", target, "-map", "0:v", "-f", "null", "-")
    decoded = run("ffmpeg", "-nostdin", "-xerror", "-i", target, "-map", "0:a", "-t", str(seconds), "-f", "f32le", "-")
    results, rejected = verify(decoded, False, seconds)
    hashes = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in (source, target)}
    report = dict(sha256=hashes, stereo_frames=len(decoded) // 8, video_frames=seconds * 30, audio_filters=filters,
                  decoded_amplitudes=results, rejected_faults=rejected, scope="Generated video and virtual inputs only")
    if args.rehearsal:
        report["pickup_contrast"] = pickup_contrast(results)
        check_gain_controls(results)
        report["rejected_faults"].extend(["weak pickup", "relative leak"])
    (args.output / "decode.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(f"Passed {seconds} stereo intervals, PCM and AAC, and {seconds * 30} generated video frames.")


if __name__ == "__main__":
    main()
