"""Install or disable the Frontier Lords pack on a Windows Crusader DE installation."""
import argparse
from pathlib import Path
import re
import subprocess
import sys
import zipfile

HERE = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
sys.path.insert(0, str(HERE.parents[1]))
from Shared.game import (
    ROOT, MANAGED, NO_WINDOW,
    api_sources, find_game_matches, find_installed_game, framework_dir, hidden_stdio, ps_quote, write_utf8_bootstrap,
)

LOADER_STORE = ".crusader-mod-loader"
CAPTAIN_OWNER = "captain"
PLUGIN = Path("BepInEx/plugins/CaptainDuel")
PLUGIN_FILES = ("CaptainDuel.dll", "CaptainPeer.exe", "adviser.py", "replay.html")
LOBBY_SESSION_FILE = Path(LOADER_STORE) / "lobby/session.json"


def parked_unit_path(owner, unit_name, store=LOADER_STORE):
    return Path(store) / "disabled" / owner / unit_name


ACTIVE_PLUGIN_FILES = tuple(PLUGIN / name for name in PLUGIN_FILES)
PARKED_PLUGIN_FILES = tuple(parked_unit_path(CAPTAIN_OWNER, PLUGIN) / name for name in PLUGIN_FILES)
FRONTIER_MARKER_FILES = ACTIVE_PLUGIN_FILES + PARKED_PLUGIN_FILES
EXTRA_MANAGED = ("UnityEngine", "UnityEngine.IMGUIModule", "UnityEngine.InputLegacyModule", "com.rlabrecque.steamworks.net")
PACKAGE_VERSION = re.search(r'const string PackageVersion = "([0-9]+\.[0-9]+\.[0-9]+)";',
                            (HERE / "DuelWire.cs").read_text(encoding="utf-8")).group(1)
PLUGIN_VERSION = PACKAGE_VERSION + ".0"


def build(data, files, stage, *, compile_command=None, lockstep=False):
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
    extra = [managed / (n + ".dll") for n in EXTRA_MANAGED]
    captain = [ROOT / "Mods/PlayerSkirmish" / (n + ".cs") for n in ["Captain", "Commands", "Orders", "Strategy", "Castle", "WarRoom", "Allies", "AllyDefenses", "Frontier", "FrontierEconomy", "FrontierEstate", "FrontierSettlement", "FrontierWorkforce", "CopperRecruitPlacementTrace", "FrontierRecruitPlacement", "FrontierRecruitPolicy", "FrontierSupport", "FrontierSiege", "FrontierCastleDefense", "FrontierTowerBattery", "FrontierGateApproach", "FrontierMoat", "FrontierWallWidth", "FrontierCastleLayers", "FrontierClearance", "FrontierResourcePerimeter", "FrontierWorkerGates", "FrontierShields", "FrontierCavalry", "FrontierRecording", "FrontierTacticalRecording", "ReplayEconomy", "FrontierFormation", "SteamReplay"]]
    peer_shim, peer_main = write_utf8_bootstrap(stage, "PeerMain")
    for name, refs, sources, options in [
        ("CaptainDuel.dll", game_refs + extra + libs, [HERE / n for n in ["Host.cs", "LocalAutosave.cs", "TeamGame.cs", "TeamMenu.cs", "TeamLeaderPicker.cs", "PickerSeats.cs", "PrivateLobby.cs", "SteamCaptain.cs", "SteamOrders.cs"]] + [ROOT / "Shared/Online/AuthenticatedLobby.cs"] + api_sources(online=True, steam=True), ["/target:library"]),
        ("CaptainPeer.exe", game_refs + [fw / "System.Web.Extensions.dll"], [HERE / "Peer.cs", peer_shim] + api_sources(online=True) + captain + [ROOT / "Mods/MarchMarshal" / n for n in ("Marshal.cs","PeaceClock.cs")], [peer_main]),
    ]:
        output = stage / name
        command = [str(fw / "csc.exe"), "/nologo", "/utf8output", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(output)]
        if lockstep and name == "CaptainPeer.exe":
            command.append("/define:HEADLESS_LOCKSTEP")
        command += options + ["/r:" + str(r) for r in refs]
        command.extend(str(s) for s in sources + [HERE / "DuelWire.cs", HERE / "DuelState.cs", HERE / "TeamMatch.cs",
                                                  HERE / "SkirmishRoster.cs", HERE / "LobbyFrames.cs"])
        if compile_command is not None:
            compile_command(command)
        else:
            with hidden_stdio(encoding="utf-8") as stdio:
                subprocess.run(command, check=True, creationflags=NO_WINDOW, **stdio)
        files["game", (PLUGIN / name).as_posix()] = output.read_bytes()
    files["game", (PLUGIN / "adviser.py").as_posix()] = (ROOT / "Mods/PlayerSkirmish/adviser.py").read_bytes()
    viewer = (ROOT / "Mods/PlayerSkirmish/replay.html").read_bytes()
    files["game", (PLUGIN / "replay.html").as_posix()] = viewer
    (stage / "replay.html").write_bytes(viewer)


def install(game, loader_path):
    sys.path.insert(0, str(ROOT / "ModLoader"))
    from manager import Installation
    from packages import frontier_lords
    Installation(game, loader=loader_path).change(frontier_lords(ROOT / "CustomLords"), True)
    print("Installed Frontier Lords", PACKAGE_VERSION, "in", game)


def remove(game):
    sys.path.insert(0, str(ROOT / "ModLoader"))
    from manager import Installation
    from packages import frontier_lords
    Installation(game).change(frontier_lords(ROOT / "CustomLords"), False)
    print("Disabled Frontier Lords; profiles and edits are parked for later use.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--loader", type=Path, help="Verified BepInEx 5.4.23.4 Windows x64 zip")
    parser.add_argument("--remove", action="store_true")
    args = parser.parse_args()
    script = Path(__file__).resolve()
    try:
        if args.game:
            game = args.game.resolve()
        else:
            pending = find_game_matches((LOBBY_SESSION_FILE,), require_managed=False)
            if pending:
                paths = ", ".join(str(p) for p in pending)
                raise ValueError(
                    "Restore your own mods in the loader before changing this lobby setup. "
                    "Pending lobby sync session(s): " + paths
                )
            elif args.remove:
                game = find_installed_game(
                    ACTIVE_PLUGIN_FILES,
                    extra_managed=EXTRA_MANAGED,
                    command_hint=f"py -3 -B {ps_quote(script)} --remove",
                ).resolve()
            else:
                game = find_installed_game(
                    FRONTIER_MARKER_FILES,
                    extra_managed=EXTRA_MANAGED,
                    command_hint=f"py -3 -B {ps_quote(script)}",
                ).resolve()
        if args.remove:
            remove(game)
        else:
            install(game, args.loader)
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError, zipfile.BadZipFile) as error:
        sys.exit(str(error))


if __name__ == "__main__":
    main()
