"""Software-only video continuity check for WorkerChecks --playback-recovery-check."""
import argparse
from array import array
import hashlib
import json
import math
from pathlib import Path
import shutil
import subprocess
import sys

ARTIFACTS = (Path(__file__).resolve().parents[1] / "artifacts").resolve()
RATE, FPS, WIDTH, HEIGHT = 48000, 60, 192, 64
FILTER = "aresample=async=100:min_comp=0.001:min_hard_comp=0.1:comp_duration=1:flags=res"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def numbered(index):
    # A twelve-bit counter above its complement. Large cells survive H.264.
    row = b"".join(bytes([224 if index & (1 << bit) else 32]) * 16 for bit in range(12))
    return (row * 32) + bytes(256 - x for x in row) * 32


def check_pictures(raw, pts, timebase, count):
    size = WIDTH * HEIGHT
    require(len(raw) == count * size and len(pts) == count, "Frame count")
    for i, stamp in enumerate(pts):
        require(stamp * FPS == i * timebase, "Video timestamp")
        for bit in range(12):
            offset = i * size + WIDTH * 16 + bit * 16 + 8
            value = raw[offset] - raw[offset + WIDTH * 32]
            require((value if i & (1 << bit) else -value) > 100, "Picture sequence")


def check_sound(raw, loss, resume, duration):
    pcm = array("f", raw)
    require(sys.byteorder == "little" and len(pcm) % 2 == 0
            and duration <= len(pcm) // 2 < duration + 1024, "Audio duration")
    for channel in (pcm[0::2], pcm[1::2]):
        require(all(map(math.isfinite, channel)), "Invalid audio")
        for start in (loss - RATE, resume + RATE // 4):
            x = y = 0.0
            for sample in range(start, start + RATE // 2):
                theta = math.tau * 440 * sample / RATE
                x += channel[sample] * math.cos(theta)
                y += channel[sample] * math.sin(theta)
            require(math.hypot(x, y) * 4 / RATE > .2, "Selected cue")
        require(max(map(abs, channel[loss + 4800:resume - 4800])) < .001, "Gap not silent")
        edge = next((i for i in range(resume - 4800, resume + 4800) if abs(channel[i]) > .1), None)
        require(edge is not None and abs(edge - resume) < 24, "Late or early return")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", nargs=2, metavar=("FIXTURE", "FRESH_OUTPUT"))
    args = parser.parse_args()
    if not args.check:
        print("Plan only. Generated 192x64 numbered video and synthetic PCM, software H.264/AAC, full decode. "
              "15 MB scratch. No devices, recorder, calibration or live admission.")
        return
    root, output = (Path(p).resolve() for p in args.check)
    require(root.is_relative_to(ARTIFACTS) and output.parent.is_relative_to(ARTIFACTS), "Use artifacts")
    report, audio = root / "recovery.json", root / "recovery.mka"
    require(all(p.resolve().parent == root for p in (report, audio)), "Linked input")
    require(report.stat().st_size <= 32768 and audio.stat().st_size <= 18000000, "Fixture bounds")
    data = json.loads(report.read_bytes())
    require(data["simulated"] is True and data["liveAdmission"] is False and data["filter"] == FILTER
            and sha(audio) == data["audio"], "Fixture changed")
    loss, resume, end = (data[key] for key in ("lossMs", "resumeMs", "duration"))
    require(all(type(x) is int and x % 10 == 0 for x in (loss, resume, end))
            and 2000 <= loss <= resume - 2000 and resume <= end - 1500 and end <= 40000 and end % 1000 == 0,
            "Invalid schedule")
    count = end * FPS // 1000
    tools = {}
    for name in ("ffmpeg", "ffprobe"):
        path = shutil.which(name)
        require(path is not None, f"Missing {name} on PATH")
        tools[name] = Path(path).resolve()
    output.mkdir()
    movie = output / "numbered.mp4"

    def run(name, *argv, source=b""):
        require(shutil.disk_usage(output).free >= 72515000000, "Space reserve")
        command = [str(tools[name]), "-v", "error", *map(str, argv)]
        with (output / "commands.jsonl").open("a", encoding="utf-8") as log:
            print(json.dumps(command), file=log)
        result = subprocess.run(command, input=source, cwd=output, capture_output=True, timeout=15,
                                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        if result.returncode or result.stderr:
            raise RuntimeError(result.stderr[:2048].decode(errors="replace"))
        return result.stdout

    run("ffmpeg", "-n", "-xerror", "-copyts", "-f", "rawvideo", "-pixel_format", "gray", "-video_size",
        f"{WIDTH}x{HEIGHT}", "-framerate", FPS, "-i", "pipe:0", "-f", "matroska", "-i", audio,
        "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-threads", "2", "-preset", "veryfast",
        "-bf", "0", "-pix_fmt", "yuv420p", "-fps_mode", "passthrough", "-af", FILTER, "-ar", RATE,
        "-ac", "2", "-c:a", "aac", "-b:a", "192k", "-fs", "10000000", movie,
        source=b"".join(map(numbered, range(count))))
    info = json.loads(run("ffprobe", "-show_entries", "stream=codec_name,time_base,start_time,channels,sample_rate"
                          ":packet=stream_index,pts,duration", "-of", "json", movie))
    video, sound = info["streams"]
    require(video["codec_name"] == "h264" and sound["codec_name"] == "aac" and sound["channels"] == 2
            and int(sound["sample_rate"]) == RATE and float(video["start_time"]) == float(sound["start_time"]) == 0,
            "Stream format")
    for index in (0, 1):
        packets = [p for p in info["packets"] if p["stream_index"] == index]
        require(packets and all(p["duration"] > 0 for p in packets)
                and all(a["pts"] + a["duration"] == b["pts"] for a, b in zip(packets, packets[1:])), "Packet gap")
    num, den = map(int, video["time_base"].split("/"))
    pts = [p["pts"] * num for p in info["packets"] if p["stream_index"] == 0]
    pixels = run("ffmpeg", "-xerror", "-threads", "1", "-i", movie, "-map", "0:v", "-fps_mode", "passthrough",
                 "-threads", "1", "-pix_fmt", "gray", "-f", "rawvideo", "-")
    check_pictures(pixels, pts, den, count)
    pcm = run("ffmpeg", "-xerror", "-i", movie, "-map", "0:a", "-f", "f32le", "-")
    check_sound(pcm, loss * 48, resume * 48, end * 48)

    # Prove a heartbeat alone cannot hide a frozen or missing picture.
    mid = (loss + resume) * FPS // 2000
    size = WIDTH * HEIGHT
    start = mid * size
    frozen = pixels[:start] + pixels[start-size:start] + pixels[start+size:]
    shifted = pts.copy()
    shifted[mid] += 1
    for frames, times, reason in ((frozen, pts, "Picture sequence"), (pixels[size:], pts[1:], "Frame count"),
                                  (pixels, shifted, "Video timestamp")):
        try:
            check_pictures(frames, times, den, count)
        except ValueError as ex:
            if str(ex) != reason:
                raise
        else:
            raise ValueError("Negative control accepted")
    for reason in ("Gap not silent", "Late or early return", "Selected cue"):
        changed = array("f", pcm)
        if reason == "Gap not silent":
            changed[(loss + 200) * 48 * 2] = .25
        else:
            length = RATE // 100 if reason == "Late or early return" else RATE
            start = (resume * 48 - 48) * 2
            changed[start:start + length * 2] = array("f", [0]) * (length * 2)
        try:
            check_sound(changed.tobytes(), loss * 48, resume * 48, end * 48)
        except ValueError as ex:
            if str(ex) != reason:
                raise
        else:
            raise ValueError("Audio negative control accepted")
    result = dict(simulated=True, frames=count, silentIntervalFrames=sum(loss * FPS <= i * 1000
                  and (i+1) * 1000 <= resume * FPS for i in range(count)),
                  audioFrames=len(pcm) // 8, controls=6, tools={k: sha(v) for k, v in tools.items()},
                  movie=sha(movie), report=sha(report), audio=sha(audio))
    (output / "verification.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(json.dumps(result))


if __name__ == "__main__":
    main()
