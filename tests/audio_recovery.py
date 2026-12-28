"""Calibrate and score coded digital recovery markers in actual H.264/AAC files."""
import argparse
from array import array
from contextlib import contextmanager, ExitStack
from functools import cache
import importlib.util
import json
import math
from pathlib import Path
import shutil
import subprocess
import sys


def sibling(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name + ".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


media = sibling("microphone_mix")
video = sibling("playback_recovery")
require, rate, fps = media.require, media.RATE, video.FPS
system, microphone = "system", "microphone"
roles = {"mixed": ("mix",), "separate": (system, microphone)}
# Seconds whose quarter- and three-quarter-second markers must be silent.
missing = {system: (2, 3, 6), microphone: (5, 7, 8)}
# Integer PCM samples on a known shared digital epoch. No offset is subtracted
# from the recorder. Allow 1 ms for detection including the calibration residual.
uncertainty_ms = 1
chunk = rate // 2
radius = rate * 75 // 1000


@contextmanager
def pinned(path, limit, expected=None):
    # FFmpeg and ffprobe reopen by name. Keep a Windows read lease denying
    # write and delete from the first hash through the last consumer.
    require(sys.platform == "win32", "Windows input leases required")
    import _winapi as win
    share_read = 1
    handle = win.CreateFile(str(path), win.GENERIC_READ, share_read, 0, win.OPEN_EXISTING, 0, 0)
    try:
        require(path.resolve(strict=True) == path.absolute() and 0 < path.stat().st_size <= limit, "input size or link")
        digest = video.sha(path)
        require(expected is None or digest == expected, "changed input")
        yield digest
    finally:
        win.CloseHandle(handle)


def check_lease(output):
    path = output / "lease.bin"
    path.write_bytes(b"fixture")
    digest = video.sha(path)
    with pinned(path, 7, digest):
        require(path.read_bytes() == b"fixture", "concurrent read")
        try:
            with path.open("r+b"):
                raise ValueError("input could change during decoding")
        except PermissionError:
            pass
    with path.open("r+b") as released:
        require(released.read() == b"fixture", "input lease outlived consumer")


def picture(frame):
    # Ten bits of frame ID, simultaneous flash, parity, then the complement.
    word = frame | ((frame % 30 == 15) << 10)
    return video.numbered(word | ((word.bit_count() & 1) << 11))


def flashes(raw, first, seconds):
    size = video.WIDTH * video.HEIGHT
    require(len(raw) == seconds * fps * size, "video duration")
    seen = {}
    for frame in range(seconds * fps):
        word = 0
        for bit in range(12):
            cell = frame * size + 16 * video.WIDTH + bit * 16 + 8
            contrast = raw[cell] - raw[cell + 32 * video.WIDTH]
            require(abs(contrast) > 100, "uncertain optical code")
            word |= int(contrast > 0) << bit
        require(word.bit_count() % 2 == 0, "picture checksum")
        identity = word & 1023
        require(identity == first * fps + frame, "dropped or wrong picture")
        flash = bool(word & 1024)
        require(flash == (identity % 30 == 15), "false flash")
        if flash:
            seen[identity // 30] = frame
    return seen


@cache
def pulse(source, identity):
    # Independent reference, sampled at the virtual endpoint. Each chip is
    # a raised cosine with its sign selected by the flash's five-bit code.
    values = []
    for n in range(3072):
        t = n / rate
        hz = (700 if source == system else 2500) + 12000 * t
        mask = 0x9e3779b9 if source == system else 0x6a09e667
        sign = (-1) ** (((n // 96) & identity).bit_count() ^ (mask >> (n // 96) & 1))
        values.append(.14 * sign * (1 - math.cos(math.tau * n / 96)) * math.sin(math.tau * t * hz))
    return values


def locate(pcm, source, identity, center, present=True):
    reference = pulse(source, identity)[::4]
    norm = math.sumprod(reference, reference)
    # Search independently of other channels and markers. Resolve the peak
    # on the original sample grid, and reject a second plausible event.
    left = center - radius
    window = pcm[left:center + radius + 3072:4]
    require(left >= 0 and len(window) == (2 * radius + 3072) // 4, "incomplete marker search")
    scores = [math.sumprod(reference, window[i:i + len(reference)]) / norm
              for i in range(radius // 2 + 1)]
    peak = max(scores)
    if not present:
        require(peak < .20, f"unexpected {source} marker {identity}")
        return None
    coarse = scores.index(peak)
    require(max(s for i, s in enumerate(scores) if abs(i - coarse) > 24) < .6, "ambiguous marker")
    start = left + coarse * 4
    strength, sample = max((math.sumprod(reference, pcm[i:i + 3072:4]) / norm, i)
                           for i in range(start - 16, start + 17))
    require(.75 < strength < 1.25, f"missing {source} marker {identity} ({strength:.3f})")
    return sample


@cache
def basis(hz):
    return [[func(math.tau * hz * j / rate) for j in range(rate // 10)] for func in (math.sin, math.cos)]


def pilots(pcm, center, channel, audible):
    # After the burst and clear of AAC overlap on either side of the change.
    block = pcm[center + 4800:center + 9600]
    for frequency, expected in ((330, system in audible and channel == 0),
                                (550, system in audible and channel == 1), (997, microphone in audible)):
        level = 2 * math.hypot(*(math.sumprod(block, wave) for wave in basis(frequency))) / len(block)
        require(abs(level - (.06 if expected else 0)) < (.008 if expected else .002),
                f"wrong pilot at sample {center} on channel {channel}, {frequency} Hz")
    if not audible:
        require(max(map(abs, block)) < 1e-5, "unexpected sound on silent lane")


def alignment(offsets):
    require(len(offsets) >= 3, "missing edge or midpoint")
    require(max(map(abs, offsets)) + uncertainty_ms <= 50, "offset exceeds 50 ms")
    require(abs(offsets[-1] - offsets[0]) + 2 * uncertainty_ms <= 20, "drift exceeds 20 ms")


def delay(source, identity):
    # Signed, non-frame-aligned calibration positions, fixed before acquisition.
    return (identity * 181 + (29 if source == system else 107)) % 3401 - 1700


def score(path, digest, layout, first, seconds, bench=False):
    # A small H.264 file can expand to gigabytes. Check the coded fixture
    # before probing frames, then bound pixels and raw output independently.
    size = media.run("ffprobe", "-select_streams", "v", "-show_entries", "stream=width,height",
                     "-of", "csv=p=0", path)
    require(size.strip() == f"{video.WIDTH},{video.HEIGHT}".encode("ascii"), "wrong marker picture size")
    media.check_streams(path, roles[layout], seconds, replay=True)
    pixels = video.WIDTH * video.HEIGHT
    frames = seconds * fps
    raw = media.run("ffmpeg", "-nostdin", "-xerror", "-max_pixels", str(pixels), "-noautorotate", "-i", path,
                    "-map", "0:v", "-fps_mode", "passthrough", "-frames:v", str(frames + 1),
                    "-fs", str(frames * pixels + 1), "-f", "rawvideo", "-pix_fmt", "gray", "-")
    markers = flashes(raw, first, seconds)
    report = {}
    for index, role in enumerate(roles[layout]):
        data = array("f", media.decode(path, index, seconds))
        require(sys.byteorder == "little" and len(data) == rate * seconds * 2 and
                all(map(math.isfinite, data)), "incorrect stereo PCM coverage")
        for channel in (0, 1):
            pcm = data[channel::2].tolist()
            for source, silent in missing.items():
                rows = []
                for identity, frame in markers.items():
                    center = frame * rate // fps
                    present = role in ("mix", source) and (bench or identity // 2 not in silent)
                    sample = locate(pcm, source, identity, center, present)
                    if sample is not None:
                        offset = sample - center
                        error = offset - (delay(source, identity) if bench else 0)
                        rows.append(dict(id=identity, frame=frame, sample=sample, offset_ms=offset / 48,
                                         residual_ms=error / 48))
                if role in ("mix", source):
                    errors = [row["residual_ms"] for row in rows]
                    if bench:
                        require(len(errors) == 20 and max(map(abs, errors)) + 1 / 48 <= uncertainty_ms,
                                "calibration exceeds detector bound")
                    else:
                        require(len(errors) == 2 * (seconds - len(silent)), "marker coverage")
                        alignment(errors)
                    report[f"{role}.{channel}.{source}"] = rows
            if not bench:
                for identity, frame in markers.items():
                    audible = {s for s, silent in missing.items()
                               if role in ("mix", s) and identity // 2 not in silent}
                    pilots(pcm, frame * rate // fps, channel, audible)
    return dict(sha256=digest, video_frames=seconds * fps, stereo_frames=seconds * rate,
                flash_frames=markers, measurements=report)


def controls():
    rejected = []

    def reject(name, reason, check, *args):
        try:
            check(*args)
        except ValueError as exc:
            require(str(exc).startswith(reason), f"wrong rejection for {name}: {exc}")
            rejected.append(name)
        else:
            raise ValueError(f"accepted {name}")

    blank = [0.] * chunk
    center = chunk // 2

    def shifted(offset):
        pcm = blank.copy()
        start = center + offset
        pcm[start:start + 3072] = pulse(system, 5)
        return pcm

    reject("wrong ID", "missing", locate, shifted(0), system, 9, center)
    reject("silent", "missing", locate, blank, microphone, 5, center)
    reject("leak", "unexpected", locate, shifted(0), system, 5, center, False)
    reject("swapped tracks", "missing", locate, shifted(0), microphone, 5, center)
    duplicate = [a + b for a, b in zip(shifted(-1700), shifted(1700))]
    reject("duplicate", "ambiguous", locate, duplicate, system, 5, center)
    pictures = [picture(i) for i in range(fps)]
    reject("dropped clock", "dropped", flashes, b"".join([pictures[1], *pictures[1:]]), 0, 1)
    # A parity-correct flash on a non-event frame.
    reject("false flash", "false", flashes, b"".join([video.numbered(3072), *pictures[1:]]), 0, 1)
    for name, reason, offsets in (("early", "offset", [-2600] * 3), ("late", "offset", [2600] * 3),
                                  ("drift", "drift", [-800, 0, 800])):
        observed = [(locate(shifted(d), system, 5, center) - center) / 48 for d in offsets]
        reject(name, reason, alignment, observed)
    return rejected


def encode(target, seconds, inputs):
    require(shutil.disk_usage(target.parent).free >= 72_530_000_000, "space reserve")
    pictures = b"".join(picture(i) for i in range(seconds * fps))
    args = ["ffmpeg", "-v", "error", "-nostdin", "-xerror", "-n", "-f", "rawvideo", "-pix_fmt", "gray",
            "-video_size", f"{video.WIDTH}x{video.HEIGHT}", "-framerate", str(fps), "-i", "-", *inputs,
            "-map", "0:v", *[arg for i in range(1, inputs.count("-i") + 1) for arg in ("-map", f"{i}:a")],
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "veryfast",
            "-threads", "2", "-g", "60", "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced*1)", "-flags", "+cgop",
            "-af", video.FILTER, "-ar", str(rate), "-ac", "2", "-c:a", "aac", "-b:a", "192k", "-t", str(seconds), target]
    subprocess.run(args, input=pictures, check=True, timeout=30)
    require(target.stat().st_size <= 4_000_000, "excessive MP4")


def calibrate(output, layout):
    # Independent generator. Known offsets are present in the input, never
    # fitted to the output of the candidate. Exercise both channels and AAC.
    inputs = []
    for role in roles[layout]:
        samples = array("f", [0.]) * (10 * rate * 2)
        for source in (system, microphone):
            if role in ("mix", source):
                for i in range(20):
                    first = i * chunk + chunk // 2 + delay(source, i)
                    for n, value in enumerate(pulse(source, i), first):
                        samples[2 * n] += value
                        samples[2 * n + 1] += value
        path = output / f"{role}.pcm"
        path.write_bytes(samples.tobytes())
        inputs.extend(["-f", "f32le", "-ar", str(rate), "-ac", "2", "-i", path])
    target = output / "calibration.mp4"
    with ExitStack() as leases:
        for role in roles[layout]:
            leases.enter_context(pinned(output / f"{role}.pcm", 10 * rate * 8))
        encode(target, 10, inputs)
    with pinned(target, 4_000_000) as digest:
        return score(target, digest, layout, 0, 10, bench=True)


def read_report(path, limit):
    with pinned(path, limit):
        return json.loads(path.read_bytes())


def prepare(root, output, layout):
    base = "recovery-" + layout
    source = root / (base + ".mka")
    data = read_report(root / (base + ".json"), 4096)
    expected = (48000, 44100, 96000, 1) if layout == "mixed" else (44100, 96000, 44100, 2)
    require((data["InitialRate"], data["ReturnRate"], data["microphoneReturnRate"],
             data["Conversions"]) == expected, "wrong conversion schedule")
    require(isinstance(data["sha256"], str) and data["ProducerAbsent"] is True and
            data["Starts"] == [0, 4000, 7000] and data["microphoneStarts"] == 3 and
            data["ResamplerFilter"] == video.FILTER, "unverified recovery input")
    target = output / "cold.mp4"
    with pinned(source, 9_000_000, data["sha256"]):
        media.check_streams(source, roles[layout], 11, raw=True)
        encode(target, 11, ["-i", source])
    chunks = output / "chunks"
    chunks.mkdir()
    with pinned(target, 4_000_000) as digest:
        result = score(target, digest, layout, 0, 11)
        media.run("ffmpeg", "-nostdin", "-xerror", "-n", "-i", target, "-map", "0:v:0", "-map", "0:a",
                  "-t", "11", "-c", "copy", "-f", "segment", "-segment_time", "1", "-segment_format", "mpegts",
                  "-reset_timestamps", "0", "-avoid_negative_ts", "disabled", "-segment_format_options",
                  "mpegts_copyts=1:avoid_negative_ts=disabled", chunks / "%06d.ts")
    paths = sorted(chunks.glob("*.ts"))
    require(len(paths) == 11 and sum(p.stat().st_size for p in paths) <= 8_000_000, "chunk bounds")
    (chunks / "concat.txt").write_text("".join(
        f"file '{i:06d}.ts'\nduration 1.000000\ninpoint {i}.000000\n" for i in range(11)), encoding="ascii")
    with ExitStack() as leases:
        hashes = [leases.enter_context(pinned(p, 8_000_000)) for p in paths]
        return dict(pcm=data, chunks=hashes, cold=result)


def published(root, layout):
    receipt = read_report(root / "result.json", 65536)
    target = (root / "published" / receipt["published"]).resolve(strict=True)
    require(target.parent == root / "published" and receipt["layout"] == layout and
            receipt["PublicationIdentityBound"] is True, "unbound publication")
    with pinned(root / "packet.mp4", 8_000_000) as digest, pinned(target, 8_000_000, digest):
        return score(target, digest, layout, 1, 10)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--plan", action="store_true")
    mode.add_argument("--prepare", nargs=3, metavar=("LOOPBACK", "FRESH_OUTPUT", "LAYOUT"))
    mode.add_argument("--score", nargs=3, metavar=("PUBLICATION", "FRESH_OUTPUT", "LAYOUT"))
    args = parser.parse_args()
    if args.plan:
        print("Generated data only. --prepare reads verified virtual PCM and produces calibration, cold MP4 and "
              "11 chunks. --score reads the actual ReplayCache publication and repeats calibration. "
              "30 MB per command, FFmpeg and ffprobe up to 30 s each. No device, worker or catalog.")
        return
    folder, destination, layout = args.prepare or args.score
    root = Path(folder).resolve(strict=True)
    output = Path(destination).resolve()
    require(root.is_relative_to(video.ARTIFACTS) and output.parent.is_relative_to(video.ARTIFACTS)
            and layout in roles and sys.byteorder == "little", "use artifacts, mixed or separate, little endian")
    require(shutil.disk_usage(output.parent).free >= 72_530_000_000, "space reserve")
    output.mkdir()
    check_lease(output)
    result = dict(scope="Digital recovery only", layout=layout, uncertainty_ms=uncertainty_ms, rejected=controls())
    if args.prepare:
        result["before"] = calibrate(output, layout)
        result.update(prepare(root, output, layout))
    else:
        result["saved"] = published(root, layout)
        result["after"] = calibrate(output, layout)
    (output / "score.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    print("Passed", layout, "cold start and pre-calibration" if args.prepare else "Save and post-calibration")


if __name__ == "__main__":
    main()
