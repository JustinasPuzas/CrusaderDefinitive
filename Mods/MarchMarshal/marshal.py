"""Build the March Marshal loader packages or run a two-seat engine duel."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from zipfile import ZIP_DEFLATED, ZipFile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import (
    api_sources, GAME_NAME, MANAGED, NATIVE_SHA256, NO_WINDOW,
    emit_output, find_game, framework_dir, hidden_stdio, native_encoding, write_utf8_bootstrap,
)

NAME = "The March Marshal"
PACKAGE_EXTRA_MANAGED = (
    "UnityEngine", "UnityEngine.InputLegacyModule", "UnityEngine.IMGUIModule", "com.rlabrecque.steamworks.net",
)


def compile_game(data, sources, target, extra_refs, library=False, defines=(), entry_type=None):
    fw = framework_dir()
    refs = [data / "Managed" / (name + ".dll") for name in MANAGED] + extra_refs
    extra_flags = []
    extra_sources = []
    if not library and entry_type:
        shim, main_flag = write_utf8_bootstrap(target.parent, entry_type)
        extra_flags.append(main_flag)
        extra_sources.append(shim)
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run([str(fw / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/optimize+", "/platform:x64",
                        "/target:" + ("library" if library else "exe"), *extra_flags, "/out:" + str(target),
                        *["/define:" + name for name in defines],
                        *["/r:" + str(path) for path in refs], *map(str, sources), *map(str, extra_sources)],
                       check=True, creationflags=NO_WINDOW, **stdio)


def package(args, data, work):
    from Shared.bepinex import get_loader
    files = get_loader(None)
    refs = []
    for name in ("BepInEx.dll", "0Harmony.dll"):
        p = work / name
        p.write_bytes(files["game", "BepInEx/core/" + name])
        refs.append(p)
    refs.extend(data / "Managed" / (n + ".dll") for n in PACKAGE_EXTRA_MANAGED)
    dest = work / "MarchMarshal.dll"
    common = api_sources(online=True) + [HERE / n for n in ("Marshal.cs", "PeaceClock.cs", "PrivateMatch.cs")]
    transport = ROOT / "Mods/CaptainDuel"
    common += [transport / n for n in ("DuelWire.cs", "DuelState.cs", "SkirmishRoster.cs", "TeamMatch.cs", "LobbyFrames.cs")]
    host = [transport / n for n in ("Host.cs", "SteamCaptain.cs", "SteamOrders.cs", "TeamLeaderPicker.cs", "PickerSeats.cs")]
    compile_game(data, common + host + [ROOT / "Shared/Online/SteamLobby.cs"] +
                 [HERE / n for n in ("MarshalPlugin.cs", "PrivateGame.cs", "PrivateMenu.cs")], dest, refs, True, ["MARSHAL_PICKER"])
    peer = work / "MarchMarshalPeer.exe"
    compile_game(data, common + [HERE / "MarshalPeer.cs", transport / "Peer.cs"], peer, [],
                 defines=["MARSHAL_PICKER"], entry_type="MarchMarshal.MarshalPeer")
    args.output.mkdir(parents=True, exist_ok=True)
    for pack, entries in [
        ("March Marshal Controller", [(dest, "MarchMarshal.dll"), (peer, "MarchMarshalPeer.exe")]),
        (NAME, [(p, NAME + "/" + p.name) for p in sorted((ROOT / "CustomLords" / NAME).iterdir()) if p.suffix in {".aivjson",".lordjson",".png"}])
    ]:
        path = args.output / (pack + ".zip")
        with ZipFile(path, "w", ZIP_DEFLATED) as archive:
            for src, entry in entries:
                archive.write(src, entry)
        print(path.resolve())


def duel(args, data, work):
    captain = args.captain_root.resolve() / "Mods/PlayerSkirmish"
    sources = api_sources(online=True)
    sources += sorted(p for p in captain.glob("*.cs") if p.name != "Match.cs")
    sources += [HERE / n for n in ("SeatTrial.cs", "Marshal.cs", "PeaceClock.cs", "PrivateMatch.cs")]
    exe = work / "MarshalTrial.exe"
    controller = (captain / "Captain.cs").read_text()
    peace_aware = "void SetPeaceMinutes(" in controller
    defines = ["CAPTAIN_PEACE"] if peace_aware else []
    if "void ObservePeaceTimer(" in controller:
        defines.append("CAPTAIN_OBSERVE_TIMER")
    if args.peace and args.opponent == "captain" and not peace_aware:
        raise ValueError("Positive peacetime requires the peace-aware Captain. Pass --captain-root with its checkout, or use --peace 0.")
    digest = hashlib.sha256()
    for source in sorted(captain.glob("*.cs")):
        if source.name != "Match.cs":
            digest.update(source.name.encode())
            digest.update(source.read_bytes())
    compile_game(data, sources, exe, [framework_dir() / "System.Web.Extensions.dll"],
                 defines=defines, entry_type="MarchMarshal.SeatTrial")
    report = work / "result.json"
    local_env = dict(os.environ, CAPTAIN_ADVISER_DIR=str(work / "adviser"), CRUSADER_CONSOLE_UTF8="1")
    def command(seat, port):
        return [str(exe), str(data), str(seat), str(args.seed), str(args.ticks), str(args.peace), str(port), str(report), args.opponent]
    run_pair(command, work, 2, local_env)
    result = json.loads(report.read_bytes())
    if args.opponent == "captain":
        result["captainSourcesSHA256"] = digest.hexdigest()
        result["captainPeaceAware"] = peace_aware
    args.report.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    last = result["records"][-1]
    print("Final engine clock", last["clock"], "recruited", last["recruited"], "audited frames", result["audits"])


def run_pair(command, work, remote_seat, local_env):
    paths = [work / "host", work / "remote"]
    for path in paths:
        path.mkdir()
    child_encoding = "utf-8" if local_env.get("CRUSADER_CONSOLE_UTF8") == "1" else native_encoding()
    with (work / "remote.log").open("w", encoding="utf-8") as log, \
            hidden_stdio(stdout=subprocess.PIPE, encoding=child_encoding) as host_stdio, \
            hidden_stdio(stdout=log, encoding=child_encoding) as guest_stdio:
        host = subprocess.Popen(command(1, 0), cwd=paths[0], env=local_env,
                                encoding=child_encoding, errors="replace",
                                creationflags=NO_WINDOW, **host_stdio)
        guest = None
        try:
            line = host.stdout.readline()
            if not line.startswith("PORT "):
                raise RuntimeError("The Marshal engine failed to start.")
            guest = subprocess.Popen(command(remote_seat, int(line.split()[1])), cwd=paths[1],
                                     env=local_env, creationflags=NO_WINDOW, **guest_stdio)
            for line in host.stdout:
                emit_output(line.rstrip(), sys.stdout, end="\n", flush=True)
            if host.wait() or guest.wait(timeout=45):
                raise RuntimeError("The engine duel failed.")
        finally:
            for process in (host, guest):
                if process is not None and process.poll() is None:
                    process.kill()
                    process.wait()
    if remote_seat == 3:
        emit_output((work / "remote.log").read_text(encoding="utf-8").strip(), sys.stdout, end="\n", flush=True)


def lord_probe(args, data, work):
    exe = work / "LordTrial.exe"
    compile_game(data, api_sources(offline=True) + [HERE / "LordTrial.cs", HERE / "Marshal.cs"], exe,
                 [framework_dir() / "System.Web.Extensions.dll"], entry_type="MarchMarshal.LordTrial")
    siege = args.mode == "siege-drill"
    lord = ROOT / "CustomLords" / ("Hard Lords/The Iron Warden" if siege else NAME)
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run([str(exe), str(data), str(lord), str(args.report.resolve()), "siege" if siege else "picker"],
                       cwd=work, env=dict(os.environ, CRUSADER_CONSOLE_UTF8="1"),
                       check=True, creationflags=NO_WINDOW, **stdio)


def picker_probe(args, data, work):
    from Mods.CaptainDuel import setup as captain
    from Shared.bepinex import get_loader
    transport = ROOT / "Mods/CaptainDuel"
    sources = api_sources(online=True) + [transport / name for name in
        ("DuelWire.cs", "DuelState.cs", "SkirmishRoster.cs", "TeamMatch.cs", "LobbyFrames.cs")]
    exe = work / "PickerProbe.exe"
    compile_game(data, sources + [HERE / "PickerProbe.cs"], exe, [], entry_type="PickerProbe")
    marshal_peer = work / "MarchMarshalPeer.exe"
    with ZipFile(args.package) as package:
        marshal_peer.write_bytes(package.read(marshal_peer.name))
    command = [str(exe), str(data), str(marshal_peer)]
    probe_env = dict(os.environ, CRUSADER_CONSOLE_UTF8="1")
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run(command, cwd=work, env=probe_env, check=True, creationflags=NO_WINDOW, **stdio)
    files = dict(get_loader(None))
    captain.build(data, files, work)
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run(command + [str(work / "CaptainPeer.exe")], cwd=work, env=probe_env,
                       check=True, creationflags=NO_WINDOW, **stdio)


def private_probe(args, data, work):
    with ZipFile(args.package) as archive:
        peer = work / "MarchMarshalPeer.exe"
        peer.write_bytes(archive.read("MarchMarshalPeer.exe"))
    sources = api_sources(online=True) + [HERE / n for n in ("PrivateProbe.cs", "PrivateMatch.cs", "Marshal.cs", "PeaceClock.cs")]
    exe = work / "PrivateProbe.exe"
    compile_game(data, sources, exe, [], entry_type="MarchMarshal.PrivateProbe")
    def command(seat, port):
        return [str(exe), str(data), str(seat), str(port), "30000", str(peer)]
    run_pair(command, work, 3, dict(os.environ, CRUSADER_CONSOLE_UTF8="1"))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--game", type=Path)
    sub = p.add_subparsers(dest="mode", required=True)
    build = sub.add_parser("package")
    build.add_argument("--output", type=Path, default=ROOT/"dist/MarchMarshal")
    lord = sub.add_parser("lord-probe", help="Verify the standalone custom lord against an idle settlement")
    lord.add_argument("--report", type=Path, required=True)
    siege = sub.add_parser("siege-drill", help="Exercise the adaptive controller against the prebuilt Iron Warden")
    siege.add_argument("--report", type=Path, required=True)
    picker = sub.add_parser("picker-probe", help="Verify separate human, Marshal and Captain seats with the packaged helpers")
    picker.add_argument("--package", type=Path, default=ROOT / "dist/MarchMarshal/March Marshal Controller.zip")
    verify = sub.add_parser("private-probe", help="Exercise the packaged Marshal helper with two local native allies")
    verify.add_argument("--package", type=Path, default=ROOT / "dist/MarchMarshal/March Marshal Controller.zip")
    match = sub.add_parser("duel")
    match.add_argument("--captain-root", type=Path, default=ROOT)
    match.add_argument("--opponent", choices=["captain", "armour"], default="captain")
    match.add_argument("--seed", type=int, default=1234)
    match.add_argument("--ticks", type=int, default=100000)
    match.add_argument("--peace", type=int, default=10)
    match.add_argument("--report", type=Path, required=True)
    args = p.parse_args()
    if args.mode == "duel" and not (0 <= args.peace <= 60 and 1 <= args.ticks < 2147483647 and -2147483648 <= args.seed < 2147483648):
        p.error("Invalid peacetime, tick limit or seed.")
    extra_managed = PACKAGE_EXTRA_MANAGED if args.mode in ("package", "picker-probe") else ()
    game = (args.game or find_game(extra_managed=extra_managed)).resolve()
    data = game / (GAME_NAME + "_Data")
    if hashlib.sha256((data / "Plugins/x86_64/CrusaderDE.dll").read_bytes()).hexdigest() != NATIVE_SHA256:
        p.error("This controller requires Stronghold Crusader DE 2.8.2.")
    with tempfile.TemporaryDirectory(prefix="march-marshal-") as tmp:
        {"duel": duel, "private-probe": private_probe, "package": package, "lord-probe": lord_probe,
         "siege-drill": lord_probe, "picker-probe": picker_probe}[args.mode](args, data, Path(tmp))


if __name__ == "__main__":
    main()
