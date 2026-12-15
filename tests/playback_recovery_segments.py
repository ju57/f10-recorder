"""Offline bridge from a verified numbered movie to the recovery segment reader."""
import argparse
import json
from pathlib import Path
import runpy
import shutil
import subprocess

base = runpy.run_path(str(Path(__file__).with_name("playback_recovery.py")))
require, sha = base["require"], base["sha"]


def check_audio_clock(pts):
    # As in ReplayExactExport, the demuxer can place the initial packet
    # group across zero one 33-bit epoch ahead. Require a single prefix
    # and exact 90 kHz samples even after unwrapping that group.
    expected = list(range(-1920, 1440000, 1920))
    wrap = 1 << 33
    prefix = 0
    while prefix < len(pts) and abs(pts[prefix]-wrap) < 90000:
        prefix += 1
    require([p-wrap for p in pts[:prefix]] + pts[prefix:] == expected, "AAC clock gap")
    return 1024


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=["plan", "prepare", "verify"])
    parser.add_argument("paths", type=Path, nargs="*")
    args = parser.parse_args()
    if args.mode == "plan":
        print("prepare MOVIE_DIR RECOVERY_JSON FRESH_SEGMENTS or verify MOVIE_DIR RECOVERY_JSON CHECK_DIR. "
              "Previously verified 16 s simulated fixture only. Software H.264 and copied AAC. "
              "Allow 25 MB. No capture, device, playback, worker or Save.")
        return
    require(len(args.paths) == 3, "Three paths required")
    root, report, work = [p.resolve() for p in args.paths]
    require(all(p.is_relative_to(base["ARTIFACTS"]) for p in (root, report, work.parent)), "Use artifacts")
    movie = root / "numbered.mp4"
    source = json.loads((root / "verification.json").read_bytes())
    data = json.loads(report.read_bytes())
    require(source["simulated"] is True and data["simulated"] is True and data["liveAdmission"] is False
            and source["frames"] == 960 and data["duration"] == 16000 and source["movie"] == sha(movie)
            and source["report"] == sha(report) and movie.stat().st_size < 10000000, "Wrong fixture")
    tools = {name: Path(shutil.which(name)).resolve() for name in ("ffmpeg", "ffprobe")}
    require(all(sha(path) == source["tools"][name] for name, path in tools.items()), "Tools changed")
    if args.mode == "prepare":
        work.mkdir()
    require(shutil.disk_usage(work).free >= 72525000000, "Space reserve")

    def run(name, *argv):
        result = subprocess.run([tools[name], "-v", "error", *map(str, argv)], cwd=work,
                                stdin=subprocess.DEVNULL, capture_output=True, timeout=15,
                                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        require(not result.returncode and not result.stderr, result.stderr[:1024])
        return result.stdout

    if args.mode == "prepare":
        csv = run("ffmpeg", "-n", "-xerror", "-i", movie, "-map", "0:v", "-map", "0:a", "-c:v",
                  "libx264", "-threads", 2, "-preset", "veryfast", "-g", 60, "-bf", 0, "-sc_threshold", 0,
                  "-flags", "+cgop", "-c:a", "copy", "-f", "segment", "-segment_time", 1,
                  "-reset_timestamps", 0, "-avoid_negative_ts", "disabled", "-segment_format", "mpegts",
                  "-segment_format_options", "mpegts_copyts=1:avoid_negative_ts=disabled",
                  "-segment_list", "pipe:1", "-segment_list_type", "csv", "-segment_list_size", 0,
                  "chunk-%09d.ts")
        (work / "closed.csv").write_bytes(csv)
        require(len(csv.splitlines()) == 16 and sum(p.stat().st_size for p in work.iterdir()) < 10000000,
                "Unexpected segment count or size")
        (work / "schedule.json").write_text(json.dumps(dict(report=sha(report), lossMs=data["lossMs"],
                                                        resumeMs=data["resumeMs"])), encoding="utf-8")
        print("Prepared sixteen numbered segments.")
        return

    inventory = json.loads((work / "integration.json").read_bytes())
    parts = inventory["closed"]
    require(inventory["simulated"] is True and inventory["liveAdmission"] is False and len(parts) == 16,
            "Incomplete synthetic inventory")
    transitions = [(r["phase"], r["time"]) for r in inventory["changes"]]
    require(inventory["report"] == sha(report) and transitions == [("Disconnect", 3000), ("Hold", data["lossMs"]),
            ("Reconnect", data["lossMs"]+2000), ("Restored", data["resumeMs"])], "Mismatched observation timeline")
    pixels, video_pts, audio_pts = bytearray(), [], []
    for i, part in enumerate(parts):
        path = work / "session" / f"chunk-{i:09d}.ts"
        require(part["File"] == path.name and part["Start"] == i and part["End"] == i+1
                and path.resolve().parent == work / "session"
                and path.stat().st_size == part["Bytes"] < 1000000 and sha(path) == part["Sha256"], "Changed chunk")
        packets = json.loads(run("ffprobe", "-show_entries", "stream=codec_name,time_base,channels,sample_rate"
                                 ":packet=pts,stream_index,flags", "-of", "json", path))
        v, a = packets["streams"]
        require(v["codec_name"] == "h264" and a["codec_name"] == "aac" and int(a["sample_rate"]) == 48000
                and a["channels"] == 2 and a["time_base"] == v["time_base"] == "1/90000", "Stream mismatch")
        frames = [p for p in packets["packets"] if p["stream_index"] == 0]
        require(len(frames) == 60 and "K" in frames[0]["flags"], "Independent segment head")
        video_pts.extend(p["pts"] for p in frames)
        audio_pts.extend(p["pts"] for p in packets["packets"] if p["stream_index"] == 1)
        # Each file must decode cold. Check sample content on the continuous
        # transport below so AAC overlap is preserved across segment boundaries.
        pixels.extend(run("ffmpeg", "-xerror", "-threads", 1, "-i", path, "-map", "0:v", "-fps_mode",
                          "passthrough", "-pix_fmt", "gray", "-threads", 1, "-f", "rawvideo", "-"))
        require(run("ffmpeg", "-xerror", "-i", path, "-map", "0:a", "-f", "f32le", "-"), "No decoded audio")
    base["check_pictures"](pixels, video_pts, 90000, 960)
    priming = check_audio_clock(audio_pts)
    print("AAC first PTS", audio_pts[0], "packets", len(audio_pts), "priming samples", priming)
    for bad in (audio_pts[1:], [-1919, *audio_pts[1:]], [*audio_pts[:40], audio_pts[40]+1, *audio_pts[41:]]):
        try:
            check_audio_clock(bad)
        except ValueError:
            continue
        raise ValueError("Accepted altered audio clock")
    # TS carries the original negative-time AAC priming packet without MP4 edit lists.
    transport = "concat:" + "|".join(f"session/chunk-{i:09d}.ts" for i in range(16))
    pcm = run("ffmpeg", "-xerror", "-i", transport, "-map", "0:a", "-f", "f32le", "-")
    require(len(pcm) == (768000 + priming)*8, "Unexpected decoded packet count")
    base["check_sound"](pcm[priming*8:], data["lossMs"]*48, data["resumeMs"]*48, 768000)
    print("Decoded 16 closed segments, 960 numbered pictures, continuous AAC timestamps, stereo cues and silence.")


if __name__ == "__main__":
    main()
