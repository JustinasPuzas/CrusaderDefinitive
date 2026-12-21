"""Offline regression checks for Wave 2.5 (ticket ee514a01):
1. P0 Ring 2 last-few-tile 0-attempt stall elimination across all 4 multi-ring maps
   (standing closed Ring 2 gate abutting walls dist<=3, inner-gate outlet PlanRing2 padding +
   multi-site BypassCurtain + unbypassable fallback outside immediate doorway, unaffordable
   final-gap SquareTower & sloped tower footprint, foreign wall bypass, redundant 1-tile spur
   prune, and redundant failed/rubble 2nd Ring 2 gate demotion -> Ring 2 seals 100%).
2. P1 Bow Ridge food liquidity: food<=30 Bread cash floor (>=55g, policy=off parity at food>30),
   surplus wood sale (Market stands, food<=25, gold<60, wood>45 keeping >=35 wood), and modest
   wartime liquidity tax at popularity>=95 && gold<100 && !peaceActive.
3. P1 Rear-protected 10x10 exterior fallback scoring (BedouinStockade, StoneBarracks, MercenaryPost)
   + 2v2 Shared-Union wartime under-garrisoned / close-threat defense throttle.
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


class BenchmarkRegressionsEe514a01Test(unittest.TestCase):
    def test_benchmark_regressions_ee514a01_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        tmp_base = Path("D:/tmp") if Path("D:/").exists() else None
        if tmp_base is not None:
            tmp_base.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="ee514a01-regression-checks-", dir=str(tmp_base) if tmp_base else None) as temp:
            folder = Path(temp)
            exe = folder / "BenchmarkRegressionsEe514a01Checks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("BenchmarkRegressionsEe514a01Checks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)

    def test_wave25_source_contracts(self):
        castle_src = (ROOT / "Mods/PlayerSkirmish/Castle.cs").read_text(encoding="utf-8")
        layers_src = (ROOT / "Mods/PlayerSkirmish/FrontierCastleLayers.cs").read_text(encoding="utf-8")
        eco_src = (ROOT / "Mods/PlayerSkirmish/FrontierEconomy.cs").read_text(encoding="utf-8")
        enclosure_src = (ROOT / "Shared/Game/TeamEnclosure.cs").read_text(encoding="utf-8")
        shared_layers_src = (ROOT / "Shared/Game/CastleLayers.cs").read_text(encoding="utf-8")

        self.assertIn("IsRedundantFailedGate(", castle_src)
        self.assertIn("DemoteRedundantFailedGateToCurtainWall(", castle_src)
        self.assertIn("BlocksImmediateGateDoorway(", enclosure_src)
        self.assertIn("PreExistingInnerOutletBlockers", shared_layers_src)
        self.assertIn("WartimeBreadEmergencyFoodAtOrBelow = 30", eco_src)
        self.assertIn("ShouldEmergencySellWoodForFood(", eco_src)
        self.assertIn("WartimeLiquidityTaxFloor(", eco_src)
        self.assertIn("ExteriorBarracksRearTier(", layers_src)
        self.assertIn("ExteriorBarracksRearScore(", layers_src)
        self.assertIn("SharedUnionWallThrottledForDefense(", castle_src)
        self.assertIn("IsSharedUnionCurtainThrottled(", castle_src)
        self.assertIn("IsSharedUnionCurtainThrottled(", eco_src)


if __name__ == "__main__":
    unittest.main()
