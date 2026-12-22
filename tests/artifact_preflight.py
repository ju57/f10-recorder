"""Read-only development storage estimate. Never reserves space or starts a trial."""
import argparse
import json
from pathlib import Path
import shutil
import sys

from artifact_inventory import inventory, redirected


def positive(value):
    if type(value) is not int or value <= 0:
        raise ValueError("Expected a positive integer byte count or multiplier")
    return value


def demand(item):
    if not isinstance(item, dict):
        raise ValueError("Expected an output estimate")
    fields = set(item) - {"copies"}
    if fields == {"bytes"}:
        size = item["bytes"]
    elif fields == {"directory"} and isinstance(item["directory"], str) and item["directory"].strip():
        if ".." in Path(item["directory"]).parts:
            raise ValueError("Expected a source directory without traversal")
        measured = inventory([item["directory"]])
        if measured["skippedLinks"] or any(v["repeatedPaths"] for v in measured["volumes"].values()):
            raise ValueError("Use explicit bytes for linked trees")
        size = measured["uniqueBytes"]
    else:
        raise ValueError("Supply bytes or a comparable directory for each output")
    return positive(size) * positive(item.get("copies", 1))


def capacity(parent):
    if not isinstance(parent, str) or not parent.strip() or ".." in Path(parent).parts:
        raise ValueError("Expected an existing destination directory without traversal")
    path = Path(parent).absolute()
    if not path.is_dir() or any(redirected(p.lstat()) for p in (path, *path.parents)):
        raise ValueError(f"Expected an unlinked destination directory: {path}")
    device = path.stat().st_dev
    if not device:
        raise ValueError("Unknown destination volume")
    return str(device), shutil.disk_usage(path).free


def estimate(plan, probe=capacity, *, outstanding=None):
    if not isinstance(plan, list) or not plan:
        raise ValueError("Expected a nonempty array of destinations")
    volumes = {}
    rows = []
    for entry in plan:
        if not isinstance(entry, dict) or set(entry) != {"parent", "budget", "reserve", "shutdown", "outputs"}:
            raise ValueError("Each destination needs parent, budget, reserve, shutdown and outputs")
        outputs = entry["outputs"]
        if not isinstance(outputs, dict) or not outputs:
            raise ValueError("Missing output estimates")
        device, free = probe(entry["parent"])
        totals = volumes.setdefault(device, dict(free=free, reserve=0, committed=0))
        totals["free"] = min(totals["free"], free)
        totals["reserve"] = max(totals["reserve"], positive(entry["reserve"]))
        sizes = {name: demand(item) for name, item in outputs.items()}
        required = sum(sizes.values()) + positive(entry["shutdown"])
        budget = positive(entry["budget"])
        totals["committed"] += budget
        rows.append(dict(parent=entry["parent"], volume=device, outputs=sizes,
                         required=required, budget=budget, margin=budget-required))
    for device, totals in volumes.items():
        headroom = totals["free"] - totals["committed"]
        floor = totals["reserve"]
        if outstanding and device in outstanding:
            prior = outstanding[device]
            headroom -= positive(prior["committed"])
            floor = max(floor, positive(prior["reserve"]))
            totals["outstanding"] = prior
        totals["headroom"] = headroom - floor
    fits = all(row["margin"] >= 0 for row in rows) and all(v["headroom"] >= 0 for v in volumes.values())
    return dict(estimateFits=fits, destinations=rows, volumes=volumes)


def unique_fields(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("Duplicate plan field")
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plan", type=Path)
    args = parser.parse_args()
    try:
        report = estimate(json.loads(args.plan.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_fields))
    except (OSError, ValueError, OverflowError) as error:
        print(error, file=sys.stderr)
        return 2
    print(json.dumps(report, indent=2))
    return 0 if report["estimateFits"] else 1


if __name__ == "__main__":
    sys.exit(main())
