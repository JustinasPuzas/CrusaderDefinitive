"""Heavy infantry physically screen actual firing troops without taking other duties."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


class FrontierFormationTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.data = find_game() / (GAME_NAME + "_Data")
        if not (cls.data / "Managed/Assembly-CSharp.dll").is_file():
            raise unittest.SkipTest("Crusader DE game assemblies are unavailable")
        cls.temp = tempfile.TemporaryDirectory(prefix="frontier-formation-")
        cls.addClassCleanup(cls.temp.cleanup)
        cls.folder = Path(cls.temp.name)
        cls.exe = cls.folder / "FrontierFormationProbe.exe"
        framework = framework_dir()
        refs = [framework / "System.Web.Extensions.dll"]
        refs.extend(cls.data / "Managed" / (name + ".dll") for name in MANAGED)
        sources = api_sources(offline=True, online=True)
        sources.extend(p for p in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if p.name != "Match.cs")
        sources.extend([ROOT / "Mods/LargeMaps/NativeMapSession.cs", Path(__file__).with_name("FrontierFormationProbe.cs")])
        subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(cls.exe),
                        *["/r:" + str(p) for p in refs], *map(str, sources)], check=True)

    def run_probe(self, mode, scenario="ground"):
        result = subprocess.run([str(self.exe), str(self.data), str(self.folder), mode, scenario],
                                cwd=self.folder, capture_output=True, text=True, timeout=120)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        for line in result.stdout.splitlines():
            if line.startswith(("Formation policy:", "Native formation", "Native supports:")):
                print(line)

    def test_formation_policy_and_duties(self):
        self.run_probe("policy")

    def test_native_physical_line_and_firing_cover(self):
        for scenario in ("ground", "tower", "archer", "bow"):
            with self.subTest(scenario=scenario):
                self.run_probe("fixture", scenario)
                self.run_probe("native", scenario)
