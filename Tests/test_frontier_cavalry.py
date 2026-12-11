"""Cavalry policy and a real horse-archer disengagement in the native engine."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


class FrontierCavalryTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.data = find_game() / (GAME_NAME + "_Data")
        if not (cls.data / "Managed/Assembly-CSharp.dll").is_file():
            raise unittest.SkipTest("Crusader DE game assemblies are unavailable")
        cls.temp = tempfile.TemporaryDirectory(prefix="frontier-cavalry-")
        cls.addClassCleanup(cls.temp.cleanup)
        cls.folder = Path(cls.temp.name)
        cls.exe = cls.folder / "FrontierCavalryProbe.exe"
        framework = framework_dir()
        refs = [framework / "System.Web.Extensions.dll"]
        refs.extend(cls.data / "Managed" / (name + ".dll") for name in MANAGED)
        sources = api_sources(offline=True, online=True)
        sources.extend(p for p in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if p.name != "Match.cs")
        sources.extend([ROOT / "Mods/LargeMaps/NativeMapSession.cs",
                        Path(__file__).with_name("FrontierCavalryProbe.cs")])
        subprocess.run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(cls.exe),
                        *["/r:" + str(p) for p in refs], *map(str, sources)], check=True)

    def run_probe(self, mode, gap=7):
        result = subprocess.run([str(self.exe), str(self.data), str(self.folder), mode, str(gap)],
                                cwd=self.folder, capture_output=True, text=True, timeout=120)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        print(result.stdout.strip())

    def test_local_policy_and_observed_movement(self):
        self.run_probe("policy")

    def test_native_moving_ranged_disengagement(self):
        for gap in (7, 3):
            with self.subTest(starting_gap=gap):
                self.run_probe("fixture", gap)
                self.run_probe("native", gap)
