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


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def run(tool, *args):
    return subprocess.run([tool, "-v", "error", *args], check=True,
                          stdout=subprocess.PIPE, timeout=30).stdout


def verify(pcm, exact):
    samples = array.array("f", pcm)
    if sys.byteorder != "little":
        samples.byteswap()
    require(len(samples) == RATE * 11 * 2, "wrong decoded duration")
    require(all(math.isfinite(x) for x in samples), "invalid PCM")
    # Avoid AAC overlap at transitions. Raw PCM is checked at every sample.
    waves = {hz: [math.sin(math.tau * hz * i / RATE) for i in range(RATE)]
             for hz in (440, 660, 997)}
    quadrature = {hz: [math.cos(math.tau * hz * i / RATE) for i in range(RATE)]
                  for hz in waves}
    rows = []
    for second in range(11):
        for ch, hz in enumerate((440, 660)):
            block = samples[second * RATE * 2 + ch:(second + 1) * RATE * 2:2]
            system = .15 if second in SYSTEM else 0
            mic = .25 if second in MIC else 0
            if exact:
                error = max(abs(x - system * waves[hz][i] - mic * waves[997][i])
                            for i, x in enumerate(block))
                require(error < 1e-6, f"PCM mismatch at {second}s channel {ch}")
            start, end = RATE // 10, RATE * 9 // 10
            levels = {}
            for freq, target in ((hz, system), (1100 - hz, 0), (997, mic)):
                def projection(reference):
                    return 2 * sum(x * y for x, y in zip(block[start:end], reference[start:end])) / (end - start)
                level = math.hypot(projection(waves[freq]), projection(quadrature[freq]))
                require(abs(level - target) < (.02 if target else .002),
                        f"wrong {freq} Hz amplitude {level} at {second}s channel {ch}")
                levels[freq] = level
            if second == 9:
                require(max(map(abs, block[start:end])) < 1e-5, "unexpected signal in silent interval")
            rows.append([second, ch, levels])
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    source = (args.fixture / "mix.mka").resolve(strict=True)
    require(source.is_file() and source.stat().st_size < 5000000, "unexpected source")
    args.output.mkdir()
    target = args.output / "mixed.mp4"
    raw = run("ffmpeg", "-nostdin", "-xerror", "-i", source, "-f", "f32le", "-")
    verify(raw, True)
    filters = []
    pipeline = args.fixture / "pipeline.json"
    if pipeline.exists():
        # Use the recorder's fixed correction settings for the acquisition
        # fixture. Do not pass an arbitrary filter graph from disk to FFmpeg.
        correction = "aresample=async=100:min_comp=0.001:min_hard_comp=0.1:comp_duration=1:flags=res"
        require(json.loads(pipeline.read_text())["ResamplerFilter"] == correction, "resampler changed")
        filters = ["-af", correction, "-ac", "2", "-ar", "48000"]
    run("ffmpeg", "-nostdin", "-n", "-xerror", "-f", "lavfi", "-i",
        "testsrc2=size=320x180:rate=30:duration=11", "-i", source,
        "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-preset", "veryfast",
        "-threads", "2", *filters, "-c:a", "aac", "-b:a", "192k", "-t", "11", target)
    video, audio = json.loads(run("ffprobe", "-show_streams", "-of", "json", target))["streams"]
    require(video["codec_name"] == "h264" and audio["codec_name"] == "aac" and
            int(audio["sample_rate"]) == RATE and audio["channels"] == 2, "stream schema")
    require(all(float(s["duration"]) == 11 and float(s["start_time"]) == 0
                for s in (video, audio)), "stream timing")
    frames = json.loads(run("ffprobe", "-show_frames", "-show_entries",
                            "frame=media_type,pts", "-of", "json", target))["frames"]
    for stream, interval, count in ((video, Fraction(1, 30), 330),
                                    (audio, Fraction(1024, RATE), math.ceil(RATE * 11 / 1024))):
        step = interval / Fraction(stream["time_base"])
        pts = [f["pts"] for f in frames if f["media_type"] == stream["codec_type"]]
        require(pts == [i * step for i in range(count)], "non-contiguous timestamps")
    run("ffmpeg", "-nostdin", "-xerror", "-i", target, "-map", "0:v", "-f", "null", "-")
    decoded = run("ffmpeg", "-nostdin", "-xerror", "-i", target, "-map", "0:a", "-t", "11", "-f", "f32le", "-")
    results = verify(decoded, False)
    hashes = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in (source, target)}
    report = dict(sha256=hashes, stereo_frames=len(decoded) // 8, video_frames=330, audio_filters=filters,
                  decoded_amplitudes=results, scope="Generated video and virtual inputs only")
    (args.output / "decode.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print("Passed 11 stereo intervals, PCM and AAC, and 330 generated video frames.")


if __name__ == "__main__":
    main()
