"""Build the Six Keeps Steam lobby maps and their full-width battlefields."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile

from play_wide import prepare_lords, write_plan
from Mods.LargeMaps.landscapes import WIDE_LANDSCAPES, STEAM_SCENARIOS
from probe import compile_engine, wide_environment
from generate import generate
from wide_path import build_path_plan
from Shared.catalog import custom_lords
from Shared.game import GAME_NAME, MANAGED, NO_WINDOW, ROOT, find_game, framework_dir, NATIVE_SHA256, hidden_stdio
from Shared.bepinex import get_loader

TITLE = "Six Keeps Crossing 1600"
HERE = Path(__file__).resolve().parent
EXTRA_MANAGED = (
    "UnityEngine", "UnityEngine.ImageConversionModule", "UnityEngine.IMGUIModule",
    "UnityEngine.InputLegacyModule", "com.rlabrecque.steamworks.net",
)


def build(game, stage, previous=None):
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
        def run(mode):
            with hidden_stdio(encoding="utf-8") as stdio:
                subprocess.run([str(exe), str(data), str(work), mode], cwd=work, check=True, timeout=240,
                               env=wide_environment(), creationflags=NO_WINDOW, **stdio)
        shutil.copyfile(exe, plugin / "SixKeeps.exe")
        current_runtime = (work / "wide-runtime.bin").read_bytes()
        # Older checkpoints replay their order history using their original native rules.
        previous = previous or ROOT / "ModLoader/resources/Six Keeps Steam 1600.zip"
        with zipfile.ZipFile(previous) as archive:
            stable_runtime = archive.read((plugin / "wide-runtime.bin").relative_to(stage).as_posix())
        (plugin / "wide-runtime.bin").write_bytes(stable_runtime)
        native = data / "Plugins/x86_64/CrusaderDE.dll"
        legacy_plan = work / "legacy.bin"
        build_path_plan(native,legacy_plan,wall_placement=False)
        if legacy_plan.read_bytes() != stable_runtime:
            raise ValueError("Legacy Steam runtime differs from the published checkpoint rules.")
        build_path_plan(native,plugin / "wide-runtime-alt.bin",arena=0x20000000,wall_placement=False)
        markers = stage / "profile/Maps"
        markers.mkdir(parents=True, exist_ok=True)
        for style, seed in {"classic":42, **STEAM_SCENARIOS}.items():
            title = TITLE if style=="classic" else WIDE_LANDSCAPES[style] + " 1600"
            dest = plugin if style=="classic" else plugin / "maps" / style
            dest.mkdir(parents=True, exist_ok=True)
            marker = markers / (title+".map")
            prepare_lords(work, style)
            (work / "wide-runtime.bin").write_bytes(current_runtime if style == "twinwall" else stable_runtime)
            if style == "twinwall":
                build_path_plan(native,dest / "wide-runtime-alt.bin",arena=0x20000000)
                (dest / "wide-runtime.bin").write_bytes(current_runtime)
                for castle in ("Warden Keep.aivjson", "Kestrel Keep.aivjson", "North Wing.aivjson", "South Wing.aivjson"):
                    shutil.copyfile(work / castle, dest / castle)
            if previous:
                # Rebuilding a native map changes its bytes and invalidates an
                # existing paired checkpoint. Reuse each previously shipped seed.
                with zipfile.ZipFile(previous) as archive:
                    seed_path=(dest/"seed.txt").relative_to(stage).as_posix()
                    if seed_path in archive.namelist() and int(archive.read(seed_path))==seed:
                        files = [dest/name for name in ("coop.map","keeps.txt","seed.txt")]
                        if style!="classic":
                            files.append(dest/"landscape.txt")
                        for file in [marker,*files]:
                            file.write_bytes(archive.read(file.relative_to(stage).as_posix()))
                        if style == "twinwall":
                            for name in ("keeps.txt","seed.txt","landscape.txt"):
                                shutil.copyfile(dest / name,work / name)
                            shutil.copyfile(dest / "coop.map",work / "six-keeps.map")
                            run("match-1600-castle")
                            run("match-1600-castle-load")
                        continue
            write_plan(work, seed, 1600, style)
            run("match-1600-write")
            run("match-1600-keeps")
            if style=="thornwatch":
                run("match-1600-approaches")
            if style!="classic":
                run("match-1600-crossing" if style=="thornwatch" else "match-1600-native")
                run("match-1600-resume")
            run("coop-map")
            if style == "twinwall":
                shutil.copyfile(work / "coop.map", work / "six-keeps.map")
                run("match-1600-castle")
                run("match-1600-castle-load")
            for name in ["coop.map", "seed.txt", "keeps.txt", "landscape.txt"]:
                shutil.copyfile(work / name, dest / name)
            generate(game, markers, "2v4", seed, title=title, landscape=style)
    (plugin / "scenarios.txt").write_text("".join(f"{WIDE_LANDSCAPES[s]} 1600\t{s}\n" for s in STEAM_SCENARIOS),encoding="ascii")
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
    add_frontier(plugin)

    finish_package(data, stage)


def add_frontier(plugin):
    from ModLoader.packages import FRONTIER_LORDS
    available = {lord.profile.stem: lord for lord in custom_lords()}
    lines = []
    for name in FRONTIER_LORDS:
        lord = available[name]
        paths = []
        for source in (lord.profile, lord.castles[0]):
            relative = Path("lords") / name / source.name
            dest = plugin / relative
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, dest)
            paths.append(relative.as_posix())
        lines.append("\t".join(paths))
    (plugin / "frontier.txt").write_text("\n".join(lines), encoding="utf-8")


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
    refs += [data / "Managed" / (s + ".dll") for s in (*MANAGED, *EXTRA_MANAGED)]
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run([str(framework_dir()/"csc.exe"),"/nologo","/utf8output","/target:library","/optimize+","/out:"+str(output)] +
                       ["/r:"+str(r) for r in refs] +
                       [str(p) for p in (sources or [HERE/"SteamWideLobby.cs", HERE/"SteamWideBridge.cs", HERE/"SteamWallArt.cs", HERE/"WideDefences.cs",
                                                     ROOT/"Shared/Online/SteamLobby.cs"])],
                       check=True, creationflags=NO_WINDOW, **stdio)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--previous", type=Path, help="Retain existing scenarios and lobby markers from this release")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="six-keeps-release-") as folder:
        stage = Path(folder)
        build(args.game or find_game(extra_managed=EXTRA_MANAGED), stage, args.previous)
        args.output.parent.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(args.output, "w", zipfile.ZIP_DEFLATED) as archive:
            for path in sorted(stage.rglob("*")):
                if path.is_file():
                    archive.write(path, path.relative_to(stage))


if __name__ == "__main__":
    main()
