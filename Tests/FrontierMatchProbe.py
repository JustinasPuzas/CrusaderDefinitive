"""Run four production Frontier controllers against native engine replicas in TEMP."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.dont_write_bytecode = True

from Shared.game import (
    GAME_NAME, MANAGED, NO_WINDOW,
    api_sources, emit_output, find_game, framework_dir, hidden_stdio, write_utf8_bootstrap,
)
from Shared.bepinex import get_loader
from Mods.CaptainDuel.setup import EXTRA_MANAGED, PLUGIN, build
from Mods.LargeMaps.generate import generate


def source_hashes():
    sources = [*api_sources(online=True, steam=True)]
    for folder in ("Mods/CaptainDuel", "Mods/PlayerSkirmish", "Mods/MarchMarshal"):
        sources.extend((ROOT / folder).glob("*.cs"))
    sources.extend((ROOT / "Mods/CaptainDuel/setup.py", Path(__file__), Path(__file__).with_suffix(".cs")))
    return {p.relative_to(ROOT).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in sorted(set(sources))}


def compile_probe(data, stage):
    framework = framework_dir()
    refs = [framework / "System.Web.Extensions.dll"] + [data / "Managed" / (n + ".dll") for n in MANAGED]
    sources = [Path(__file__).with_suffix(".cs"), *api_sources(online=True)]
    sources.extend(ROOT / "Mods/CaptainDuel" / (n + ".cs")
                   for n in ("DuelWire", "DuelState", "TeamMatch", "SkirmishRoster", "LobbyFrames"))
    probe = stage / "FrontierMatchProbe.exe"
    shim, main_flag = write_utf8_bootstrap(stage, "FrontierMatchProbe")
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run([str(framework / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/platform:x64",
                        main_flag, "/out:" + str(probe)]
                       + ["/r:" + str(p) for p in refs] + [str(p) for p in sources] + [str(shim)],
                       check=True, creationflags=NO_WINDOW, **stdio)
    return probe


def run_probe_job(command, cwd, env, log_path, timeout=900):
    child_encoding = "utf-8" if (env or {}).get("CRUSADER_CONSOLE_UTF8") == "1" else None
    with log_path.open("w", encoding="utf-8") as log, \
            hidden_stdio(stdout=log, stderr=subprocess.STDOUT, encoding=child_encoding) as stdio:
        job = subprocess.Popen(command, cwd=cwd, env=env, creationflags=NO_WINDOW, **stdio)
        try:
            job.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/PID", str(job.pid), "/T", "/F"],
                           capture_output=True, creationflags=NO_WINDOW)
            job.wait()
            raise
    emit_output(log_path.read_text(encoding="utf-8"), sys.stdout, end="\n", flush=True)
    return job.returncode


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--work", type=Path, help="Preserve binaries and native run logs here")
    parser.add_argument("--ticks", type=int, default=16000)
    parser.add_argument("--peace-minutes", type=int, choices=range(61), default=1, metavar="0..60")
    parser.add_argument("--teams", choices=("split", "all", "both"), default="both")
    parser.add_argument("--prebuilt", choices=("on", "off", "both"), default="both")
    parser.add_argument("--build-only", action="store_true")
    parser.add_argument("--map", type=Path, help="Use an existing six-start map from a temporary fixture")
    args = parser.parse_args()
    if args.ticks < 5000:
        parser.error("At least 5000 frames are needed to observe peacetime and recruitment.")
    if args.peace_minutes * 2400 + 2500 > args.ticks:
        parser.error("Allow at least 2500 frames after peacetime for the recruitment check.")
    work = (args.work or Path(tempfile.mkdtemp(prefix="frontier-native-probe-"))).resolve()
    work.mkdir(parents=True, exist_ok=True)
    print(work, flush=True)
    game = find_game(extra_managed=EXTRA_MANAGED)
    data = game / (GAME_NAME + "_Data")
    before = source_hashes()
    stage = work / "build"
    stage.mkdir()
    files = get_loader()
    build(data, files, stage)
    after = source_hashes()
    if before != after:
        raise RuntimeError("Production source changed during compilation. Re-run after the source settles.")
    (work / "sources.json").write_text(json.dumps(after, indent=2), encoding="utf-8")
    helper = stage / "CaptainPeer.exe"
    assert helper.read_bytes() == files["game", (PLUGIN / "CaptainPeer.exe").as_posix()]
    probe = compile_probe(data, stage)
    if args.build_only:
        return 0
    if args.map:
        map_path = args.map.resolve()
    else:
        map_path, report = generate(game, work / "maps", "2v4", 42, title="Frontier native test")
        print(report, flush=True)
    modes = ("split", "all") if args.teams == "both" else (args.teams,)
    starts = (False, True) if args.prebuilt == "both" else (args.prebuilt == "on",)
    env = dict(os.environ, CAPTAIN_ADVISER_DIR=str(work / "unused-adviser"), CRUSADER_CONSOLE_UTF8="1")
    results = []
    failures = []
    for mode in modes:
        for prebuilt in starts:
            run = work / (mode + ("-prebuilt" if prebuilt else "-empty"))
            run.mkdir()
            returncode = run_probe_job(
                [str(probe), str(data), str(map_path), str(helper),
                 str(run), mode, str(prebuilt), str(args.ticks),
                 str(ROOT / "CustomLords/Hard Lords/The Iron Warden"), str(args.peace_minutes)],
                cwd=run, env=env, log_path=run / "host.log", timeout=900,
            )
            if returncode:
                failures.append({"mode": mode, "prebuilt": prebuilt, "exitCode": returncode,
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
