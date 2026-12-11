"""Portable shields are built, crewed and moved through the native player controls."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


class FrontierShieldTest(unittest.TestCase):
    def test_native_shields(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="frontier-shields-") as temp:
            exe = Path(temp) / "FrontierShieldProbe.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(p for p in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if p.name != "Match.cs")
            sources.extend([Path(__file__).with_name("FrontierShieldProbe.cs"), ROOT / "Mods/LargeMaps/NativeMapSession.cs"])
            subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                            *["/r:" + str(p) for p in refs], *map(str, sources)], check=True)
            for mode in ("fixture", "production"):
                result = subprocess.run([str(exe), str(data), temp, mode], cwd=temp, capture_output=True, text=True, timeout=120)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                print(result.stdout)
            for seed in (281, 282, 283):
                for count in (0, 3):
                    result = subprocess.run([str(exe), str(data), temp, "arrows" + str(count), str(seed)],
                                            cwd=temp, capture_output=True, text=True, timeout=120)
                    self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                    print(result.stdout)
                result = [json.loads((Path(temp) / ("arrows" + str(count) + "-" + str(seed) + ".json")).read_text()) for count in (0, 3)]
                self.assertGreater(result[0]["damage"], 0, result)
                print("Seed", seed, "matched infantry arrow damage with 0/3 portable shields", [r["damage"] for r in result])
