"""Tower screens retain access and are measured against native catapult shots."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


class FrontierTowerScreenTest(unittest.TestCase):
    def test_native_tower_screens(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="frontier-tower-screen-") as temp:
            exe = Path(temp) / "FrontierTowerScreenProbe.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(p for p in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if p.name != "Match.cs")
            sources.extend([Path(__file__).with_name("FrontierTowerScreenProbe.cs"), ROOT / "Mods/LargeMaps/NativeMapSession.cs"])
            subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                            *["/r:" + str(p) for p in refs], *map(str, sources)], check=True)
            for mode in ("geometry", "fixture", "construction"):
                result = subprocess.run([str(exe), str(data), temp, mode], cwd=temp, capture_output=True, text=True, timeout=120)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                print(result.stdout)
            for seed in (281, 282, 283):
                for depth in range(3):
                    result = subprocess.run([str(exe), str(data), temp, "damage" + str(depth), str(seed)],
                                            cwd=temp, capture_output=True, text=True, timeout=120)
                    self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                    print(result.stdout)
                results = [json.loads((Path(temp) / ("damage" + str(depth) + "-" + str(seed) + ".json")).read_text()) for depth in range(3)]
                self.assertGreater(results[0]["damage"], 0, results)
                print("Seed", seed, "catapult tower damage for 0/1/2 protective wall courses", [r["damage"] for r in results])
