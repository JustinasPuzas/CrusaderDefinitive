"""Run the Captain against one to three allied lords with the installed DE engine."""
import argparse
import hashlib
import os
from pathlib import Path
import subprocess
import shutil
import sys
import tempfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1]))
from Shared.game import ROOT, GAME_NAME, MANAGED, NATIVE_SHA256, api_sources, find_game, framework_dir
from Shared import headless


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, help="Game installation folder (auto-detected by default)")
    parser.add_argument("--ticks", type=int, default=160000, help="Simulation time limit (default 160000)")
    parser.add_argument("--seed", type=int, default=1234)
    parser.add_argument("--headless", action="store_true", help="Isolate a concurrent benchmark on D:")
    parser.add_argument("--lockstep", action="store_true", help="Use synchronized start with --seed (implies --headless)")
    parser.add_argument("--build-only", action="store_true", help="Warm the headless build cache without starting a match")
    parser.add_argument("--opponents", type=int, choices=(1,2,3), default=1,
                        help="Face the Iron Warden, then add the Kestrel and the Sapper as his allies")
    parser.add_argument("--frontier", choices=("The Salt Widow", "The Copper Rider", "The Bellfounder", "The Orchard Keeper"),
                        help="Play this Frontier controller in the benchmark")
    parser.add_argument("--terra", action="store_true", help="Wait for live Terra advice at strategic checkpoints")
    parser.add_argument("--war-chest",action="store_true",help="Use the equal 10,000-gold starting preset for every seat")
    parser.add_argument("--peace-minutes",type=int,default=0,metavar="0..60",help="Minutes on the native multiplayer peace timer (0 to 60)")
    parser.add_argument("--map",choices=("Border Patrol","Crater Lake"),default="Border Patrol")
    parser.add_argument("--build-from-scratch",action="store_true",help="Have enemy lords construct their castles during the match")
    parser.add_argument("--report", type=Path, help="Save the match events and final score as JSON")
    parser.add_argument("--replay", type=Path, help="Save a self-contained, playable HTML battle map")
    parser.add_argument("--open-replay", action="store_true", help="Open the saved replay in the default browser")
    parser.add_argument("--interactive", action="store_true", help="Pause the simulation for player commands in the terminal")
    args = parser.parse_args()
    isolated = args.headless or args.lockstep or args.build_only
    if isolated and (args.interactive or args.terra or args.open_replay):
        parser.error("Headless runs cannot use interactive input, live advice or a browser.")
    if isolated:
        for path in (args.report, args.replay):
            if path:
                headless.on_d(path)
    if not 0<=args.peace_minutes<=60:
        parser.error("Peacetime must be between 0 and 60 game minutes.")
    if args.ticks < 1 or not -2147483648 <= args.seed <= 2147483647 or args.ticks > 2147483646:
        parser.error("Use a positive 32-bit tick limit and a signed 32-bit seed.")
    if args.open_replay and not args.replay:
        parser.error("--open-replay requires --replay")
    if args.report and args.replay and args.report.resolve() == args.replay.resolve():
        parser.error("Use separate files for the JSON report and the HTML replay.")
    data = (args.game or find_game()).resolve() / (GAME_NAME + "_Data")
    native = data / "Plugins/x86_64/CrusaderDE.dll"
    if not native.is_file():
        parser.error("Game files not found. Pass --game with the installation folder.")
    if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
        parser.error("This game build has different native data layouts. This controller supports DE 2.8.2.")
    framework = framework_dir()
    context = headless.temporary_slot() if isolated else tempfile.TemporaryDirectory(prefix="warden-skirmish-")
    with context as tmp:
        work = tmp.work if isolated else Path(tmp)
        exe = work / "Captain.exe"
        refs = [framework / "System.Web.Extensions.dll"]
        refs += [data / "Managed" / (name + ".dll") for name in MANAGED]
        cmd = [str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/optimize+", "/out:" + str(exe)]
        compile_command = tmp.compile if isolated else headless.compile_hidden
        compile_command(cmd + ["/r:" + str(p) for p in refs] + [str(p) for p in api_sources(offline=True)]
                        + [str(p) for p in sorted(HERE.glob("*.cs"))])
        if args.build_only:
            return 0
        opponents = [("The Iron Warden", "Iron Gate"), ("The Kestrel", "Falcon Roost"), ("The Sapper", "Breach Yard")]
        for lord, castle in opponents[:args.opponents]:
            source = ROOT / "CustomLords/Hard Lords" / lord
            for name in [lord + ".lordjson", castle + ".aivjson"]:
                shutil.copyfile(source / name, work / name)
        environment = tmp.env if isolated else os.environ.copy()
        if args.frontier:
            environment["FRONTIER_TEAM_RULES"] = "default=terra" if args.terra else "default=local"
        if args.terra:
            root = Path(os.environ.get("CAPTAIN_ADVISER_DIR") or Path(os.environ["LOCALAPPDATA"])/"CrusaderCaptain/adviser")
            if not args.frontier and not (root/"terra-thread.txt").is_file():
                parser.error("Configure the Terra strategy chat before using --terra.")
            shutil.copy2(HERE/"adviser.py",work/"adviser.py")
        log = work / "match.json"
        command = [str(exe), str(data), str(work), str(args.ticks), str(args.seed),
                   str(log) if args.report or args.replay else "", str(bool(args.replay)), str(args.interactive),
                   str(args.opponents), str(args.terra), str(args.war_chest), str(args.peace_minutes),
                   args.map, str(not args.build_from_scratch), args.frontier or "", str(args.lockstep)]
        if isolated:
            run = tmp.run(command, timeout=900)
            if run.stdout:
                print(run.stdout, end="")
            if run.stderr:
                print(run.stderr, end="", file=sys.stderr)
            returncode = run.returncode
        elif args.interactive:
            returncode = subprocess.run(command, cwd=work, env=environment, creationflags=0).returncode
        else:
            # Keep live advice and progress visible when the child has no console.
            with subprocess.Popen(command, cwd=work, env=environment, creationflags=headless.NO_WINDOW,
                                  stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace") as child:
                for line in child.stdout:
                    print(line, end="", flush=True)
                returncode = child.wait()
        if returncode:
            return returncode
        if args.report:
            args.report.write_bytes(log.read_bytes())
        if args.replay:
            template = (HERE / "replay.html").read_text(encoding="utf-8")
            payload = log.read_text(encoding="utf-8-sig").replace("<", "\\u003c")
            args.replay.write_text(template.replace("__MATCH_DATA__", payload), encoding="utf-8")
            print("Replay saved to", args.replay.resolve())
            if args.open_replay:
                os.startfile(args.replay.resolve())
        return 0

if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        sys.exit(str(error))
