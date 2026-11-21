"""Compile the isolated building portrait candidate without launching Crusader."""

import argparse
import hashlib
from pathlib import Path
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Shared.game import GAME_NAME, MANAGED, NATIVE_SHA256, default_profile, find_game, framework_dir


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="new private candidate directory")
    args = parser.parse_args()
    game = find_game().resolve()
    output = args.output.resolve()
    if output.is_relative_to(game) or output.is_relative_to(default_profile().resolve()):
        parser.error("build outside the game and profile directories")
    data = game / (GAME_NAME + "_Data")
    core = game / "BepInEx/core"
    source = Path(__file__).with_name("BuildingOwnerPortrait.cs")
    managed = data / "Managed"
    if sha256(data / "Plugins/x86_64/CrusaderDE.dll") != NATIVE_SHA256:
        parser.error("expected DE 2.8.2")
    managed_hash = sha256(managed / "Assembly-CSharp.dll")
    if f'"{managed_hash}"' not in source.read_text(encoding="utf-8"):
        parser.error("managed assembly differs from the inspected build")

    output.mkdir(parents=True)
    candidate = output / "BuildingOwnerPortrait.dll"
    references = [core / "BepInEx.dll", core / "0Harmony.dll", core / "Mono.Cecil.dll"]
    references.extend(managed / (name + ".dll") for name in (*MANAGED, "UnityEngine"))
    subprocess.run([str(framework_dir() / "csc.exe"), "/nologo", "/target:library",
                    "/platform:x64", "/out:" + str(candidate),
                    *("/r:" + str(path) for path in references), str(source)],
                   cwd=output, check=True)
    print(f"{sha256(candidate)}  {candidate}")


if __name__ == "__main__":
    main()
