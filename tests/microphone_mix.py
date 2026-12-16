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


def verify(pcm, exact, seconds, role="mix", source_start=0):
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
        source_second = second + source_start
        system = .15 if role != "microphone" and (rehearsal or source_second in SYSTEM) else 0
        audible = STAGES[second // 12][1] == "enabled" if rehearsal else source_second in MIC
        mic = .25 if role != "system" and audible else 0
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
        if not system and not mic:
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


def check_streams(path, roles, seconds, raw=False, replay=False):
    streams = json.loads(run("ffprobe", "-show_streams", "-of", "json", path))["streams"]
    audio = streams if raw else streams[1:]
    require(len(audio) == len(roles), "wrong audio track count")
    require(all(s["codec_name"] == ("pcm_f32le" if raw else "aac") and
                int(s["sample_rate"]) == RATE and s["channels"] == 2 for s in audio), "audio schema")
    if not raw:
        require(streams[0]["codec_name"] == "h264", "video schema")
        require(all(float(s["duration"]) == seconds and float(s["start_time"]) == 0
                    for s in streams), "stream timing")
    frames = json.loads(run("ffprobe", "-show_frames", "-show_entries",
                            "frame=stream_index,pts,nb_samples", "-of", "json", path))["frames"]
    for stream in streams:
        if raw:
            interval = Fraction(1, 100)  # Ten millisecond virtual endpoint packets
        elif stream["codec_type"] == "video":
            interval = Fraction(1, 60 if replay else 30)
        elif replay:
            # A copy edit can start part-way through an AAC access unit.
            cursor = 0
            for frame in frames:
                if frame["stream_index"] == stream["index"]:
                    require(frame["pts"] * Fraction(stream["time_base"]) * RATE == cursor and
                            0 < frame["nb_samples"] <= 1024, "decoded replay audio gap or overlap")
                    cursor += frame["nb_samples"]
            require(seconds * RATE <= cursor < seconds * RATE + 1024, "replay audio coverage")
            continue
        else:
            interval = Fraction(1024, RATE)
        step = interval / Fraction(stream["time_base"])
        pts = [f["pts"] for f in frames if f["stream_index"] == stream["index"]]
        require(pts == [i * step for i in range(math.ceil(seconds / interval))], "non-contiguous timestamps")


def decode(path, index, seconds=None):
    limit = ["-t", str(seconds)] if seconds else []
    return run("ffmpeg", "-nostdin", "-xerror", "-i", path, "-map", f"0:a:{index}", *limit, "-f", "f32le", "-")


def check_separate_faults(target, roles, seconds):
    """Prove that a playable file can still have the wrong tracks or content."""
    rejected = []

    def reject(fault, expected, check, *args):
        try:
            check(*args)
        except ValueError as exc:
            require(str(exc).startswith(expected), f"unexpected rejection for {fault}: {exc}")
            rejected.append(fault)
        else:
            raise ValueError(f"accepted {fault}")

    for name, mapping in (("missing", [0]), ("extra", [0, 1, 0]), ("swapped", [1, 0])):
        altered = target.with_name(name + ".mp4")
        maps = [arg for index in mapping for arg in ("-map", f"0:a:{index}")]
        run("ffmpeg", "-nostdin", "-n", "-xerror", "-i", target, "-map", "0:v:0",
            *maps, "-c", "copy", altered)
        if name == "swapped":
            check_streams(altered, roles, seconds)
            reject(name, "wrong 440 Hz amplitude", verify, decode(altered, 0, seconds), False, seconds, "system")
        else:
            reject(name, "wrong audio track count", check_streams, altered, roles, seconds)

    mic = decode(target, 1, seconds)
    stride = RATE * 8
    leaked = mic[:2 * stride] + mic[:stride] + mic[3 * stride:]
    reject("muted leak", "wrong 997 Hz amplitude", verify, leaked, False, seconds, "microphone")
    reject("truncated mic", "wrong decoded duration", verify, mic[:-8], False, seconds, "microphone")
    corrupt = bytearray(mic)
    corrupt[2 * stride:2 * stride + 4] = bytes.fromhex("0000c07f")  # float NaN in muted PCM
    reject("corrupt silence", "invalid PCM", verify, corrupt, False, seconds, "microphone")
    return rejected


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture", type=Path)
    parser.add_argument("output", type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--rehearsal", action="store_true", help="Check the one-minute paused worker schedule")
    mode.add_argument("--separate", action="store_true", help="Check ordered system and microphone tracks")
    mode.add_argument("--replay", choices=("mixed", "separate"), help="Decode a generated 1–11 s replay MP4")
    mode.add_argument("--staged-reference", type=Path, help="Compare a staged 0.95–10.95 s replay to a verified 1–11 s two-track Save")
    args = parser.parse_args()
    if args.replay or args.staged_reference:
        target = args.fixture.resolve(strict=True)
        require(target.is_file() and target.stat().st_size < 16_000_000, "unexpected replay")
        roles = ("system", "microphone") if args.replay == "separate" or args.staged_reference else ("mix",)
        check_streams(target, roles, 10, replay=True)
        run("ffmpeg", "-nostdin", "-xerror", "-i", target, "-map", "0:v", "-f", "null", "-")
        overlap = None
        if args.staged_reference:
            reference = args.staged_reference.resolve(strict=True)
            require(reference.is_file() and reference.stat().st_size < 16_000_000 and
                    not reference.samefile(target), "unexpected reference replay")
            check_streams(reference, roles, 10, replay=True)
            # The first three rebuilt pictures shift the beginning by 50 ms.
            # Both AAC lanes must match every overlapping decoded sample.
            offset = RATE // 20
            overlap = dict(reference_sha256=hashlib.sha256(reference.read_bytes()).hexdigest(),
                           offset_frames=offset, identical_stereo_frames_per_track=10 * RATE - offset)
        scores = {}
        for i, role in enumerate(roles):
            pcm = decode(target, i, 10)
            scores[role] = verify(pcm, False, 10, role, source_start=1)[0]
            if overlap:
                original = decode(reference, i, 10)
                verify(original, False, 10, role, source_start=1)
                require(pcm[offset * 8:] == original[:-offset * 8], f"staged {role} samples shifted or changed")
        args.output.mkdir()
        report = dict(sha256=hashlib.sha256(target.read_bytes()).hexdigest(), video_frames=600,
                      stereo_frames=10 * RATE, decoded_amplitudes=scores, scope="Generated replay only")
        if overlap:
            report["staged_overlap"] = overlap
        (args.output / "decode.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
        print(f"Passed 600 replay pictures and 480000 stereo frames per track ({', '.join(roles)}).")
        return
    roles = ("system", "microphone") if args.separate else ("mix",)
    source = (args.fixture / ("separate.mka" if args.separate else "mix.mka")).resolve(strict=True)
    seconds = 60 if args.rehearsal else 11
    require(source.is_file() and source.stat().st_size < (25_000_000 if args.rehearsal else 5_000_000 * len(roles)),
            "unexpected source")
    if args.rehearsal:
        check_rehearsal(args.fixture, source)
    args.output.mkdir()
    target = args.output / ("separate.mp4" if args.separate else "mixed.mp4")
    if args.separate:
        check_streams(source, roles, seconds, raw=True)
    for i, role in enumerate(roles):
        verify(decode(source, i), True, seconds, role)
    filters = []
    pipeline = args.fixture / ("result.json" if args.rehearsal else "pipeline.json")
    if args.separate:
        pipeline = args.fixture / "separate.json"
    if args.rehearsal or args.separate or pipeline.exists():
        # Use the recorder's fixed correction settings for the acquisition
        # fixture. Do not pass an arbitrary filter graph from disk to FFmpeg.
        correction = "aresample=async=100:min_comp=0.001:min_hard_comp=0.1:comp_duration=1:flags=res"
        require(json.loads(pipeline.read_text())["ResamplerFilter"] == correction, "resampler changed")
        filters = ["-af", correction, "-ac", "2", "-ar", "48000"]
    run("ffmpeg", "-nostdin", "-n", "-xerror", "-f", "lavfi", "-i",
        f"testsrc2=size=320x180:rate=30:duration={seconds}", "-i", source,
        "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-preset", "veryfast",
        "-threads", "2", *filters, "-c:a", "aac", "-b:a", "192k", "-t", str(seconds), target)
    check_streams(target, roles, seconds)
    run("ffmpeg", "-nostdin", "-xerror", "-i", target, "-map", "0:v", "-f", "null", "-")
    tracks = {}
    rejected = []
    for i, role in enumerate(roles):
        decoded = decode(target, i, seconds)
        tracks[role], faults = verify(decoded, False, seconds, role)
        rejected.extend(faults)
    results = tracks if args.separate else tracks["mix"]
    if args.separate:
        rejected.extend(check_separate_faults(target, roles, seconds))
    hashes = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in (source, target)}
    report = dict(sha256=hashes, stereo_frames=len(decoded) // 8, video_frames=seconds * 30, audio_filters=filters,
                  decoded_amplitudes=results, rejected_faults=rejected, scope="Generated video and virtual inputs only")
    if args.rehearsal:
        report["pickup_contrast"] = pickup_contrast(results)
        check_gain_controls(results)
        report["rejected_faults"].extend(["weak pickup", "relative leak"])
    (args.output / "decode.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(f"Passed {seconds} stereo intervals per track ({', '.join(roles)}), PCM and AAC, and {seconds * 30} generated video frames.")


if __name__ == "__main__":
    main()
