"""Install or remove the local Captain duel on a Windows Crusader DE installation."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

HERE = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
sys.path.insert(0, str(HERE.parents[1]))
from Shared.game import ROOT, GAME_NAME, MANAGED, NATIVE_SHA256, api_sources, default_profile, find_game, framework_dir
from Shared.bepinex import get_loader

PLUGIN = Path("BepInEx/plugins/CaptainDuel")
MARKER = "The Captain - Local Duel"
MANIFEST = PLUGIN / "captain-install.json"
PLUGIN_FILES = ("CaptainDuel.dll", "CaptainPeer.exe", "adviser.py")
PLUGIN_VERSION = "1.8.0.0"


def lord_files():
    folder = ROOT / "CustomLords" / MARKER
    return {name: (folder / name).read_bytes()
            for name in (MARKER + ".lordjson", "Duel keep.aivjson", "avatar.png")}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def target_paths(game):
    profile = default_profile()
    return {"game": game, "lord": profile / "CustomLords" / MARKER}


def target(roots, group, name):
    root = roots[group].resolve()
    path = (root / name).resolve()
    if root not in path.parents:
        raise ValueError("Unexpected path " + str(path))
    return path


def build(data, files, stage):
    fw = framework_dir()
    managed = data / "Managed"
    core = stage / "refs"
    core.mkdir()
    libs = []
    for name in ["BepInEx.dll", "0Harmony.dll"]:
        dll = core / name
        dll.write_bytes(files["game", "BepInEx/core/" + name])
        libs.append(dll)
    game_refs = [managed / (n + ".dll") for n in MANAGED]
    extra = [managed / (n + ".dll") for n in ["UnityEngine", "UnityEngine.IMGUIModule", "UnityEngine.InputLegacyModule", "com.rlabrecque.steamworks.net"]]
    captain = [ROOT / "Mods/PlayerSkirmish" / (n + ".cs") for n in ["Captain", "Commands", "Orders", "Strategy", "Castle", "WarRoom", "Allies", "AllyDefenses"]]
    for name, refs, sources, options in [
        ("CaptainDuel.dll", game_refs + extra + libs, [HERE / n for n in ["Host.cs", "TeamGame.cs", "TeamMenu.cs", "TeamLeaderPicker.cs", "PickerSeats.cs", "PrivateLobby.cs", "SteamCaptain.cs", "SteamOrders.cs"]] + api_sources(online=True, steam=True), ["/target:library"]),
        ("CaptainPeer.exe", game_refs + [fw / "System.Web.Extensions.dll"], [HERE / "Peer.cs"] + api_sources(online=True) + captain + [ROOT / "Mods/MarchMarshal" / n for n in ("Marshal.cs","PeaceClock.cs")], []),
    ]:
        output = stage / name
        command = [str(fw / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(output)]
        subprocess.run(command + options + ["/r:" + str(r) for r in refs] +
                       [str(s) for s in sources + [HERE / "DuelWire.cs", HERE / "DuelState.cs", HERE / "TeamMatch.cs",
                                                   HERE / "SkirmishRoster.cs", HERE / "LobbyFrames.cs"]], check=True)
        files["game", (PLUGIN / name).as_posix()] = output.read_bytes()
    files["game", (PLUGIN / "adviser.py").as_posix()] = (ROOT / "Mods/PlayerSkirmish/adviser.py").read_bytes()


def install(game, loader_path):
    roots = target_paths(game)
    data = game / (GAME_NAME + "_Data")
    if digest((data / "Plugins/x86_64/CrusaderDE.dll").read_bytes()) != NATIVE_SHA256:
        raise ValueError("This release supports Crusader DE 2.8.2.")
    manifest = game / MANIFEST
    previous = json.loads(manifest.read_text(encoding="utf-8")) if manifest.is_file() else []
    owned = {(g, n): h for g, n, h in previous}
    files = get_loader(loader_path)
    with tempfile.TemporaryDirectory(prefix="captain-build-") as tmp:
        build(data, files, Path(tmp))
    files.update({("lord", name): payload for name, payload in lord_files().items()})
    changes = []
    backups = {}
    for (group, name), payload in files.items():
        path = target(roots, group, name)
        if path.exists():
            old = path.read_bytes()
            if old == payload:
                continue
            if owned.get((group, name)) != digest(old) or not name.startswith(PLUGIN.as_posix() + "/"):
                raise ValueError("Installation stopped because an existing file differs: " + str(path))
            backups[path] = old
            changes.append((group, name, payload))
        else:
            changes.append((group, name, payload))
    added = []
    try:
        for group, name, payload in changes:
            path = target(roots, group, name)
            path.parent.mkdir(parents=True, exist_ok=True)
            if path in backups:
                replace_file(path, payload)
            else:
                with path.open("xb") as output:
                    added.append(path)
                    output.write(payload)
            owned[group, name] = digest(payload)
        receipt = [[g, n, h] for (g, n), h in owned.items()]
        replace_file(manifest, json.dumps(receipt, indent=2).encode("utf-8"))
    except BaseException:
        for path in reversed(added):
            path.unlink(missing_ok=True)
        for path, contents in backups.items():
            if path.read_bytes() != contents:
                replace_file(path, contents)
        raise
    print("Installed Captain Duel in", game)


def replace_file(path, contents):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        pending = Path(stream.name)
        try:
            stream.write(contents)
            stream.close()
            os.replace(pending, path)
        finally:
            stream.close()
            pending.unlink(missing_ok=True)


def remove(game):
    roots = target_paths(game)
    manifest = game / MANIFEST
    if not manifest.is_file():
        print("Captain Duel has no installation record here.")
        return
    rows = json.loads(manifest.read_text(encoding="utf-8"))
    other_plugins = [p for folder in ["plugins", "patchers"] for p in (game / "BepInEx" / folder).rglob("*.dll")
                     if p.resolve() != (game / PLUGIN / "CaptainDuel.dll").resolve()]
    for group, name, checksum in rows:
        path = target(roots, group, name)
        if not path.is_file():
            continue
        if other_plugins and group == "game" and not name.startswith(PLUGIN.as_posix() + "/"):
            continue
        if digest(path.read_bytes()) == checksum:
            path.unlink()
        else:
            print("Kept modified file", path)
    manifest.unlink()
    for directory in [roots["lord"], game / PLUGIN]:
        if directory.exists() and not any(directory.iterdir()):
            directory.rmdir()
    print("Removed Captain Duel.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=find_game())
    parser.add_argument("--loader", type=Path, help="Verified BepInEx 5.4.23.4 Windows x64 zip")
    parser.add_argument("--remove", action="store_true")
    args = parser.parse_args()
    try:
        if args.remove:
            remove(args.game.resolve())
        else:
            install(args.game.resolve(), args.loader)
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError, zipfile.BadZipFile) as error:
        sys.exit(str(error))
