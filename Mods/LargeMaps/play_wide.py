"""Play Six Keeps Crossing solo or in two-player co-op on 1600 and 3200 maps."""
import argparse
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import random
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile

from probe import compile_engine, wide_environment
from Shared.catalog import custom_lords
from Shared.game import GAME_NAME, find_game
from Mods.LargeMaps.landscapes import WIDE_LANDSCAPES, battlefield


def prepare_lords(work, landscape="classic", width=1600):
    available = {lord.profile.stem: lord for lord in custom_lords()}
    lines = []
    for name in ("The Captain - Local Duel", "The Iron Warden", "The Kestrel", "The Sapper", "The March Marshal"):
        lord = available.get(name)
        if not lord or not lord.castles:
            raise ValueError("Missing the profile or castle for " + name)
        castle = lord.castles[0]
        if landscape == "twinwall" and name in ("The Sapper", "The March Marshal"):
            from Mods.LargeMaps.twinwall import write_wing
            castle = write_wing(work, castle, name == "The Sapper")
        if landscape == "twinwall" and width == 1600 and name in ("The Iron Warden", "The Kestrel"):
            from Mods.LargeMaps.twinwall import write_independent
            castle = write_independent(work,castle,name == "The Iron Warden")
        lines.append(f"{lord.profile}\t{castle}\n")
    (work / "lords.txt").write_text("".join(lines), encoding="utf-8")


def connection(args):
    if args.join:
        invite = input("Paste your friend's invite: ") if args.join is True else args.join
        try:
            fields = invite.strip().split("/")
            if len(fields) == 6:
                args.landscape = fields.pop(4)
            else:
                args.landscape = "classic"
            host, port, size, seed, key = fields
            port, args.size, args.seed = int(port), int(size), int(seed)
        except ValueError:
            raise ValueError("Paste the full invite printed by the host.") from None
        if not host or args.landscape not in WIDE_LANDSCAPES or args.size not in (1600, 3200) or not 1 <= port <= 65535:
            raise ValueError("Invalid co-op invite.")
        if len(key) != 32 or any(c not in "0123456789abcdef" for c in key):
            raise ValueError("Invalid co-op invite key.")
        return 2, host, port, key
    if args.host:
        if not 1 <= args.port <= 65535:
            raise ValueError("Choose a TCP port between 1 and 65535.")
        bind = ipaddress.IPv4Address(args.bind)
        address = socket.gethostbyname(socket.gethostname()) if bind.is_unspecified else str(bind)
        return 1, address, args.port, secrets.token_hex(16)
    return None


def sites(seed, width, landscape="classic"):
    rng = random.Random(seed)
    spread = rng.randint(270, 325)
    front = rng.randint(890, 960)
    rear = rng.randint(1160, 1240)
    # Keep the first garrison beside the crossing. Give its ally a second approach from the west.
    points=[(765, 774), (rng.randint(415, 470), rng.randint(860, 950)), (front, 800-spread),
            (front, 800+spread), (rear, 665), (rear, 935)]
    mid=width//2
    starts = [(mid-35, mid-26)] + [(mid+(x-800)*width//1600, mid+(y-800)*width//1600) for x,y in points[1:]]
    if landscape == "twinwall":
        # The two authored wings meet at a fixed distance in native tiles at every width.
        bx = starts[4][0]
        starts[4:] = [(bx, mid-16), (bx, mid+16)]
    return starts


def terrain(seed, width, landscape="classic"):
    rng = random.Random(seed)
    # Every district uses the same oasis shape. The two defenders each receive two districts.
    patch = []
    for y in range(-8, 9):
        half = int((1 - (y / 9) ** 2) ** .5 * 12) + rng.randrange(-1, 2)
        patch.extend((x, y) for x in range(-half, half + 1))
    for seat, (cx, cy) in enumerate(sites(seed, width, landscape)):
        side = -1 if seat < 2 else 1
        for dy in ([-34, 34] if seat < 2 else [-34] if landscape == "twinwall" and seat == 4 else [34]):
            for x, y in patch:
                yield 19, cx + side * 29 + x, cy + dy + y, 1
            for x in range(-7,8,3):
                for y in range(-5,6,3):
                    yield 41, cx + side * 47 + x, cy + dy + y, 1
            deposits = ((16,59),(12,73)) if landscape == "caravan" else ((12,58),(16,73))
            for tool, offset in deposits:
                for x in (-2,0,2):
                    for y in (-2,0,2):
                        yield tool, cx + side * offset + x, cy + dy + y, 1


def write_plan(work, seed, width, landscape):
    starts = sites(seed, width, landscape)
    home = list(terrain(seed, width, landscape))
    ground, witnesses = ([], []) if landscape == "classic" else battlefield(landscape, seed, width, starts, 2)
    def rows(name, values):
        (work / name).write_text("".join(" ".join(map(str, row)) + "\n" for row in values), encoding="ascii")
    rows("keeps.txt", starts)
    rows("terrain.txt", ground + home)
    rows("home-terrain.txt", home)
    # A release build can visit several maps in the same native work directory.
    for extra in ("summit.txt", "approaches.txt"):
        (work / extra).unlink(missing_ok=True)
    if landscape=="thornwatch":
        from Mods.LargeMaps.thornwatch import summit
        hx,hy=starts[1]
        rows("summit.txt", summit(hx,hy))
        witnesses.extend((24,hx+dx,hy+dy,height) for dx,dy,height in
                         [(0,0,24),(12,16,24),(0,30,12),(64,0,8)])
        x,y=starts[0]
        rows("approaches.txt", [(x+141,y+12), (x+12,y+16)])
    rows("witnesses.txt", witnesses)
    (work / "seed.txt").write_text(str(seed), encoding="ascii")
    (work / "landscape.txt").write_text(WIDE_LANDSCAPES[landscape], encoding="ascii")


def play(args):
    candidate = getattr(args, "candidate", None)
    if candidate is not None:
        candidate = candidate.resolve()
        meta = json.loads((candidate / "plan.json").read_text(encoding="utf-8"))
        report = json.loads((candidate / "native.json").read_text(encoding="utf-8"))
        if meta["width"] != 1600 or meta["humans"] != 2 or len(meta["keeps"]) != 6:
            raise ValueError("This launcher supports wide candidates with two allied and four opposing starts.")
        if any(mark in meta["title"] for mark in "/\\:") or report["phase_codes"].get("terrain") != 0:
            raise ValueError("Expected a candidate that passed native terrain reopen.")
        keeps = [list(map(int, line.split())) for line in (candidate / "keeps.txt").read_text().splitlines()]
        if keeps != meta["keeps"] or int((candidate / "seed.txt").read_text()) != meta["seed"]:
            raise ValueError("Candidate start markers or seed differ from the reviewed plan.")
        source_map = candidate / (meta["title"] + ".map")
        if hashlib.sha256(source_map.read_bytes()).hexdigest() != report["map_sha256"]:
            raise ValueError("The candidate map differs from the verified native file.")
        if args.edit or args.edit_check or args.check or args.opening:
            raise ValueError("Choose solo play, host, join, or prepare for a reviewed candidate.")
        args.size, args.seed = meta["width"], meta["seed"]
    peer = connection(args)
    if candidate is not None and (args.size != meta["width"] or args.seed != meta["seed"]
                                  or args.landscape != "classic"):
        raise ValueError("The co-op invite is for a different battlefield.")
    if args.landscape=="twinwall" and args.size!=1600:
        raise ValueError("Choose size 1600 for Twinwall March.")
    if not 0 <= args.seed < 2**31:
        raise ValueError("Choose a seed between 0 and 2147483647.")
    data = (args.game or find_game()).resolve() / (GAME_NAME + "_Data")
    folder = args.output or Path(os.environ["LOCALAPPDATA"]) / "Crusader Mod Loader" / "Six Keeps Crossing"
    if candidate is not None:
        folder = folder / "Reviewed Maps" / source_map.stem
    folder = folder.absolute() / str(args.size) / str(args.seed)
    if args.landscape != "classic":
        folder /= args.landscape
    folder.mkdir(parents=True, exist_ok=True)
    map_file = folder / "six-keeps.map"
    saved_game = folder / "six-keeps.sav"
    session_folder = folder
    if peer:
        session_folder = folder / ("co-op-host" if peer[0] == 1 else "co-op-ally")
        session_folder.mkdir(exist_ok=True)
        saved_game = session_folder / "six-keeps.sav"
    import msvcrt
    with (session_folder / "session.lock").open("a+b") as lock, tempfile.TemporaryDirectory(dir=session_folder) as tmp:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as ex:
            raise RuntimeError("This seed is already open in another window.") from ex
        work = Path(tmp)
        cache = (folder / "Runtime" if candidate is not None else
                 Path(os.environ["LOCALAPPDATA"]) / "Crusader Mod Loader" / "Six Keeps Runtime")
        exe = compile_engine(data, work, expanded=True, navigation=True, window=True, width=args.size,
                             cache=cache if peer else None)
        prepare_lords(work, args.landscape, args.size)
        if candidate is None:
            write_plan(work, args.seed, args.size, args.landscape)
        else:
            for name in ("keeps.txt", "seed.txt", "landscape.txt"):
                shutil.copyfile(candidate / name, work / name)
            if args.coop_check:
                shutil.copyfile(candidate / "test-coop-waypoints.txt", work / "test-coop-waypoints.txt")
        (work / "save-path.txt").write_text(str(saved_game), encoding="utf-8")
        (work / "map-target.txt").write_text(str(map_file), encoding="utf-8")
        def run(mode, timeout=None):
            subprocess.run([str(exe), str(data), str(work), mode], cwd=work, check=True, timeout=timeout,
                           env=wide_environment())
        if peer and peer[0] == 2:
            pass  # The host transfers the actual map, including editor changes.
        elif candidate is not None:
            shutil.copyfile(source_map, work / "six-keeps.map")
        elif not map_file.exists():
            run(f"match-{args.size}-write", 180)
            run(f"match-{args.size}-keeps", 180)
            shutil.copyfile(work / "six-keeps.map", work / "publish.map")
            try:
                (work / "publish.map").rename(map_file)
            except FileExistsError:
                shutil.copyfile(map_file, work / "six-keeps.map")
        else:
            shutil.copyfile(map_file, work / map_file.name)
        if peer:
            seat, host, port, key = peer
            resume = args.resume
            if seat == 1:
                checkpoint = Path(str(saved_game) + ".checkpoint")
                if checkpoint.exists() and not args.coop_check and not resume and sys.stdin.isatty():
                    resume = input("Continue your co-op checkpoint? [Y/n] ").strip().lower() != "n"
                if resume and not checkpoint.exists():
                    raise ValueError("There is no co-op checkpoint for this map.")
                if not resume:
                    run("coop-map", 180)
                suffix = "" if args.landscape == "classic" else args.landscape + "/"
                print(f"Invite: {host}/{port}/{args.size}/{args.seed}/{suffix}{key}", flush=True)
            mode = "resume" if resume else "new"
            (work / "coop.txt").write_text(f"{seat}\n{host}\n{port}\n{key}\n{mode}\n{args.bind}\n", encoding="ascii")
            run("coop-check" if args.coop_check else "coop")
        elif args.prepare:
            print("Ready:", source_map if candidate is not None else map_file)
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
    parser.add_argument("--landscape", choices=WIDE_LANDSCAPES, default="classic")
    parser.add_argument("--size", type=int, choices=[1600,3200], default=1600)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--output", type=Path, help="Map and save directory")
    parser.add_argument("--candidate", type=Path, help="A verified 1600 six-seat candidate directory.")
    checks=parser.add_mutually_exclusive_group()
    checks.add_argument("--prepare", action="store_true", help="Generate and validate this map without opening the window")
    checks.add_argument("--check", action="store_true", help="Exercise the tactical window controls in a new output directory")
    checks.add_argument("--opening", action="store_true", help="Inspect the opening economy after 10000 ticks")
    checks.add_argument("--edit", action="store_true", help="Open the full-width terrain editor for this seed")
    checks.add_argument("--edit-check", action="store_true", help="Paint and reload a tile across the center line")
    checks.add_argument("--host", action="store_true", help="Host a private two-player co-op game")
    checks.add_argument("--join", nargs="?", const=True, metavar="INVITE", help="Join a friend using a co-op invite")
    parser.add_argument("--port", type=int, default=37842)
    parser.add_argument("--bind", default="0.0.0.0", help="Host on a particular IPv4 interface, e.g. your LAN or VPN address")
    parser.add_argument("--resume", action="store_true", help="Host from the last paired checkpoint")
    parser.add_argument("--coop-check", action="store_true", help=argparse.SUPPRESS)
    try:
        play(parser.parse_args())
    except (OSError, RuntimeError, ValueError, subprocess.SubprocessError) as exc:
        sys.exit(str(exc))
