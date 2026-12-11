"""Stage a Six Keeps helper update from a source snapshot, preserving published maps."""
import argparse
import hashlib
import importlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile


ROOT = Path(__file__).resolve().parents[2]


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def stage_helpers(destination, game, previous, expected, accepted=None):
    previous = previous.resolve(strict=True)
    game = game.resolve(strict=True)
    destination = destination.resolve()
    # This command creates a candidate. Promotion and installation belong to the lead.
    destination.mkdir(parents=True, exist_ok=False)
    if digest(previous) != expected:
        raise ValueError("The previous scenario archive differs from the specified hash.")
    acceptance = json.loads(accepted.read_text(encoding="utf-8")) if accepted else None
    if acceptance:
        for item in acceptance["files"]:
            if digest(ROOT / item["path"]) != item["sha256"]:
                raise ValueError("A canonical input differs from the frozen controller: " + item["path"])
    source = destination / "source"
    for folder in ("Shared", "Mods/LargeMaps", "Mods/FrontierDefences", "Mods/PlayerSkirmish"):
        for path in sorted((ROOT / folder).rglob("*")):
            if not path.is_file() or path.suffix not in {".cs", ".py", ".zip"} or "__pycache__" in path.parts:
                continue
            target = source / path.relative_to(ROOT)
            target.parent.mkdir(parents=True, exist_ok=True)
            data = path.read_bytes()
            target.write_bytes(data)
            if path.read_bytes() != data:
                raise ValueError("A source changed while taking the snapshot: " + str(path))
    if acceptance:
        for item in acceptance["files"]:
            target = source / item["path"]
            if target.is_file() and digest(target) != item["sha256"]:
                raise ValueError("A frozen input changed while taking the snapshot: " + item["path"])
    # Shared geometry must use the expanded world's bounds. Derive a wide-only
    # contract in the snapshot, keeping the accepted ordinary source intact.
    world = source / "Shared/Game/GameWorld.cs"
    original_world = digest(world)
    contract = world.read_text(encoding="utf-8")
    declaration = "public const int NativeWidth = 800;"
    if contract.count(declaration) != 1:
        raise ValueError("Review the shared world contract before deriving wide bounds.")
    world.write_text(contract.replace(declaration, "public const int NativeWidth = WideRuntime.Width;"), encoding="utf-8")
    adaptations = {"Shared/Game/GameWorld.cs": dict(original_sha256=original_world,
                    derived_sha256=digest(world), change="NativeWidth bound to WideRuntime.Width in the wide snapshot")}

    # Import the frozen copy in this command's fresh Python process.
    sys.path[:0] = [str(source / "Mods/LargeMaps"), str(source)]
    probe = importlib.import_module("probe")
    builder = importlib.import_module("steam_build")
    game_api = importlib.import_module("Shared.game")
    bepinex = importlib.import_module("Shared.bepinex")
    data = game / (game_api.GAME_NAME + "_Data")
    if digest(data / "Plugins/x86_64/CrusaderDE.dll") != game_api.NATIVE_SHA256:
        raise ValueError("This build requires the supported Crusader DE 2.8.2 native module.")
    package = destination / "package"
    package.mkdir()
    with zipfile.ZipFile(previous) as archive:
        for entry in archive.infolist():
            target = (package / entry.filename).resolve()
            if package not in target.parents:
                raise ValueError("Invalid scenario archive path: " + entry.filename)
        archive.extractall(package)
    build = destination / "build"
    build.mkdir()
    core = build / "core"
    core.mkdir()
    for (_, name), payload in bepinex.get_loader().items():
        if name.startswith("BepInEx/core/"):
            (core / Path(name).name).write_bytes(payload)

    commands = []
    run = subprocess.run

    def compile_only(command, *args, **kwargs):
        if Path(command[0]).name.lower() != "csc.exe":
            raise ValueError("Helper staging only permits compiler subprocesses.")
        inputs = [Path(arg) for arg in command if str(arg).endswith(".cs") and Path(arg).is_file()]
        sources = {path.relative_to(source).as_posix(): digest(path) for path in inputs}
        references = {str(Path(arg[3:])): digest(Path(arg[3:])) for arg in command
                      if str(arg).startswith("/r:") and Path(arg[3:]).is_file()}
        result = run(command, *args, **kwargs)
        if any(digest(source / name) != signature for name, signature in sources.items()):
            raise ValueError("A source changed during compilation.")
        commands.append(dict(arguments=list(map(str, command)), sources=sources, references=references))
        return result

    subprocess.run = compile_only
    try:
        exe = probe.compile_engine(data, build, expanded=True, navigation=True, window=True, width=1600)
        plugin = package / "game/BepInEx/plugins/SixKeepsSteam"
        shutil.copyfile(exe, plugin / "SixKeeps.exe")
        builder.compile_plugin(data, core, plugin / "SixKeepsSteam.dll")
    finally:
        subprocess.run = run
    files = sorted(path for path in plugin.rglob("*")
                   if path.is_file() and path.name not in {"release.txt", "SixKeepsBriefing.dll"})
    release = hashlib.sha256(b"".join(bytes.fromhex(digest(path)) for path in files)).hexdigest()
    (plugin / "release.txt").write_text(release, encoding="ascii")
    manifest = {path.relative_to(package).as_posix(): digest(path)
                for folder in ("game", "profile") for path in (package / folder).rglob("*") if path.is_file()}
    (package / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="ascii")
    replacements = {"manifest.json", "game/BepInEx/plugins/SixKeepsSteam/SixKeeps.exe",
                    "game/BepInEx/plugins/SixKeepsSteam/SixKeepsSteam.dll",
                    "game/BepInEx/plugins/SixKeepsSteam/release.txt"}
    with zipfile.ZipFile(previous) as archive:
        for entry in archive.infolist():
            if not entry.is_dir() and entry.filename not in replacements:
                if archive.read(entry) != (package / entry.filename).read_bytes():
                    raise ValueError("A preserved scenario asset changed: " + entry.filename)
    output = destination / "Six Keeps Steam 1600 - candidate.zip"
    with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED) as archive:
        for path in sorted(package.rglob("*")):
            if path.is_file():
                archive.write(path, path.relative_to(package).as_posix())
    with zipfile.ZipFile(output) as archive:
        if archive.testzip():
            raise ValueError("The candidate scenario archive failed its integrity check.")
    snapshot = {path.relative_to(source).as_posix(): digest(path)
                for path in source.rglob("*") if path.is_file()}
    record = dict(status="unpromoted; native gameplay validation pending", canonical_root=str(ROOT),
                  source_snapshot=str(source), snapshot_files=snapshot,
                  accepted_controller_digest=acceptance["sourceDigest"] if acceptance else None,
                  wide_adaptations=adaptations,
                  previous=str(previous), previous_sha256=expected, game_native_sha256=game_api.NATIVE_SHA256,
                  commands=commands, outputs={name: manifest[name] for name in replacements if name in manifest},
                  release=release, package=str(output), package_sha256=digest(output),
                  preserved_asset_count=len(manifest) - 3)
    (destination / "sources.json").write_text(json.dumps(record, indent=2), encoding="utf-8")
    print(output)
    print("SHA256 " + record["package_sha256"])
    print(destination / "sources.json")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path, help="A new candidate staging directory")
    parser.add_argument("--game", required=True, type=Path)
    parser.add_argument("--previous", required=True, type=Path)
    parser.add_argument("--previous-sha256", required=True)
    parser.add_argument("--accepted-controller", type=Path, help="Frozen controller sources.json to verify before copying")
    args = parser.parse_args()
    stage_helpers(args.destination, args.game, args.previous, args.previous_sha256, args.accepted_controller)
