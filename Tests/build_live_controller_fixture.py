"""Build candidate binaries and run registration checks without starting the game."""

import argparse
import hashlib
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Mods.CaptainDuel.setup import build
from Shared.game import GAME_NAME, MANAGED, ROOT, api_sources, find_game, framework_dir


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="New directory for the isolated fixture")
    parser.add_argument("--game", type=Path, default=find_game())
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir()
    game = args.game.resolve()
    data = game / (GAME_NAME + "_Data")
    helper = output / "BepInEx/plugins/CaptainDuel"
    helper.mkdir(parents=True)
    files = {("game", "BepInEx/core/" + name): (game / "BepInEx/core" / name).read_bytes()
             for name in ("BepInEx.dll", "0Harmony.dll")}
    build(data, files, helper)
    refs = [data / "Managed" / (name + ".dll") for name in MANAGED]
    framework = framework_dir()
    csc = [str(framework / "csc.exe"), "/nologo", "/platform:x64", "/optimize+"]

    def compile_to(path, sources, references=(), options=()):
        subprocess.run(csc + ["/out:" + str(path), *options] +
                       ["/r:" + str(item) for item in references] +
                       [str(item) for item in sources], check=True)

    sample_id = "sample.rush-keeper"
    local_config = output / "BepInEx/config/FrontierControllers"
    local_config.mkdir(parents=True)
    sample = local_config / (sample_id + ".dll")
    compile_to(sample, [ROOT / "Shared/FirstAI/LiveGranary.cs"], [helper / "CaptainPeer.exe", *refs],
               ["/target:library"])
    digest = hashlib.sha256(sample.read_bytes()).hexdigest()
    (local_config / "enabled.tsv").write_text(f"{sample_id}\t1\t{digest}\tThe Rush Keeper\n", encoding="utf-8")

    common = ROOT / "Mods/CaptainDuel"
    registry = common / "ControllerRegistry.cs"
    probe = output / "ControllerRegistrationProbe.exe"
    compile_to(probe, [ROOT / "Tests/ControllerRegistrationProbe.cs", registry])
    with tempfile.TemporaryDirectory(prefix="controller-registry-") as folder:
        subprocess.run([str(probe), str(sample), folder, str(data), str(helper / "CaptainPeer.exe")],
                       check=True, timeout=30)

    native = output / "LiveControllerNative.exe"
    compile_to(native, api_sources(online=True) + [ROOT / "Tests/LiveControllerNative.cs", registry] +
               [common / name for name in ("DuelWire.cs", "DuelState.cs", "LobbyFrames.cs", "SkirmishRoster.cs", "TeamMatch.cs")],
               refs, ["/unsafe", "/define:LIVE_CONTROLLERS"])
    guest = output / "GuestInstall"
    shutil.copytree(local_config, guest / "BepInEx/config/FrontierControllers")
    guest_peer = guest / "BepInEx/plugins/CaptainDuel/CaptainPeer.exe"
    guest_peer.parent.mkdir(parents=True)
    print("Built and validated isolated runtime in", output)
    print("The match runner owns the native launch.")
    print(f'& "{native}" "{data}" host "{helper / "CaptainPeer.exe"}" "{guest_peer}"')


if __name__ == "__main__":
    main()
