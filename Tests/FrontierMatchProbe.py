"""Run four Frontier controllers against isolated native engine replicas on D:."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.dont_write_bytecode = True

from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir
from Shared.bepinex import get_loader
from Shared import headless
from Mods.CaptainDuel.setup import build, PLUGIN
from Mods.LargeMaps.generate import generate


def source_hashes():
    sources = [*api_sources(online=True, steam=True)]
    for folder in ("Mods/CaptainDuel", "Mods/PlayerSkirmish", "Mods/MarchMarshal"):
        sources.extend((ROOT / folder).glob("*.cs"))
    sources.extend((ROOT / "Mods/CaptainDuel/setup.py", ROOT / "Shared/headless.py",
                    Path(__file__), Path(__file__).with_suffix(".cs")))
    return {p.relative_to(ROOT).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in sorted(set(sources))}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--work", type=Path, help="Preserve binaries and native run logs here")
    parser.add_argument("--ticks", type=int, default=16000)
    parser.add_argument("--peace-minutes", type=int, choices=range(61), default=1, metavar="0..60")
    parser.add_argument("--teams", choices=("split", "all", "both"), default="both")
    parser.add_argument("--prebuilt", choices=("on", "off", "both"), default="both")
    parser.add_argument("--build-only", action="store_true")
    parser.add_argument("--lockstep", action="store_true", help="Use a fixed start seed and check peer clocks every frame")
    parser.add_argument("--seed", type=int, help="Lockstep seed (default 1234)")
    parser.add_argument("--replays", action="store_true", help="Record inside each match directory (default off)")
    parser.add_argument("--map", type=Path, help="Use an existing six-start map from a temporary fixture")
    args = parser.parse_args()
    if args.seed is not None and (not args.lockstep or not -2147483648 <= args.seed <= 2147483647):
        parser.error("--seed requires --lockstep and a signed 32-bit value.")
    if args.ticks < 5000:
        parser.error("At least 5000 frames are needed to observe peacetime and recruitment.")
    if args.peace_minutes * 2400 + 2500 > args.ticks:
        parser.error("Allow at least 2500 frames after peacetime for the recruitment check.")
    work = headless.on_d(args.work) if args.work else Path(tempfile.mkdtemp(
        prefix="frontier-native-probe-", dir=headless.scratch()))
    work.mkdir(parents=True, exist_ok=True)
    print(work, flush=True)
    data = find_game() / (GAME_NAME + "_Data")
    framework = framework_dir()
    before = source_hashes()
    stage = work / "build"
    stage.mkdir()
    builder = headless.Slot(stage)
    files = get_loader()
    build(data, files, stage, compile_command=builder.compile, lockstep=args.lockstep)
    helper = stage / "CaptainPeer.exe"
    assert helper.read_bytes() == files["game", (PLUGIN / "CaptainPeer.exe").as_posix()]
    refs = [framework / "System.Web.Extensions.dll"] + [data / "Managed" / (n + ".dll") for n in MANAGED]
    sources = [Path(__file__).with_suffix(".cs"), *api_sources(online=True)]
    sources.extend(ROOT / "Mods/CaptainDuel" / (n + ".cs")
                   for n in ("DuelWire", "DuelState", "TeamMatch", "SkirmishRoster", "LobbyFrames"))
    probe = stage / "FrontierMatchProbe.exe"
    builder.compile([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(probe)]
                    + ["/r:" + str(p) for p in refs] + [str(p) for p in sources])
    after = source_hashes()
    if before != after:
        raise RuntimeError("Production source changed during compilation. Re-run after the source settles.")
    (work / "sources.json").write_text(json.dumps(after, indent=2), encoding="utf-8")
    if args.build_only:
        return 0
    if args.map:
        map_path = args.map.resolve()
    else:
        map_path, report = generate(find_game(), work / "maps", "2v4", 42, title="Frontier native test", slot=builder)
        print(report, flush=True)
    modes = ("split", "all") if args.teams == "both" else (args.teams,)
    starts = (False, True) if args.prebuilt == "both" else (args.prebuilt == "on",)
    results = []
    failures = []
    for mode in modes:
        for prebuilt in starts:
            run = work / (mode + ("-prebuilt" if prebuilt else "-empty"))
            slot = headless.Slot(run, replays=args.replays)
            # The host passes this slot's FRONTIER_REPLAY_DIR and session to all four helpers.
            command = [str(probe), str(data), str(map_path), str(helper), str(run), mode,
                       str(prebuilt), str(args.ticks), str(ROOT / "CustomLords/Hard Lords/The Iron Warden"),
                       str(args.peace_minutes)]
            if args.lockstep:
                command.append(str(1234 if args.seed is None else args.seed))
            with (run / "host.log").open("w", encoding="utf-8") as log:
                job = slot.run(command, timeout=900, stdout=log, stderr=subprocess.STDOUT)
            print((run / "host.log").read_text(encoding="utf-8", errors="replace"), flush=True)
            if job.returncode:
                failures.append({"mode": mode, "prebuilt": prebuilt, "exitCode": job.returncode,
                                 "log": str(run / "host.log")})
            else:
                results.append(json.loads((run / "result.json").read_text(encoding="utf-8")))
    if len(starts) == 2:
        for mode in modes:
            a = next((r for r in results if r["mode"] == mode and not r["prebuilt"]), None)
            b = next((r for r in results if r["mode"] == mode and r["prebuilt"]), None)
            if a and b and b["cpuEarlyBuildings"] <= a["cpuEarlyBuildings"]:
                failures.append({"mode": mode, "reason": "Prebuilt CPU has no additional starting buildings"})
    (work / "results.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
    (work / "failures.json").write_text(json.dumps(failures, indent=2), encoding="utf-8")
    if failures:
        raise RuntimeError("Native validation failures. Read " + str(work / "failures.json"))
    print("Passed all " + str(len(results)) + " native configurations.", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
