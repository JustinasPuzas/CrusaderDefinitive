"""Prepare candidate plans and run their isolated native editor and seat checks."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Mods.LargeMaps.generate import compile_mapper, run_mapper
from Mods.LargeMaps.human_ai_layouts import build, CANDIDATES, COMMONS, QUARRY
from Shared.game import find_game, NATIVE_SHA256


def write_new(path, payload):
    try:
        with path.open("xb") as out:
            out.write(payload)
    except FileExistsError:
        if path.read_bytes() != payload:
            raise


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def prepare(output):
    output.mkdir(parents=True, exist_ok=True)
    for candidate in CANDIDATES:
        folder = output / candidate.slug
        folder.mkdir(exist_ok=True)
        plan, resources = build(candidate)
        write_new(folder / "plan.txt", "".join(" ".join(map(str, row)) + "\n" for row in plan).encode("ascii"))
        metadata = {
            "title": candidate.title, "width": 800, "seed": candidate.seed,
            "humans": candidate.humans, "keeps": [home[:2] for home in candidate.homes],
            "lanes": candidate.lanes, "home_resources": resources,
            "contested": COMMONS if candidate == QUARRY else [], "description": candidate.description,
        }
        write_new(folder / "plan.json", (json.dumps(metadata, indent=2) + "\n").encode("utf-8"))


def native(output, game):
    if any((output / c.slug / (c.title + ".map")).exists() for c in CANDIDATES):
        raise FileExistsError("Choose a fresh output folder for a new native run.")
    prepare(output)
    with tempfile.TemporaryDirectory(prefix="crusader-map-review-") as work_name:
        work = Path(work_name)
        exe, data = compile_mapper(game, work)
        for c in CANDIDATES:
            target = output / c.slug
            scratch = work / c.slug
            scratch.mkdir()
            shutil.copyfile(target / "plan.txt", scratch / "plan.txt")
            preset = f"candidate-{c.humans}v{len(c.homes) - c.humans}"
            args = [exe, data, c.title, str(c.seed), preset]
            for phase in ("write", "verify"):
                try:
                    log = run_mapper(args + [phase], scratch)
                except (OSError, RuntimeError) as exc:
                    write_new(target / (phase + ".log"), (str(exc) + "\n").encode("utf-8"))
                    raise
                write_new(target / (phase + ".log"), (log + "\n").encode("utf-8"))
                if log:
                    print(log, flush=True)
            map_path = scratch / (c.title + ".map")
            for name in ("terrain.bin", map_path.name):
                write_new(target / name, (scratch / name).read_bytes())
            hashes = {"map_sha256": digest(map_path), "plan_sha256": digest(target / "plan.txt"),
                      "terrain_sha256": digest(target / "terrain.bin"),
                      "mapper_sha256": digest(exe), "game_engine_sha256": NATIVE_SHA256}
            write_new(target / "native.json", (json.dumps(hashes, indent=2) + "\n").encode("utf-8"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--native", action="store_true", help="Run only in the sole native runner queue.")
    parser.add_argument("--game", type=Path)
    args = parser.parse_args()
    output = args.output.resolve()
    if args.native:
        native(output, args.game or find_game())
    else:
        prepare(output)


if __name__ == "__main__":
    main()
