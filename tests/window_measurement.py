"""Offline, private selected-window diagnostics. Decode every stream without playback."""
import argparse
from array import array
from bisect import bisect_left
import csv
from fractions import Fraction
from hashlib import sha256
from itertools import groupby
import json
from math import cos, sin, sqrt, pi
from operator import mul
from pathlib import Path
import subprocess


def require(condition, message):
    if not condition:
        raise ValueError(message)


def run(*command):
    return subprocess.run(command, check=True, stdout=subprocess.PIPE, timeout=120).stdout


def load(path):
    return json.loads(path.read_bytes())


def check_picture_clock(first, pts, index, mp4):
    # Match window_retained.py. Allow one 48 kHz mux tick over the
    # entire MP4, never one per picture. TS has an exact 90 kHz clock.
    error = abs(pts - first - Fraction(index, 60))
    require(error <= (Fraction(1, 48000) if mp4 else 0), "Video gap or overlap")


def check_freshness(pictures, paints, epoch, frequency, uncertainty):
    """Measure stale output only after a newer fixture paint definitely finished."""
    require(frequency > 0 and uncertainty >= 0 and pictures and paints, "Missing publication clock")
    last_id = max(paints)
    worst = 0
    for pts, identity in pictures:
        require(identity in paints, "Picture did not have a source publication")
        if identity == last_id:
            continue
        newer = paints.get(identity + 1)
        require(newer and paints[identity][1] <= newer[0] <= newer[1], "Missing or reversed paint bracket")
        # Use the later edge of the next publication and allow the uncertain
        # clock bridge plus an entire output tick before counting lost time.
        age = pts - Fraction(newer[1] - epoch + uncertainty, frequency) - Fraction(1, 60)
        worst = max(worst, age)
    require(worst < 2, "Fixture advanced while the selected recording stayed stale for two seconds")
    return round(float(worst * 1000), 3)


def check_audio_tail(video, audio, first, end, frames):
    # Track durations reflect MP4 edits. The decoder may return up to one
    # additional padded AAC frame. Neither can hide a missing audio tail.
    def span(track):
        scale = Fraction(track["time_base"])
        start = track["start_pts"] * scale
        return start, start + track["duration_ts"] * scale
    v0, v1 = span(video)
    a0, a1 = span(audio)
    tick = Fraction(1, 48000)
    require(abs(v0) <= tick and abs(v1 - Fraction(frames, 60)) <= tick, "Video duration changed")
    require(abs(a0 - v0) <= tick and abs(a1 - v1) <= Fraction(1, 60), "Saved audio duration changed")
    require(abs(first - a0) <= tick and -tick <= end - a1 <= 1024*tick, "Decoded AAC coverage changed")


def decode(paths, args):
    pictures, samples, first, end = [], array("f"), None, None
    # Each TS resets its transport counters. Decode independently, then
    # check continuity of the original media timestamps across boundaries.
    for path in paths:
        data = json.loads(run(args.ffprobe, "-v", "error", "-show_frames", "-show_entries",
            "stream=codec_name,time_base,width,height,sample_rate,channels,start_pts,duration_ts:frame=media_type,pts,pkt_dts,nb_samples",
            "-of", "json", path))
        video, audio = data["streams"]
        require((video["codec_name"], video["width"], video["height"]) == ("h264", 1920, 1080)
                and (audio["codec_name"], audio["channels"], int(audio["sample_rate"])) == ("aac", 2, 48000),
                "Media format changed")
        base = [args.ffmpeg, "-nostdin", "-v", "error", "-xerror", "-i", path]
        rgb = run(*base, "-map", "0:v:0", "-vf", "crop=1856:1024:0:0,scale=29:16:flags=area",
                  "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo", "-")
        pcm = array("f", run(*base, "-map", "0:a:0", "-f", "f32le", "-"))
        count = offset = 0
        for frame in data["frames"]:
            require(frame["pts"] == frame["pkt_dts"], "Missing or reordered frame clock")
            if frame["media_type"] == "audio":
                pts = frame["pts"] * Fraction(audio["time_base"])
                if first is None:
                    first = pts
                require(end is None or abs(pts - end) <= Fraction(1, 48000), "Audio gap or overlap")
                count += frame["nb_samples"]
                end = pts + Fraction(frame["nb_samples"], 48000)
                continue
            pts = frame["pts"] * Fraction(video["time_base"])
            if pictures:
                check_picture_clock(pictures[0][0], pts, len(pictures), path.suffix == ".mp4")
            image = rgb[offset:offset+29*16*3]
            offset += 29*16*3
            red, green, blue = image[-3:]
            require(green > red + 18 and green > blue + 8, "Unexpected background")
            number = 0
            for b in range(16):
                a, c = (image[(row*29+1+b)*3+1] for row in (1, 2))
                require(abs(a-c) > 160, "Unreadable complementary visual code")
                number |= int(a > c) << b
            require(number > 0 and (not pictures or number >= pictures[-1][1]), "Reversed picture identity")
            pictures.append((pts, number))
        require(len(pcm) == count*2 and len(rgb) == offset, "Decoded sample or frame count differs")
        samples.extend(pcm)
    require(pictures and samples, "Missing media")
    if path.suffix == ".mp4":
        check_audio_tail(video, audio, first, end, len(pictures))
    mono = [(a+b)*.5 for a,b in zip(samples[::12], samples[1::12])]
    return pictures, float(first), mono


def marker(signal, expected, identity):
    # Independent template at 8 kHz, then decode every Manchester bit.
    template = [sin(2*pi*(600*t+4300*t*t)) for t in (i/8000 for i in range(1200))]
    energy = sum(map(mul, template, template))
    center = round(expected*8000)
    require(center >= 1600 and center + 15000 < len(signal), "Incomplete marker context")
    def score(i):
        portion = signal[i:i+1200]
        return sum(map(mul, template, portion))/sqrt(max(1e-18, energy*sum(map(mul, portion, portion))))
    quality, at = max((score(i), i) for i in range(center-800, center+801))
    require(quality >= .8, f"Marker {identity} absent or weak, correlation {quality:.3f}")
    def symbol(i):
        def power(f):
            phase = 2*pi*f/8000
            return sum(sum(signal[i+n]*fn(n*phase) for n in range(32,368))**2 for fn in (cos,sin))
        low, high = power(900), power(1500)
        require(max(low, high) > 4*min(low, high), "Ambiguous coded audio")
        return int(high > low)
    value = 0
    for b in range(16):
        n = at + 1200 + b*800
        bit = symbol(n)
        require(bit != symbol(n+400), "Invalid Manchester pair")
        value |= bit << b
    require(value == identity, f"Expected audio ID {identity}, found {value}")
    return at/8000, quality


def allocation(folder, close, freq):
    records = [json.loads(row) for row in (folder/"allocation.jsonl").read_text().splitlines()]
    good = [r for r in records if "missed" not in r]
    before = [r for r in good if r["at"] <= close["lost"]][-1]
    after = [r for r in good if r["start"] >= close["absent"]][0]
    active = [r for r in good if r["at"] <= after["at"]]
    require(len({(r["Volume"],r["unit"]) for r in good}) == 1, "Changed storage identity")
    peak = max(sum(p["growth"] for p in active if r["at"]-2*freq <= p["at"] <= r["at"])
               for r in active if r["stage"] != "prepare")
    return dict(observations=len(good), misses=len(records)-len(good),
        max_gap_ms=round(max(b["at"]-a["at"] for a,b in zip(good, good[1:]))*1000/freq, 3),
        allocation_unit=after["unit"], media_at_close=after["inputs"],
        max_positive_growth_2s=peak, stop_growth=after["total"]-before["total"],
        max_outputs=max(r["outputs"] for r in good), max_combined=max(r["combined"] for r in good))


def check_playback(source, close):
    if ("playbackContinuityRequired" not in source and "playbackBeforeStop" not in close
            and "playbackAfterStop" not in close):
        return "unobserved"
    require(source.get("playbackContinuityRequired") is True
            and close.get("playbackBeforeStop") is True and close.get("playbackAfterStop") is True,
            "Interrupted or incomplete playback evidence")
    return "continuous"


def analyze(folder, args, paints):
    source, close = (load(folder/(key+".json")) for key in ("source","closure"))
    freq, epoch = source["QpcFrequency"], source["QpcEpoch"]
    def relative(qpc):
        return (qpc-epoch)/freq
    require(close["CaptureProducerAbsent"], "Unconfirmed producer stop")
    playback = check_playback(source, close)
    stats = allocation(folder, close, freq)
    print(folder.name, stats, flush=True)
    capture = Path(source["DirectoryPath"])
    require(capture.parent in (folder/"buffer", args.root/"buffer"), "Unexpected buffer")
    rows = list(csv.reader((capture/"segments.csv").read_text().splitlines()))
    minute = source.get("mode") == "minute"
    require((63 <= len(rows) <= 68 if minute else 2 <= len(rows) <= 11)
            and all(row[0] == f"chunk-{i:09d}.ts" for i,row in enumerate(rows)),
            "Unexpected manifest")
    paths = [capture/r[0] for r in rows]
    if args.replay_root:
        saved = load(args.replay_root/"verification.json")
        require(saved["source"] == capture.name and saved["PublicationIdentityBound"] and
                [sha256(p.read_bytes()).hexdigest() for p in [capture/"segments.csv", *paths]]
                == [digest.lower() for digest in saved["hashes"]], "Reproduction source changed")
        clip = (args.replay_root/"clips"/saved["file"]).resolve(strict=True)
        require(clip.parent == args.replay_root/"clips" and clip.suffix == ".mp4"
                and sha256(clip.read_bytes()).hexdigest() == saved["sha256"].lower(), "Reproduction clip changed")
        finish = saved["savedEnd"]
    else:
        saved = load(folder/"saved.json")
        require(close["absent"] <= saved["RequestedQpc"] and saved["Validation"]["PublicationIdentityBound"],
                "Unconfirmed post-loss publication")
        clip = Path(saved["File"]).resolve(strict=True)
        require(clip.parent in (folder/"clips", args.root/"clips") and clip.suffix == ".mp4", "Unexpected clip")
        finish = saved["End"]
    original, audio_start, audio = decode(paths, args)
    output, out_audio_start, out_audio = decode([clip], args)
    begin = saved["Start"]
    expected = [(pts,n) for pts,n in original if begin - .000001 <= float(pts) < finish - .000001]
    if minute:
        require(abs(finish-begin-60) < 1e-9 and len(output) == 3600, "Incomplete one-minute replay")
    require([n for _,n in expected] == [n for _,n in output], "Picture lineage or count mismatch")
    require(all(abs(float(p)-begin-float(q)) < .000025 for (p,_),(q,_) in zip(expected,output)),
            "Changed output timestamp")
    stale_ms = check_freshness(original, paints, epoch, freq, source["BridgeUncertaintyTicks"])
    render = list(csv.reader((folder/"source-render-clock.csv").read_text().splitlines()))[1:]
    clock = [(int(r[1])/int(r[2]), relative(int(r[3])*freq/1e7)) for r in render if int(r[1])]
    require(all(int(r[6]) == 0 and int(r[4]) - 1 <= int(r[3])*freq/1e7 <= int(r[5])+1
                for r in render if int(r[1])), "Unverified audio clock")
    require(all(0 <= b-a and 0 < d-c <= .025 and abs(b-a-d+c) <= .002
                for (a,c),(b,d) in zip(clock,clock[1:])), "Render clock gap or reset")
    markers = []
    identities = [3,4,15,16,28,29] if minute else range(1, int(clock[-1][0]/2)+1)
    for identity in identities:
        t = 2*identity
        j = bisect_left([n for n,_ in clock], t)
        (a,c),(b,d) = clock[j-1:j+1]
        event = c+(t-a)*(d-c)/(b-a)
        if event-begin < .25 or finish-event < 1.9:
            continue
        at, quality = marker(audio, event-audio_start, identity)
        out_at, out_quality = marker(out_audio, event-begin-out_audio_start, identity)
        audio_error = audio_start+at-event
        out_error = begin+out_audio_start+out_at-event
        # Compare the first occurrence of the closest distinct source picture
        # with its own publication bracket, never a repeated CFR copy.
        seen = {}
        for (pts,n),(q,_) in zip(expected,output):
            seen.setdefault(n,(float(pts),float(q)+begin))
        key = min(seen,key=lambda n:abs(relative(sum(paints[n])/2)-event))
        lo, hi = map(relative,paints[key])
        require(lo <= hi and abs((lo+hi)/2-event) <= .1, "No nearby visual event")
        src, dst = seen[key]
        error = audio_error - (src-(lo+hi)/2)
        out = out_error - (dst-(lo+hi)/2)
        uncertainty = (hi-lo)/2 + (d-c)/2 + 1/60 + .000125 + source["BridgeUncertaintyTicks"]/freq
        markers.append(dict(id=identity, picture=key, correlation=round(min(quality,out_quality),4),
            source_ms=round(1000*error,3), saved_ms=round(1000*out,3),
            bound_ms=round(1000*(max(abs(error),abs(out))+uncertainty),3),
            export_change_ms=round(1000*(out_error-audio_error),3)))
    require(len(markers) >= (6 if minute else 2), "Insufficient complete coded events")
    repeated = max(len(list(g)) for _,g in groupby(n for _,n in output))
    return dict(session=folder.name, phase=close["phase"], offline_reexport=bool(args.replay_root),
        exit_code=close["CaptureExitCode"], playback=playback,
        loss_observed_ms=round((close["lost"]-close["requested"])*1000/freq,3),
        drain_ms=round((close["absent"]-close["lost"])*1000/freq,3), saved_seconds=finish-begin,
        frames=len(output), max_repeat=repeated, max_stale_ms=stale_ms, markers=markers, storage=stats,
        max_mux_ticks=float(max(abs(p-output[0][0]-Fraction(i,60))*48000 for i,(p,_) in enumerate(output))),
        clip_sha256=sha256(clip.read_bytes()).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--replay-root", type=Path, help="Hash-bound offline export of one failed session")
    parser.add_argument("--ffmpeg", default="ffmpeg.exe")
    parser.add_argument("--ffprobe", default="ffprobe.exe")
    options = parser.parse_args()
    options.root = options.root.resolve(strict=True)
    if options.replay_root:
        options.replay_root = options.replay_root.resolve(strict=True)
    visual = {int(n):(int(a),int(b)) for n,a,b in csv.reader((options.root/"paint.csv").read_text().splitlines())}
    folders = sorted(options.root.glob("*-evidence"))
    require(1 <= len(folders) <= 2, "Expected controlled sessions")
    if options.replay_root:
        session = load(options.replay_root/"verification.json")["source"]
        folders = [f for f in folders if (f/"source.json").is_file()
                   and Path(load(f/"source.json")["DirectoryPath"]).name == session]
        require(len(folders) == 1, "Expected exactly one matching source for offline re-export")
    for folder in folders:
        result = analyze(folder,options,visual)
        print(json.dumps(result),flush=True)
        require(all(m["bound_ms"] < 50 for m in result["markers"]), "A/V bound reached 50 ms")
