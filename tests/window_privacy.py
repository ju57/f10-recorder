"""Check owned window colors and motion in the full privacy test or the separate minimize diagnostic."""
import argparse
import csv
import json
from pathlib import Path
import subprocess
from uuid import UUID


def run(*args):
    return subprocess.run(args, stdout=subprocess.PIPE, timeout=15, check=True).stdout


def pixels(ffmpeg, path):
    return run(ffmpeg, "-v", "error", "-xerror", "-nostdin", "-i", path, "-map", "0:v:0",
               "-frames:v", "301", "-vf", "scale=256:160:flags=area", "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo", "-")


def check(ok, reason):
    if not ok:
        raise ValueError(reason)


def review(root, ffmpeg, ffprobe):
    report = json.loads((root / "verification.json").read_bytes())
    check(report["Completed"], "Controller did not finish")
    frame_size = 256 * 160 * 3
    check(report["live"] or report.get("screenshots"), "No media requested")
    images = sorted((root / "pictures").glob("*.png"))
    check(len(images) == 2, "Expected only two authorized screenshots")
    for image, expected in zip(images, [(32, 72, 52), (128, 0, 0)]):
        frame = pixels(ffmpeg, image)
        check(len(frame) == frame_size and tuple(frame[-900:-897]) == expected, "Wrong screenshot source")
        print(image.name, "verified", expected)
    sessions = sorted(root.glob("session-*"))
    if not report["live"]:
        check(not sessions, "Unexpected recording during screenshots")
        return
    check(len(sessions) == 2, "Expected two private window sessions")
    decode_sessions(sessions, ffmpeg, ffprobe)


def check_minimize_plan(plan):
    build = plan.get("build")
    check(isinstance(build, str) and UUID(build).int != 0, "Missing controller build identity")
    scope = plan["verification"]
    timing = dict(controllerSeconds=30, segmentWaitSeconds=8, captureHeartbeatSeconds=3, shutdownGraceSeconds=5,
                  captures=1, closedSaves=0)
    check(scope["level"] == "functional" and scope["mode"] == "minimize"
          and all(type(scope.get(key)) is int and scope[key] == value for key, value in timing.items())
          and scope["productionAdmission"] is False and scope["issuesCalibration"] is False,
          "Expected a private minimize diagnostic")
    footprint = plan["footprint"]
    limits = dict(OutputBudget=512 << 20, ScratchBudget=64 << 20, MinimumFree=100 << 30,
                  OutputShutdown=128 << 20, ScratchShutdown=32 << 20)
    check(all(type(footprint.get(key)) is int and footprint[key] == value for key, value in limits.items()),
          "Unexpected minimize storage limits")
    check(all(isinstance(footprint.get(key), str) and footprint[key].strip()
              for key in ("OutputRetention", "ScratchRetention")), "Missing retention policy")


def review_minimize(root, ffmpeg, ffprobe, scratch=None):
    plan = json.loads((root / "functional-test.json").read_bytes())
    check_minimize_plan(plan)
    # The controller writes verification.json before the final disk check.
    # Only open paths selected by the reviewer, never locations from a report.
    scratch = scratch or Path(str(root) + ".scratch")
    footprint = plan["footprint"]
    check(Path(footprint["Output"]) == root.resolve() and Path(footprint["Scratch"]) == scratch.resolve(),
          "Unexpected output or scratch location")
    inventory = json.loads((scratch / "retention-inventory.json").read_bytes())
    check(inventory["completed"] is True and inventory["build"] == plan["build"]
          and inventory["profile"] == footprint, "Missing matching successful storage closure")
    report = json.loads((root / "verification.json").read_bytes())
    check(report["Completed"] is True and report["live"] is True and report["screenshots"] is False
          and report["systemAudio"] is False, "Incomplete or unexpected minimize trial")
    sessions = list(root.glob("session-*"))
    check(len(sessions) == 1 and not any(root.rglob("*.png")) and not any(root.rglob("*.mp4")),
          "Expected one video session without screenshots or saved clips")
    output = root.resolve()
    session = output / sessions[0].name
    files = inventory.get("files")
    check(isinstance(files, list) and files, "Missing retention inventory entries")
    recorded = {}
    for row in files:
        check(type(row.get("bytes")) is int and row["bytes"] >= 0 and row.get("retention") == "protected"
              and isinstance(row.get("reason"), str) and row["reason"].strip(), "Incomplete retention entry")
        path = Path(row["path"])
        if path.is_relative_to(output):
            check(path not in recorded, "Duplicate output entry")
            recorded[path] = row["bytes"]
        else:
            check(path.is_relative_to(scratch.resolve()) and path.suffix.lower() not in {".ts", ".png", ".mp4"},
                  "Unexpected inventory location or scratch media")
    check(session.resolve() == session and (session / "segments.csv").is_file(), "Missing local manifest")
    local = {}
    for path in output.rglob("*"):
        check(path.resolve() == path, "Linked trial output")
        if path.is_file():
            if path.name == "segments.csv" or path.suffix.lower() == ".ts":
                check(path.parent == session, "Media outside the single session")
            local[path] = path.stat().st_size
    check(recorded == local and inventory.get("outputBytes") == sum(local.values())
          and sum(local.values()) < footprint["OutputBudget"] - footprint["OutputShutdown"]
          and inventory.get("error", "missing") is None, "Trial outputs differ from the closed inventory")
    decode_sessions(sessions, ffmpeg, ffprobe)


def decode_sessions(sessions, ffmpeg, ffprobe):
    frame_size = 256 * 160 * 3
    for session in sessions:
        previous = None
        positions = []
        segments = list(csv.reader((session / "segments.csv").read_text().splitlines()))
        check(2 <= len(segments) <= 10, "Unexpected closed segment count")
        for index, (name, start, end) in enumerate(segments):
            check(name == f"chunk-{index:09d}.ts", "Unexpected segment path")
            path = session / name
            info = json.loads(run(ffprobe, "-v", "error", "-show_entries",
                                  "stream=codec_type,width,height:packet=pts,dts,flags", "-of", "json", path))
            stream, = info["streams"]
            check(stream["codec_type"] == "video", "Expected video only")
            packets = info["packets"]
            check(0 < len(packets) <= 300, "Unexpected frame count")
            check("K" in packets[0]["flags"], "Segment lacks an initial key frame")
            frames = pixels(ffmpeg, path)
            check(len(frames) == len(packets) * frame_size, "Decode count mismatch")
            for n, packet in enumerate(packets):
                stamp = int(packet["pts"])
                check(stamp == int(packet["dts"]) and (previous is None or stamp - previous == 3000),
                      "Timestamp discontinuity in 30 fps session")
                previous = stamp
                frame = frames[n*frame_size:(n+1)*frame_size]
                r, g, b = frame[-900:-897]
                check(g > r + 18 and g > b + 8, f"Unexpected background in {name} frame {n}: {r,g,b}")
                columns = [i % 256 for i, green in enumerate(frame[1::3])
                           if green > 160 and frame[3*i+2] > 160 and frame[3*i] < 100]
                check(len(columns) > 20, f"Missing cyan marker in {name} frame {n}")
                positions.append(round(sum(columns) / len(columns)))
            print(session.name, name, stream, len(packets), "decoded frames", packets[0]["pts"], previous)
        print("Motion:", len(set(positions)), "distinct marker positions in", len(positions), "pictures")
        check(len(set(positions)) >= 15, "No sustained marker motion")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("root", type=Path)
    parser.add_argument("--minimize-only", action="store_true", help="Review only the single minimize diagnostic")
    parser.add_argument("--scratch", type=Path, help="Override the minimize diagnostic's sibling scratch path")
    parser.add_argument("--ffmpeg", required=True, type=Path)
    parser.add_argument("--ffprobe", required=True, type=Path)
    args = parser.parse_args()
    if args.minimize_only:
        review_minimize(args.root, args.ffmpeg, args.ffprobe, args.scratch)
    elif args.scratch:
        parser.error("--scratch requires --minimize-only")
    else:
        review(args.root, args.ffmpeg, args.ffprobe)
