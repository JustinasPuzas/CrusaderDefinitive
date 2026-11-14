"""Compile the Frontier Lords lobby plugin and its isolated native castle survey."""
from pathlib import Path
import hashlib
import subprocess
import sys
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir

HERE = Path(__file__).resolve().parent
FILES = ("FrontierDefences.dll", "CastleSurvey.exe")


def input_digest():
    paths = [*HERE.glob("*.cs"), Path(__file__), *api_sources(offline=True), HERE.parents[1] / "Shared/Online/SteamLobby.cs"]
    digest = hashlib.sha256()
    for path in sorted(paths):
        digest.update(path.relative_to(HERE.parents[1]).as_posix().encode())
        digest.update(path.read_bytes().replace(b"\r\n", b"\n"))
    return digest.hexdigest().encode("ascii")


def build(output, game):
    output.mkdir(parents=True, exist_ok=True)
    managed = game / (GAME_NAME + "_Data/Managed")
    refs = [managed / (name + ".dll") for name in MANAGED]
    compiler = [str(framework_dir() / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64"]
    for name, sources, extra, flags in (
        (FILES[1], ["Survey.cs", "MatchPlan.cs", "Blueprint.cs", "Courtyard.cs", "CastlePlans.cs"],
         [framework_dir() / "System.Web.Extensions.dll"], []),
        (FILES[0], ["FrontierPlugin.cs", "MatchPlan.cs"],
         [game / "BepInEx/core" / n for n in ("BepInEx.dll", "0Harmony.dll")] +
         [managed / (n + ".dll") for n in ("UnityEngine", "com.rlabrecque.steamworks.net")], ["/target:library"]),
    ):
        files = [HERE / s for s in sources]
        if name == FILES[1]:
            files += api_sources(offline=True)
        else:
            files.append(HERE.parents[1] / "Shared/Online/SteamLobby.cs")
        subprocess.run(compiler + flags + ["/out:" + str(output / name)] +
                       ["/r:" + str(r) for r in refs + extra] + list(map(str, files)), check=True)
    with zipfile.ZipFile(HERE / "Frontier Defences.zip", "w", zipfile.ZIP_DEFLATED) as z:
        for name in FILES:
            z.write(output / name, name)
        z.comment = input_digest()


if __name__ == "__main__":
    build(Path(sys.argv[1]), find_game())
