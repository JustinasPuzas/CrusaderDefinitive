"""Build portable Windows releases from this checkout into dist/."""
import argparse
from pathlib import Path
import os
import tempfile
import zipfile

from packages import ROOT, folder_page, library
from steam_scenarios import BUNDLE, Release
from Shared.game import api_sources
from build_loader_update import build as build_update


def files_in(folder, suffixes):
    return sorted(path for path in (ROOT / folder).rglob("*")
                  if path.is_file() and path.suffix.lower() in suffixes and "__pycache__" not in path.parts
                  and "modpage" not in path.relative_to(ROOT / folder).parts)


def build(update_source=None):
    captain = files_in("Mods/CaptainDuel", {".cs", ".py", ".md"})
    skirmish = files_in("Mods/PlayerSkirmish", {".cs", ".py", ".md", ".html"})
    terrain = files_in("Mods/LargeMaps", {".cs", ".py", ".md", ".ps1", ".cmd"})
    terrain += [ROOT / "Mods/FrontierDefences" / (name + ".cs")
                for name in ("Blueprint", "Courtyard", "CastlePlans", "MatchPlan")]
    loader = [p for p in files_in("ModLoader", {".cs", ".py", ".md"})
              if not p.name.startswith(("test_", "build_"))]
    loader.append(ROOT / "ModLoader/loader-release.json")
    loader += [p for p in (ROOT / "ModLoader/web").rglob("*") if p.is_file()]
    captain += [ROOT / "Mods/MarchMarshal" / name for name in ("Marshal.cs", "PeaceClock.cs")]
    with Release():
        loader.append(BUNDLE)
    shared = files_in("Shared", {".cs", ".py", ".zip", ".md"})
    shared.append(ROOT / "Shared/FirstAI/index.html")
    lords = files_in("CustomLords", {".lordjson", ".aivjson", ".png"})
    page_dirs = [page for mod in library()[0] for page in
                 [mod.page, *(folder_page(lord / "modpage") for lord in mod.roster)]
                 if page and page.is_dir()]
    pages = [p for folder in page_dirs for p in folder.rglob("*") if p.is_file() and p.resolve() == p.absolute()]
    play = [ROOT / "Start Terra Adviser.cmd", ROOT / "Play Skirmish.cmd"]
    core = api_sources(offline=True) + [ROOT / "Shared/game.py", ROOT / "Shared/catalog.py", ROOT / "Shared/README.md"]
    release = ROOT / "dist"
    release.mkdir(exist_ok=True)

    def archive(stage, name, paths, base=ROOT, catalog=None):
        pending = stage / name
        with zipfile.ZipFile(pending, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as pack:
            for path in sorted(set(paths)):
                pack.write(path, path.relative_to(base).as_posix())
            if catalog:
                pack.writestr("ModLoader/update-source.txt", catalog.strip() + "\n")
        with zipfile.ZipFile(pending) as pack:
            if pack.testzip() is not None:
                raise IOError("Could not verify " + name)

    with tempfile.TemporaryDirectory(dir=release) as temp:
        stage = Path(temp)
        hard = ROOT / "CustomLords/Hard Lords"
        archive(stage, "Hard Lords.zip", [p for p in lords + pages if hard in p.parents], hard)
        archive(stage, "Captain player tool.zip", play + skirmish + core + [p for p in lords if hard in p.parents])
        steam = play + loader + captain + terrain + shared + lords + pages + [
            p for p in skirmish if p.name != "Warden skirmish.html"
        ] + [
            ROOT / name for name in ("Crusader Mod Loader.cmd", "Play Six Keeps 1600.cmd",
                                    "Edit Six Keeps 1600.cmd", "Play Six Keeps 3200.cmd",
                                    "Host Six Keeps Co-op.cmd", "Join Six Keeps Co-op.cmd")
        ]
        archive(stage, "Crusader Mod Loader - Steam.zip", steam, catalog=update_source)
        archive(stage, "Frontier Lords.zip", steam, catalog=update_source)
        archive(stage, "Captain Private Multiplayer.zip", steam + [
            ROOT / "Install Captain Duel.cmd", ROOT / "Remove Captain Duel.cmd"
        ], catalog=update_source)
        for path in sorted(stage.iterdir()):
            os.replace(path, release / path.name)
            print(release / path.name)
    for path in build_update(release / "loader-updates"):
        print(path)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--update-source", help="Project-controlled direct HTTPS update catalog for the portable release")
    build(parser.parse_args().update_source)
