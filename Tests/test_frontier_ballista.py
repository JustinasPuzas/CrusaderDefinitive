"""Native tower batteries use suitable towers, paid crews and counter-siege targeting."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


class FrontierBallistaTest(unittest.TestCase):
    def test_native_mounted_ballistas(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="frontier-ballista-") as temp:
            exe = Path(temp) / "FrontierBallistaProbe.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(p for p in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if p.name != "Match.cs")
            sources.append(Path(__file__).with_name("FrontierBallistaProbe.cs"))
            sources.append(ROOT / "Mods/LargeMaps/NativeMapSession.cs")
            subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                            *["/r:" + str(p) for p in refs], *map(str, sources)], check=True)
            for mode in (None, "fixture", "target"):
                command = [str(exe), str(data), temp] + ([mode] if mode else [])
                result = subprocess.run(command, cwd=temp, capture_output=True, text=True, timeout=120)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                for line in result.stdout.splitlines():
                    if line.startswith(("Native mounted guns", "Editor catapult", "Tower size")):
                        print(line)
