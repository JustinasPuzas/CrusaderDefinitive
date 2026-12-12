"""Generate a seeded 800-wide native skirmish map with the installed DE editor."""
import argparse
import hashlib
import math
from pathlib import Path
import random
import secrets
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Shared.game import GAME_NAME, MANAGED, NATIVE_SHA256, api_sources, default_profile, find_game, framework_dir
from Mods.LargeMaps.landscapes import LANDSCAPES, battlefield


PRESETS = {"1v1": "Twin Oases", "2v2": "Four Crowns", "2v4": "Six Lords Crossing"}
HERE = Path(__file__).resolve().parent
GRASS, WOOD, STONE, IRON = 19, 41, 12, 16
RIVER, DIRT, SAND = 14, 18, 11


def layout(preset, seed, landscape="classic"):
    rng = random.Random(seed)
    defender = rng.randint(213, 232)
    spread = rng.randint(78, 97)
    if preset == "1v1":
        starts = [(defender, 399), (799 - defender, 399)]
    elif preset == "2v2":
        starts = [(x, y) for x in (defender, 799 - defender) for y in (399 - spread, 400 + spread)]
    else:
        outer = rng.randint(520, 530)
        inner = rng.randint(614, 623)
        starts = [(defender, 320), (defender, 479), (outer, 232), (outer, 567),
                  (inner, 350), (inner, 449)]
        if landscape == "twinwall":
            starts[4:] = [(inner,383), (inner,415)]

    strokes = []

    def paint(tool, x, y, size):
        if abs(x - 399.5) + abs(y - 399.5) < 394 - size * 2:
            strokes.append((tool, x, y, size, 1))

    if landscape != "classic":
        ground, _ = battlefield(landscape, seed, 800, starts, 1 if preset == "1v1" else 2)
        strokes = [(*stamp, 1) for stamp in ground]
        rng = random.Random(f"{seed}/home")
    else:
        # Paired dry gaps in a seasonal river leave broad approaches for siege armies.
        # Each horizontal stamp has a reflected partner on the opposite bank.
        crossing = rng.randint(80, 133)
        half_gap = rng.randint(20, 31)
        phase = rng.uniform(0, 2 * math.pi)
        frequency = rng.uniform(21, 40)
        for y in range(12, 400, 4):
            if abs((399 - y) - crossing) < half_gap or (preset == "2v4" and 399 - y < 23):
                continue
            width = round(9 + 6 * math.sin(y / frequency + phase))
            for dy in (y, 799 - y):
                for offset in range(0, width + 1, 5):
                    for x in (399 - offset, 400 + offset):
                        paint(RIVER, x, dy, 6)

        # Border oases and dry washes vary the landscape outside the personal economies.
        for _ in range(150):
            x, y = rng.randrange(45, 389), rng.randrange(24, 391)
            if abs(x - 399.5) + abs(y - 399.5) > 361:
                continue
            feature = rng.choice((DIRT, SAND, GRASS))
            trail = [(x, y)]
            for _ in range(rng.randint(5, 15)):
                px, py = trail[-1]
                trail.append((px + rng.randint(-4, 6), py + rng.randint(-4, 6)))
            copies = [(px2, py2) for px, py in trail for px2 in (px, 799 - px)
                      for py2 in (py, 799 - py)]
            if any(abs(px - 399.5) < 40 or
                   any(max(abs(px - sx), abs(py - sy)) < 90 for sx, sy in starts)
                   for px, py in copies):
                continue
            for px, py in copies:
                paint(feature, px, py, 6)
            if feature == GRASS:
                for px, py in trail[::2]:
                    for mx in (px, 799 - px):
                        for my in (py, 799 - py):
                            paint(WOOD, mx, my, 1)

    # Generate one home economy and reflect it into each occupied sector. A clear
    # square around every keep leaves the CPU room to lay out its castle.
    patches = []
    for dx in range(-17, 20, 5):
        for dy in range(49, 76, 5):
            if ((dx - 1) / 22) ** 2 + ((dy - 62) / 16) ** 2 < rng.uniform(.82, 1.18):
                patches.append((GRASS, dx, dy, 5))
    deposits = ((IRON, -18), (STONE, -40)) if landscape == "caravan" else ((STONE, -18), (IRON, -40))
    for tool, cy in deposits:
        for k in range(5):
            patches.append((tool, 54 + 4 * k, cy + rng.randint(-2, 2), 5))
    for x in range(49, 76, 3):
        for y in range(6, 37, 3):
            if ((x - 62) / 15) ** 2 + ((y - 21) / 18) ** 2 < rng.uniform(.72, 1.14):
                patches.append((WOOD, x + rng.randrange(2), y + rng.randrange(2), 1))

    for seat, (sx, sy) in enumerate(starts, 1):
        fx = 1 if sx < 400 else -1
        fy = -1 if sy < 399 else 1
        if preset == "2v4" and seat in (3, 4):
            fy = -fy
        if preset == "2v4" and seat >= 5:
            fx = 1  # Put the rear castles' mines clear of the allied front row.
        for tool, dx, dy, size in patches:
            if landscape == "twinwall" and preset == "2v4" and seat >= 5:
                # The two adjoining keeps farm and mine on their outside flanks.
                paint(tool, sx + dx, sy + (-1 if seat==5 else 1)*abs(dy), size)
                continue
            paint(tool, sx + fx * dx, sy + fy * dy, size)
            if preset == "2v4" and seat <= 2:
                # The defenders get a second economic district behind each keep.
                paint(tool, sx - fx * dx, sy - fy * dy, size)
        strokes.append((60, sx, sy, 0, seat))
    return strokes


def generate(game, maps, preset, seed, *, title=None, landscape="classic", slot=None):
    if preset not in PRESETS or not 0 <= seed <= 2147483647:
        raise ValueError("Choose a listed layout and a seed between 0 and 2147483647.")
    if landscape not in LANDSCAPES and not (landscape=="twinwall" and preset=="2v4"):
        raise ValueError("Choose a listed landscape.")
    name = PRESETS[preset] if landscape == "classic" else "Twinwall March" if landscape=="twinwall" else LANDSCAPES[landscape]
    title = title or f"{name} {preset} - {seed}"
    maps = Path(maps).resolve()
    target = maps / (title + ".map")
    if target.exists():
        raise FileExistsError("This seed already exists. Choose another seed or move " + str(target))
    data = Path(game).resolve() / (GAME_NAME + "_Data")
    native = data / "Plugins/x86_64/CrusaderDE.dll"
    if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
        raise ValueError("Map generation requires Windows Crusader DE 2.8.2.")
    strokes = layout(preset, seed, landscape)
    maps.mkdir(parents=True, exist_ok=True)
    # Publish only after a second process has started the saved map as a skirmish.
    # Same-volume rename on Windows refuses to overwrite even simultaneous runs.
    with tempfile.TemporaryDirectory(dir=maps, prefix="cml-gen-") as folder:
        work = Path(folder)
        plan = work / "plan.txt"
        plan.write_text("\n".join(" ".join(map(str, stroke)) for stroke in strokes), encoding="ascii")
        compiler = framework_dir() / "csc.exe"
        exe = work / "SkirmishMap.exe"
        compile_args = [str(compiler), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe)]
        compile_args += ["/r:" + str(data / "Managed" / (ref + ".dll")) for ref in MANAGED]
        compile_args += [str(HERE / f) for f in ("SkirmishMap.cs", "NativeMapSession.cs")]
        compile_args.extend(str(path) for path in api_sources())
        def run(args):
            if slot is not None:
                proc = slot.run(args, cwd=work, timeout=180)
            else:
                proc = subprocess.run(args, cwd=work, capture_output=True, text=True, timeout=180,
                                      creationflags=subprocess.CREATE_NO_WINDOW)
            if proc.returncode:
                raise RuntimeError(proc.stderr.strip() or proc.stdout.strip() or
                                   f"Native map process exited with code {proc.returncode}.")
            return proc.stdout.strip()
        if slot is not None:
            compile_args.append("/utf8output")
            slot.compile(compile_args)
        else:
            run(compile_args)
        args = [str(exe), str(data), title, str(seed), preset]
        run(args + ["write"])
        report = run(args + ["verify"])
        (work / target.name).rename(target)
    return target, report


def default_maps():
    return default_profile() / "Maps"


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--game", type=Path)
    p.add_argument("--maps", type=Path, default=default_maps())
    p.add_argument("--preset", choices=PRESETS, default="2v4")
    p.add_argument("--landscape", choices=LANDSCAPES, default="classic")
    p.add_argument("--seed", type=int)
    args = p.parse_args()
    try:
        result, check = generate(args.game or find_game(), args.maps, args.preset,
                                 args.seed if args.seed is not None else secrets.randbelow(2 ** 31), landscape=args.landscape)
        print(check)
        print(result)
    except (OSError, ValueError, RuntimeError, subprocess.TimeoutExpired) as exc:
        sys.exit(str(exc))
