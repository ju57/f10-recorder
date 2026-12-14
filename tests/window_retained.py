"""Compare the published window MP4 to each eligible original frame, in order."""
import argparse
import csv
from fractions import Fraction
import hashlib
import json
from pathlib import Path
import re

from window_privacy import check, pixels, run


def verified(path, digest, maximum):
    check(0 < path.stat().st_size <= maximum, "Unbounded or empty input")
    check(hashlib.sha256(path.read_bytes()).hexdigest() == digest.lower(), "Changed input")
    return path


def decode(path, args, start, fps, output=False):
    metadata = json.loads(run(args.ffprobe, "-v", "error", "-show_entries",
                              "stream=index,codec_name,width,height,time_base,channels,sample_rate,duration:packet=stream_index,pts,dts,duration,flags",
                              "-of", "json", path))
    stream, *audio = metadata["streams"]
    check(stream["codec_name"] == "h264", "Unexpected codec")
    packets = [p for p in metadata["packets"] if p["stream_index"] == stream["index"]]
    sound_span = None
    if fps == 60:
        track, = audio
        check((stream["width"], stream["height"]) == (1920, 1080) and track["codec_name"] == "aac"
              and track["channels"] == 2 and int(track["sample_rate"]) == 48000, "Wrong A/V recipe")
        sound = [p for p in metadata["packets"] if p["stream_index"] == track["index"]]
        check(0 < len(sound) <= 300 and all(p["pts"] == p["dts"] for p in sound)
              and all((b["pts"] - a["pts"]) * Fraction(track["time_base"]) == Fraction(1024, 48000)
                      for a, b in zip(sound, sound[1:])), "AAC timestamp gap")
        pcm = run(args.ffmpeg, "-v", "error", "-xerror", "-nostdin", "-i", path, "-map", "0:a:0",
                  "-frames:a", "301", "-f", "s16le", "-")
        check(len(pcm) > 0 and len(pcm) % 4 == 0, "Invalid decoded stereo samples")
        sound_span = (sound[0]["pts"] * Fraction(track["time_base"]),
                      (sound[-1]["pts"] + sound[-1]["duration"]) * Fraction(track["time_base"]))
        if output:
            gap = abs(Fraction(stream["duration"]) - Fraction(track["duration"]))
            print(path.name, "decoded stereo samples", len(pcm) // 4, "track length difference", float(gap))
            check(gap <= Fraction(1, fps), "Saved audio and video end more than one picture apart")
    else:
        check(not audio, "Unexpected audio on video-only clip")
    if start is None:
        start = int(packets[0]["pts"]) * Fraction(stream["time_base"])
    check(0 < len(packets) <= 300 and "K" in packets[0]["flags"], "Invalid packet count or first frame")
    frames = pixels(args.ffmpeg, path)
    size = 256 * 160 * 3
    check(len(frames) == len(packets) * size, "Incomplete decode")
    positions = []
    for index, packet in enumerate(packets):
        stamp = int(packet["pts"]) * Fraction(stream["time_base"])
        check(packet["pts"] == packet["dts"] and abs(stamp - start - Fraction(index, fps)) <= Fraction(1, 48000),
              f"Unexpected timestamp in {path.name} frame {index}")
        rgb = frames[index * size:(index + 1) * size]
        r, g, b = rgb[-900:-897]
        check(g > r + 18 and g > b + 8, "Unexpected source color")
        marker = [i % 256 for i, green in enumerate(rgb[1::3])
                  if green > 160 and rgb[3*i+2] > 160 and rgb[3*i] < 100]
        check(len(marker) > 20, "Missing cyan marker")
        positions.append(sum(marker) / len(marker))
    return (stream["width"], stream["height"]), positions, sound_span


def review(args):
    report = json.loads((args.root / "verification.json").read_bytes())
    check(re.fullmatch(r"session-[0-9a-f]{32}", report["source"]), "Invalid source name")
    source = args.live / report["source"]
    hashes = report["hashes"]
    manifest = verified(source / "segments.csv", hashes[0], 4096)
    segments = list(csv.reader(manifest.read_text().splitlines()))
    check(2 <= len(segments) <= 10 and len(segments) + 1 == len(hashes), "Wrong input count")
    output, = (args.root / "clips").glob("*.mp4")
    check(output.name == report["file"] and report["PublicationIdentityBound"], "Unexpected published file")
    fps = 60 if report.get("audio") else 30
    expected = []
    last_audio = None
    for i, (name, start, end) in enumerate(segments):
        check(name == f"chunk-{i:09d}.ts", "Invalid segment name")
        path = verified(source / name, hashes[i + 1], 16 << 20)
        dimensions, positions, span = decode(path, args, Fraction(start) if i else None, fps)
        if span:
            check(last_audio is None or last_audio == span[0], "Source AAC discontinuity across segments")
            last_audio = span[1]
        if i == 0:
            continue  # The first acquisition segment is excluded from replay.
        if i == 1:
            shape = dimensions
        check(dimensions == shape and len(positions) == round((Fraction(end) - Fraction(start)) * fps),
              "Wrong frame geometry or source duration")
        expected.extend(positions)
    actual_shape, actual, _ = decode(verified(output, report["sha256"], 64 << 20), args, Fraction(0), fps, True)
    check(actual_shape == shape and float(segments[1][1]) == report["Start"] and float(segments[-1][2]) == report["end"],
          "Retained interval bounds changed")
    if last_audio is not None:
        # Derive the last fully covered picture independently from ffprobe.
        first = round(Fraction(segments[1][1]) * fps)
        count = min(len(expected), int(last_audio * fps) - first)
        check(count >= fps and abs(report["savedEnd"] - (first + count) / fps) < 0.000001,
              "Unexpected retained A/V endpoint")
        expected = expected[:count]
    check(len(expected) == len(actual) == (report["Frames"] or report["CodedPictures"]), "Wrong number of retained frames")
    delta = max(abs(a - b) for a, b in zip(expected, actual))
    check(delta <= 1, f"Marker sequence changed by {delta:.3f} scaled pixels")
    print(output.name, shape, len(actual), "ordered frames at", fps, "FPS, max marker difference", round(delta, 3))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("live", type=Path)
    parser.add_argument("--ffmpeg", required=True, type=Path)
    parser.add_argument("--ffprobe", required=True, type=Path)
    review(parser.parse_args())
