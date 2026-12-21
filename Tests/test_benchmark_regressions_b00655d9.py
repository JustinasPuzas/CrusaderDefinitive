"""Offline regression checks for Wave 2.4 (ticket b00655d9):
1. P0 BedouinStockade (mapper 79) exact DE 2.8.2 10x10 [-2..+7] footprint & ally Ring 1 exclusion
   (Crater Lake (640,426) vs Ring 1 wall 638..641,432 & gatehouse 644,432; MP-Two Falls Seat 2 (314,371)
   vs Seat 1 Ring 1 wall 312..318,369 & Seat 2 west gatehouse 310,367 / south wall 319,379; outward fallback).
2. P1 Bow Ridge wartime >= 55g Bread emergency cash floor ahead of non-critical stone buys and
   discretionary recruitment whenever Market stands and food <= 20 (preserving policy=off parity for food > 20).
3. P2 Post-Ring-2 Tier B stone-only outpost 150g / 35f / bill+15s survey gate & 100g / 25f build gate.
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


class BenchmarkRegressionsB00655d9Test(unittest.TestCase):
    def test_benchmark_regressions_b00655d9_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        tmp_base = Path("D:/tmp") if Path("D:/").exists() else None
        if tmp_base is not None:
            tmp_base.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="b00655d9-regression-checks-", dir=str(tmp_base) if tmp_base else None) as temp:
            folder = Path(temp)
            exe = folder / "BenchmarkRegressionsB00655d9Checks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("BenchmarkRegressionsB00655d9Checks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)

    def test_wave24_source_contracts(self):
        policy_src = (ROOT / "Shared/Game/CastleServicePolicy.cs").read_text(encoding="utf-8")
        layers_src = (ROOT / "Mods/PlayerSkirmish/FrontierCastleLayers.cs").read_text(encoding="utf-8")
        estate_src = (ROOT / "Mods/PlayerSkirmish/FrontierEstate.cs").read_text(encoding="utf-8")
        recruit_place_src = (ROOT / "Mods/PlayerSkirmish/FrontierRecruitPlacement.cs").read_text(encoding="utf-8")
        eco_src = (ROOT / "Mods/PlayerSkirmish/FrontierEconomy.cs").read_text(encoding="utf-8")
        siege_src = (ROOT / "Mods/PlayerSkirmish/FrontierSiege.cs").read_text(encoding="utf-8")
        phase5_src = (ROOT / "Shared/Game/CastlePhase5Outpost.cs").read_text(encoding="utf-8")
        outpost_src = (ROOT / "Mods/PlayerSkirmish/FrontierResourcePerimeter.cs").read_text(encoding="utf-8")
        captain_src = (ROOT / "Mods/PlayerSkirmish/Captain.cs").read_text(encoding="utf-8")

        self.assertIn("BedouinStockadeFootprintValid(", policy_src)
        self.assertIn("FourQuadBarracksFootprintValid(", layers_src)
        self.assertIn("FourQuadBarracksFootprintValid(", estate_src)
        self.assertIn("BedouinStockadeFootprintValid(", recruit_place_src)
        self.assertIn("WartimeBreadEmergencyCashFloor(", eco_src)
        self.assertIn("WartimeBreadEmergencyCashFloor(", siege_src)
        self.assertIn("OutpostPostRing2GoldFloor = 150", phase5_src)
        self.assertIn("OutpostPostRing2FoodFloor = 35", phase5_src)
        self.assertIn("OutpostPostRing2StoneReserveMargin = 15", phase5_src)
        self.assertIn("hud->gold<100 || hud->total_food<25", outpost_src)
        self.assertIn("CanRunFrontierResourceOutpost(", outpost_src)
        self.assertIn("CanRunFrontierResourceOutpost(", captain_src)


if __name__ == "__main__":
    unittest.main()
