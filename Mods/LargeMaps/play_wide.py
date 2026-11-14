"""Play Six Keeps Crossing using the installed DE simulation and a 1600-tile tactical view."""
import argparse
import os
from pathlib import Path
import random
import shutil
import subprocess
import sys
import tempfile

from probe import compile_engine
from Shared.game import GAME_NAME, find_game


def sites(seed, width):
    rng = random.Random(seed)
    spread = rng.randint(270, 325)
    front = rng.randint(890, 960)
    rear = rng.randint(1160, 1240)
    # Keep the first garrison beside the crossing. Give its ally a second approach from the west.
    points=[(765, 774), (rng.randint(415, 470), rng.randint(860, 950)), (front, 800-spread),
            (front, 800+spread), (rear, 665), (rear, 935)]
    mid=width//2
    return [(mid-35, mid-26)] + [(mid+(x-800)*width//1600, mid+(y-800)*width//1600) for x,y in points[1:]]


def terrain(seed, width):
    rng = random.Random(seed)
    # Every district uses the same oasis shape. The two defenders each receive two districts.
    patch = []
    for y in range(-8, 9):
        half = int((1 - (y / 9) ** 2) ** .5 * 12) + rng.randrange(-1, 2)
        patch.extend((x, y) for x in range(-half, half + 1))
    for seat, (cx, cy) in enumerate(sites(seed, width)):
        side = -1 if seat < 2 else 1
        for dy in ([-34, 34] if seat < 2 else [34]):
            for x, y in patch:
                yield 19, cx + side * 29 + x, cy + dy + y, 1
            for x in range(-7,8,3):
                for y in range(-5,6,3):
                    yield 41, cx + side * 47 + x, cy + dy + y, 1
            for tool, offset in ((12,58),(16,73)):
                for x in (-2,0,2):
                    for y in (-2,0,2):
                        yield tool, cx + side * offset + x, cy + dy + y, 1


def play(args):
    if not 0 <= args.seed < 2**31:
        raise ValueError("Choose a seed between 0 and 2147483647.")
    data = (args.game or find_game()).resolve() / (GAME_NAME + "_Data")
    folder = args.output or Path(os.environ["LOCALAPPDATA"]) / "Crusader Mod Loader" / "Six Keeps Crossing"
    folder = folder.absolute() / str(args.size) / str(args.seed)
    folder.mkdir(parents=True, exist_ok=True)
    map_file = folder / "six-keeps.map"
    saved_game = folder / "six-keeps.sav"
    import msvcrt
    with (folder / "session.lock").open("a+b") as lock, tempfile.TemporaryDirectory(dir=folder) as tmp:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as ex:
            raise RuntimeError("This seed is already open in another window.") from ex
        work = Path(tmp)
        exe = compile_engine(data, work, expanded=True, navigation=True, window=True, width=args.size)
        (work / "seed.txt").write_text(str(args.seed), encoding="ascii")
        (work / "keeps.txt").write_text("".join(f"{x} {y}\n" for x, y in sites(args.seed,args.size)), encoding="ascii")
        (work / "terrain.txt").write_text("".join(" ".join(map(str, stroke)) + "\n"
                                                 for stroke in terrain(args.seed,args.size)), encoding="ascii")
        (work / "save-path.txt").write_text(str(saved_game), encoding="utf-8")
        (work / "map-target.txt").write_text(str(map_file), encoding="utf-8")
        def run(mode, timeout=None):
            subprocess.run([str(exe), str(data), str(work), mode], cwd=work, check=True, timeout=timeout)
        if not map_file.exists():
            run(f"match-{args.size}-write", 180)
            run(f"match-{args.size}-keeps", 180)
            shutil.copyfile(work / "six-keeps.map", work / "publish.map")
            (work / "publish.map").rename(map_file)
        else:
            shutil.copyfile(map_file, work / map_file.name)
        if args.prepare:
            print("Ready:", map_file)
        elif args.edit_check:
            run("edit-check",180)
            shutil.copyfile(map_file, work / map_file.name)
            run("edit-verify",180)
        elif args.edit:
            run("edit")
        elif args.opening:
            run("opening", 180)
        elif args.check:
            if saved_game.exists():
                raise FileExistsError("For a window check, use a new output directory.")
            run("window-check", 180)
            shutil.copyfile(saved_game, work / saved_game.name)
            shutil.move(folder / "window-soldiers.txt", work / "soldiers.txt")
            run(f"match-{args.size}-resume", 180)
        else:
            run("play")
        print("Map and saves:", folder)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--size", type=int, choices=[1600,3200], default=1600)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--output", type=Path, help="Map and save directory")
    checks=parser.add_mutually_exclusive_group()
    checks.add_argument("--prepare", action="store_true", help="Generate and validate this map without opening the window")
    checks.add_argument("--check", action="store_true", help="Exercise the tactical window controls in a new output directory")
    checks.add_argument("--opening", action="store_true", help="Inspect the opening economy after 10000 ticks")
    checks.add_argument("--edit", action="store_true", help="Open the full-width terrain editor for this seed")
    checks.add_argument("--edit-check", action="store_true", help="Paint and reload a tile across the center line")
    try:
        play(parser.parse_args())
    except (OSError, RuntimeError, ValueError, subprocess.SubprocessError) as exc:
        sys.exit(str(exc))
