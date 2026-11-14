"""Build the two-PC Steam lobby package for Six Keeps Crossing, seed 42."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile

from play_wide import prepare_lords, sites, terrain
from probe import compile_engine
from generate import generate
from Shared.catalog import custom_lords
from Shared.game import GAME_NAME, ROOT, find_game, framework_dir, NATIVE_SHA256
from Shared.bepinex import get_loader

TITLE = "Six Keeps Crossing 1600"
HERE = Path(__file__).resolve().parent


def build(game, stage):
    data = game / (GAME_NAME + "_Data")
    if hashlib.sha256((data / "Plugins/x86_64/CrusaderDE.dll").read_bytes()).hexdigest() != NATIVE_SHA256:
        raise ValueError("This build needs Stronghold Crusader DE 2.8.2.")
    stage.mkdir(parents=True, exist_ok=True)
    plugin = stage / "game/BepInEx/plugins/SixKeepsSteam"
    plugin.mkdir(parents=True, exist_ok=True)
    for (_, name), payload in get_loader().items():
        target = stage / "game" / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(payload)
    names = ["The Captain - Local Duel", "The Iron Warden", "The Kestrel", "The Sapper", "The March Marshal"]
    by_name = {lord.profile.stem: lord for lord in custom_lords()}
    with tempfile.TemporaryDirectory(prefix="six-keeps-steam-") as tmp:
        work = Path(tmp)
        exe = compile_engine(data, work, expanded=True, navigation=True, window=True)
        prepare_lords(work)
        (work / "seed.txt").write_text("42", encoding="ascii")
        (work / "keeps.txt").write_text("".join(f"{x} {y}\n" for x, y in sites(42,1600)), encoding="ascii")
        (work / "terrain.txt").write_text("".join(" ".join(map(str,s))+"\n" for s in terrain(42,1600)), encoding="ascii")
        def run(mode):
            subprocess.run([str(exe), str(data), str(work), mode], cwd=work, check=True, timeout=240)
        run("match-1600-write")
        run("match-1600-keeps")
        run("coop-map")
        shutil.copyfile(exe, plugin / "SixKeeps.exe")
        for name in ["wide-runtime.bin", "coop.map", "seed.txt", "keeps.txt"]:
            shutil.copyfile(work / name, plugin / name)
    generate(game, stage / "profile/Maps", "2v4", 42, title=TITLE)
    lines = []
    for index, name in enumerate(names):
        lord = by_name[name]
        # The LAN handshake also fingerprints its optional solo ally (slot two).
        for asset in [lord.profile, lord.castles[0]]:
            dest = plugin / "lords" / name / asset.name
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(asset, dest)
        lines.append("lords/"+name+"/"+lord.profile.name+"\t"+"lords/"+name+"/"+lord.castles[0].name)
        if index:
            shutil.copytree(lord.profile.parent, stage / "profile/CustomLords" / name, dirs_exist_ok=True,
                            ignore=shutil.ignore_patterns("modpage"))
    (plugin / "roster.txt").write_text("\n".join(lines), encoding="utf-8")
    finish_package(data, stage)


def finish_package(data, stage):
    plugin = stage / "game/BepInEx/plugins/SixKeepsSteam"
    compile_plugin(data, stage / "game/BepInEx/core", plugin / "SixKeepsSteam.dll")
    # The briefing is local UI text and does not affect compatibility between players.
    files = sorted(p for p in plugin.rglob("*") if p.is_file() and p.name not in ("release.txt", "SixKeepsBriefing.dll"))
    release = hashlib.sha256(b"".join(hashlib.sha256(p.read_bytes()).digest() for p in files)).hexdigest()
    (plugin / "release.txt").write_text(release, encoding="ascii")
    add_briefing(data, stage)
    for name in ["Install Six Keeps.cmd", "Install Six Keeps.ps1", "Steam Co-op.md"]:
        shutil.copyfile(HERE / name, stage / name)
    (stage / "manifest.json").write_text(json.dumps({p.relative_to(stage).as_posix():hashlib.sha256(p.read_bytes()).hexdigest()
        for sub in ["game","profile"] for p in (stage/sub).rglob("*") if p.is_file()},indent=2),encoding="ascii")


def add_briefing(data, stage):
    folder = stage / "game/BepInEx/plugins/SixKeepsSteam"
    compile_plugin(data, stage / "game/BepInEx/core", folder / "SixKeepsBriefing.dll", [HERE/"SixKeepsBriefing.cs"])


def compile_plugin(data, core, output, sources=None):
    refs = [core / "BepInEx.dll", core / "0Harmony.dll"]
    refs += [data / "Managed" / (s+".dll") for s in ["Assembly-CSharp","UnityEngine",
        "UnityEngine.CoreModule","UnityEngine.IMGUIModule","UnityEngine.InputLegacyModule","Noesis.NoesisGUI","com.rlabrecque.steamworks.net"]]
    subprocess.run([str(framework_dir()/"csc.exe"),"/nologo","/target:library","/optimize+","/out:"+str(output)] +
                   ["/r:"+str(r) for r in refs] +
                   [str(p) for p in (sources or [HERE/"SteamWideLobby.cs", HERE/"SteamWideBridge.cs",
                                                 ROOT/"Shared/Online/SteamLobby.cs"])],check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--game", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="six-keeps-release-") as folder:
        stage = Path(folder)
        build(args.game or find_game(), stage)
        args.output.parent.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(args.output, "w", zipfile.ZIP_DEFLATED) as archive:
            for path in sorted(stage.rglob("*")):
                if path.is_file():
                    archive.write(path, path.relative_to(stage))
