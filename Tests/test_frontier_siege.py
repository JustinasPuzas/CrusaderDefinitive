"""Native siege execution, formation progress and verified breach coverage."""
from pathlib import Path
import json
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


class FrontierSiegeTest(unittest.TestCase):
    def test_native_siege(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        work = Path(tempfile.mkdtemp(prefix="frontier-siege-"))
        print("Siege evidence:", work, flush=True)
        exe = work / "FrontierSiegeProbe.exe"
        refs = [framework_dir() / "System.Web.Extensions.dll"]
        refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
        sources = api_sources(offline=True, online=True)
        sources.extend(p for p in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if p.name != "Match.cs")
        sources.extend([Path(__file__).with_name("FrontierSiegeProbe.cs"), ROOT / "Mods/LargeMaps/NativeMapSession.cs"])
        subprocess.run([str(framework_dir() / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                        *["/r:" + str(p) for p in refs], *map(str, sources)], check=True)
        for mode in ("decisions", "fixture", "native", "build", "forward"):
            result = subprocess.run([str(exe), str(data), str(work), mode], cwd=work,
                                    capture_output=True, text=True, timeout=180)
            print(result.stdout, flush=True)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        for name in ("siege.json", "siege-build.json"):
            result = json.loads((work / name).read_text())
            self.assertGreater(result["damage"], 0)
            self.assertGreater(result["selected"], 0)
            self.assertTrue(result["closedHold"])
            self.assertTrue(result["passable"])
            self.assertGreaterEqual(result["arrived"], 4)
            if name == "siege-build.json":
                self.assertTrue(result["pieceMoved"])


if __name__ == "__main__":
    unittest.main()
