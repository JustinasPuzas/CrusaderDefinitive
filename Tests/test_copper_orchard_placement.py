"""Copper orchard placement, routing, and economy recovery rules."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


class CopperOrchardPlacementTest(unittest.TestCase):
    def test_copper_orchard_placement_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        with tempfile.TemporaryDirectory(prefix="copper-orchard-checks-") as temp:
            folder = Path(temp)
            exe = folder / "CopperOrchardPlacementChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("CopperOrchardPlacementChecks.cs"))
            subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                            *["/r:" + str(path) for path in refs], *map(str, sources)], check=True)
            subprocess.run([str(exe), str(data / "Managed")], cwd=folder, check=True, timeout=30)
