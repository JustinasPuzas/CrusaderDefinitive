"""Native Frontier stone budgets, timber-free barracks and granary recovery."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


class FrontierStoneTest(unittest.TestCase):
    def test_stone_demand_and_budgets(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="frontier-stone-") as temp:
            exe = Path(temp) / "FrontierStoneProbe.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(p for p in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if p.name != "Match.cs")
            sources.append(Path(__file__).with_name("FrontierStoneProbe.cs"))
            subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                            *["/r:" + str(p) for p in refs], *map(str, sources)], check=True)
            subprocess.run([str(exe), str(data)], cwd=temp, check=True, timeout=90)
