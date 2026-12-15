"""Offline coded playback check. Only accepts hash-bound local MP4s and the measured tools."""
import argparse
from array import array
import gzip
import hashlib
import json
import math
from pathlib import Path
import shutil
import subprocess
import sys

ARTIFACTS = Path(__file__).resolve().parents[1] / "artifacts"
TOOLS = {
    "ffmpeg.exe": "3256173f3f8bffd7df12227c68adf68025edb1832273a9530688a7bb1ed8edec",
    "ffprobe.exe": "f0d36ecbbdd3bcfac3efa078c96c7271c2e68b3810595552ac3b7f17e9a65c52",
}
RATE, FPS, SECONDS = 48000, 60, 60
BIN = RATE // 200  # 5 ms, integral cycles at each code frequency
CODES = {"A": (600, 1000), "B": (1600, 2000)}
MIN_TONE, MAX_OTHER, MAX_QUIET, MAX_RATIO = .008, .0012, .001, .05
SLOTS = ("A", "B", "AB", "")
TIMES = [start + .5 * slot for start in (1, 29, 57) for slot in range(4)]


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def run(exe, *args, data=b""):
    result = subprocess.run([exe, "-v", "error", *args], input=data, capture_output=True, timeout=60)
    if result.returncode or result.stderr:
        raise RuntimeError(result.stderr.decode(errors="replace")[-2000:] or f"Exit {result.returncode}")
    return result.stdout


def code(target, index):
    pair = CODES[target]
    return pair[::-1] if index // 4 == 1 else pair


def generate(ffmpeg, path, target, inject=False):
    """Render a software-only example of the selected output and a five-cell clock strip."""
    samples = array("f", [0]) * (RATE * SECONDS * 2)
    video = ["color=black:s=320x180:r=60:d=60"]
    for i, t in enumerate(TIMES):
        frame = round(t * FPS)
        for column, bit in enumerate(f"{17+i:05b}"):
            if bit == "1":
                video.append(f"drawbox=x={column*32}:y=0:w=32:h=24:c=white:t=fill:"
                             f"enable='between(n,{frame},{frame+5})'")
        if target in SLOTS[i % 4]:
            start = round(t * RATE)
            for j in range(RATE // 5):
                frequency = code(target, i)[j // (RATE // 10)]
                envelope = min(1, j / 96, (RATE // 5 - j) / 96)
                value = .04 * envelope * math.sin(math.tau * frequency * j / RATE)
                k = 2 * (start + j)
                samples[k] = samples[k+1] = value
                if inject and SLOTS[i % 4] == "AB":
                    hz = code("B", i)[j // (RATE // 10)]
                    samples[k+1] += .004 * envelope * math.sin(math.tau * hz * j / RATE)
    run(ffmpeg, "-nostdin", "-n", "-f", "lavfi", "-i", ",".join(video),
        "-f", "f32le", "-ar", str(RATE), "-ac", "2", "-i", "pipe:0",
        "-c:v", "libx264", "-threads", "2", "-preset", "ultrafast", "-bf", "0",
        "-c:a", "aac", "-b:a", "192k", "-fs", "8000000", path, data=samples.tobytes())


def decode(tools, path, expected, record):
    require(path.is_file() and path.suffix.lower() == ".mp4" and path.is_relative_to(ARTIFACTS)
            and 0 < path.stat().st_size <= 512_000_000, "Expected a bounded local artifact MP4")
    record.update(file=str(path), sha256=sha(path), bytes=path.stat().st_size)
    require(record["sha256"] == expected.lower(), "Input hash mismatch")
    source = ["-protocol_whitelist", "file", "-f", "mov", "-threads", "2", "-i", path]
    probe = json.loads(run(tools / "ffprobe.exe", "-of", "json", "-show_entries",
                           "stream=codec_name,codec_type,width,height,sample_rate,channels,duration:"
                           "frame=media_type,pts_time,nb_samples", *source))
    streams = probe["streams"]
    require(len(streams) == 2 and sorted(s["codec_type"] for s in streams) == ["audio", "video"]
            and all(abs(float(s["duration"]) - SECONDS) <= .1 for s in streams), "Stream layout/duration")
    v = next(s for s in streams if s["codec_type"] == "video")
    a = next(s for s in streams if s["codec_type"] == "audio")
    require(v["codec_name"] == "h264" and 160 <= v["width"] <= 1920 and 24 <= v["height"] <= 1080
            and a["codec_name"] == "aac" and int(a["sample_rate"]) == RATE and a["channels"] == 2,
            "Expected H.264 and 48 kHz stereo AAC")
    pts = [float(f["pts_time"]) for f in probe["frames"] if f["media_type"] == "video"]
    audio = [f for f in probe["frames"] if f["media_type"] == "audio"]
    require(abs(len(pts) - SECONDS * FPS) <= 2 and abs(pts[0]) <= .05
            and all(abs(t - pts[0] - i/FPS) <= .001 for i, t in enumerate(pts)), "Video timeline")
    first = float(audio[0]["pts_time"])
    count = 0
    for frame in audio:
        require(abs((float(frame["pts_time"]) - first) * RATE - count) < 1, "Audio timeline")
        count += int(frame["nb_samples"])
    require(abs(first) <= .05 and abs(count - RATE * SECONDS) <= 2048, "Audio coverage")
    record.update(streams=streams, frames=len(pts), samples=count, audioStart=first, videoStart=pts[0])
    decoder = [tools / "ffmpeg.exe", "-nostdin", "-xerror", "-copyts", *source]
    strip = run(*decoder, "-map", "0:v:0", "-vf", "crop=160:24:0:0,scale=5:1:flags=area,format=gray",
                "-fps_mode", "passthrough", "-f", "rawvideo", "pipe:1")
    pcm = array("f", run(*decoder, "-map", "0:a:0", "-f", "f32le", "pipe:1"))
    require(len(strip) == 5 * len(pts) and len(pcm) == count * 2 and sha(path) == expected.lower(),
            "Decode coverage or file identity changed")
    return strip, pts, pcm, first


def markers(strip, pts):
    events = []
    previous = 0
    for i, t in enumerate(pts):
        cells = strip[i*5:i*5+5]
        require(all(x < 48 or x > 207 for x in cells), "Ambiguous marker")
        value = sum((x > 207) << (4-j) for j, x in enumerate(cells))
        if value and value != previous:
            require(previous == 0 and value == 17 + len(events) and len(events) < len(TIMES), "Marker order")
            require(abs(t - TIMES[len(events)]) <= .15, "Marker placement")
            events.append([t, 0])
        if value:
            events[-1][1] += 1
        previous = value
    require(len(events) == len(TIMES) and all(4 <= length <= 8 for _, length in events), "Marker coverage")
    return [t for t, _ in events]


BASIS = {hz: [[func(math.tau * hz * j / RATE) for j in range(BIN)] for func in (math.cos, math.sin)]
         for pair in CODES.values() for hz in pair}


def amplitude(block, hz):
    return 2 * math.hypot(*(math.sumprod(block, wave) for wave in BASIS[hz])) / BIN


def check_channel(samples, first, times, target, result):
    other = "B" if target == "A" else "A"
    result.update(onsetsMs=[], minTone=1., maxOther=0., maxQuiet=0., maxRatio=0.)
    # Score the whole clip. Exempt only the measured selected bursts from silence.
    active = set()
    for i, t in enumerate(times):
        if target not in SLOTS[i % 4]:
            continue
        center = round((t - first) * RATE / BIN)
        pair = code(target, i)
        onset = next((b for b in range(center-24, center+25)
                      if max(amplitude(samples[b*BIN:(b+1)*BIN], hz) for hz in pair) >= MIN_TONE), None)
        require(onset is not None, "Missing selected code")
        offset = 1000 * (first + onset * BIN / RATE - t)
        result["onsetsMs"].append(round(offset, 3))
        require(abs(offset) + 5 <= 50.00001, "Content offset")
        active.update(range(onset-1, onset+41))
        for j in range(40):
            block = samples[(onset+j)*BIN:(onset+j+1)*BIN]
            # Do not score spectral purity across a tone transition.
            if j in (0, 1, 18, 19, 20, 21, 38, 39):
                continue
            tone = amplitude(block, pair[j // 20])
            leak = max(amplitude(block, hz) for hz in CODES[other])
            result["minTone"] = min(result["minTone"], tone)
            result["maxOther"] = max(result["maxOther"], leak)
            require(tone >= MIN_TONE, "Selected code order or level")
            ratio = leak / tone
            result["maxRatio"] = max(result["maxRatio"], ratio)
            require(leak <= MAX_OTHER and ratio <= MAX_RATIO, "Competing code")
            require(amplitude(block, pair[1-j//20]) <= min(MAX_OTHER, MAX_RATIO * tone),
                    "Overlapping code halves")
    result["quietLimit"] = min(MAX_QUIET, MAX_RATIO * result["minTone"] / math.sqrt(2))
    for start in range(0, len(samples), BIN):
        block = samples[start:start+BIN]
        power = math.sumprod(block, block) / len(block)
        require(math.isfinite(power), "Nonfinite audio")
        if start // BIN not in active:
            result["maxQuiet"] = max(result["maxQuiet"], math.sqrt(power))
            require(result["maxQuiet"] <= result["quietLimit"], "Unexpected sound")


def score(decoded, target, record):
    strip, pts, pcm, first = decoded
    record.update(selected=target, channels={})
    times = record["markers"] = markers(strip, pts)
    for channel, label in enumerate(("left", "right")):
        result = record["channels"][label] = {}
        check_channel(pcm[channel::2], first, times, target, result)
    record["passed"] = True


def rehearse(tools, root, report):
    examples = {}
    for target in CODES:
        path = root / f"{target}.mp4"
        generate(tools / "ffmpeg.exe", path, target)
        record = report[target] = {}
        examples[target] = decode(tools, path, sha(path), record)
        score(examples[target], target, record)

    strip, pts, clean, first = examples["A"]
    competing = examples["B"][2]
    controls = report["controls"] = {}

    def reject(name, reason, pcm=clean, video=strip, timeline=pts, start=first, right_only=False):
        trial = controls[name] = {}
        try:
            score((video, timeline, pcm, start), "A", trial)
        except ValueError as exc:
            trial["rejected"] = str(exc)
            require(str(exc) == reason, f"{name} failed for an unexpected reason: {exc}")
            if right_only:
                require("right" in trial["channels"], f"{name} failed on the clean left channel")
        else:
            raise ValueError(f"{name} was falsely accepted")

    reject("wrong-endpoint", "Missing selected code", competing)
    reject("silence", "Missing selected code", array("f", [0]) * len(clean))
    missing = clean[:]
    missing[1::2] = array("f", [0]) * (len(clean)//2)
    reject("silent-right", "Missing selected code", missing, right_only=True)
    reject("missing-video", "Marker order", video=bytes(5*FPS*2) + strip[5*FPS*2:])
    quiet = array("f", (x * .25 for x in clean))
    score((strip, pts, quiet, first), "A", report.setdefault("attenuated", {}))
    shifted = report["shifted"] = {}
    score((strip, pts, clean, first + .035), "A", shifted)
    for channel in shifted["channels"].values():
        require(channel["onsetsMs"] == [35.] * 6, "Lost audio PTS origin")
    for slot, name, reason in [(1, "B-only", "Unexpected sound"), (2, "mixed", "Competing code")]:
        mixed = quiet[:]
        start = round(TIMES[slot] * RATE) * 2
        for j in range(start+1, start + 2*RATE//5, 2):
            mixed[j] += .025 * competing[j]  # Right only, 20 dB below the attenuated signal.
        reject(name, reason, mixed, right_only=True)
    path = root / "mixed.mp4"
    generate(tools / "ffmpeg.exe", path, "A", inject=True)
    video, timeline, mixed, start = decode(tools, path, sha(path), report.setdefault("mixedFile", {}))
    reject("encoded-mix", "Competing code", mixed, video, timeline, start, right_only=True)
    wrong = clean[:]
    mid = round(TIMES[4] * RATE) * 2
    for j in range(2*RATE//5):
        wrong[mid+j] += clean[2*RATE+j]
    reject("both-halves", "Overlapping code halves", wrong)
    wrong[mid:mid+2*RATE//5] = clean[2*RATE:2*RATE+2*RATE//5]
    reject("wrong-middle-code", "Selected code order or level", wrong)
    shift = 2 * round(.065 * RATE)
    zeros = array("f", [0]) * shift
    reject("early", "Content offset", clean[shift:] + zeros)
    reject("late", "Content offset", zeros + clean[:-shift])


def check_pair(tools, root, report, manifest, expected):
    """Cross-check the WorkerChecks generator with the independent media scorer."""
    require(manifest.is_relative_to(ARTIFACTS) and manifest.name == "simulation.json"
            and 0 < manifest.stat().st_size <= 131072, "Expected a bounded simulation manifest")
    raw = manifest.read_bytes()
    require(hashlib.sha256(raw).hexdigest() == expected.lower(), "Simulation hash mismatch")
    source = json.loads(raw)
    require(source["schema"] == "offline-playback-pair-v2" and source["simulated"] is True
            and source["playback"] is False and source["capture"] is False and source["a"] != source["b"],
            "Expected two simulated IDs")
    report.update(manifest=str(manifest), sha256=expected, helper=source["helper"])

    def artifact(name, limit):
        path = (manifest.parent / name).resolve(strict=True)
        require(path.parent == manifest.parent and path.is_file() and 0 < path.stat().st_size <= limit
                and sha(path) == source["files"][name].lower(), f"Changed signal artifact {name}")
        return path

    strip = artifact("markers.gray", 5 * FPS * SECONDS)
    require(strip.stat().st_size == 5 * FPS * SECONDS, "Incomplete marker strip")
    for target in CODES:
        track = artifact(f"{target}.f32.gz", 24_000_000)
        size = RATE * SECONDS * 8
        with gzip.open(track, "rb") as stream:
            pcm = stream.read(size + 1)
        require(len(pcm) == size, "Incomplete or excessive PCM")
        # Reproduce the packet timestamp offsets as sample delays against
        # the video strip. The scorer sees only the independently decoded file.
        delay = source["delay" + target]
        require(type(delay) is int and 0 <= delay <= 40, "Unexpected simulation delay")
        shift = delay * RATE // 1000 * 8
        pcm = bytes(shift) + pcm[:size-shift]
        output = root / f"{target}.mp4"
        run(tools / "ffmpeg.exe", "-nostdin", "-n", "-protocol_whitelist", "file",
            "-f", "rawvideo", "-pixel_format", "gray", "-video_size", "5x1", "-framerate", "60", "-i", strip,
            "-f", "f32le", "-ar", str(RATE), "-ac", "2", "-i", "pipe:0",
            "-vf", "scale=160:24:flags=neighbor,pad=320:180:0:0,format=yuv420p",
            "-c:v", "libx264", "-threads", "2", "-preset", "ultrafast", "-bf", "0",
            "-c:a", "aac", "-b:a", "192k", "-fs", "8000000", output, data=pcm)
        record = report[target] = {"endpointHash": source[target.lower()]}
        score(decode(tools, output, sha(output), record), target, record)
        timeline = source["timeline"]
        require([row["Id"] for row in timeline] == list(range(17, 29))
                and source["cutoff"] - source["origin"] == SECONDS * 10_000_000, "Simulation timeline")
        for channel, label in enumerate(("left", "right")):
            rows = [r for r in source["observed" + target] if r["Channel"] == channel and r["Active"]]
            expected_ids = [17 + i for i in range(12) if target in SLOTS[i % 4]]
            require([r["Marker"] for r in rows] == expected_ids, "Witness marker mismatch")
            observed = [(r["Onset100ns"] - timeline[r["Marker"]-17]["Qpc100ns"]) / 10000 for r in rows]
            measured = record["channels"][label]["onsetsMs"]
            require(all(abs(t - delay) <= 5 and abs(t + 2.5 - w) <= 5
                        for t, w in zip(measured, observed, strict=True)), "Decoded onset disagrees with witness")
            record["channels"][label]["witnessCentersMs"] = observed
        artifact(track.name, 24_000_000)
        artifact(strip.name, 5 * FPS * SECONDS)


def check_publication(tools, root, report, manifest, expected):
    """Verify the exact worker output after it has shut down."""
    require(manifest.is_relative_to(ARTIFACTS) and manifest.name in ("controller.json", "worker-take.json")
            and 0 < manifest.stat().st_size <= 131072, "Expected bounded controller evidence")
    raw = manifest.read_bytes()
    require(hashlib.sha256(raw).hexdigest() == expected.lower(), "Controller hash mismatch")
    run_info = json.loads(raw)
    closed = manifest.name == "controller.json"
    require(run_info["failure"] is None and run_info["attempts"] == 1
            and (run_info["simulatedTimeline"] is True and run_info["closed"] is True
                 and run_info["capture"] is False if closed else run_info["live"] is True),
            "Incomplete or inconsistent worker trial")
    saved = run_info["saved"]
    require(run_info["trace"][-1] == {"quit": saved["Instance"], "normal": True}
            and saved["Frequency"] > 0 and 0 < saved["Requested"] <= saved["Created"] <= saved["Observed"]
            and saved["Observed"] - saved["Requested"] <= 60 * saved["Frequency"]
            and abs(saved["End"] - saved["Start"] - SECONDS) < .000001, "Worker publication or shutdown")
    path = Path(saved["File"]).resolve(strict=True)
    require(path.is_relative_to(manifest.parent / "output") and path.stat().st_size == saved["Bytes"],
            "Unexpected worker output")
    take_file = (manifest.parent / "take.json").resolve(strict=True)
    require(take_file.parent == manifest.parent and take_file.stat().st_size <= 131072, "Unexpected take")
    take_bytes = take_file.read_bytes()
    require(hashlib.sha256(take_bytes).hexdigest() == run_info["takeHash"].lower(), "Take hash mismatch")
    take = json.loads(take_bytes)
    cues = take["Timeline"]
    require([cue["Id"] for cue in cues] == list(range(17, 29))
            and len(take["SpreadMs"]) == 3 and all(0 <= d <= 20 for d in take["SpreadMs"]), "Witness overlap")
    # The closed session has no live epoch. Its first second is pre-roll.
    start = take["Origin"] if closed else saved["Requested"] * 10_000_000 // saved["Frequency"] - SECONDS * 10_000_000
    require(abs(start - take["Origin"]) <= 500000, "Save cutoff vs presentation clock")
    report.update(manifest=str(manifest), sha256=expected, simulatedTimeline=closed, request=saved["Request"],
                  session=saved["Session"], spreadMs=take["SpreadMs"])
    record = report["input"] = {}
    score(decode(tools, path, saved["Sha256"], record), "A", record)
    errors = [1000 * (t - (cue["Qpc100ns"] - start) / 10_000_000)
              for t, cue in zip(record["markers"], cues, strict=True)]
    record["markerErrorsMs"] = errors
    require(all(abs(e) <= 50 for e in errors), "Video markers disagree with the saved interval")
    for role in CODES:
        rows = take[role]
        require(len(rows) == 24, "Incomplete witness coverage")
        for channel, label in enumerate(("left", "right")):
            ordered = [row for row in rows if row["Channel"] == channel]
            require([r["Marker"] for r in ordered] == list(range(17, 29))
                    and all(r["Active"] == (role in SLOTS[i % 4]) for i, r in enumerate(ordered)),
                    "Witness identity or slot mismatch")
            active = [r for r in ordered if r["Active"]]
            for j, row in enumerate(active):
                i = row["Marker"] - 17
                offset = (row["Onset100ns"] - cues[i]["Qpc100ns"]) / 10000
                require(abs(offset) <= 45 and row["MinTone"] >= MIN_TONE, "Missing independent signal")
                if role == "A":
                    onset = record["channels"][label]["onsetsMs"][j]
                    require(abs(errors[i] + onset + 2.5 - offset) <= 45, "Decoded signal disagrees with witness")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    commands.add_parser("plan")
    analyze = commands.add_parser("analyze")
    pair = commands.add_parser("pair")
    publication = commands.add_parser("publication")
    for command in (pair, publication):
        command.add_argument("--manifest", type=Path, required=True)
        command.add_argument("--sha256", required=True)
    for command in (commands.add_parser("check"), analyze, pair, publication):
        command.add_argument("--tools", type=Path, required=True)
        command.add_argument("--output", type=Path, required=True)
    analyze.add_argument("--input", type=Path, required=True)
    analyze.add_argument("--sha256", required=True)
    analyze.add_argument("--selected", choices=CODES, required=True)
    options = parser.parse_args()
    if options.action == "plan":
        print("Offline only. Python 3.12+, pinned FFmpeg/ffprobe. No device, playback or capture. "
              "check generates three 60 s black/marker H.264 + stereo AAC MP4s and tests decoded controls. "
              "pair encodes and scores both tracks and markers from a hash-bound WorkerChecks simulation. "
              "publication checks the worker's saved MP4 and clock against the bound controller evidence. "
              "analyze reads one SHA-256-bound MP4 under artifacts. Fresh output under artifacts, "
              "allow 40 MB plus reserve, at most twelve processes, 60 s each. Retain reports and files.")
        return
    require(sys.byteorder == "little" and sys.version_info >= (3, 12), "Use little-endian Python 3.12+")
    tools = options.tools.resolve(strict=True)
    for name, digest in TOOLS.items():
        require(sha(tools / name) == digest, f"Wrong tool: {name}")
    root = options.output.resolve()
    require(root.is_relative_to(ARTIFACTS) and root.parent.is_dir(), "Use a fresh artifacts subdirectory")
    require(shutil.disk_usage(root.parent).free >= 64_540_000_000, "Insufficient reserve")
    root.mkdir()
    report = dict(mode=options.action, script=sha(Path(__file__)), tools=TOOLS, passed=False)
    try:
        if options.action == "check":
            rehearse(tools, root, report)
        elif options.action == "pair":
            check_pair(tools, root, report, options.manifest.resolve(strict=True), options.sha256)
        elif options.action == "publication":
            check_publication(tools, root, report, options.manifest.resolve(strict=True), options.sha256)
        else:
            record = report["input"] = {}
            decoded = decode(tools, options.input.resolve(strict=True), options.sha256, record)
            score(decoded, options.selected, record)
        report["passed"] = True
    except Exception as exc:
        report["error"] = str(exc)
        raise
    finally:
        (root / "report.json").write_text(json.dumps(report, indent=2, allow_nan=False), encoding="utf-8")
    print(f"Passed offline {options.action}. {root / 'report.json'}")


if __name__ == "__main__":
    main()
