"""Package a verified six-seat battlefield with the existing private wide launcher."""
import argparse
import json
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

from probe import api_sources
from play_wide import prepare_lords
from Shared.game import ROOT
from Mods.LargeMaps.validate_human_ai import digest


HERE = Path(__file__).resolve().parent
RUNTIME_FILES = (
    "play_wide.py", "probe.py", "geometry.py", "wide_path.py", "wide_runtime.py", "wide_walls.py",
    "wide_ground_order.py",
    "landscapes.py", "thornwatch.py", "twinwall.py", "EditorProbe.cs", "EditorRoundTrip.cs",
    "TerrainDocument.cs", "NativeMapSession.cs", "NativeWidthProbe.cs", "WideSaveProbe.cs",
    "WideMapSections.cs", "WideMatchProbe.cs", "WideRuntime.cs", "WideWallSprites.cs",
    "WidePathProbe.cs", "GroundOrderProbe.cs", "ResourceBrushProbe.cs", "WideLandscapeReview.cs",
    "WidePlay.cs", "WideCoop.cs", "CoopCheckpoint.cs",
)


def bundle(candidate, output):
    metadata = json.loads((candidate / "plan.json").read_text(encoding="utf-8"))
    result = json.loads((candidate / "native.json").read_text(encoding="utf-8"))
    terrain = json.loads((candidate / "audit.json").read_text(encoding="utf-8"))
    if metadata["width"] != 1600 or metadata["humans"] != 2 or len(metadata["keeps"]) != 6:
        raise ValueError("This bundle is for a two-human and four-AI wide battlefield.")
    if terrain["failures"] or any(result["phase_codes"].get(s) != 0 for s in ("terrain", "seats", "reload", "routes")):
        raise ValueError("The native seat, route and terrain checks must pass before packaging.")
    title = metadata["title"]
    native = candidate / (title + ".map")
    if digest(native) != result["map_sha256"]:
        raise ValueError("Map identity differs from the native fixture.")
    source = [*(HERE / name for name in RUNTIME_FILES), *api_sources(offline=True, online=True),
              ROOT / "Shared/game.py", ROOT / "Shared/catalog.py"]
    for name in ("Blueprint", "Courtyard", "CastlePlans", "MatchPlan"):
        source.append(ROOT / "Mods/FrontierDefences" / (name + ".cs"))
    import tempfile
    with tempfile.TemporaryDirectory(prefix="wide-roster-package-") as temp:
        work = Path(temp)
        prepare_lords(work)
        for line in (work / "lords.txt").read_text(encoding="utf-8").splitlines():
            source.extend(Path(path) for path in line.split("\t"))
    with ZipFile(output, "x", compression=ZIP_DEFLATED, compresslevel=5) as archive:
        for file in dict.fromkeys(source):
            archive.write(file, file.relative_to(ROOT).as_posix())
        for filename in (native.name, "plan.json", "native.json", "keeps.txt", "seed.txt",
                         "landscape.txt", "terrain.log", "seats.log", "reload.log", "routes.log", "audit.json"):
            archive.write(candidate / filename, "Battlefield/" + filename)
        for name, argument in (("Play solo", ""), ("Host LAN co-op", " --host"), ("Join LAN co-op", " --join")):
            archive.writestr(name + ".cmd", "@echo off\r\n"
                'pushd "%~dp0"\r\n'
                "py -3 -B Mods\\LargeMaps\\play_wide.py --candidate Battlefield" + argument + " %*\r\n"
                "set RUN_RESULT=%errorlevel%\r\npopd\r\n"
                "if not %RUN_RESULT%==0 pause\r\nexit /b %RUN_RESULT%\r\n")
        archive.writestr("Read me.txt", f"""{title}

For Windows, Python 3 and Stronghold Crusader DE 2.8.2.
Extract the full ZIP. The .cmd launchers open the project's wide tactical
runtime. The map belongs in the Battlefield folder beside the launcher.

Play solo gives the second allied keep to the Captain.
For two players on the same LAN use matching copies of this ZIP. The host
opens Host LAN co-op.cmd and shares the printed invite with the ally.
The ally runs Join LAN co-op.cmd and enters that invite.
The LAN session and tactical saves are independent of the Steam lobby.

March armies in short orders along the marked roads. Reissue the order
if a soldier stalls. The two-seat test used these short orders to cross
the map and resume a synchronized checkpoint.

The four opposing player starts use the existing wide custom roster.
The audit, seat logs and native route evidence are in Battlefield.
""")
    with ZipFile(output) as archive:
        if archive.testzip() is not None:
            raise OSError("The resulting ZIP failed integrity checks.")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("candidate", type=Path)
    p.add_argument("output", type=Path)
    args = p.parse_args()
    bundle(args.candidate.resolve(), args.output.resolve())
