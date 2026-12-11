"""Build a loader-only ZIP and a catalog entry for the official release source."""
import argparse
import hashlib
import json
from pathlib import Path
import zipfile

from loader_release import HERE, current
from lobby_sync import atomic


def update_files():
    paths = [path for path in HERE.iterdir() if path.is_file()
             and (path.suffix in {".py", ".cs", ".md"} or path.name == "loader-release.json")
             and not path.name.startswith(("test_", "build_"))]
    for directory in ("web", "resources"):
        paths.extend(path for path in (HERE / directory).rglob("*")
                     if path.is_file() and path.absolute() == path.resolve())
    return sorted(paths)


def build(destination):
    info = current()
    destination.mkdir(parents=True, exist_ok=True)
    asset = destination / ("Crusader-Mod-Loader-" + info["version"] + ".zip")
    working = asset.with_suffix(".pending")
    with zipfile.ZipFile(working, "w", zipfile.ZIP_DEFLATED) as archive:
        for path in update_files():
            archive.write(path, "ModLoader/" + path.relative_to(HERE).as_posix())
    working.replace(asset)
    index = destination / "loader-catalog.json"
    records = json.loads(index.read_bytes())["releases"] if index.is_file() else []
    records = [entry for entry in records if entry["version"] != info["version"]]
    records.append(dict(info, archive=asset.name, bytes=asset.stat().st_size,
                        sha256=hashlib.sha256(asset.read_bytes()).hexdigest()))
    atomic(index, json.dumps({"schema": 1, "releases": records}, indent=2).encode())
    return asset, index


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    for output in build(parser.parse_args().destination):
        print(output)
