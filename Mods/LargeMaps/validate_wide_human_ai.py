"""Prepare 1600 plans and run their sequential private-engine fixtures."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

from probe import compile_engine, wide_environment
from Shared.game import GAME_NAME, NATIVE_SHA256, find_game
from Mods.LargeMaps.terrain_detail import ROCKS, SHRUBS
from Mods.LargeMaps.validate_human_ai import digest, write_new
from Mods.LargeMaps.wide_human_ai import CANDIDATES, plan


def rows(folder, name, values):
    write_new(folder / name, "".join(" ".join(map(str, row)) + "\n" for row in values).encode("ascii"))


def prepare(output):
    for candidate in CANDIDATES:
        for detailed in (False, True):
            folder = output / candidate.slug / ("detail" if detailed else "base")
            folder.mkdir(parents=True, exist_ok=True)
            terrain, heights, samples, meta = plan(candidate, detailed)
            rows(folder, "keeps.txt", meta["keeps"])
            rows(folder, "terrain.txt", terrain)
            if heights:
                rows(folder, "summit.txt", heights)
            # Read all rock/shrub/tree samples as well as the authored hill crests.
            rows(folder, "detail-witnesses.txt", samples + [s for s in terrain if s[0] in (
                *ROCKS, *SHRUBS, 40, 41, 42, 43)])
            waypoints = []
            for i, (_, y, _) in enumerate(candidate.lanes):
                crosses = ((733, y), (877, y))
                waypoints.extend(crosses if i % 2 == 0 else crosses[::-1])
            rows(folder, "approaches.txt", waypoints)
            for name, value in (("seed", candidate.seed), ("landscape", candidate.title),
                                ("review-seats", candidate.humans)):
                write_new(folder / (name + ".txt"), (str(value) + "\n").encode("ascii"))
            write_new(folder / "plan.json", (json.dumps(meta, indent=2) + "\n").encode("utf-8"))


def run(exe, data, work, phase, dest):
    try:
        result = subprocess.run([exe, data, work, "match-1600-review-" + phase],
                                env=wide_environment(), cwd=work, timeout=240,
                                capture_output=True, text=True, creationflags=subprocess.CREATE_NO_WINDOW)
        code, log = result.returncode, result.stdout + result.stderr
    except subprocess.TimeoutExpired:
        code, log = 124, "Native phase reached its 240-second timeout.\n"
    write_new(dest / (phase + ".log"), log.encode("utf-8"))
    print(f"{dest.parent.name}/{dest.name}: {phase} exit {code}", flush=True)
    if log:
        print(log.strip(), flush=True)
    return code


def native(output, game):
    prepare(output)
    data = game.resolve() / (GAME_NAME + "_Data")
    with tempfile.TemporaryDirectory(prefix="wide-maps-review-") as temp:
        root = Path(temp)
        exe = compile_engine(data, root, expanded=True, navigation=True, window=True)
        for candidate in CANDIDATES:
            for variant in ("base", "detail"):
                source = output / candidate.slug / variant
                map_target = source / (candidate.title + ".map")
                if map_target.exists():
                    raise FileExistsError("Use a new output folder for a new native run.")
                work = root / (candidate.slug + "-" + variant)
                work.mkdir()
                for path in source.glob("*.txt"):
                    shutil.copyfile(path, work / path.name)
                shutil.copyfile(root / "wide-runtime.bin", work / "wide-runtime.bin")
                status = {}
                stages = ["write", "terrain"] if variant == "base" else [
                    "write", "terrain", "seats", "reload", "routes"]
                for stage in stages:
                    if stage == "reload" and status["seats"] != 0:
                        continue
                    status[stage] = run(exe, data, work, stage, source)
                    if status[stage] and stage in ("write", "terrain"):
                        break
                if status.get("terrain") == 0:
                    for name in ("terrain.bin", "links.bin", "surface.bin", "height.bin", "detail-readback.tsv"):
                        write_new(source / name, (work / name).read_bytes())
                    write_new(map_target, (work / "six-keeps.map").read_bytes())
                if status.get("reload") == 0:
                    write_new(source / "seat-check.sav", (work / "seat-check.sav").read_bytes())
                report = {"phase_codes": status, "game_sha256": NATIVE_SHA256,
                          "runtime_sha256": digest(root / "wide-runtime.bin"), "helper_sha256": digest(exe)}
                if map_target.exists():
                    report["map_sha256"] = digest(map_target)
                    report["terrain_sha256"] = digest(source / "terrain.bin")
                write_new(source / "native.json", (json.dumps(report, indent=2) + "\n").encode("utf-8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--native", action="store_true", help="Only use through the sole native runner queue.")
    args = parser.parse_args()
    if args.native:
        native(args.output.resolve(), args.game or find_game())
    else:
        prepare(args.output.resolve())
