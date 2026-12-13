"""Build and run a private, offline practice skirmish on Crusader DE 2.8.2."""

import argparse
import hashlib
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1]))
from Shared.catalog import lord_files
from Shared.game import GAME_NAME, MANAGED, NATIVE_SHA256, api_sources, find_game, framework_dir


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, help="Crusader installation folder, if Steam discovery misses it")
    parser.add_argument("--name", default="The Reedkeeper", help="Name of the seat running FirstLord.cs")
    parser.add_argument("--opponent", type=Path, help="An exported custom-lord folder to run as a native CPU opponent")
    args = parser.parse_args()
    if not args.name.strip():
        parser.error("Give your controller a name.")

    opponent = []
    if args.opponent:
        assets = lord_files(args.opponent.resolve())
        if len(assets.castles) != 1:
            parser.error("Use a working copy of the opponent folder containing exactly one .aivjson for this test.")
        opponent = [str(assets.profile), str(assets.castles[0])]

    data = (args.game or find_game()).resolve() / (GAME_NAME + "_Data")
    native = data / "Plugins/x86_64/CrusaderDE.dll"
    if not native.is_file():
        parser.error("Game files are missing. Pass --game with the installation folder.")
    if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
        parser.error("This starter requires the supported Windows x64 Crusader DE 2.8.2 build.")

    framework = framework_dir()
    compiler = framework / "csc.exe"
    if not compiler.is_file():
        parser.error("The Windows x64 .NET Framework C# compiler is missing.")
    refs = [framework / "System.Web.Extensions.dll"]
    refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)

    with tempfile.TemporaryDirectory(prefix="crusader-first-ai-") as folder:
        work = Path(folder)
        exe = work / "FirstLord.exe"
        command = [str(compiler), "/nologo", "/unsafe", "/platform:x64", "/optimize+", "/out:" + str(exe)]
        command += ["/r:" + str(path) for path in refs]
        command += [str(path) for path in api_sources(offline=True)] + [str(HERE / "FirstLord.cs")]
        print("Starting a private offline practice match as " + args.name, flush=True)
        subprocess.run(command, cwd=work, check=True, timeout=60)
        subprocess.run([str(exe), str(data), str(work), args.name, *opponent], cwd=work, check=True, timeout=60)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, subprocess.CalledProcessError, subprocess.TimeoutExpired) as error:
        sys.exit(str(error))
