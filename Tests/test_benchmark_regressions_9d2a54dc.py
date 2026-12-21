"""Offline regression checks for Wave 2.3 (ticket 9d2a54dc, from b00a8fe9 on af45c55b):
1. P0 River Crossing 11-wood deadlock recovery (Market emergency wood auto-buy to >=30,
   opening 15-wood farm reserve ahead of 4th-6th hovel/woodcutter, same-bank woodcutter BFS).
2. P1 Open Desert early Fletcher #1 scheduling (0m peace / timber startup + peaceRemaining <= 14,000t)
   and Bow Ridge Market emergency food recovery at food <= 10, gold >= 100.
3. P1 MP-Two Falls final 1-2 tile Ring 1 gap around struct 461 (310,360-363) beside a 5x5 gatehouse
   (310,364 / 310,370 BypassCurtain), seat 1 319,379 Clearance un-pause (moat sector isolation +
   DynamicExtra decay + no infinite Tries>=2 pause), and Shared Allied Union Ring 2 adoption.
4. P2 Crater Lake Tier B Fortified Resource Outpost post-Ring-2-seal 500g / 35f / bill+15s gate
   (threatCount < 4) and BuildFrontierResourcePerimeter 300g / 25f build gate.
"""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
sys.path.insert(0, str(ROOT))
from Shared.game import GAME_NAME, MANAGED, api_sources, find_game, framework_dir


def _run(command, **kwargs):
    result = subprocess.run(
        command, capture_output=True, text=True, errors="replace",
        creationflags=NO_WINDOW, **kwargs)
    if result.stdout:
        sys.stdout.write(result.stdout)
        sys.stdout.flush()
    if result.stderr:
        sys.stderr.write(result.stderr)
        sys.stderr.flush()
    result.check_returncode()
    return result


class BenchmarkRegressions9d2a54dcTest(unittest.TestCase):
    def test_benchmark_regressions_9d2a54dc_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        tmp_base = Path("D:/tmp") if Path("D:/").exists() else None
        if tmp_base is not None:
            tmp_base.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="9d2a54dc-regression-checks-", dir=str(tmp_base) if tmp_base else None) as temp:
            folder = Path(temp)
            exe = folder / "BenchmarkRegressions9d2a54dcChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("BenchmarkRegressions9d2a54dcChecks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)

    def test_wave23_source_contracts(self):
        eco_src = (ROOT / "Mods/PlayerSkirmish/FrontierEconomy.cs").read_text(encoding="utf-8")
        estate_src = (ROOT / "Mods/PlayerSkirmish/FrontierEstate.cs").read_text(encoding="utf-8")
        enclosure_src = (ROOT / "Shared/Game/TeamEnclosure.cs").read_text(encoding="utf-8")
        clearance_src = (ROOT / "Mods/PlayerSkirmish/FrontierClearance.cs").read_text(encoding="utf-8")
        phase5_src = (ROOT / "Shared/Game/CastlePhase5Outpost.cs").read_text(encoding="utf-8")
        outpost_src = (ROOT / "Mods/PlayerSkirmish/FrontierResourcePerimeter.cs").read_text(encoding="utf-8")

        self.assertIn("ShouldEmergencyBuyFrontierWood(", eco_src)
        self.assertIn("OpeningFarmWoodReserveBlocks(", eco_src)
        self.assertIn("IsPriorityFirstFletcherWindow(", eco_src)
        self.assertIn("TryEmergencyBuyFrontierFood(", eco_src)
        self.assertIn("WoodcutterStockpileDistances(", estate_src)
        self.assertIn("ExpandBypassBarrierAnchor(", enclosure_src)
        self.assertIn("MoatClearanceSectors", clearance_src)
        self.assertIn("OutpostPostRing2GoldFloor = 500", phase5_src)
        self.assertIn("OutpostPostRing2FoodFloor = 35", phase5_src)
        self.assertIn("OutpostPostRing2StoneReserveMargin = 15", phase5_src)
        self.assertIn("IsRing2SealedForOutpost(", outpost_src)
        self.assertIn("hud->gold<300 || hud->total_food<25", outpost_src)


if __name__ == "__main__":
    unittest.main()
