"""Build or install the experimental continuous terrain editor plugin."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Shared.game import (
    GAME_NAME, MANAGED, NATIVE_SHA256, NO_WINDOW,
    find_game, find_installed_game, framework_dir, hidden_stdio, ps_quote,
)

EXTRA_MANAGED = ("UnityEngine", "UnityEngine.IMGUIModule", "UnityEngine.InputLegacyModule")
CORE_REFS = ("BepInEx.dll", "0Harmony.dll")
REQUIRED_FILES = tuple("BepInEx/core/" + name for name in CORE_REFS)


def compile_plugin(data, core, assembly):
    managed = data / "Managed"
    references = [core / name for name in CORE_REFS]
    references += [managed / (name + ".dll") for name in (*MANAGED, *EXTRA_MANAGED)]
    for reference in references:
        if not reference.is_file():
            raise FileNotFoundError("Missing dependency: " + str(reference))
    folder = Path(__file__).resolve().parent
    sources = [folder / "EditorPlugin.cs", folder / "TerrainDocument.cs"]
    compiler = framework_dir() / "csc.exe"
    with hidden_stdio(encoding="utf-8") as stdio:
        subprocess.run([str(compiler), "/nologo", "/utf8output", "/target:library", "/unsafe", "/platform:x64",
                        "/r:System.Web.Extensions.dll", "/out:" + str(assembly)] +
                       ["/r:" + str(reference) for reference in references] +
                       [str(source) for source in sources], check=True, creationflags=NO_WINDOW, **stdio)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path)
    parser.add_argument("--install", action="store_true", help="Install into the existing BepInEx plugins directory.")
    parser.add_argument("--remove", action="store_true", help="Remove this plugin only.")
    parser.add_argument("--output", type=Path, help="Keep the compiled plugin at this path.")
    args = parser.parse_args()
    if args.install and args.remove:
        parser.error("Choose install or remove.")
    plugin_rel = Path("BepInEx/plugins/LargeTerrainEditor.dll")
    if args.game:
        game = args.game.resolve()
    elif args.remove:
        script = Path(__file__).resolve()
        game = find_installed_game(
            (plugin_rel,),
            extra_managed=EXTRA_MANAGED,
            required_files=REQUIRED_FILES,
            command_hint=f"py -3 -B {ps_quote(script)} --remove",
        ).resolve()
    else:
        game = find_game(extra_managed=EXTRA_MANAGED, required_files=REQUIRED_FILES).resolve()
    target = game / plugin_rel
    if args.remove:
        target.unlink(missing_ok=True)
        print("Removed", target)
        return
    data = game / (GAME_NAME + "_Data")
    native = data / "Plugins/x86_64/CrusaderDE.dll"
    if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
        parser.error("The terrain editor requires the supported Crusader DE 2.8.2 build.")
    core = game / "BepInEx/core"
    with tempfile.TemporaryDirectory(prefix="large-terrain-plugin-") as temporary:
        assembly = Path(temporary) / "LargeTerrainEditor.dll"
        compile_plugin(data, core, assembly)
        print("Compiled continuous terrain editor plugin.")
        if args.output:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(assembly, args.output)
            print("Saved", args.output.resolve())
        if args.install:
            target.parent.mkdir(parents=True, exist_ok=True)
            staged = target.with_suffix(".dll.new")
            shutil.copyfile(assembly, staged)
            os.replace(staged, target)
            print("Installed", target)
            print("Large Terrain Editor 0.2.0 is ready for the next game launch. Open Map Editor and press F8.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
