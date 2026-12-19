"""Build portable Windows releases from this checkout into dist/."""
import argparse
from pathlib import Path
import os
import sys
import tempfile
import zipfile

_HERE = Path(__file__).resolve().parent
if str(_HERE) not in sys.path:
    sys.path.insert(0, str(_HERE))

from packages import ROOT, folder_page, library
from steam_scenarios import BUNDLE, Release
from Shared.game import api_sources


def _is_regular_file(path):
    return path.is_file() and path.resolve() == path.absolute()


def files_in(folder, suffixes):
    base = ROOT / folder
    return sorted(
        path
        for path in base.rglob("*")
        if _is_regular_file(path)
        and path.suffix.lower() in suffixes
        and "__pycache__" not in path.parts
        and "modpage" not in path.relative_to(base).parts
    )


def _require_regular_files(paths):
    missing = [str(path) for path in paths if not _is_regular_file(path)]
    if missing:
        raise FileNotFoundError("Missing or linked release source files: " + ", ".join(missing))
    return paths


def build(output_dir=None, *, quiet=False):
    captain = files_in("Mods/CaptainDuel", {".cs", ".py", ".md"})
    skirmish = files_in("Mods/PlayerSkirmish", {".cs", ".py", ".md", ".html"})
    terrain = files_in("Mods/LargeMaps", {".cs", ".py", ".md", ".ps1", ".cmd"})
    terrain += _require_regular_files([
        ROOT / "Mods/FrontierDefences" / (name + ".cs")
        for name in ("Blueprint", "Courtyard", "CastlePlans", "MatchPlan")
    ])
    loader = [
        p for p in files_in("ModLoader", {".cs", ".py", ".md"})
        if not p.name.startswith("test_") and p.name != "build_releases.py"
    ]
    loader += sorted(
        p for p in (ROOT / "ModLoader/web").rglob("*")
        if _is_regular_file(p) and "__pycache__" not in p.parts
    )
    captain += _require_regular_files([
        ROOT / "Mods/MarchMarshal" / name for name in ("Marshal.cs", "PeaceClock.cs")
    ])
    with Release():
        loader.append(_require_regular_files([BUNDLE])[0])
    shared = files_in("Shared", {".cs", ".py", ".zip", ".md"})
    lords = files_in("CustomLords", {".lordjson", ".aivjson", ".png"})
    page_dirs = [
        page
        for mod in library()[0]
        for page in [mod.page, *(folder_page(lord / "modpage") for lord in mod.roster)]
        if page and page.is_dir()
    ]
    pages = [p for folder in page_dirs for p in folder.rglob("*") if _is_regular_file(p)]
    play = _require_regular_files([ROOT / "Start Terra Adviser.cmd", ROOT / "Play Skirmish.cmd"])
    core = _require_regular_files(
        api_sources(offline=True) + [
            ROOT / "Shared/game.py",
            ROOT / "Shared/headless.py",
            ROOT / "Shared/catalog.py",
            ROOT / "Shared/README.md",
        ]
    )
    release = Path(output_dir).resolve() if output_dir is not None else (ROOT / "dist")
    release.mkdir(parents=True, exist_ok=True)

    def archive(stage, name, paths, base=ROOT):
        pending = stage / name
        seen_members = set()
        with zipfile.ZipFile(pending, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as pack:
            for path in sorted(set(paths)):
                if not _is_regular_file(path):
                    raise FileNotFoundError("Missing or linked archive source: " + str(path))
                member = path.relative_to(base).as_posix()
                member_key = member.casefold()
                if member_key in seen_members:
                    raise ValueError("Duplicate archive member path: " + member)
                seen_members.add(member_key)
                pack.write(path, member)
        with zipfile.ZipFile(pending) as pack:
            if pack.testzip() is not None:
                raise IOError("Could not verify " + name)

    built = {}
    with tempfile.TemporaryDirectory(dir=release) as temp:
        stage = Path(temp)
        hard = ROOT / "CustomLords/Hard Lords"
        archive(stage, "Hard Lords.zip", [p for p in lords + pages if hard in p.parents], hard)
        archive(stage, "Captain player tool.zip", play + skirmish + core + [p for p in lords if hard in p.parents])
        launchers = _require_regular_files([
            ROOT / name
            for name in (
                "Crusader Mod Loader.cmd",
                "Play Six Keeps 1600.cmd",
                "Edit Six Keeps 1600.cmd",
                "Play Six Keeps 3200.cmd",
                "Host Six Keeps Co-op.cmd",
                "Join Six Keeps Co-op.cmd",
            )
        ])
        steam = (
            play + loader + captain + terrain + shared + lords + pages
            + [p for p in skirmish if p.name != "Warden skirmish.html"]
            + launchers
        )
        archive(stage, "Crusader Mod Loader - Steam.zip", steam)
        archive(stage, "Frontier Lords.zip", steam)
        archive(
            stage,
            "Captain Private Multiplayer.zip",
            steam + _require_regular_files([
                ROOT / "Install Captain Duel.cmd",
                ROOT / "Remove Captain Duel.cmd",
            ]),
        )
        for path in sorted(stage.iterdir()):
            dest = release / path.name
            os.replace(path, dest)
            built[path.name] = dest
            if not quiet:
                print(dest)
    return built


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=None, help="Destination directory for built release archives (defaults to dist/)")
    args = parser.parse_args(argv)
    build(output_dir=args.output)


if __name__ == "__main__":
    main()
