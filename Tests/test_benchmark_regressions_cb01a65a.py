"""Offline regression checks for Wave 2.7 (ticket cb01a65a):
1. P0 Wartime Ring 2 rush throttle (Open Desert / Border Patrol unsealed stone drain):
   - When !peaceActive and solo Ring 2 is unsealed (and not an observed breach repair),
     gate wartime Ring 2 adoption (GrowFrontier / CanSurveyOuterRingGrowth), non-repair
     Ring 2 masonry (BuildCurtain), and Ring 2 stone-buy (TradeFrontierStone) behind
     ownArmy >= 35 && Math.Max(threatCount, frontierThreat) < 4 && stone >= 30.
   - Never throttles peacetime Ring 2, Ring 1 sealing/repairs, or already-sealed Ring 2
     breach repairs.
2. P0 Keep quarry + OxTether cluster on the SAME side of Ring 2 (Border Patrol):
   - SelectOxTetherSite prefers stockpile/inner-keep side and same side of active Ring 2.
   - PlanRing2 / PlanAlliedUnionRing2 co-enclose quarries with nearby ox tethers (<= 18t)
     when the quarry is inside / within 12t of Ring 2's SourceMask, or co-exclude both outside
     when co-enclosure is infeasible (never slicing x=227 wall between x=237..243 quarries
     and x=223..226 ox tethers).
3. P1 Sealed Ring 2 CRENAL=26 priority window ahead of Ring 3 stone spend (Crater Lake):
   - Once Ring 2 is sealed, mount up to 12 enemy-facing CRENAL=26 battlements (and their
     backing C2/C3 columns) when stone >= 25 && threat < 4 before Ring 3 consumes stone,
     without ever delaying Ring 1/2 breach repairs.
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


class BenchmarkRegressionsCb01a65aTest(unittest.TestCase):
    def test_benchmark_regressions_cb01a65a_checks(self):
        data = find_game() / (GAME_NAME + "_Data")
        if not (data / "Managed/Assembly-CSharp.dll").is_file():
            self.skipTest("Crusader DE game assemblies are unavailable")
        framework = framework_dir()
        tmp_base = Path("D:/tmp") if Path("D:/").exists() else None
        if tmp_base is not None:
            tmp_base.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="cb01a65a-regression-checks-", dir=str(tmp_base) if tmp_base else None) as temp:
            folder = Path(temp)
            exe = folder / "BenchmarkRegressionsCb01a65aChecks.exe"
            refs = [framework / "System.Web.Extensions.dll"]
            refs.extend(data / "Managed" / (name + ".dll") for name in MANAGED)
            sources = api_sources(offline=True, online=True)
            sources.extend(path for path in (ROOT / "Mods/PlayerSkirmish").glob("*.cs") if path.name != "Match.cs")
            sources.append(Path(__file__).with_name("BenchmarkRegressionsCb01a65aChecks.cs"))
            _run([str(framework / "csc.exe"), "/nologo", "/unsafe", "/optimize+", "/platform:x64", "/out:" + str(exe),
                  *["/r:" + str(path) for path in refs], *map(str, sources)])
            _run([str(exe), str(data / "Managed")], cwd=folder, timeout=60)

    def test_wave27_source_contracts(self):
        castle_src = (ROOT / "Mods/PlayerSkirmish/Castle.cs").read_text(encoding="utf-8")
        frontier_src = (ROOT / "Mods/PlayerSkirmish/Frontier.cs").read_text(encoding="utf-8")
        eco_src = (ROOT / "Mods/PlayerSkirmish/FrontierEconomy.cs").read_text(encoding="utf-8")
        width_src = (ROOT / "Mods/PlayerSkirmish/FrontierWallWidth.cs").read_text(encoding="utf-8")
        phase2_src = (ROOT / "Shared/Game/CastlePhase2Planner.cs").read_text(encoding="utf-8")
        phase3_src = (ROOT / "Shared/Game/CastlePhase3AlliedUnion.cs").read_text(encoding="utf-8")

        self.assertIn("Ring2WartimeMinArmy", castle_src)
        self.assertIn("Ring2WartimeMaxThreat", castle_src)
        self.assertIn("Ring2WartimeMinStone", castle_src)
        self.assertIn("Ring2WallThrottledForArmyReadiness(", castle_src)
        self.assertIn("IsRing2AdoptionThrottled(", castle_src)
        self.assertIn("IsRing2CurtainThrottled(", castle_src)
        self.assertIn("IsRing2AdoptionThrottled(", frontier_src)
        self.assertIn("IsRing2CurtainThrottled(", eco_src)

        self.assertIn("OxTetherSideTier(", eco_src)
        self.assertIn("QuarryFootprintEdgeDistance(", eco_src)
        self.assertIn("ApplyPreSolveQuarryTetherCoEnclosure(", phase2_src)
        self.assertIn("EnforcePostSolveQuarryTetherSameSide(", phase2_src)
        self.assertIn("ApplyPreSolveQuarryTetherCoEnclosure(", phase3_src)
        self.assertIn("EnforcePostSolveQuarryTetherSameSide(", phase3_src)

        self.assertIn("Ring2CrenelWindowTarget", castle_src)
        self.assertIn("SealedRing2CrenelWindowActive(", castle_src)
        self.assertIn("TryPlaceSealedRing2PriorityCrenel(", castle_src)
        self.assertIn("CrenelSiteGroundClear(", width_src)
        self.assertIn("ObservePendingWallCourse(", width_src)


if __name__ == "__main__":
    unittest.main()
