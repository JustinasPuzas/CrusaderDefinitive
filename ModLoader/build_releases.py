"""Build portable Windows releases from this checkout into dist/."""
from pathlib import Path
import os
import tempfile
import zipfile

from html import escape
from packages import FRONTIER_LORDS, LIBRARY, MARSHAL_CONTROLLER, ROOT, folder_page, library
from steam_scenarios import BUNDLE, Release
from Shared.game import api_sources


def files_in(folder, suffixes):
    return sorted(path for path in (ROOT / folder).rglob("*")
                  if path.is_file() and path.suffix.lower() in suffixes and "__pycache__" not in path.parts
                  and "modpage" not in path.relative_to(ROOT / folder).parts)


def frontier_pack(destination, lords):
    cards = []
    with zipfile.ZipFile(destination, "w", zipfile.ZIP_DEFLATED) as pack:
        for lord, description in FRONTIER_LORDS.items():
            folder = ROOT / "CustomLords" / lord
            for path in lords:
                if path.parent == folder:
                    pack.write(path, lord + "/" + path.name)
            for path in sorted((folder / "modpage").iterdir()):
                pack.write(path, "modpage/" + lord + "/" + path.name)
            url = escape(lord, quote=True)
            cards.append(f'<article><a href="{url}/index.html"><img src="{url}/portrait.jpg" alt=""><h2>{escape(lord)}</h2></a><p>{escape(description)}</p></article>')
        pack.writestr("modpage/index.html", '<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Frontier Lords</title><style>'
            'body{max-width:960px;margin:2rem auto;padding:0 1rem;background:#172125;color:#f3ebd8;font:18px/1.5 Georgia,serif}main{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,220px),1fr));gap:22px}img{display:block;width:100%}h2{font-size:1.3em;margin:.55em 0 .15em}p{margin:.25em 0}a{color:#e2be85}</style>'
            '<h1>Frontier Lords</h1><main>' + ''.join(cards) + '</main></html>')
    with zipfile.ZipFile(destination) as pack:
        if pack.testzip():
            raise IOError("Could not verify Frontier Lords.zip")


def build():
    from Mods.FrontierDefences.build import HERE as defence_dir, input_digest
    with zipfile.ZipFile(defence_dir / "Frontier Defences.zip") as plugin:
        if plugin.comment != input_digest() or plugin.testzip():
            raise ValueError("Rebuild the Frontier Defences plugin before packaging the Steam loader.")
    marshal = LIBRARY / MARSHAL_CONTROLLER
    captain = files_in("Mods/CaptainDuel", {".cs", ".py", ".md"})
    skirmish = files_in("Mods/PlayerSkirmish", {".cs", ".py", ".md", ".html"})
    terrain = files_in("Mods/LargeMaps", {".cs", ".py", ".md", ".ps1", ".cmd"})
    loader = [p for p in files_in("ModLoader", {".cs", ".py", ".md"})
              if not p.name.startswith("test_") and p.name != "build_releases.py"]
    loader += [p for p in (ROOT / "ModLoader/web").rglob("*") if p.is_file()]
    loader += files_in("Mods/FrontierDefences", {".cs", ".py", ".zip"})
    captain += [ROOT / "Mods/MarchMarshal" / name for name in ("Marshal.cs", "PeaceClock.cs")]
    with Release():
        loader.append(BUNDLE)
    shared = files_in("Shared", {".cs", ".py", ".zip", ".md"})
    lords = files_in("CustomLords", {".lordjson", ".aivjson", ".png"})
    page_dirs = [page for mod in library()[0] for page in
                 [mod.page, *(folder_page(lord / "modpage") for lord in mod.roster)]
                 if page and page.is_dir()]
    pages = [p for folder in page_dirs for p in folder.rglob("*") if p.is_file() and p.resolve() == p.absolute()]
    play = [ROOT / "Start Terra Adviser.cmd", ROOT / "Play Skirmish.cmd"]
    core = api_sources(offline=True) + [ROOT / "Shared/game.py", ROOT / "Shared/catalog.py", ROOT / "Shared/README.md"]
    release = ROOT / "dist"
    release.mkdir(exist_ok=True)

    def archive(stage, name, paths, base=ROOT):
        pending = stage / name
        with zipfile.ZipFile(pending, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as pack:
            for path in sorted(set(paths)):
                pack.write(path, path.relative_to(base).as_posix())
        with zipfile.ZipFile(pending) as pack:
            if pack.testzip() is not None:
                raise IOError("Could not verify " + name)

    with tempfile.TemporaryDirectory(dir=release) as temp:
        stage = Path(temp)
        frontier_pack(stage / "Frontier Lords.zip", lords)
        hard = ROOT / "CustomLords/Hard Lords"
        archive(stage, "Hard Lords.zip", [p for p in lords + pages if hard in p.parents], hard)
        archive(stage, "Captain player tool.zip", play + skirmish + core + [p for p in lords if hard in p.parents])
        controller = [p for p in skirmish if p.suffix in {".cs", ".py"}]
        archive(stage, "Captain Private Multiplayer.zip", captain + controller + shared + lords +
                [ROOT / "Start Terra Adviser.cmd", ROOT / "Install Captain Duel.cmd", ROOT / "Remove Captain Duel.cmd"])
        archive(stage, "Crusader Mod Loader - Steam.zip", play + loader + captain + terrain + shared + lords + pages +
                [p for p in skirmish if p.name != "Warden skirmish.html"] +
                [ROOT / name for name in ("Crusader Mod Loader.cmd", "Play Six Keeps 1600.cmd",
                                          "Edit Six Keeps 1600.cmd", "Play Six Keeps 3200.cmd",
                                          "Host Six Keeps Co-op.cmd", "Join Six Keeps Co-op.cmd")] + [marshal])
        for path in sorted(stage.iterdir()):
            os.replace(path, release / path.name)
            print(release / path.name)


if __name__ == "__main__":
    build()
