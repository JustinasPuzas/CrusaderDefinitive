"""Compare managed cursor inputs and native footprint readback in the private map engine."""
import argparse
import csv
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

from probe import compile_engine, wide_environment
from Shared.game import GAME_NAME, find_game


def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def compact(tiles):
    return {"count": len(tiles),
            "bounds": [min(x for x, _ in tiles), min(y for _, y in tiles),
                       max(x for x, _ in tiles), max(y for _, y in tiles)] if tiles else None,
            "tiles": sorted(tiles, key=lambda point: (point[1], point[0]))}


def summarize(path):
    tables = {}
    with path.open(newline="") as source:
        for row in csv.DictReader(source, delimiter="\t"):
            case = tables.setdefault(row["case"], {})
            stage = case.setdefault(row["stage"], {})
            stage[int(row["dx"]), int(row["dy"])] = row
    results = {}
    for case, tables in tables.items():
        before, placed = tables["before"], tables["placed"]
        identity = next(iter(before.values()))
        masks = {}
        for method, table in tables.items():
            if not method.startswith("hover"):
                continue
            masks[method] = {
                flag: compact([pos for pos, row in table.items() if row[flag] != before[pos][flag]])
                for flag in ("construction", "alpha", "graphic", "structure")
            }
        results[case] = dict(
            mapper=int(identity["mapper"]), cursor=[int(identity["cursorX"]), int(identity["cursorY"])],
            placed=compact([pos for pos, row in placed.items()
                            if row["structure"] != before[pos]["structure"] and int(row["structure"]) > 0]),
            hover=masks,
        )
    return results


def measure(output, game):
    output.mkdir(parents=True, exist_ok=False)
    data = game.resolve() / (GAME_NAME + "_Data")
    result = {"native_sha256": sha(data / "Plugins/x86_64/CrusaderDE.dll"),
              "map_rotation": 0, "native_viewport_tiles": [32, 32], "navigation_zoom": 1, "widths": {}}
    for width in (800, 1600, 3200):
        evidence = output / str(width)
        evidence.mkdir()
        with tempfile.TemporaryDirectory(prefix="placement-probe-") as tmp:
            work = Path(tmp)
            exe = compile_engine(data, work, expanded=True, navigation=True, width=max(1600, width))
            details = {"helper_sha256": sha(exe), "exit_codes": {}}
            result["widths"][width] = details
            for stage in ("write", "placement"):
                try:
                    proc = subprocess.run([exe, data, work, f"match-{width}-{stage}"], cwd=work,
                                          env=wide_environment(), timeout=180, capture_output=True)
                    code, log = proc.returncode, proc.stdout + proc.stderr
                except subprocess.TimeoutExpired as error:
                    code, log = 124, (error.stdout or b"") + (error.stderr or b"") + b"\nFixture timed out.\n"
                (evidence / (stage + ".log")).write_bytes(log)
                details["exit_codes"][stage] = code
                print(f"{width} {stage}: {code}", flush=True)
                if log:
                    print(log.decode(errors="replace").strip(), flush=True)
                if code and stage == "write":
                    break
            reference = work / "six-keeps.map"
            if reference.exists():
                details["map_sha256"] = sha(reference)
            grid = work / "placement-tiles.tsv"
            if grid.exists():
                shutil.copyfile(grid, evidence / grid.name)
                details["cases"] = summarize(grid)
    (output / "placement-result.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--game", type=Path)
    args = parser.parse_args()
    measure(args.output.resolve(), args.game or find_game())
